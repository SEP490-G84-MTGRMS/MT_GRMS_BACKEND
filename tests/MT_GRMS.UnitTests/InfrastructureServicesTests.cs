using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Application.Inventory;
using MT_GRMS.Application.Inventory.Dtos;
using MT_GRMS.Application.Reports;
using MT_GRMS.Application.Reports.Dtos;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using MT_GRMS.Infrastructure.Services;
using Xunit;

namespace MT_GRMS.UnitTests;

public class InfrastructureServicesTests
{
    private const string TenantId = "tenant-infra-01";

    private class TestTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = TenantId;
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public Guid? CurrentBranchId { get; set; } = null;
        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }
        public string CurrentRole { get; set; } = "STORE_OWNER";
        public void SetRole(string? role) => CurrentRole = role ?? string.Empty;
    }

    private AppDbContext CreateDbContext()
    {
        var tenant = new TestTenantContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"InfraDb_{Guid.NewGuid()}")
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        return new AppDbContext(options, tenant);
    }

    [Fact]
    public async Task LocalFileStorage_Save_Read_Exists_AndValidation()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"StorageTest_{Guid.NewGuid()}");
        var inMemorySettings = new Dictionary<string, string?>
        {
            { "SUPPLIER_ORDER_STORAGE_PATH", tempDir },
            { "SUPPLIER_ORDER_STORAGE_PROVIDER", "LOCAL" }
        };
        var config = new ConfigurationBuilder().AddInMemoryCollection(inMemorySettings).Build();
        var storage = new LocalFileStorage(config, NullLogger<LocalFileStorage>.Instance);

        try
        {
            var content = "Hello World Excel Content";
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(content));

            // 1. Save
            var result = await storage.SaveAsync("folder/test.txt", ms, "text/plain");
            Assert.Equal("folder/test.txt", result.StorageKey);
            Assert.True(result.SizeBytes > 0);
            Assert.False(string.IsNullOrEmpty(result.Sha256Hex));

            // 2. Exists
            Assert.True(await storage.ExistsAsync("folder/test.txt"));
            Assert.False(await storage.ExistsAsync("non_existent.txt"));

            // 3. Read
            await using var readStream = await storage.OpenReadAsync("folder/test.txt");
            using var reader = new StreamReader(readStream);
            var text = await reader.ReadToEndAsync();
            Assert.Equal(content, text);

            // 4. Path traversal should throw
            await Assert.ThrowsAsync<InvalidOperationException>(() => storage.OpenReadAsync("../outside.txt"));
            await Assert.ThrowsAsync<ArgumentException>(() => storage.OpenReadAsync(""));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task EmailService_DevModeFallback_ShouldReturnFalseWithoutSmtp()
    {
        var options = Options.Create(new EmailSettings
        {
            SmtpUser = "", // Empty triggers dev fallback
            SmtpPass = ""
        });
        var envMock = new Mock<IHostEnvironment>();
        envMock.Setup(e => e.EnvironmentName).Returns(Environments.Development);

        var service = new EmailService(options, NullLogger<EmailService>.Instance, envMock.Object);

        await service.SendPasswordResetOtpAsync("test@example.com", "Test User", "123456");
        var res1 = await service.SendLoginOtpAsync("test@example.com", "Test User", "123456");
        var res2 = await service.SendRegistrationOtpAsync("test@example.com", "Test User", "My Store", "123456");

        Assert.False(res1);
        Assert.False(res2);
    }

    [Fact]
    public async Task StoreOwnerDashboardService_GetAsync_ShouldCalculateDashboard()
    {
        using var db = CreateDbContext();
        var branch = new Branch
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchCode = "BR-01",
            Name = "Chi nhanh Quan 1",
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };
        db.Branches.Add(branch);
        db.FinanceAccounts.AddRange(
            new FinanceAccount { Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, AccountType = FinanceAccountType.Till, AccountName = "Ket quay CN1", CurrentBalance = 1_500_000m, IsActive = true },
            new FinanceAccount { Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, AccountType = FinanceAccountType.Safe, AccountName = "Ket sat CN1", CurrentBalance = 2_500_000m, IsActive = true },
            new FinanceAccount { Id = Guid.NewGuid(), TenantId = TenantId, BranchId = null, AccountType = FinanceAccountType.Bank, AccountName = "NH chung", CurrentBalance = 10_000_000m, IsActive = true });
        await db.SaveChangesAsync();

        var tenantContext = new TestTenantContext();
        var mockRepo = new Mock<IStoreOwnerDashboardRepository>();
        mockRepo.Setup(r => r.GetActiveBranchesAsync(TenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new DashboardBranchInfo(branch.Id, branch.Name)]);
        mockRepo.Setup(r => r.GetOrderSummaryAsync(It.IsAny<Guid?>(), It.IsAny<IReadOnlySet<Guid>>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DashboardOrderSummary(10_500_000m, 300_000m, 200_000m, 10));
        mockRepo.Setup(r => r.GetCashbookPnlFlowsAsync(It.IsAny<Guid?>(), It.IsAny<IReadOnlySet<Guid>>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DashboardCashbookFlows(500_000m, [new DashboardExpenseLineDto("Chi phi dien", 400_000m)], 100_000m));
        mockRepo.Setup(r => r.GetCogsSummaryAsync(It.IsAny<Guid?>(), It.IsAny<IReadOnlySet<Guid>>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DashboardCogsSummary(6_000_000m, "ACTUAL", null));
        mockRepo.Setup(r => r.GetShrinkageLossAsync(It.IsAny<Guid?>(), It.IsAny<IReadOnlySet<Guid>>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(50_000m);
        mockRepo.Setup(r => r.GetNetRevenueAsync(It.IsAny<Guid?>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(8_000_000m);
        var realRepo = new StoreOwnerDashboardRepository(db);
        mockRepo.Setup(r => r.GetLiveFundBalancesAsync(It.IsAny<Guid?>(), It.IsAny<IReadOnlySet<Guid>>(), It.IsAny<CancellationToken>()))
            .Returns<Guid?, IReadOnlySet<Guid>, CancellationToken>((bId, set, ct) => realRepo.GetLiveFundBalancesAsync(bId, set, ct));
        mockRepo.Setup(r => r.GetRevenueTrendAsync(It.IsAny<Guid?>(), It.IsAny<IReadOnlySet<Guid>>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<bool>(), It.IsAny<TimeZoneInfo>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<DashboardRevenueTrendPointDto>());
        mockRepo.Setup(r => r.GetTopSellingProductsAsync(It.IsAny<Guid?>(), It.IsAny<IReadOnlySet<Guid>>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<DashboardTopProductDto>());
        mockRepo.Setup(r => r.GetExpiryWarningCountAsync(TenantId, It.IsAny<Guid?>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(2);

        var mockInv = new Mock<IInventoryService>();
        var stockSummary = new InventoryPagedResultDto(
            Items: new List<InventoryStockItemDto>(),
            TotalCount: 0,
            PageIndex: 1,
            PageSize: 1,
            KpiSummary: new InventoryKpiSummaryDto(0, 0, 0, 0, 0, 0)
        );
        mockInv.Setup(i => i.GetPagedStockSummaryAsync(It.IsAny<InventoryFilterQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(stockSummary);

        var service = new StoreOwnerDashboardService(mockRepo.Object, mockInv.Object, tenantContext);

        // 1. Period "today" (toàn bộ chi nhánh -> gồm cả NH dùng chung; P&L thuần POS và hiện cảnh báo OFF_POS_SALE)
        var resToday = await service.GetAsync("today", null);
        Assert.NotNull(resToday);
        Assert.Equal(10_500_000m, resToday!.Finance.GrossSales);
        Assert.Equal(500_000m, resToday.Finance.RevenueDeductions);
        Assert.Equal(10_000_000m, resToday.Finance.NetRevenue);
        Assert.Equal(4_000_000m, resToday.Finance.GrossProfit);
        Assert.Equal(450_000m, resToday.Finance.OperatingExpenses);
        Assert.Contains(resToday.Finance.ExpenseBreakdown, x => x.Label == "Hao hụt kiểm kho & điều chuyển" && x.Amount == 50_000m);
        Assert.Equal(100_000m, resToday.Finance.OtherIncome);
        Assert.Equal(3_650_000m, resToday.Finance.NetProfit);
        Assert.Equal(14_000_000m, resToday.Finance.TotalFundBalance);
        Assert.Equal(10_000_000m, resToday.Finance.SharedBankBalance);
        Assert.Equal(
            "Không gồm 500.000 ₫ thu bán hàng ngoài POS (theo dõi riêng tại Sổ quỹ & Thuế HKD).",
            resToday.Finance.CogsWarningNotice);

        // 2. Period "yesterday" theo 1 chi nhánh -> Bank dùng chung không cộng vào Tổng chi nhánh nhưng giữ SharedBankBalance để UI note
        var resYesterday = await service.GetAsync("yesterday", branch.Id);
        Assert.NotNull(resYesterday);
        Assert.Equal(0m, resYesterday!.Finance.BankBalance);
        Assert.Equal(10_000_000m, resYesterday.Finance.SharedBankBalance);
        Assert.Equal(4_000_000m, resYesterday.Finance.TotalFundBalance);

        // 3. Period "last7days"
        var res7Days = await service.GetAsync("last7days", null);
        Assert.NotNull(res7Days);

        // 4. Period "thisMonth"
        var resMonth = await service.GetAsync("thisMonth", null);
        Assert.NotNull(resMonth);

        // 5. Unknown branch -> null
        var resUnknownBranch = await service.GetAsync("today", Guid.NewGuid());
        Assert.Null(resUnknownBranch);
    }

    [Fact]
    public async Task StoreOwnerDashboardService_SubscriptionExpense_ShouldIncludePaidPlanAndExcludeTopup()
    {
        using var db = CreateDbContext();
        var branch1 = new Branch { Id = Guid.NewGuid(), TenantId = TenantId, BranchCode = "BR-01", Name = "CN 1", IsActive = true, CreatedAt = DateTime.UtcNow };
        var branch2 = new Branch { Id = Guid.NewGuid(), TenantId = TenantId, BranchCode = "BR-02", Name = "CN 2", IsActive = true, CreatedAt = DateTime.UtcNow };
        db.Branches.AddRange(branch1, branch2);

        var nowUtc = DateTime.UtcNow;
        db.WalletTransactions.AddRange(
            new WalletTransaction { TenantId = TenantId, TransactionCode = "SUB-1", Type = "PURCHASE_PLAN", Amount = 275_000m, Status = "SUCCESS", CreatedAt = nowUtc.AddMinutes(-10), CompletedAt = nowUtc.AddMinutes(-10) },
            new WalletTransaction { TenantId = TenantId, TransactionCode = "SUB-2", Type = "PURCHASE_ADDON", Amount = 88_000m, Status = "SUCCESS", CreatedAt = nowUtc.AddMinutes(-5) },
            new WalletTransaction { TenantId = TenantId, TransactionCode = "TOPUP-1", Type = "TOPUP", Amount = 500_000m, Status = "SUCCESS", CreatedAt = nowUtc.AddMinutes(-15), CompletedAt = nowUtc.AddMinutes(-15) },
            new WalletTransaction { TenantId = TenantId, TransactionCode = "SUB-FAIL", Type = "UPGRADE_PLAN", Amount = 100_000m, Status = "FAILED", CreatedAt = nowUtc.AddMinutes(-4) },
            new WalletTransaction { TenantId = "other-tenant", TransactionCode = "SUB-OTHER", Type = "PURCHASE_PLAN", Amount = 999_000m, Status = "SUCCESS", CreatedAt = nowUtc.AddMinutes(-4) }
        );
        await db.SaveChangesAsync();

        var realRepo = new StoreOwnerDashboardRepository(db);
        var mockRepo = new Mock<IStoreOwnerDashboardRepository>();
        mockRepo.Setup(r => r.GetActiveBranchesAsync(TenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new DashboardBranchInfo(branch1.Id, branch1.Name), new DashboardBranchInfo(branch2.Id, branch2.Name)]);
        mockRepo.Setup(r => r.GetOrderSummaryAsync(It.IsAny<Guid?>(), It.IsAny<IReadOnlySet<Guid>>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DashboardOrderSummary(2_000_000m, 0m, 0m, 4));
        mockRepo.Setup(r => r.GetCashbookPnlFlowsAsync(It.IsAny<Guid?>(), It.IsAny<IReadOnlySet<Guid>>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DashboardCashbookFlows(0m, [new DashboardExpenseLineDto("Chi phi dien", 100_000m)], 0m));
        mockRepo.Setup(r => r.GetCogsSummaryAsync(It.IsAny<Guid?>(), It.IsAny<IReadOnlySet<Guid>>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DashboardCogsSummary(1_000_000m, "ACTUAL", null));
        mockRepo.Setup(r => r.GetShrinkageLossAsync(It.IsAny<Guid?>(), It.IsAny<IReadOnlySet<Guid>>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0m);
        mockRepo.Setup(r => r.GetSubscriptionExpenseAsync(TenantId, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns<string, DateTime, DateTime, CancellationToken>((tid, from, to, ct) => realRepo.GetSubscriptionExpenseAsync(tid, from, to, ct));
        mockRepo.Setup(r => r.GetNetRevenueAsync(It.IsAny<Guid?>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0m);
        mockRepo.Setup(r => r.GetLiveFundBalancesAsync(It.IsAny<Guid?>(), It.IsAny<IReadOnlySet<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DashboardFundBalances(0m, 0m, 0m, 0m));
        mockRepo.Setup(r => r.GetRevenueTrendAsync(It.IsAny<Guid?>(), It.IsAny<IReadOnlySet<Guid>>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<bool>(), It.IsAny<TimeZoneInfo>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<DashboardRevenueTrendPointDto>());
        mockRepo.Setup(r => r.GetTopSellingProductsAsync(It.IsAny<Guid?>(), It.IsAny<IReadOnlySet<Guid>>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<DashboardTopProductDto>());
        mockRepo.Setup(r => r.GetExpiryWarningCountAsync(TenantId, It.IsAny<Guid?>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);

        var mockInv = new Mock<IInventoryService>();
        mockInv.Setup(i => i.GetPagedStockSummaryAsync(It.IsAny<InventoryFilterQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new InventoryPagedResultDto(new List<InventoryStockItemDto>(), 0, 1, 1, new InventoryKpiSummaryDto(0, 0, 0, 0, 0, 0)));

        var service = new StoreOwnerDashboardService(mockRepo.Object, mockInv.Object, new TestTenantContext());

        // Toàn bộ chi nhánh -> tính 275k + 88k = 363k (bỏ TOPUP 500k, FAILED 100k, other-tenant 999k)
        var allBranches = await service.GetAsync("today", null);
        Assert.NotNull(allBranches);
        Assert.Contains(allBranches!.Finance.ExpenseBreakdown, x => x.Label == "Dịch vụ gói hệ thống" && x.Amount == 363_000m);
        Assert.Equal(463_000m, allBranches.Finance.OperatingExpenses);
        Assert.Equal(537_000m, allBranches.Finance.NetProfit);

        // Lọc 1 chi nhánh lẻ trong chuỗi 2 chi nhánh -> không cộng chi phí gói toàn gian hàng
        var singleBranch = await service.GetAsync("today", branch1.Id);
        Assert.NotNull(singleBranch);
        Assert.DoesNotContain(singleBranch!.Finance.ExpenseBreakdown, x => x.Label == "Dịch vụ gói hệ thống");
        Assert.Equal(100_000m, singleBranch.Finance.OperatingExpenses);
        Assert.Equal(900_000m, singleBranch.Finance.NetProfit);
    }

    [Fact]
    public async Task CloudinaryService_Unconfigured_ShouldThrowInvalidOperationException()
    {
        var options = Options.Create(new CloudinarySettings
        {
            CloudName = "",
            ApiKey = "",
            ApiSecret = ""
        });
        var service = new CloudinaryService(options, NullLogger<CloudinaryService>.Instance);

        using var ms = new MemoryStream(new byte[] { 1, 2, 3 });
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UploadImageAsync(ms, "test.png", "folder"));
    }
}
