using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Moq;
using MT_GRMS.Application.Admin.Repositories;
using MT_GRMS.Application.Admin.Services;
using MT_GRMS.Domain.Entities.Identity;
using MT_GRMS.Domain.Entities.SaaS;
using Xunit;

namespace MT_GRMS.UnitTests;

public class AdminDashboardServiceTests
{
    private readonly Mock<ITenantRepository> _mockTenantRepo;
    private readonly Mock<ISubscriptionPlanRepository> _mockPlanRepo;
    private readonly AdminDashboardService _service;

    public AdminDashboardServiceTests()
    {
        _mockTenantRepo = new Mock<ITenantRepository>();
        _mockPlanRepo = new Mock<ISubscriptionPlanRepository>();
        _service = new AdminDashboardService(_mockTenantRepo.Object, _mockPlanRepo.Object);
    }

    [Fact]
    public async Task GetKpiMetricsAsync_ShouldReturnMrrTenantCountAndSuccessfulPurchases()
    {
        _mockTenantRepo.Setup(r => r.GetTotalCountAsync(It.IsAny<CancellationToken>())).ReturnsAsync(10);
        _mockTenantRepo.Setup(r => r.GetSuccessfulUpgradeCountAsync(It.IsAny<CancellationToken>())).ReturnsAsync(4);

        var plan = new SubscriptionPlan { Id = "PRO", PriceMonthly = 249_000m };
        var activeTenants = new List<Tenant>
        {
            new() { Id = "t1", Status = "ACTIVE", SubscriptionPlan = plan },
            new() { Id = "t2", Status = "ACTIVE", SubscriptionPlan = plan, SubscriptionExpiresAt = DateTime.UtcNow.AddDays(1) },
            new() { Id = "t3", Status = "ACTIVE", SubscriptionPlan = plan, SubscriptionExpiresAt = DateTime.UtcNow.AddDays(-1) },
            new() { Id = "t4", Status = "ACTIVE", SubscriptionPlan = plan, LockType = "HARD" }
        };
        _mockTenantRepo.Setup(r => r.GetAllActiveWithPlanAsync(It.IsAny<CancellationToken>())).ReturnsAsync(activeTenants);

        var metrics = await _service.GetKpiMetricsAsync();
        Assert.Collection(metrics,
            metric =>
            {
                Assert.Equal("mrr", metric.Id);
                Assert.Equal(498_000m.ToString("N0", CultureInfo.GetCultureInfo("vi-VN")), metric.Value);
            },
            metric =>
            {
                Assert.Equal("total_tenants", metric.Id);
                Assert.Equal("10", metric.Value);
            },
            metric =>
            {
                Assert.Equal("successful_upgrades", metric.Id);
                Assert.Equal("4", metric.Value);
            });
    }

    [Fact]
    public async Task GetPlanDistributionAsync_ShouldReturnDistributions()
    {
        var plans = new List<SubscriptionPlan>
        {
            new() { Id = "TRIAL", PlanCode = "TRIAL", PlanName = "Trial", PriceMonthly = 0m, MaxBranches = 1, MaxStaff = 3 },
            new() { Id = "PRO", PlanCode = "PRO", PlanName = "Pro", PriceMonthly = 249_000m, MaxBranches = 5, MaxStaff = 20 }
        };
        var counts = new Dictionary<string, int>
        {
            ["TRIAL"] = 5,
            ["PRO"] = 10
        };

        _mockPlanRepo.Setup(r => r.GetAllAsync(null, null, It.IsAny<CancellationToken>())).ReturnsAsync(plans);
        _mockPlanRepo.Setup(r => r.GetActiveTenantCountsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(counts);

        var dist = await _service.GetPlanDistributionAsync();
        Assert.Equal(2, dist.Count);
        Assert.Equal(5, dist[0].TenantCount);
        Assert.Equal(10, dist[1].TenantCount);
    }

    [Fact]
    public async Task GetMonthlyAnalyticsAsync_DoesNotEstimatePastMonthsFromCurrentSubscriptions()
    {
        var plans = new List<SubscriptionPlan>
        {
            new() { Id = "PRO", PriceMonthly = 249_000m }
        };
        var activeTenants = new List<Tenant>
        {
            new() { Id = "t1", Status = "ACTIVE", SubscriptionPlan = plans[0] }
        };

        _mockPlanRepo.Setup(r => r.GetAllAsync(null, null, It.IsAny<CancellationToken>())).ReturnsAsync(plans);
        _mockTenantRepo.Setup(r => r.GetActiveCountAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        _mockTenantRepo.Setup(r => r.GetAllActiveWithPlanAsync(It.IsAny<CancellationToken>())).ReturnsAsync(activeTenants);

        var analytics = await _service.GetMonthlyAnalyticsAsync();
        Assert.Empty(analytics);
    }

    [Fact]
    public async Task TenantRepository_GetSuccessfulUpgradeCountAsync_CountsPurchaseAndUpgradePlanOnly()
    {
        var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<MT_GRMS.Infrastructure.Persistence.AppDbContext>()
            .UseInMemoryDatabase($"DashboardKpi_{Guid.NewGuid()}")
            .Options;
        await using var db = new MT_GRMS.Infrastructure.Persistence.AppDbContext(options);
        db.WalletTransactions.AddRange(
            new WalletTransaction { TenantId = "t1", TransactionCode = "TX1", Type = "PURCHASE_PLAN", Status = "SUCCESS" },
            new WalletTransaction { TenantId = "t1", TransactionCode = "TX2", Type = "UPGRADE_PLAN", Status = "SUCCESS" },
            new WalletTransaction { TenantId = "t1", TransactionCode = "TX3", Type = "PURCHASE_PLAN", Status = "SUCCESS", IsDeleted = true },
            new WalletTransaction { TenantId = "t1", TransactionCode = "TX4", Type = "PURCHASE_ADDON", Status = "SUCCESS" },
            new WalletTransaction { TenantId = "t1", TransactionCode = "TX5", Type = "TOPUP", Status = "SUCCESS" },
            new WalletTransaction { TenantId = "t1", TransactionCode = "TX6", Type = "PURCHASE_PLAN", Status = "PENDING" }
        );
        await db.SaveChangesAsync();

        var repo = new MT_GRMS.Infrastructure.Repositories.TenantRepository(db);
        var count = await repo.GetSuccessfulUpgradeCountAsync();

        Assert.Equal(2, count);
    }
}
