using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Api.Controllers;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.IntegrationTests;

public class AdminDashboardOverviewTests
{
    [Fact]
    public async Task Overview_FiltersTodayThisMonthAndThisYear_AndSumsPaidSaaSTransactions()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var context = new AppDbContext(options, new TenantContext());

        var now = DateTime.UtcNow;
        var vnNow = now.AddHours(7);
        var janStartLocal = new DateTime(vnNow.Year, 1, 1);
        var earlierThisYearUtc = DateTime.SpecifyKind(janStartLocal.AddDays(2).AddHours(-7), DateTimeKind.Utc);
        var lastYearUtc = DateTime.SpecifyKind(janStartLocal.AddDays(-5).AddHours(-7), DateTimeKind.Utc);

        context.SubscriptionPlans.Add(new SubscriptionPlan
        {
            Id = "PRO",
            PlanCode = "PRO",
            PlanName = "Gói Pro",
            PriceMonthly = 250_000m,
            MaxBranches = 2,
            MaxStaff = 100
        });

        foreach (var id in new[] { "one", "two" })
        {
            context.Tenants.Add(new Tenant { Id = id, Code = id, Subdomain = id, Name = id, Status = "ACTIVE", CurrentPlan = "PRO" });
            context.Branches.Add(new Branch { TenantId = id, Name = id, BranchCode = id });
        }

        var rows = new[]
        {
            ("one", "PURCHASE_PLAN", "SUCCESS", false, now, 300_000m),
            ("two", "UPGRADE_PLAN", "SUCCESS", false, now, 200_000m),
            ("one", "PURCHASE_ADDON", "SUCCESS", false, earlierThisYearUtc, 80_000m),
            ("one", "TOPUP", "SUCCESS", false, now, 500_000m),
            ("one", "PURCHASE_PLAN", "FAILED", false, now, 99_000m),
            ("one", "PURCHASE_PLAN", "SUCCESS", true, now, 99_000m),
            ("one", "PURCHASE_PLAN", "SUCCESS", false, lastYearUtc, 400_000m)
        };

        foreach (var (tenantId, type, status, deleted, date, amount) in rows)
        {
            context.WalletTransactions.Add(new WalletTransaction
            {
                TenantId = tenantId,
                Amount = amount,
                Type = type,
                Status = status,
                IsDeleted = deleted,
                CreatedAt = date
            });
        }

        await context.SaveChangesAsync();

        var controller = new AdminDashboardOverviewController(context);

        var todayResponse = Assert.IsType<OkObjectResult>(await controller.Get("today"));
        var todayData = JsonSerializer.SerializeToElement(todayResponse.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)).GetProperty("data");
        Assert.Equal(2, todayData.GetProperty("totalTenants").GetInt32());
        Assert.Equal(2, todayData.GetProperty("purchaseCount").GetInt32());
        Assert.Equal(500_000m, todayData.GetProperty("purchaseAmount").GetDecimal());
        Assert.Equal(24, todayData.GetProperty("points").GetArrayLength());
        Assert.Equal(1, todayData.GetProperty("plans").GetArrayLength());
        Assert.Equal(2, todayData.GetProperty("plans")[0].GetProperty("tenantCount").GetInt32());

        var thisYearResponse = Assert.IsType<OkObjectResult>(await controller.Get("thisYear"));
        var thisYearData = JsonSerializer.SerializeToElement(thisYearResponse.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)).GetProperty("data");
        Assert.Equal(3, thisYearData.GetProperty("purchaseCount").GetInt32());
        Assert.Equal(580_000m, thisYearData.GetProperty("purchaseAmount").GetDecimal());
        Assert.Equal(12, thisYearData.GetProperty("points").GetArrayLength());

        Assert.IsType<BadRequestObjectResult>(await controller.Get("invalid"));
    }
}
