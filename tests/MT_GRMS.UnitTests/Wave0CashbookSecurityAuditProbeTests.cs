using System.Linq.Expressions;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MT_GRMS.Api.Controllers;
using MT_GRMS.Api.Hubs;
using MT_GRMS.Infrastructure.Services.SePay;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Finance.FinanceAccounts;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Application.Reports;
using MT_GRMS.Application.Tax;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Entities.System;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using MT_GRMS.Infrastructure.Services;
using MT_GRMS.Infrastructure.Workers;

namespace MT_GRMS.UnitTests;

/// <summary>
/// Wave 0 Probe-B (Unit Tests):
/// Reproduces security, cashbook Q6-C/validation, dashboard historical branch retention,
/// and OperationalReminderWorker multi-tenant / Group 1 vs Group 2 defects.
/// </summary>
public class Wave0CashbookSecurityAuditProbeTests
{
    [Fact]
    public async Task PaymentsController_CheckOrderStatus_CrossBranchStaff_RejectsForbidden()
    {
        const string tenantId = "tenant-check-branch";
        var branchA = Guid.NewGuid();
        var branchB = Guid.NewGuid();

        var tenantCtx = new ProbeTenantContext(tenantId, Guid.NewGuid(), branchA, SystemRoles.Staff);
        await using var db = CreateInMemoryDbContext(tenantCtx);

        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BranchId = branchB,
            OrderCode = "HD20261201001",
            Status = "PendingPayment",
            PaymentStatus = "PENDING_PAYMENT",
            TotalAmount = 500_000m,
            FinalAmount = 500_000m
        });
        await db.SaveChangesAsync();

        var controller = CreatePaymentsController(db, tenantCtx);
        controller.ControllerContext = CreateControllerContext(SystemRoles.Staff, tenantId, branchA);

        IActionResult? actionResult = null;
        BusinessException? thrownBizEx = null;
        try
        {
            actionResult = await controller.CheckOrderStatus("HD20261201001", CancellationToken.None);
        }
        catch (BusinessException ex)
        {
            thrownBizEx = ex;
        }

        // Before Wave 2 fix: returns OkObjectResult (200) leaking Branch B's order to Branch A staff.
        // After Wave 2 fix: BranchScopeGuard throws BusinessException("FORBIDDEN") or controller returns 403 ForbidResult.
        if (thrownBizEx != null)
        {
            Assert.Equal("FORBIDDEN", thrownBizEx.ErrorCode);
        }
        else
        {
            Assert.NotNull(actionResult);
            var isForbid = actionResult is ForbidResult
                || (actionResult is IStatusCodeActionResult statusRes && statusRes.StatusCode == StatusCodes.Status403Forbidden);
            Assert.True(isForbid, $"Expected 403 Forbidden for cross-branch Staff access, but got {actionResult!.GetType().Name}.");
        }
    }

    [Fact]
    public async Task PaymentsController_MissingTenantContext_RejectsWithoutHardcodedFallback()
    {
        var tenantCtx = new ProbeTenantContext(string.Empty, Guid.Empty, null, string.Empty);
        await using var db = CreateInMemoryDbContext(tenantCtx);

        // Seed the previously hardcoded fallback tenant with an active branch + bank account
        const string hardcodedFallbackTenant = "tenant_an_nhien_02";
        var fallbackBranchId = Guid.NewGuid();
        var fallbackBankId = Guid.NewGuid();
        db.Tenants.Add(new Tenant
        {
            Id = hardcodedFallbackTenant,
            Name = "An Nhiên 02",
            Subdomain = hardcodedFallbackTenant,
            Code = hardcodedFallbackTenant,
            Status = "ACTIVE",
            IsSepayEnabled = true
        });
        db.Branches.Add(new Branch
        {
            Id = fallbackBranchId,
            TenantId = hardcodedFallbackTenant,
            BranchCode = "AN02",
            Name = "An Nhiên CN2",
            IsActive = true,
            CurrentBankFinanceAccountId = fallbackBankId
        });
        db.FinanceAccounts.Add(new FinanceAccount
        {
            Id = fallbackBankId,
            TenantId = hardcodedFallbackTenant,
            BranchId = fallbackBranchId,
            AccountType = FinanceAccountType.Bank,
            AccountName = "MB An Nhiên",
            BankCode = "MB",
            AccountNumber = "0901234567",
            AccountHolderName = "AN NHIEN",
            SepayConnectionStatus = SepayConnectionStatus.Connected,
            IsActive = true
        });
        await db.SaveChangesAsync();

        var controller = CreatePaymentsController(db, tenantCtx);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext() // Anonymous, no X-Tenant-Id header, no tenant_id claim
        };

        var resultWithBranch = await controller.GetPublicQrConfig(
            tenantId: null,
            branchId: fallbackBranchId,
            orderCode: null,
            CancellationToken.None);

        var resultNoBranch = await controller.GetPublicQrConfig(
            tenantId: null,
            branchId: null,
            orderCode: null,
            CancellationToken.None);

        // Before Wave 2 fix: ResolveTenantId falls back to "tenant_an_nhien_02" -> resultWithBranch returns 200 OK leaking bank config!
        Assert.IsNotType<OkObjectResult>(resultWithBranch);
        var statusCode = (resultWithBranch as IStatusCodeActionResult)?.StatusCode;
        Assert.True(
            statusCode is StatusCodes.Status401Unauthorized or StatusCodes.Status404NotFound or StatusCodes.Status400BadRequest,
            $"Expected 401/404/400 when tenant context is missing, got {statusCode}.");

        var serializedWithBranch = JsonSerializer.Serialize((resultWithBranch as ObjectResult)?.Value);
        var serializedNoBranch = JsonSerializer.Serialize((resultNoBranch as ObjectResult)?.Value);
        Assert.DoesNotContain(hardcodedFallbackTenant, serializedWithBranch, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(hardcodedFallbackTenant, serializedNoBranch, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FinanceAccountsController_NonOwnerOrUnknownRole_RejectedFailClosed()
    {
        const string tenantId = "tenant-fa-auth";
        var branchId = Guid.NewGuid();
        var tenantCtx = new ProbeTenantContext(tenantId, Guid.NewGuid(), null, "AUDITOR");
        await using var db = CreateInMemoryDbContext(tenantCtx);

        db.Tenants.Add(new Tenant { Id = tenantId, Name = "Store", Subdomain = tenantId, Code = tenantId });
        db.Branches.Add(new Branch { Id = branchId, TenantId = tenantId, BranchCode = "CN1", Name = "CN1", IsActive = true });
        db.FinanceAccounts.Add(new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BranchId = branchId,
            AccountType = FinanceAccountType.Bank,
            AccountName = "Vietcombank",
            BankCode = "VCB",
            AccountNumber = "1234567890",
            AccountHolderName = "OWNER",
            IsDefaultForVietQr = true,
            IsActive = true
        });
        await db.SaveChangesAsync();

        var gateway = new SepayGatewayAdapter(
            Mock.Of<IHttpClientFactory>(),
            new EphemeralDataProtectionProvider(),
            new ConfigurationBuilder().Build());
        var service = new FinanceAccountService(new FinanceAccountRepository(db), new UnitOfWork(db), gateway, tenantCtx);
        var controller = new FinanceAccountsController(service, tenantCtx)
        {
            ControllerContext = CreateControllerContext("AUDITOR", tenantId, branchId: null)
        };

        // 1. Controller fail-closed check on unknown role
        var qrResult = await controller.GetVietQrDefault(branchId: null, CancellationToken.None);
        Assert.IsType<ForbidResult>(qrResult.Result);

        // 2. Service-level StoreOwner enforcement check for non-owner (STAFF)
        tenantCtx.SetRole(SystemRoles.Staff);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.CreateAsync(
            new SaveFinanceAccountRequest("Safe", "Safe", branchId, null, null, null, null, true, false),
            CancellationToken.None));
    }

    [Fact]
    public async Task VoidTaxPayment_UnlockedPeriod_Succeeds_And_LockedTaxEntry_ChecksBothOriginAndVoidDates()
    {
        const string tenantId = "tenant-q6c-void";
        var branchId = Guid.NewGuid();
        var tenantCtx = new ProbeTenantContext(tenantId, Guid.NewGuid(), branchId, SystemRoles.StoreOwner);

        var bank = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BranchId = branchId,
            AccountType = FinanceAccountType.Bank,
            AccountName = "Ngân hàng Q6-C",
            CurrentBalance = 5_000_000m,
            IsActive = true
        };

        // Case 1 (Q6-C): TAX_PAYMENT (IsTaxApplicable = false) must void cleanly even when period is locked
        var cashbookRepo1 = new FakeCashbookRepository();
        cashbookRepo1.Accounts.Add(bank);
        var accountRepo1 = new FakeGenericRepository<FinanceAccount>();
        accountRepo1.Items.Add(bank);

        var alwaysLockedGuard = new Mock<ITaxPeriodLockGuard>();
        alwaysLockedGuard
            .Setup(g => g.ValidateTaxPeriodUnlockedAsync(It.IsAny<DateTime>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BusinessException("TAX_PERIOD_LOCKED", "Kỳ thuế đã nộp."));

        var service1 = new CashbookService(cashbookRepo1, accountRepo1, tenantCtx, new FakeUnitOfWork(), taxPeriodLockGuard: alwaysLockedGuard.Object);
        var taxPayment = await service1.CreatePaymentAsync(new CreatePaymentRequest(
            bank.Id, 1_000_000m, "Nộp thuế nhà nước", "Nộp thuế Q1", "TAX-001",
            CategoryCode: CashbookSourceTypes.TaxPayment, IsTaxApplicable: false));

        // Before Wave 2 fix: VoidTransactionAsync checks (origEntry.IsTaxApplicable || origEntry.CategoryCode == TaxPayment) and throws TAX_PERIOD_LOCKED.
        var voidedTaxPayment = await service1.VoidTransactionAsync(taxPayment.Id, new VoidEntryRequest("Nhập sai số tiền nộp"), CancellationToken.None);
        Assert.Equal(5_000_000m, bank.CurrentBalance);
        Assert.Equal(CashbookSourceTypes.Compensating, voidedTaxPayment.SourceType);

        // Case 2: Tax-applicable entry from unlocked Q1/2026 cannot be voided if current void period (DateTime.UtcNow) is locked
        var cashbookRepo2 = new FakeCashbookRepository();
        cashbookRepo2.Accounts.Add(bank);
        var accountRepo2 = new FakeGenericRepository<FinanceAccount>();
        accountRepo2.Items.Add(bank);

        var originDateUtc = new DateTime(2026, 2, 10, 8, 0, 0, DateTimeKind.Utc);
        var currentPeriodLockedGuard = new Mock<ITaxPeriodLockGuard>();
        currentPeriodLockedGuard
            .Setup(g => g.ValidateTaxPeriodUnlockedAsync(It.IsAny<DateTime>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((DateTime dt, string _, CancellationToken _) =>
            {
                if (dt.Date == originDateUtc.Date)
                    return Task.CompletedTask; // Origin Q1 is unlocked
                throw new BusinessException("TAX_PERIOD_LOCKED", "Kỳ hiện tại đã nộp.");
            });

        var service2 = new CashbookService(cashbookRepo2, accountRepo2, tenantCtx, new FakeUnitOfWork(), taxPeriodLockGuard: currentPeriodLockedGuard.Object);
        var offPosEntry = await service2.CreateReceiptAsync(new CreateReceiptRequest(
            bank.Id, 400_000m, "Thu ngoài POS", "Bán lẻ ngoài POS", "OFF-001",
            CategoryCode: "OFF_POS_SALE", IsTaxApplicable: true, OccurredAtUtc: originDateUtc));

        // Before Wave 2 fix: VoidTransactionAsync only checks origEntry.OccurredAtUtc (unlocked), ignores DateTime.UtcNow (locked).
        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service2.VoidTransactionAsync(offPosEntry.Id, new VoidEntryRequest("Hủy giao dịch")));
        Assert.Equal("TAX_PERIOD_LOCKED", ex.ErrorCode);
    }

    [Fact]
    public async Task CashbookValidation_RejectsDirectionBypass_And_DescriptionOver500InVoidAndTransfer()
    {
        const string tenantId = "tenant-cb-val";
        var branchId = Guid.NewGuid();
        var tenantCtx = new ProbeTenantContext(tenantId, Guid.NewGuid(), branchId, SystemRoles.StoreOwner);

        var bank = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BranchId = branchId,
            AccountType = FinanceAccountType.Bank,
            AccountName = "Ngân hàng chính",
            CurrentBalance = 3_000_000m,
            IsActive = true
        };
        var safe = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BranchId = branchId,
            AccountType = FinanceAccountType.Safe,
            AccountName = "Két sắt chính",
            CurrentBalance = 2_000_000m,
            IsActive = true
        };

        var cashbookRepo = new FakeCashbookRepository();
        cashbookRepo.Accounts.AddRange([bank, safe]);
        var accountRepo = new FakeGenericRepository<FinanceAccount>();
        accountRepo.Items.AddRange([bank, safe]);

        var service = new CashbookService(cashbookRepo, accountRepo, tenantCtx, new FakeUnitOfWork());

        // 1. Direction bypass: TAX_PAYMENT as Receipt must be rejected
        await Assert.ThrowsAsync<BusinessException>(() => service.CreateReceiptAsync(new CreateReceiptRequest(
            bank.Id, 100_000m, "Nộp thuế", "Bypass receipt", "TAX-BYPASS",
            CategoryCode: CashbookSourceTypes.TaxPayment, IsTaxApplicable: false)));

        // 2. Direction bypass: OFF_POS_SALE as Payment must be rejected
        await Assert.ThrowsAsync<BusinessException>(() => service.CreatePaymentAsync(new CreatePaymentRequest(
            bank.Id, 100_000m, "Bán ngoài POS", "Bypass payment", "OFF-BYPASS",
            CategoryCode: "OFF_POS_SALE", IsTaxApplicable: true)));

        // 3. Description > 500 in VoidTransactionAsync must be rejected
        var receipt = await service.CreateReceiptAsync(new CreateReceiptRequest(
            bank.Id, 100_000m, "Thu nhập khác", "Hợp lệ", "REF-VALID", CategoryCode: "OTHER_INCOME"));
        await Assert.ThrowsAsync<BusinessException>(() => service.VoidTransactionAsync(
            receipt.Id,
            new VoidEntryRequest(new string('A', 520))));

        // 4. Description > 500 in TransferFundsAsync must be rejected
        await Assert.ThrowsAsync<BusinessException>(() => service.TransferFundsAsync(
            new TransferFundRequest(bank.Id, safe.Id, 200_000m, new string('B', 520))));
    }

    [Fact]
    public async Task StoreOwnerDashboardRepository_AllChainMode_IncludesClosedBranchHistoricalRevenue()
    {
        const string tenantId = "tenant-dash-q1";
        var activeBranchId = Guid.NewGuid();
        var closedBranchId = Guid.NewGuid();
        var tenantCtx = new ProbeTenantContext(tenantId, Guid.NewGuid(), null, SystemRoles.StoreOwner);

        await using var db = CreateInMemoryDbContext(tenantCtx);

        db.Branches.AddRange(
            new Branch { Id = activeBranchId, TenantId = tenantId, BranchCode = "CN1", Name = "CN Hoạt động", IsActive = true, IsDeleted = false },
            new Branch { Id = closedBranchId, TenantId = tenantId, BranchCode = "CN2", Name = "CN Đã đóng", IsActive = false, IsDeleted = false });

        var orderTime = new DateTime(2026, 5, 15, 5, 0, 0, DateTimeKind.Utc);
        db.Orders.AddRange(
            new Order
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                BranchId = activeBranchId,
                OrderCode = "HD-CN1-01",
                OrderDate = orderTime,
                Status = "Completed",
                PaymentStatus = "PAID",
                TotalAmount = 1_000_000m,
                FinalAmount = 1_000_000m
            },
            new Order
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                BranchId = closedBranchId,
                OrderCode = "HD-CN2-01",
                OrderDate = orderTime,
                Status = "Completed",
                PaymentStatus = "PAID",
                TotalAmount = 500_000m,
                FinalAmount = 500_000m
            });
        await db.SaveChangesAsync();

        var repo = new StoreOwnerDashboardRepository(db);
        var netRevenue = await repo.GetNetRevenueAsync(
            branchId: null,
            fromUtc: new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc),
            toUtc: new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));

        // Before Wave 2 fix: StoreOwnerDashboardRepository.GetNetRevenueAsync filters b.IsActive && !b.IsDeleted -> returns 1,000,000m.
        // After Wave 2 fix: Retains historical revenue from non-deleted closed branch -> returns 1,500,000m.
        Assert.Equal(1_500_000m, netRevenue);
    }

    [Fact]
    public async Task OperationalReminderWorker_ScansActiveTenantsFromDb_And_DistinguishesGroup1VsGroup2()
    {
        const string group1Tenant = "tenant-db-group1";
        const string group2Tenant = "tenant-db-group2";
        const string inactiveTenant = "tenant-db-locked";

        // Intentionally NO per-tenant entries under Notifications:OperatingRules
        var settings = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"Notifications:BusinessEvents:{BusinessNotificationTypes.TaxFilingReminder}"] = "true"
            })
            .Build();

        var dbName = Guid.NewGuid().ToString("N");
        await using var services = new ServiceCollection()
            .AddDbContext<AppDbContext>(options => options.UseInMemoryDatabase(dbName))
            .AddScoped<ITenantContext, TenantContext>()
            .AddScoped<IUnitOfWork, UnitOfWork>()
            .AddScoped<IRepository<OutboxMessage>, GenericRepository<OutboxMessage>>()
            .AddScoped<IStoreOwnerDashboardRepository, StoreOwnerDashboardRepository>()
            .AddScoped<IHouseholdTaxRepository, HouseholdTaxRepository>()
            .AddScoped<NotificationOutbox>()
            .AddSingleton<IConfiguration>(settings)
            .BuildServiceProvider();

        using (var seedScope = services.CreateScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<AppDbContext>();
            var g1Branch = Guid.NewGuid();
            var g2Branch = Guid.NewGuid();
            var inactiveBranch = Guid.NewGuid();

            db.Tenants.AddRange(
                new Tenant { Id = group1Tenant, Name = "HKD Nhóm 1", Subdomain = group1Tenant, Code = group1Tenant, Status = "ACTIVE" },
                new Tenant { Id = group2Tenant, Name = "HKD Nhóm 2", Subdomain = group2Tenant, Code = group2Tenant, Status = "ACTIVE" },
                new Tenant { Id = inactiveTenant, Name = "HKD Khóa", Subdomain = inactiveTenant, Code = inactiveTenant, Status = "LOCKED" });

            db.Branches.AddRange(
                new Branch { Id = g1Branch, TenantId = group1Tenant, BranchCode = "G1", Name = "G1", IsActive = true },
                new Branch { Id = g2Branch, TenantId = group2Tenant, BranchCode = "G2", Name = "G2", IsActive = true },
                new Branch { Id = inactiveBranch, TenantId = inactiveTenant, BranchCode = "LK", Name = "LK", IsActive = true });

            var year2025Date = new DateTime(2025, 10, 15, 8, 0, 0, DateTimeKind.Utc);
            db.Orders.AddRange(
                new Order
                {
                    Id = Guid.NewGuid(),
                    TenantId = group1Tenant,
                    BranchId = g1Branch,
                    OrderCode = "HD-G1-2025",
                    OrderDate = year2025Date,
                    Status = "Completed",
                    PaymentStatus = "PAID",
                    TotalAmount = 500_000_000m, // <= 1 billion => Group 1 (Quarter = 0 only)
                    FinalAmount = 500_000_000m
                },
                new Order
                {
                    Id = Guid.NewGuid(),
                    TenantId = group2Tenant,
                    BranchId = g2Branch,
                    OrderCode = "HD-G2-2025",
                    OrderDate = year2025Date,
                    Status = "Completed",
                    PaymentStatus = "PAID",
                    TotalAmount = 1_500_000_000m, // > 1 billion => Group 2 (Quarter = 1..4 only)
                    FinalAmount = 1_500_000_000m
                },
                new Order
                {
                    Id = Guid.NewGuid(),
                    TenantId = inactiveTenant,
                    BranchId = inactiveBranch,
                    OrderCode = "HD-LOCKED-2025",
                    OrderDate = year2025Date,
                    Status = "Completed",
                    PaymentStatus = "PAID",
                    TotalAmount = 2_000_000_000m,
                    FinalAmount = 2_000_000_000m
                });

            await db.SaveChangesAsync();
        }

        // 2026-01-29 is 4 days before 2026-02-02 (statutory deadline for both 2025 Quarter=0 and 2025 Quarter=4)
        var clock = new FixedClock(new DateTimeOffset(2026, 1, 29, 8, 0, 0, TimeSpan.Zero));
        using var worker = new OperationalReminderWorker(
            services.GetRequiredService<IServiceScopeFactory>(),
            settings,
            NullLogger<OperationalReminderWorker>.Instance,
            clock);

        await worker.StartAsync(CancellationToken.None);
        await worker.StopAsync(CancellationToken.None);

        using var verifyScope = services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var outboxRows = await verifyDb.OutboxMessages.IgnoreQueryFilters().ToListAsync();

        var group1Reminders = outboxRows
            .Where(m => m.TenantId == group1Tenant)
            .Select(m => JsonSerializer.Deserialize<BusinessNotification>(m.PayloadJson)!)
            .Where(n => n.Type == BusinessNotificationTypes.TaxFilingReminder)
            .ToList();

        var group2Reminders = outboxRows
            .Where(m => m.TenantId == group2Tenant)
            .Select(m => JsonSerializer.Deserialize<BusinessNotification>(m.PayloadJson)!)
            .Where(n => n.Type == BusinessNotificationTypes.TaxFilingReminder)
            .ToList();

        var inactiveReminders = outboxRows.Where(m => m.TenantId == inactiveTenant).ToList();

        // Before Wave 2 fix: Worker only scans static config -> group1Reminders and group2Reminders are empty (and even if configured, loops 0..4 for both).
        var g1Single = Assert.Single(group1Reminders);
        Assert.Equal(new TaxPeriodReminderSource(2025, 0), g1Single.TaxFilingPeriod);

        var g2Single = Assert.Single(group2Reminders);
        Assert.Equal(new TaxPeriodReminderSource(2025, 4), g2Single.TaxFilingPeriod);

        Assert.Empty(inactiveReminders);
    }

    private static AppDbContext CreateInMemoryDbContext(ITenantContext tenantContext)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"Wave0Probe_{Guid.NewGuid()}")
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        return new AppDbContext(options, tenantContext);
    }

    private static PaymentsController CreatePaymentsController(AppDbContext db, ITenantContext tenantContext)
    {
        var env = new Mock<IWebHostEnvironment>();
        env.SetupGet(e => e.EnvironmentName).Returns(Environments.Development);
        var hub = new Mock<IHubContext<NotificationHub>>();
        var hubClients = new Mock<IHubClients>();
        hubClients.Setup(c => c.Group(It.IsAny<string>())).Returns(Mock.Of<IClientProxy>());
        hub.SetupGet(h => h.Clients).Returns(hubClients.Object);

        return new PaymentsController(
            db,
            Mock.Of<IHttpClientFactory>(),
            new ConfigurationBuilder().Build(),
            NullLogger<PaymentsController>.Instance,
            tenantContext,
            new EphemeralDataProtectionProvider(),
            env.Object,
            Mock.Of<INotificationService>(),
            hub.Object);
    }

    private static ControllerContext CreateControllerContext(string role, string tenantId, Guid? branchId)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Role, role),
            new("role", role),
            new("tenant_id", tenantId),
            new("TenantId", tenantId)
        };
        if (branchId.HasValue)
        {
            claims.Add(new Claim("branchId", branchId.Value.ToString()));
        }

        return new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"))
            }
        };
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

    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(1);
    }

    private sealed class FakeGenericRepository<T> : IRepository<T> where T : class, ITenantEntity
    {
        public List<T> Items { get; } = [];

        public Task<T?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Items.FirstOrDefault(x => x.Id == id));

        public Task<IReadOnlyList<T>> GetAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<T>>(Items.ToList());

        public Task<IReadOnlyList<T>> FindAsync(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<T>>(Items.AsQueryable().Where(predicate).ToList());

        public Task AddAsync(T entity, CancellationToken cancellationToken = default)
        {
            if (entity.Id == Guid.Empty) entity.Id = Guid.NewGuid();
            Items.Add(entity);
            return Task.CompletedTask;
        }

        public void Update(T entity) { }
        public void Delete(T entity) => Items.Remove(entity);
    }

    private sealed class FakeCashbookRepository : ICashbookRepository
    {
        public List<FinanceAccount> Accounts { get; } = [];
        public List<CashbookEntry> Entries { get; } = [];

        public Task<FinanceAccount?> GetAccountWithLockAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult(Accounts.FirstOrDefault(a => a.Id == accountId));

        public Task<CashbookEntry?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Entries.FirstOrDefault(e => e.Id == id));

        public Task<IReadOnlyList<CashbookEntry>> GetAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CashbookEntry>>(Entries.ToList());

        public Task<IReadOnlyList<CashbookEntry>> FindAsync(Expression<Func<CashbookEntry, bool>> predicate, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CashbookEntry>>(Entries.AsQueryable().Where(predicate).ToList());

        public Task AddAsync(CashbookEntry entity, CancellationToken cancellationToken = default)
        {
            if (entity.Id == Guid.Empty) entity.Id = Guid.NewGuid();
            Entries.Add(entity);
            return Task.CompletedTask;
        }

        public void Update(CashbookEntry entity) { }
        public void Delete(CashbookEntry entity) => Entries.Remove(entity);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
