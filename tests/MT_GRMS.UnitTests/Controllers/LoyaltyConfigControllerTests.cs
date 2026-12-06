using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Moq;
using MT_GRMS.Api.Controllers;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Promotions;
using MT_GRMS.Application.Promotions.Dtos;
using MT_GRMS.Infrastructure.Persistence;
using Xunit;

namespace MT_GRMS.UnitTests.Controllers;

public class LoyaltyConfigControllerTests
{
    private readonly Mock<ILoyaltyService> _mockLoyalty;
    private readonly Mock<ITenantContext> _mockTenant;
    private const string TenantId = "tenant-loyalty-01";

    public LoyaltyConfigControllerTests()
    {
        _mockLoyalty = new Mock<ILoyaltyService>();
        _mockTenant = new Mock<ITenantContext>();
        _mockTenant.SetupGet(t => t.CurrentTenantId).Returns(TenantId);
    }

    private AppDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"LoyaltyDb_{Guid.NewGuid()}")
            .Options;

        return new AppDbContext(options, _mockTenant.Object);
    }

    private static ControllerContext CreateContext()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Name, "Store Owner")
        }, "TestAuth"));

        return new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = user }
        };
    }

    [Fact]
    public async Task GetConfig_ShouldReturnOk()
    {
        var config = new LoyaltyConfigDto(true, 10_000m, 1, 1, 1_000m, 100, false);
        _mockLoyalty.Setup(s => s.GetConfigAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(config);

        var controller = new LoyaltyConfigController(_mockLoyalty.Object)
        {
            ControllerContext = CreateContext()
        };

        var result = await controller.GetConfig(CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(result);
        var apiRes = Assert.IsType<ApiResponse<LoyaltyConfigDto>>(ok.Value);
        Assert.True(apiRes.Success);
        Assert.True(apiRes.Data?.IsEnabled);
    }

    [Fact]
    public async Task UpdateConfig_ShouldReturnOk()
    {
        var request = new UpdateLoyaltyConfigRequest(true, 20_000m, 2, 2, 2_000m, 200, false);
        var config = new LoyaltyConfigDto(true, 20_000m, 2, 2, 2_000m, 200, false);
        _mockLoyalty.Setup(s => s.UpdateConfigAsync(request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(config);

        var controller = new LoyaltyConfigController(_mockLoyalty.Object)
        {
            ControllerContext = CreateContext()
        };

        var result = await controller.UpdateConfig(request, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(result);
        var apiRes = Assert.IsType<ApiResponse<LoyaltyConfigDto>>(ok.Value);
        Assert.True(apiRes.Success);
    }

    [Fact]
    public async Task PromotionRepository_LoyaltyConfig_ShouldPersistDirectlyOnTenantsTable()
    {
        using var context = CreateDbContext();
        context.Tenants.Add(new MT_GRMS.Domain.Entities.SaaS.Tenant
        {
            Id = TenantId,
            Name = "Cửa hàng test Loyalty",
            Subdomain = "loyalty-test",
            Code = "LOY01"
        });
        await context.SaveChangesAsync();

        var repo = new MT_GRMS.Infrastructure.Repositories.PromotionRepository(context);
        var initial = await repo.GetLoyaltySettingAsync(TenantId);
        Assert.NotNull(initial);
        Assert.True(initial!.IsEnabled);
        Assert.Equal(10000m, initial.EarningRateAmount);

        var updated = new LoyaltyConfigDto(
            IsEnabled: false,
            EarningRateAmount: 25000m,
            EarningPoints: 3,
            RedemptionRatePoints: 2,
            RedemptionRateAmount: 2000m,
            MinRedemptionPoints: 50,
            AllowPointsWithPromotions: false,
            PointsExpiryMonths: 6,
            MaxRedemptionPercent: 30);
        await repo.SaveLoyaltySettingAsync(TenantId, updated);

        var reloaded = await repo.GetLoyaltySettingAsync(TenantId);
        Assert.NotNull(reloaded);
        Assert.False(reloaded!.IsEnabled);
        Assert.Equal(25000m, reloaded.EarningRateAmount);
        Assert.Equal(3, reloaded.EarningPoints);
        Assert.Equal(2, reloaded.RedemptionRatePoints);
        Assert.Equal(2000m, reloaded.RedemptionRateAmount);
        Assert.Equal(50, reloaded.MinRedemptionPoints);
        Assert.False(reloaded.AllowPointsWithPromotions);
        Assert.Equal(6, reloaded.PointsExpiryMonths);
        Assert.Equal(30, reloaded.MaxRedemptionPercent);
    }
}
