using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MT_GRMS.Api.Common;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Tax;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using MT_GRMS.Infrastructure.Services.Tax;
using Npgsql;

namespace MT_GRMS.IntegrationTests;

public sealed class Wave0TaxEInvoicePostgresProbeTests : IAsyncLifetime
{
    private const string TenantId = "tenant-wave0-pg";
    private readonly string _schema = $"audit_probe_{Guid.NewGuid():N}";
    private string? _adminConnection;
    private string _isolatedConnection = string.Empty;

    private sealed class TestTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = TenantId;
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public Guid? CurrentBranchId { get; set; }
        public string CurrentRole { get; set; } = SystemRoles.StoreOwner;

        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }

        public void SetRole(string? role) => CurrentRole = role ?? string.Empty;
    }

    private sealed class IsolatedSchemaInterceptor(string schema) : DbConnectionInterceptor
    {
        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"SET search_path TO \"{schema}\"";
            cmd.ExecuteNonQuery();
            cmd.CommandText = "SELECT current_schema()";
            Assert.Equal(schema, cmd.ExecuteScalar() as string);
        }

        public override async Task ConnectionOpenedAsync(
            DbConnection connection,
            ConnectionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = $"SET search_path TO \"{schema}\"";
            await cmd.ExecuteNonQueryAsync(cancellationToken);
            cmd.CommandText = "SELECT current_schema()";
            Assert.Equal(schema, await cmd.ExecuteScalarAsync(cancellationToken) as string);
        }
    }

    public async Task InitializeAsync()
    {
        AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
        EnvLoader.Load();
        var raw = Environment.GetEnvironmentVariable("DB_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(raw))
            throw new InvalidOperationException("DB_CONNECTION_STRING is required for isolated PostgreSQL probe tests.");

        var builder = new NpgsqlConnectionStringBuilder(raw)
        {
            Pooling = false,
            IncludeErrorDetail = false,
            Timeout = 20
        };
        if (!string.IsNullOrWhiteSpace(builder.Host))
        {
            builder.Host = builder.Host.Replace("-pooler.", ".", StringComparison.OrdinalIgnoreCase);
        }

        _adminConnection = builder.ConnectionString;
        _isolatedConnection = new NpgsqlConnectionStringBuilder(_adminConnection)
        {
            SearchPath = _schema,
            Pooling = true,
            MaxPoolSize = 4,
            ApplicationName = _schema
        }.ConnectionString;

        await using var admin = new NpgsqlConnection(_adminConnection);
        await admin.OpenAsync();
        await using (var createCmd = new NpgsqlCommand($"CREATE SCHEMA \"{_schema}\"", admin))
        {
            await createCmd.ExecuteNonQueryAsync();
        }

        await using var db = CreateDbContext(new TestTenantContext());
        await db.Database.OpenConnectionAsync();
        var currentSchema = await db.Database.SqlQueryRaw<string>("SELECT current_schema() AS \"Value\"").SingleAsync();
        Assert.Equal(_schema, currentSchema);
        await db.Database.ExecuteSqlRawAsync(db.Database.GenerateCreateScript());
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(_adminConnection)) return;
        if (!_schema.StartsWith("audit_probe_", StringComparison.Ordinal) || _schema.Length != 44)
            throw new InvalidOperationException("Refusing to drop unexpected schema name.");

        await using (var poolConn = new NpgsqlConnection(_isolatedConnection))
        {
            NpgsqlConnection.ClearPool(poolConn);
        }

        await using var admin = new NpgsqlConnection(_adminConnection);
        await admin.OpenAsync();
        await using var dropCmd = new NpgsqlCommand($"DROP SCHEMA IF EXISTS \"{_schema}\" CASCADE", admin);
        await dropCmd.ExecuteNonQueryAsync();
    }

    private AppDbContext CreateDbContext(ITenantContext tenantContext)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(_isolatedConnection)
            .AddInterceptors(new IsolatedSchemaInterceptor(_schema))
            .Options;
        return new AppDbContext(options, tenantContext);
    }

    private static EInvoiceService CreateEInvoiceService(
        AppDbContext db,
        ITenantContext tenantCtx)
    {
        var eInvRepo = new EInvoiceRepository(db);
        var taxRepo = new HouseholdTaxRepository(db, tenantCtx);
        var uow = new UnitOfWork(db);
        var lockGuard = new TaxPeriodLockGuard(taxRepo);

        var ctor = typeof(EInvoiceService)
            .GetConstructors()
            .OrderByDescending(c => c.GetParameters().Length)
            .First();
        var parameters = ctor.GetParameters();
        var args = new object?[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            var pt = parameters[i].ParameterType;
            if (pt == typeof(IEInvoiceRepository)) args[i] = eInvRepo;
            else if (pt == typeof(IHouseholdTaxRepository)) args[i] = taxRepo;
            else if (pt == typeof(ITenantContext)) args[i] = tenantCtx;
            else if (pt == typeof(IUnitOfWork)) args[i] = uow;
            else if (pt == typeof(ITaxPeriodLockGuard)) args[i] = lockGuard;
            else args[i] = parameters[i].HasDefaultValue ? parameters[i].DefaultValue : null;
        }
        return (EInvoiceService)ctor.Invoke(args);
    }

    [Fact]
    public async Task DuplicateTenantSymbolNumber_RejectedByPostgresUniqueIndex_23505_WhileSoftDeletedAllowsReuse()
    {
        var tenantCtx = new TestTenantContext();
        await using var db = CreateDbContext(tenantCtx);

        var branch = new Branch
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchCode = "CN-PG-01",
            Name = "Chi nhánh PG 01",
            IsActive = true
        };
        tenantCtx.CurrentBranchId = branch.Id;

        db.Tenants.Add(new Tenant
        {
            Id = TenantId,
            Name = "Hộ kinh doanh PG",
            Subdomain = "pgprobe",
            Code = "PGPROBE",
            TaxCode = "0312345678",
            DefaultInvoiceSymbol = "2C26MMT",
            TaxApprovedDate = new DateOnly(2026, 1, 1)
        });
        db.Branches.Add(branch);

        var order1 = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "HD-PG-001",
            OrderDate = new DateTime(2026, 3, 1, 5, 0, 0, DateTimeKind.Utc),
            BusinessDate = new DateOnly(2026, 3, 1),
            TotalAmount = 100_000m,
            FinalAmount = 100_000m,
            PaymentStatus = "PAID",
            Status = "Completed"
        };
        var order2 = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "HD-PG-002",
            OrderDate = new DateTime(2026, 3, 1, 6, 0, 0, DateTimeKind.Utc),
            BusinessDate = new DateOnly(2026, 3, 1),
            TotalAmount = 200_000m,
            FinalAmount = 200_000m,
            PaymentStatus = "PAID",
            Status = "Completed"
        };
        db.Orders.AddRange(order1, order2);
        await db.SaveChangesAsync();

        // 1. Verify UX_EInvoices_Tenant_Symbol_Number exists in isolated schema on PostgreSQL
        var indexExists = await db.Database.SqlQuery<int>(
            $"""
            SELECT count(*)::int AS "Value"
            FROM pg_indexes
            WHERE schemaname = {_schema}
              AND indexname = 'UX_EInvoices_Tenant_Symbol_Number'
            """).SingleAsync();
        Assert.Equal(1, indexExists);

        // 2. Service-level: MarkSubmittedAsync must reject duplicate (TenantId, InvoiceSymbol, InvoiceNumber)
        var eInvService = CreateEInvoiceService(db, tenantCtx);
        var inv1 = await eInvService.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(OrderId: order1.Id, BuyerName: "Khách 1"));
        var inv2 = await eInvService.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(OrderId: order2.Id, BuyerName: "Khách 2"));

        await eInvService.MarkSubmittedAsync(
            new MarkEInvoicesSubmittedRequest([new MarkEInvoiceSubmittedItem(inv1.Id, "00000001")]));

        await Assert.ThrowsAsync<BusinessException>(() =>
            eInvService.MarkSubmittedAsync(
                new MarkEInvoicesSubmittedRequest([new MarkEInvoiceSubmittedItem(inv2.Id, "00000001")])));

        // 3. DB-level: Direct active duplicate insert throws 23505; soft-deleted record allows reuse
        var rawActive1 = new EInvoice
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            ReferenceCode = "RAW-DUP-1",
            InvoiceSymbol = "2C26MMT",
            InvoiceNumber = "00000999",
            InvoiceDate = new DateOnly(2026, 3, 2),
            Nature = EInvoiceNature.Original,
            Amount = 50_000m,
            PaymentMethod = "TM",
            BuyerType = EInvoiceBuyerType.Personal,
            BuyerName = "Raw 1",
            SubmissionStatus = EInvoiceSubmissionStatus.Submitted,
            SubmittedAtUtc = DateTime.UtcNow,
            IsDeleted = false
        };
        db.EInvoices.Add(rawActive1);
        await db.SaveChangesAsync();

        var rawActive2 = new EInvoice
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            ReferenceCode = "RAW-DUP-2",
            InvoiceSymbol = "2C26MMT",
            InvoiceNumber = "00000999",
            InvoiceDate = new DateOnly(2026, 3, 2),
            Nature = EInvoiceNature.Original,
            Amount = 50_000m,
            PaymentMethod = "TM",
            BuyerType = EInvoiceBuyerType.Personal,
            BuyerName = "Raw 2",
            SubmissionStatus = EInvoiceSubmissionStatus.Unsubmitted,
            IsDeleted = false
        };
        db.EInvoices.Add(rawActive2);
        var dbEx = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        var pgEx = Assert.IsType<PostgresException>(dbEx.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, pgEx.SqlState);

        db.Entry(rawActive2).State = EntityState.Detached;
        await db.Database.ExecuteSqlRawAsync(
            """UPDATE "EInvoices" SET "IsDeleted" = true WHERE "Id" = {0}""",
            rawActive1.Id);

        var rawReuse = new EInvoice
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            ReferenceCode = "RAW-REUSE-1",
            InvoiceSymbol = "2C26MMT",
            InvoiceNumber = "00000999",
            InvoiceDate = new DateOnly(2026, 3, 3),
            Nature = EInvoiceNature.Original,
            Amount = 50_000m,
            PaymentMethod = "TM",
            BuyerType = EInvoiceBuyerType.Personal,
            BuyerName = "Raw Reuse",
            SubmissionStatus = EInvoiceSubmissionStatus.Unsubmitted,
            IsDeleted = false
        };
        db.EInvoices.Add(rawReuse);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task CreateFromOrder_NonCompletedOrder_PendingPickupOrPendingPayment_Rejected()
    {
        var tenantCtx = new TestTenantContext();
        await using var db = CreateDbContext(tenantCtx);

        var branch = new Branch
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchCode = "CN-PG-02",
            Name = "Chi nhánh PG 02",
            IsActive = true
        };
        tenantCtx.CurrentBranchId = branch.Id;

        db.Tenants.Add(new Tenant
        {
            Id = TenantId,
            Name = "Hộ kinh doanh PG 2",
            Subdomain = "pgprobe2",
            Code = "PGPROBE2",
            TaxCode = "0312345678",
            DefaultInvoiceSymbol = "2C26MMT",
            TaxApprovedDate = new DateOnly(2026, 1, 1)
        });
        db.Branches.Add(branch);

        var pendingPickupOrder = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "PO-PG-001",
            OrderDate = new DateTime(2026, 3, 5, 5, 0, 0, DateTimeKind.Utc),
            BusinessDate = new DateOnly(2026, 3, 5),
            TotalAmount = 300_000m,
            FinalAmount = 300_000m,
            PaymentStatus = "PENDING",
            Status = "PendingPickup"
        };
        var pendingPaymentOrder = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "HD-PG-PEND",
            OrderDate = new DateTime(2026, 3, 5, 6, 0, 0, DateTimeKind.Utc),
            BusinessDate = new DateOnly(2026, 3, 5),
            TotalAmount = 200_000m,
            FinalAmount = 200_000m,
            PaymentStatus = "PENDING_PAYMENT",
            Status = "PendingPayment"
        };
        db.Orders.AddRange(pendingPickupOrder, pendingPaymentOrder);
        await db.SaveChangesAsync();

        var eInvService = CreateEInvoiceService(db, tenantCtx);

        await Assert.ThrowsAsync<BusinessException>(() =>
            eInvService.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(
                OrderId: pendingPickupOrder.Id,
                BuyerName: "Khách đặt trước")));

        await Assert.ThrowsAsync<BusinessException>(() =>
            eInvService.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(
                OrderId: pendingPaymentOrder.Id,
                BuyerName: "Khách chờ QR")));
    }
}
