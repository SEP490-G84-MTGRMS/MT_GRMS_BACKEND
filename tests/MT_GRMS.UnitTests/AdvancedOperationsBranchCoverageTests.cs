using MT_GRMS.Infrastructure.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Claims;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;
using MT_GRMS.Api.Controllers;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Application.Admin.Dtos;
using MT_GRMS.Application.Admin.Services;
using MT_GRMS.Application.Catalog;
using MT_GRMS.Application.Catalog.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Stocktakes;
using MT_GRMS.Application.Stocktakes.Dtos;
using MT_GRMS.Application.Suppliers;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Identity;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.UnitTests.Controllers;
using Xunit;

namespace MT_GRMS.UnitTests;

public class AdvancedOperationsBranchCoverageTests
{
    private class FakeTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-adv-01";
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public string CurrentRole { get; set; } = "STORE_OWNER";
        public Guid? CurrentBranchId { get; set; } = Guid.NewGuid();
        public string? CustomRawUserId { get; set; } = null;
        public string CurrentRawUserId => CustomRawUserId ?? (CurrentUserId != Guid.Empty ? CurrentUserId.ToString() : string.Empty);

        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }

        public void SetRole(string? role)
        {
            CurrentRole = role ?? "STORE_OWNER";
        }
    }
    // =========================================================================
    // SECTION 3: TenantStoreController Purchase Subscription Branches
    // =========================================================================

    [Fact]
    public async Task TenantStoreController_PurchaseSubscription_ValidationAndBonus_Branches()
    {
        var tenantId = "tenant-sub-branch-01";
        var userId = "user-sub-branch-01";
        var tenantContext = new FakeTenantContext { CurrentTenantId = tenantId, CurrentUserId = Guid.NewGuid() };

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"AdvTenantSubDb_{Guid.NewGuid()}")
            .Options;
        using var dbContext = new AppDbContext(options, tenantContext);

        var tenant = new Tenant
        {
            Id = tenantId,
            Name = "Sieu Thi Adv",
            CurrentPlan = "PRO",
            SubscriptionStatus = "ACTIVE",
            WalletBalance = 20000000m,
            Status = "ACTIVE"
        };
        var tenantUser = new TenantUser
        {
            TenantId = tenantId,
            UserId = userId,
            IsActive = true,
            Role = SystemRoles.StoreOwner
        };
        var user = new User
        {
            Id = userId,
            FullName = "Store Owner Adv",
            Email = "owneradv@test.com",
            IsEmailVerified = true
        };
        dbContext.Tenants.Add(tenant);
        dbContext.TenantUsers.Add(tenantUser);
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var mockTenantService = new Mock<ITenantService>();
        var mockPlanService = new Mock<ISubscriptionPlanService>();

        var controller = new TenantStoreController(mockTenantService.Object, mockPlanService.Object, dbContext, new TenantSubscriptionService(dbContext));
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId),
            new("tenant_id", tenantId),
            new(ClaimTypes.Role, SystemRoles.StoreOwner)
        };
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth")) }
        };

        // 1. ExtraStorageGb < 0 or > 100 -> 400
        var reqStorageNeg = new PurchaseSubscriptionRequest("PRO", 12, ExtraStorageGb: -1);
        var resStorageNeg = await controller.PurchaseSubscription(reqStorageNeg, CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(resStorageNeg);

        var reqStorageOver = new PurchaseSubscriptionRequest("PRO", 12, ExtraStorageGb: 105);
        var resStorageOver = await controller.PurchaseSubscription(reqStorageOver, CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(resStorageOver);

        // 2. PlanCode contains TRIAL -> 400 TRIAL_ENDPOINT_REQUIRED
        var reqTrial = new PurchaseSubscriptionRequest("TRIAL", 12);
        var resTrial = await controller.PurchaseSubscription(reqTrial, CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(resTrial);

        // 3. PlanCode not STANDARD or PRO -> 400 INVALID_PLAN_CODE
        var reqInvalidPlan = new PurchaseSubscriptionRequest("ULTRA", 12);
        var resInvalidPlan = await controller.PurchaseSubscription(reqInvalidPlan, CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(resInvalidPlan);

        // 4. Downgrade from PRO to STANDARD while active -> 400 DOWNGRADE_NOT_ALLOWED
        var reqDowngrade = new PurchaseSubscriptionRequest("STANDARD", 12);
        var resDowngrade = await controller.PurchaseSubscription(reqDowngrade, CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(resDowngrade);

        // 5. Success Purchase PRO for 24 months with WALLET payment -> +27 months (24 + 3 bonus)
        var reqPro24 = new PurchaseSubscriptionRequest(
            PlanCode: "PRO",
            Months: 24,
            PaymentMethod: "WALLET",
            ExtraBranches: 2,
            ExtraStorageGb: 10
        );

        var resPro24 = await controller.PurchaseSubscription(reqPro24, CancellationToken.None);
        var okPro24 = Assert.IsType<OkObjectResult>(resPro24);
        var apiResPro24 = Assert.IsType<ApiResponse<PurchaseSubscriptionResponse>>(okPro24.Value);
        Assert.True(apiResPro24.Success);
        Assert.Equal("PRO", tenant.CurrentPlan);
        Assert.Equal(2, tenant.ExtraBranches);
        Assert.Equal(10, tenant.ExtraStorageGb);
        Assert.True(tenant.WalletBalance < 20000000m);

        // 6. Idempotency test: same RequestId -> returns existing transaction
        var reqId = Guid.NewGuid();
        var reqIdempotent = new PurchaseSubscriptionRequest(
            PlanCode: "PRO",
            Months: 12,
            PaymentMethod: "WALLET",
            RequestId: reqId
        );
        var resFirst = await controller.PurchaseSubscription(reqIdempotent, CancellationToken.None);
        Assert.IsType<OkObjectResult>(resFirst);

        var resSecond = await controller.PurchaseSubscription(reqIdempotent, CancellationToken.None);
        var okSecond = Assert.IsType<OkObjectResult>(resSecond);
        var apiResSecond = Assert.IsType<ApiResponse<PurchaseSubscriptionResponse>>(okSecond.Value);
        Assert.Contains("trước đó", apiResSecond.Message);
    }

    // =========================================================================
    // SECTION 4: TenantStoreController Activate Trial Subscription Branches
    // =========================================================================

    [Fact]
    public async Task TenantStoreController_ActivateTrialSubscription_Branches()
    {
        var tenantId = "tenant-trial-branch-01";
        var userId = "user-trial-branch-01";
        var tenantContext = new FakeTenantContext { CurrentTenantId = tenantId };

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"AdvTenantTrialDb_{Guid.NewGuid()}")
            .Options;
        using var dbContext = new AppDbContext(options, tenantContext);

        var mockTenantService = new Mock<ITenantService>();
        var mockPlanService = new Mock<ISubscriptionPlanService>();

        var controller = new TenantStoreController(mockTenantService.Object, mockPlanService.Object, dbContext, new TenantSubscriptionService(dbContext));

        // 1. Missing claims -> 403 Forbidden
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) }
        };
        var resNoClaims = await controller.ActivateTrialSubscription(CancellationToken.None);
        var objNoClaims = Assert.IsType<ObjectResult>(resNoClaims);
        Assert.Equal(StatusCodes.Status403Forbidden, objNoClaims.StatusCode);

        // Seed tenant, tenantUser, user
        var tenant = new Tenant
        {
            Id = tenantId,
            Name = "Cua hang Trial",
            CurrentPlan = null,
            SubscriptionStatus = "NO_PLAN"
        };
        var tenantUser = new TenantUser
        {
            TenantId = tenantId,
            UserId = userId,
            IsActive = true,
            Role = SystemRoles.StoreOwner
        };
        var user = new User
        {
            Id = userId,
            FullName = "Store Owner Trial",
            Email = "trialowner@test.com",
            IsEmailVerified = false // not verified yet
        };
        dbContext.Tenants.Add(tenant);
        dbContext.TenantUsers.Add(tenantUser);
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId),
            new("tenant_id", tenantId),
            new(ClaimTypes.Role, SystemRoles.StoreOwner)
        };
        controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));

        // 2. Email not verified -> 403 Forbidden
        var resUnverified = await controller.ActivateTrialSubscription(CancellationToken.None);
        var objUnverified = Assert.IsType<ObjectResult>(resUnverified);
        Assert.Equal(StatusCodes.Status403Forbidden, objUnverified.StatusCode);

        // Verify email
        user.IsEmailVerified = true;
        await dbContext.SaveChangesAsync();

        // 3. Eligible trial activation -> 200 Ok
        var resSuccess = await controller.ActivateTrialSubscription(CancellationToken.None);
        var okSuccess = Assert.IsType<OkObjectResult>(resSuccess);
        Assert.NotNull(okSuccess.Value);
        Assert.Equal("TRIAL", tenant.CurrentPlan);
        Assert.Equal("TRIAL", tenant.SubscriptionStatus);
        Assert.NotNull(tenant.TrialStartedAt);
        Assert.NotNull(tenant.TrialExpiresAt);
        Assert.NotNull(user.TrialConsumedAt);

        // 4. Repeated trial activation when trial already started and expired -> 409 Conflict
        tenant.TrialExpiresAt = DateTime.UtcNow.AddDays(-1);
        await dbContext.SaveChangesAsync();

        var resAlready = await controller.ActivateTrialSubscription(CancellationToken.None);
        var objAlready = Assert.IsType<ObjectResult>(resAlready);
        Assert.Equal(StatusCodes.Status409Conflict, objAlready.StatusCode);
    }

    // =========================================================================
    // SECTION 5: StocktakeService Validation & Workflow Branches
    // =========================================================================

    [Fact]
    public async Task StocktakeService_Detail_Submit_Review_Validation_Branches()
    {
        var stRepoMock = new Mock<IStocktakeRepository>();
        var uow = new Mock<IUnitOfWork>();
        var tenant = new FakeTenantContext
        {
            CurrentTenantId = "tenant-stk-cov",
            CurrentRole = "STORE_OWNER"
        };

        var service = new StocktakeService(
            stRepoMock.Object,
            tenant,
            uow.Object
        );

        var stId = Guid.NewGuid();

        // 1. GetByIdAsync: not found -> NotFoundException
        stRepoMock.Setup(r => r.GetDetailDtoByIdAsync("tenant-stk-cov", stId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((StocktakeDetailDto?)null);
        await Assert.ThrowsAsync<NotFoundException>(() => service.GetByIdAsync(stId));

        // 2. CreateAsync: empty branchId -> BusinessException
        var cmdEmptyBranch = new CreateStocktakeCommand(Guid.Empty, "LOT", "PERIODIC", null, null, null, null);
        await Assert.ThrowsAsync<BusinessException>(() => service.CreateAsync(cmdEmptyBranch));

        // 3. CompleteAsync: not found -> NotFoundException
        stRepoMock.Setup(r => r.GetByIdAsync("tenant-stk-cov", stId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stocktake?)null);
        await Assert.ThrowsAsync<NotFoundException>(() => service.CompleteAsync(stId));

        // 4. CompleteAsync: status not DRAFT (e.g. COMPLETED) -> BusinessException
        var completedStk = new Stocktake
        {
            Id = stId,
            TenantId = "tenant-stk-cov",
            BranchId = Guid.NewGuid(),
            Status = StocktakeStatus.Completed
        };
        stRepoMock.Setup(r => r.GetByIdAsync("tenant-stk-cov", stId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(completedStk);
        await Assert.ThrowsAsync<BusinessException>(() => service.CompleteAsync(stId));

        // 5. CompleteAsync: employee from another branch -> BusinessException
        var branchId = Guid.NewGuid();
        var draftStk = new Stocktake
        {
            Id = stId,
            TenantId = "tenant-stk-cov",
            BranchId = branchId,
            Status = StocktakeStatus.Draft,
            Lines = new List<StocktakeDetail>()
        };
        stRepoMock.Setup(r => r.GetByIdAsync("tenant-stk-cov", stId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(draftStk);

        var otherEmpTenant = new FakeTenantContext
        {
            CurrentTenantId = "tenant-stk-cov",
            CurrentRole = "EMPLOYEE",
            CurrentBranchId = Guid.NewGuid()
        };
        var otherEmpService = new StocktakeService(stRepoMock.Object, otherEmpTenant, uow.Object);
        await Assert.ThrowsAsync<BusinessException>(() => otherEmpService.CompleteAsync(stId));

        // 6. CompleteAsync: valid DRAFT -> transitions to COMPLETED
        stRepoMock.Setup(r => r.GetDetailDtoByIdAsync("tenant-stk-cov", stId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StocktakeDetailDto(stId, "KK-001", branchId, "BR01", "Branch 1", "ALL", "PERIODIC", "COMPLETED", "Owner", DateTime.UtcNow, DateTime.UtcNow, null, new List<StocktakeLineDto>()));

        var completeRes = await service.CompleteAsync(stId);
        Assert.NotNull(completeRes);
        Assert.Equal(StocktakeStatus.Completed, draftStk.Status);
        Assert.NotNull(draftStk.CompletedAt);
    }

    // =========================================================================
    // SECTION 6: CatalogService Create & Update Validation Branches
    // =========================================================================

    [Fact]
    public async Task CatalogService_CreateAndUpdate_Validation_Branches()
    {
        var prodRepo = new Mock<IProductRepository>();
        var catRepo = new Mock<ICategoryRepository>();
        var uow = new Mock<IUnitOfWork>();
        var tenant = new FakeTenantContext();

        var service = new CatalogService(prodRepo.Object, catRepo.Object, uow.Object, tenant);

        var validCatId = Guid.NewGuid();

        // 1. CreateProductAsync: empty name -> ArgumentException
        var reqEmptyName = new ProductCreateRequest("", validCatId, 10000);
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateProductAsync(reqEmptyName));

        // 2. CreateProductAsync: negative selling price -> ArgumentException
        var reqNegPrice = new ProductCreateRequest("Product 1", validCatId, -500);
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateProductAsync(reqNegPrice));

        // 3. CreateProductAsync: minStock > maxStock -> ArgumentException
        var reqInvalidStock = new ProductCreateRequest("Product 1", validCatId, 10000, MinStock: 50, MaxStock: 10);
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateProductAsync(reqInvalidStock));

        // 4. CreateProductAsync: category not found -> BusinessException CATEGORY_NOT_FOUND
        catRepo.Setup(r => r.GetByIdAsync(validCatId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Category?)null);
        var reqNoCat = new ProductCreateRequest("Product 1", validCatId, 10000);
        var exNoCat = await Assert.ThrowsAsync<BusinessException>(() => service.CreateProductAsync(reqNoCat));
        Assert.Equal("CATEGORY_NOT_FOUND", exNoCat.ErrorCode);

        // 5. UpdateProductAsync: product not found -> NotFoundException
        var prodId = Guid.NewGuid();
        prodRepo.Setup(r => r.GetByIdWithCategoryAsync(prodId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Product?)null);
        var updateReq = new ProductUpdateRequest("Product Updated", validCatId, 15000);
        await Assert.ThrowsAsync<NotFoundException>(() => service.UpdateProductAsync(prodId, updateReq));

        // 6. DeleteProductAsync: product not found -> NotFoundException
        prodRepo.Setup(r => r.GetByIdAsync(prodId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Product?)null);
        await Assert.ThrowsAsync<NotFoundException>(() => service.DeleteProductAsync(prodId));

        // 7. DeleteProductAsync: product has orders -> BusinessException PRODUCT_HAS_ORDERS
        var existingProd = new Product { Id = prodId, Name = "Product Active" };
        prodRepo.Setup(r => r.GetByIdAsync(prodId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingProd);
        prodRepo.Setup(r => r.HasOrdersAsync(prodId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var exHasOrders = await Assert.ThrowsAsync<BusinessException>(() => service.DeleteProductAsync(prodId));
        Assert.Equal("PRODUCT_HAS_ORDERS", exHasOrders.ErrorCode);
    }
}
