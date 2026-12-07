using System.Data.Common;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MT_GRMS.Api.Common;
using MT_GRMS.Api.Filters;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using Npgsql;

namespace MT_GRMS.IntegrationTests;

/// <summary>
/// Wave 0 Probe-B (PostgreSQL Integration):
/// Reproduces real PostgreSQL concurrency, shared-bank branch attribution, and +07:00 / half-open interval bugs
/// in an isolated temporary schema without touching the public schema.
/// </summary>
public class Wave0CashbookPostgresProbeTests
{
    [Fact]
    public async Task IdempotencyFilter_ConcurrentDuplicateKey23505_RollsBackToSavepointAndReplaysResponse_Without25P02()
    {
        await using var harness = await IsolatedPostgresHarness.CreateAsync();
        const string tenantId = "tenant-pg-idem";
        var userId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var idempotencyKey = Guid.NewGuid().ToString("N");

        var interceptor = new PauseBeforeIdempotencyInsertInterceptor();

        var tenantCtx1 = new ProbeTenantContext(tenantId, userId, branchId, SystemRoles.StoreOwner);
        var tenantCtx2 = new ProbeTenantContext(tenantId, userId, branchId, SystemRoles.StoreOwner);

        await using var db1 = harness.CreateDbContext(tenantCtx1);
        await using var db2 = harness.CreateDbContext(tenantCtx2, interceptor);

        var filter1 = new IdempotencyFilter(db1, tenantCtx1, useProblemDetails: false, transactional: true);
        var filter2 = new IdempotencyFilter(db2, tenantCtx2, useProblemDetails: false, transactional: true);

        var payload1 = new Dictionary<string, object?>
        {
            ["amount"] = 250_000m,
            ["categoryCode"] = "OFF_POS_SALE"
        };
        var payload2 = new Dictionary<string, object?>
        {
            ["amount"] = 250_000m,
            ["categoryCode"] = "OFF_POS_SALE"
        };

        var execCtx1 = CreateExecutingContext("POST", "/api/cashbook/receipts", idempotencyKey, payload1);
        var execCtx2 = CreateExecutingContext("POST", "/api/cashbook/receipts", idempotencyKey, payload2);

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        // Request 2 enters first, passes initial SELECT, and pauses right before INSERT INTO "IdempotencyRecords"
        var req2DelegateCalled = false;
        var task2 = Task.Run(async () =>
        {
            await filter2.OnActionExecutionAsync(execCtx2, () =>
            {
                req2DelegateCalled = true;
                return Task.FromResult(new ActionExecutedContext(execCtx2, [], execCtx2.Controller)
                {
                    Result = new ObjectResult(new { voucherCode = "PT-RACE-002" }) { StatusCode = 200 }
                });
            });
        }, timeoutCts.Token);

        try
        {
            await interceptor.InsertReached.WaitAsync(timeoutCts.Token);

            // While Request 2 is inside an open transaction before INSERT, Request 1 runs and commits COMPLETED
            await filter1.OnActionExecutionAsync(execCtx1, () =>
                Task.FromResult(new ActionExecutedContext(execCtx1, [], execCtx1.Controller)
                {
                    Result = new ObjectResult(new { voucherCode = "PT-RACE-001" }) { StatusCode = 200 }
                }));
        }
        finally
        {
            interceptor.ReleaseInsert();
        }

        // Before Wave 2 fix: Request 2 hits Postgres 23505 -> transaction enters 25P02 aborted state -> throws PostgresException (25P02).
        // After Wave 2 fix: Savepoint rollback recovers the transaction and replays Request 1's 200 response.
        await task2;

        Assert.False(req2DelegateCalled);
        var replayed = Assert.IsType<ContentResult>(execCtx2.Result);
        Assert.Equal(200, replayed.StatusCode);
        using var json = JsonDocument.Parse(replayed.Content!);
        Assert.Equal("PT-RACE-001", json.RootElement.GetProperty("voucherCode").GetString());
    }

    [Fact]
    public async Task SharedBankVoucher_PersistsOriginatingBranchId_InsteadOfNull()
    {
        await using var harness = await IsolatedPostgresHarness.CreateAsync();
        const string tenantId = "tenant-pg-shared-bank";
        var userId = Guid.NewGuid();
        var branchAId = Guid.NewGuid();
        var branchBId = Guid.NewGuid();
        var sharedBankId = Guid.NewGuid();

        var tenantCtx = new ProbeTenantContext(tenantId, userId, branchAId, SystemRoles.StoreOwner);
        await using var db = harness.CreateDbContext(tenantCtx);

        db.Tenants.Add(new Tenant
        {
            Id = tenantId,
            Name = "Chuỗi An Nhiên",
            Subdomain = tenantId,
            Code = tenantId,
            Status = "ACTIVE"
        });
        db.Branches.AddRange(
            new Branch
            {
                Id = branchAId,
                TenantId = tenantId,
                BranchCode = "CN-A",
                Name = "Chi nhánh A",
                IsActive = true
            },
            new Branch
            {
                Id = branchBId,
                TenantId = tenantId,
                BranchCode = "CN-B",
                Name = "Chi nhánh B",
                IsActive = true
            });
        db.FinanceAccounts.Add(new FinanceAccount
        {
            Id = sharedBankId,
            TenantId = tenantId,
            BranchId = null, // Shared chain bank account
            AccountType = FinanceAccountType.Bank,
            AccountName = "Ngân hàng dùng chung toàn chuỗi",
            BankName = "MBBank",
            BankCode = "MB",
            AccountNumber = "999888777",
            AccountHolderName = "CHU HO KINH DOANH",
            CurrentBalance = 1_000_000m,
            IsActive = true
        });
        await db.SaveChangesAsync();

        var cashbookService = new CashbookService(
            new CashbookRepository(db, tenantCtx),
            new GenericRepository<FinanceAccount>(db),
            tenantCtx,
            new UnitOfWork(db),
            new GenericRepository<Branch>(db));

        var receipt = await cashbookService.CreateReceiptAsync(new CreateReceiptRequest(
            AccountId: sharedBankId,
            Amount: 350_000m,
            Category: "Thu bán hàng ngoài POS",
            Description: "Thu qua ngân hàng dùng chung tại Chi nhánh A",
            ReferenceCode: "PT-SHARED-A1",
            CategoryCode: "OFF_POS_SALE",
            IsTaxApplicable: true));

        var payment = await cashbookService.CreatePaymentAsync(new CreatePaymentRequest(
            AccountId: sharedBankId,
            Amount: 100_000m,
            Category: "Chi phí vận hành",
            Description: "Chi điện nước từ ngân hàng dùng chung tại Chi nhánh A",
            ReferenceCode: "PC-SHARED-A1",
            CategoryCode: "OTHER_PAYMENT",
            IsTaxApplicable: true));

        var persistedReceipt = await db.CashbookEntries.AsNoTracking().SingleAsync(e => e.Id == receipt.Id);
        var persistedPayment = await db.CashbookEntries.AsNoTracking().SingleAsync(e => e.Id == payment.Id);

        // Before Wave 2 fix: CashbookService passes account.BranchId (null), losing branch attribution.
        // After Wave 2 fix (Q3-3A): Shared bank entry persists the originating branchAId.
        Assert.Equal(branchAId, receipt.BranchId);
        Assert.Equal(branchAId, persistedReceipt.BranchId);
        Assert.Equal(branchAId, payment.BranchId);
        Assert.Equal(branchAId, persistedPayment.BranchId);
    }

    [Fact]
    public async Task CashbookDateQuery_UnspecifiedAndVietnamTimezoneBoundary_MatchesHalfOpenInterval()
    {
        await using var harness = await IsolatedPostgresHarness.CreateAsync();
        const string tenantId = "tenant-pg-tz";
        var userId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var safeId = Guid.NewGuid();

        var tenantCtx = new ProbeTenantContext(tenantId, userId, branchId, SystemRoles.StoreOwner);
        await using var db = harness.CreateDbContext(tenantCtx);

        db.Tenants.Add(new Tenant
        {
            Id = tenantId,
            Name = "Cửa hàng TZ",
            Subdomain = tenantId,
            Code = tenantId,
            Status = "ACTIVE"
        });
        db.Branches.Add(new Branch
        {
            Id = branchId,
            TenantId = tenantId,
            BranchCode = "CN-TZ",
            Name = "Chi nhánh TZ",
            IsActive = true
        });
        db.FinanceAccounts.Add(new FinanceAccount
        {
            Id = safeId,
            TenantId = tenantId,
            BranchId = branchId,
            AccountType = FinanceAccountType.Safe,
            AccountName = "Két sắt TZ",
            CurrentBalance = 5_000_000m,
            IsActive = true
        });
        await db.SaveChangesAsync();

        var cashbookService = new CashbookService(
            new CashbookRepository(db, tenantCtx),
            new GenericRepository<FinanceAccount>(db),
            tenantCtx,
            new UnitOfWork(db),
            new GenericRepository<Branch>(db));

        // 1. Submit Unspecified 2026-03-31 20:00:00 (20:00 VN +07:00 = 13:00 UTC, still Q1)
        var q1Voucher = await cashbookService.CreateReceiptAsync(new CreateReceiptRequest(
            AccountId: safeId,
            Amount: 200_000m,
            Category: "Thu bán hàng ngoài POS",
            Description: "Phiếu cuối Q1 lúc 20:00 giờ VN",
            ReferenceCode: "PT-Q1-2000",
            CategoryCode: "OFF_POS_SALE",
            IsTaxApplicable: true,
            OccurredAtUtc: new DateTime(2026, 3, 31, 20, 0, 0, DateTimeKind.Unspecified)));

        var persistedQ1 = await db.CashbookEntries.AsNoTracking().SingleAsync(e => e.Id == q1Voucher.Id);
        // Before Wave 2 fix: saved as 2026-03-31 20:00:00 UTC (2026-04-01 03:00 VN = Q2!).
        Assert.Equal(new DateTime(2026, 3, 31, 13, 0, 0, DateTimeKind.Utc), persistedQ1.OccurredAtUtc);

        // 2. Seed exact VN day boundary records on PostgreSQL:
        //    - 2026-12-01 23:30:00 +07:00 = 2026-12-01 16:30:00 UTC
        //    - 2026-12-01 23:59:59.999999 +07:00 = 2026-12-01 16:59:59.999999 UTC (1 microsecond before midnight)
        //    - 2026-12-02 00:00:00 +07:00 = 2026-12-01 17:00:00 UTC (exact start of next day)
        var lateDec1Id = Guid.NewGuid();
        var lastMicroDec1Id = Guid.NewGuid();
        var midnightDec2Id = Guid.NewGuid();

        db.CashbookEntries.AddRange(
            new CashbookEntry
            {
                Id = lateDec1Id,
                TenantId = tenantId,
                AccountId = safeId,
                BranchId = branchId,
                EntryCode = "CB-DEC1-2330",
                EntryType = CashbookEntryType.Receipt,
                Amount = 100_000m,
                BalanceAfter = 5_300_000m,
                SourceType = CashbookSourceTypes.Manual,
                CategoryCode = "OTHER_INCOME",
                ReferenceCode = "REF-2330",
                Description = "Giao dịch 23:30 +07:00 ngày 01/12",
                OccurredAtUtc = new DateTime(2026, 12, 1, 16, 30, 0, DateTimeKind.Utc)
            },
            new CashbookEntry
            {
                Id = lastMicroDec1Id,
                TenantId = tenantId,
                AccountId = safeId,
                BranchId = branchId,
                EntryCode = "CB-DEC1-235959",
                EntryType = CashbookEntryType.Receipt,
                Amount = 150_000m,
                BalanceAfter = 5_450_000m,
                SourceType = CashbookSourceTypes.Manual,
                CategoryCode = "OTHER_INCOME",
                ReferenceCode = "REF-235959",
                Description = "Giao dịch 23:59:59.999999 +07:00 ngày 01/12",
                OccurredAtUtc = new DateTime(2026, 12, 1, 16, 59, 59, 999, DateTimeKind.Utc).AddTicks(9990)
            },
            new CashbookEntry
            {
                Id = midnightDec2Id,
                TenantId = tenantId,
                AccountId = safeId,
                BranchId = branchId,
                EntryCode = "CB-DEC2-0000",
                EntryType = CashbookEntryType.Receipt,
                Amount = 250_000m,
                BalanceAfter = 5_700_000m,
                SourceType = CashbookSourceTypes.Manual,
                CategoryCode = "OTHER_INCOME",
                ReferenceCode = "REF-0000",
                Description = "Giao dịch 00:00:00 +07:00 ngày 02/12",
                OccurredAtUtc = new DateTime(2026, 12, 1, 17, 0, 0, DateTimeKind.Utc)
            });
        await db.SaveChangesAsync();

        var mar31Page = await cashbookService.GetEntriesPageAsync(new CashbookEntryQuery(
            AccountId: safeId,
            FromDate: new DateTime(2026, 3, 31, 0, 0, 0, DateTimeKind.Unspecified),
            ToDate: new DateTime(2026, 3, 31, 0, 0, 0, DateTimeKind.Unspecified)));
        Assert.Contains(mar31Page.Items, x => x.Id == q1Voucher.Id);

        var dec1Page = await cashbookService.GetEntriesPageAsync(new CashbookEntryQuery(
            AccountId: safeId,
            FromDate: new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Unspecified),
            ToDate: new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Unspecified)));
        Assert.Contains(dec1Page.Items, x => x.Id == lateDec1Id);
        Assert.Contains(dec1Page.Items, x => x.Id == lastMicroDec1Id);
        Assert.DoesNotContain(dec1Page.Items, x => x.Id == midnightDec2Id);

        var dec2Page = await cashbookService.GetEntriesPageAsync(new CashbookEntryQuery(
            AccountId: safeId,
            FromDate: new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Unspecified),
            ToDate: new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Unspecified)));
        Assert.Contains(dec2Page.Items, x => x.Id == midnightDec2Id);
        Assert.DoesNotContain(dec2Page.Items, x => x.Id == lateDec1Id);
        Assert.DoesNotContain(dec2Page.Items, x => x.Id == lastMicroDec1Id);
    }

    private static ActionExecutingContext CreateExecutingContext(
        string method,
        string path,
        string idempotencyKey,
        Dictionary<string, object?> actionArgs)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Method = method;
        httpContext.Request.Path = path;
        httpContext.Request.Headers["Idempotency-Key"] = idempotencyKey;

        var actionContext = new ActionContext(
            httpContext,
            new RouteData(),
            new ActionDescriptor(),
            new ModelStateDictionary());

        return new ActionExecutingContext(
            actionContext,
            [],
            actionArgs,
            controller: new object());
    }

    private sealed class ProbeTenantContext : ITenantContext
    {
        public ProbeTenantContext(string tenantId, Guid userId, Guid? branchId, string role)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
            CurrentRole = role;
        }

        public string CurrentTenantId { get; private set; }
        public Guid CurrentUserId { get; private set; }
        public Guid? CurrentBranchId { get; private set; }
        public string CurrentRole { get; private set; }

        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }

        public void SetRole(string? role) => CurrentRole = role?.Trim() ?? string.Empty;
    }

    private sealed class PauseBeforeIdempotencyInsertInterceptor : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _insertReached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _triggered;

        public Task InsertReached => _insertReached.Task;
        public void ReleaseInsert() => _release.TrySetResult();

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            await WaitIfInsertAsync(command, cancellationToken);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await WaitIfInsertAsync(command, cancellationToken);
            return result;
        }

        public override async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            await WaitIfInsertAsync(command, cancellationToken);
            return result;
        }

        private async Task WaitIfInsertAsync(DbCommand command, CancellationToken cancellationToken)
        {
            if (command.CommandText.Contains("INSERT INTO \"IdempotencyRecords\"", StringComparison.Ordinal) &&
                Interlocked.Exchange(ref _triggered, 1) == 0)
            {
                _insertReached.TrySetResult();
                await _release.Task.WaitAsync(cancellationToken);
            }
        }
    }

    private sealed class IsolatedPostgresHarness : IAsyncDisposable
    {
        private readonly NpgsqlConnection _adminConnection;
        private readonly string _schema;
        private readonly string _isolatedConnectionString;

        private IsolatedPostgresHarness(NpgsqlConnection adminConnection, string schema, string isolatedConnectionString)
        {
            _adminConnection = adminConnection;
            _schema = schema;
            _isolatedConnectionString = isolatedConnectionString;
        }

        public static async Task<IsolatedPostgresHarness> CreateAsync()
        {
            AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
            EnvLoader.Load();
            var rawConnectionString = Environment.GetEnvironmentVariable("DB_CONNECTION_STRING");
            if (string.IsNullOrWhiteSpace(rawConnectionString))
            {
                throw new InvalidOperationException("DB_CONNECTION_STRING is required in .env to run Wave 0 PostgreSQL probe tests.");
            }

            var schema = $"audit_probe_{Guid.NewGuid():N}";
            var targetBuilder = new NpgsqlConnectionStringBuilder(rawConnectionString)
            {
                Pooling = false,
                IncludeErrorDetail = false,
                Timeout = 15
            };
            targetBuilder.Host = targetBuilder.Host!.Replace("-pooler.", ".", StringComparison.OrdinalIgnoreCase);

            var isolatedBuilder = new NpgsqlConnectionStringBuilder(targetBuilder.ConnectionString)
            {
                SearchPath = schema,
                Pooling = true,
                MaxPoolSize = 8,
                ApplicationName = schema
            };

            var adminConnection = new NpgsqlConnection(targetBuilder.ConnectionString);
            var harness = new IsolatedPostgresHarness(adminConnection, schema, isolatedBuilder.ConnectionString);

            try
            {
                await adminConnection.OpenAsync();
                await using (var createCmd = new NpgsqlCommand($"CREATE SCHEMA \"{schema}\"", adminConnection))
                {
                    await createCmd.ExecuteNonQueryAsync();
                }

                await using var setupDb = harness.CreateDbContext(new ProbeTenantContext("bootstrap", Guid.Empty, null, SystemRoles.StoreOwner));
                await setupDb.Database.OpenConnectionAsync();
                Assert.Equal(schema, await setupDb.Database.SqlQueryRaw<string>("SELECT current_schema() AS \"Value\"").SingleAsync());

                var ddlScript = setupDb.Database.GenerateCreateScript();
                await using var ddlCmd = new NpgsqlCommand(ddlScript, (NpgsqlConnection)setupDb.Database.GetDbConnection());
                await ddlCmd.ExecuteNonQueryAsync();

                return harness;
            }
            catch
            {
                await harness.DisposeAsync();
                throw;
            }
        }

        public AppDbContext CreateDbContext(ITenantContext tenantContext, params IInterceptor[] extraInterceptors)
        {
            var interceptors = new List<IInterceptor> { new IsolatedSchemaInterceptor(_schema) };
            interceptors.AddRange(extraInterceptors);

            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(_isolatedConnectionString)
                .AddInterceptors(interceptors)
                .Options;

            return new AppDbContext(options, tenantContext);
        }

        public async ValueTask DisposeAsync()
        {
            await using (_adminConnection)
            {
                if (_adminConnection.State != System.Data.ConnectionState.Open)
                {
                    return;
                }

                await using var dropCmd = new NpgsqlCommand($"DROP SCHEMA IF EXISTS \"{ _schema }\" CASCADE", _adminConnection);
                await dropCmd.ExecuteNonQueryAsync();
            }
        }
    }

    private sealed class IsolatedSchemaInterceptor(string schema) : DbConnectionInterceptor
    {
        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SET search_path TO \"{schema}\"";
            command.ExecuteNonQuery();
        }

        public override async Task ConnectionOpenedAsync(
            DbConnection connection,
            ConnectionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SET search_path TO \"{schema}\"";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
