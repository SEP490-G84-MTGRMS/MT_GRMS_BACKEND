using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Branches;
using MT_GRMS.Application.Branches.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Application.Stocktakes;
using MT_GRMS.Application.Stocktakes.Dtos;
using MT_GRMS.Application.Transfers;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.System;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using Xunit;

namespace MT_GRMS.IntegrationTests;

/// <summary>
/// End-to-end integration tests for the simplified 2-table inter-branch Transfer flow (FE-15),
/// covering 1:N auto-clone, WAC recalculation, GRN cancel protection, Branch deactivation guard,
/// Dashboard In-Transit Loss, and Stocktake stale-snapshot detection.
/// </summary>
public class TransferBusinessFlowIntegrationTests
{
    private sealed class FakeTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-retail-int-01";
        public Guid CurrentUserId { get; set; } = Guid.Parse("11111111-1111-1111-1111-111111111111");
        public string CurrentRawUserId => CurrentUserId.ToString();
        public Guid? CurrentBranchId { get; set; }
        public string CurrentRole { get; set; } = SystemRoles.StoreOwner;

        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }

        public void SetRole(string? role) => CurrentRole = role?.Trim() ?? string.Empty;
    }

    private static (ITransferService Service, AppDbContext Context, FakeTenantContext Tenant) CreateScope(string dbName)
    {
        var tenant = new FakeTenantContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;
        var context = new AppDbContext(options, tenant);
        var service = new TransferService(
            new GenericRepository<Transfer>(context),
            new GenericRepository<TransferDetail>(context),
            new GenericRepository<BranchStock>(context),
            new GenericRepository<Branch>(context),
            new TransferRepository(context),
            tenant,
            new UnitOfWork(context),
            new NotificationOutbox(new GenericRepository<OutboxMessage>(context)),
            new UserRepository(context));

        return (service, context, tenant);
    }

    private static async Task<(Branch Source, Branch Dest, Product SourceProd, BranchStock SourceStock)> SeedPairAsync(
        AppDbContext db,
        string tenantId,
        decimal qty = 30m,
        decimal costPrice = 20000m)
    {
        var source = new Branch { TenantId = tenantId, BranchCode = "CN-A", Name = "Chi nhánh A", IsActive = true, IsHeadquarter = true };
        var dest = new Branch { TenantId = tenantId, BranchCode = "CN-B", Name = "Chi nhánh B", IsActive = true };
        var category = new Category { TenantId = tenantId, CategoryCode = "CAT-A", Name = "Thực phẩm" };
        var product = new Product
        {
            TenantId = tenantId,
            BranchId = source.Id,
            CategoryId = category.Id,
            ProductCode = "SP-001",
            Barcode = "893000000001",
            Name = "Dầu ăn Simply 1L",
            BaseUnit = "Chai",
            CostPrice = costPrice,
            HasBatches = true,
            SellRawByWeight = false,
            Status = ProductStatus.Active
        };
        product.Units.Add(new ProductUnit
        {
            TenantId = tenantId,
            ProductId = product.Id,
            UnitName = "Chai",
            ConversionRate = 1m,
            Price = 28000m,
            IsBaseUnit = true
        });

        var stockId = Domain.Common.Uuid7.NewGuid();
        var (exp, code) = Application.Inventory.BranchStockAvailability.ResolveLotIdentity(true, DateTime.UtcNow.Date.AddMonths(8), stockId);
        var stock = new BranchStock
        {
            Id = stockId,
            TenantId = tenantId,
            BranchId = source.Id,
            ProductId = product.Id,
            BatchCode = code,
            ExpiryDate = exp,
            QuantityOnHand = qty
        };

        db.Branches.AddRange(source, dest);
        db.Categories.Add(category);
        db.Products.Add(product);
        db.BranchStocks.Add(stock);
        await db.SaveChangesAsync();
        return (source, dest, product, stock);
    }

    [Fact]
    public async Task FullFlow_AutoClonesToDestination_UpdatesDashboardLoss_And_RespectsGrnCancelRule()
    {
        var (service, db, tenant) = CreateScope($"trf-int-full-{Guid.NewGuid():N}");
        var (source, dest, sourceProd, sourceStock) = await SeedPairAsync(db, tenant.CurrentTenantId, qty: 20m, costPrice: 25000m);
        var grnRepo = new GoodsReceiptRepository(db);

        // 1. Create Pending transfer -> MUST NOT block GRN cancel (BR-TRF-11)
        var created = await service.CreateTransferAsync(
            new CreateTransferRequest(source.Id, dest.Id, "Cấp hàng đợt 1", [new TransferLineRequest(sourceStock.Id, 10m)]),
            CancellationToken.None);
        Assert.False(await grnRepo.HasAnyStockUsageHistoryAsync([sourceStock.Id]));

        // 2. Dispatch -> deducts source stock and NOW blocks GRN cancel (BR-TRF-11)
        var dispatched = await service.DispatchTransferAsync(created.Id, new DispatchTransferRequest(created.RowVersion), CancellationToken.None);
        Assert.Equal("InTransit", dispatched.Status);
        Assert.True(await grnRepo.HasAnyStockUsageHistoryAsync([sourceStock.Id]));

        // 3. Receive 8/10 (2 lost in transit) -> auto-clones Product in Dest, credits 8, Dashboard computes Loss = 2 * 25000 = 50000
        var received = await service.ReceiveTransferAsync(
            created.Id,
            new ReceiveTransferRequest("Vỡ 2 chai", [new ReceiveTransferLineRequest(dispatched.Items[0].Id, 8m, "Vỡ khi vận chuyển")], dispatched.RowVersion),
            CancellationToken.None);

        Assert.Equal("Completed", received.Status);
        Assert.True(received.HasDiscrepancy);
        Assert.True(await grnRepo.HasAnyStockUsageHistoryAsync([sourceStock.Id]));

        var destProd = await db.Products.SingleAsync(p => p.BranchId == dest.Id && p.Barcode == sourceProd.Barcode);
        Assert.Equal(25000m, destProd.CostPrice);
        var destStock = await db.BranchStocks.SingleAsync(s => s.BranchId == dest.Id && s.ProductId == destProd.Id);
        Assert.Equal(8m, destStock.QuantityOnHand);

        var dashboardRepo = new StoreOwnerDashboardRepository(db);
        var loss = await dashboardRepo.GetShrinkageLossAsync(
            dest.Id,
            new HashSet<Guid> { source.Id, dest.Id },
            DateTime.UtcNow.AddHours(-1),
            DateTime.UtcNow.AddHours(1));
        Assert.Equal(50000m, loss);
    }

    [Fact]
    public async Task CancelledTransfer_DoesNotBlockGrnCancel_And_BranchDeactivationGuardEnforced()
    {
        var (service, db, tenant) = CreateScope($"trf-int-guard-{Guid.NewGuid():N}");
        var (source, dest, _, sourceStock) = await SeedPairAsync(db, tenant.CurrentTenantId, qty: 15m);
        var grnRepo = new GoodsReceiptRepository(db);
        var branchRepo = new BranchRepository(db);
        var branchService = new BranchService(
            branchRepo,
            new UnitOfWork(db),
            tenant,
            new TenantRepository(db),
            new SubscriptionPlanRepository(db));

        var created = await service.CreateTransferAsync(
            new CreateTransferRequest(source.Id, dest.Id, null, [new TransferLineRequest(sourceStock.Id, 5m)]),
            CancellationToken.None);

        // BR-TRF-12: Cannot deactivate or delete destination branch while transfer is Pending
        var disableEx = await Assert.ThrowsAsync<BusinessException>(() =>
            branchService.ToggleBranchStatusAsync(dest.Id, new UpdateBranchStatusRequest { IsActive = false }));
        Assert.Equal("BRANCH_HAS_OPEN_TRANSFERS", disableEx.ErrorCode);

        var deleteEx = await Assert.ThrowsAsync<BusinessException>(() =>
            branchService.DeleteBranchAsync(dest.Id));
        Assert.Equal("BRANCH_HAS_OPEN_TRANSFERS", deleteEx.ErrorCode);

        // Cancel transfer -> GRN cancel remains unblocked AND branch deactivation now succeeds
        await service.CancelTransferAsync(created.Id, new CancelTransferRequest("Không cần chuyển nữa", created.RowVersion), CancellationToken.None);
        Assert.False(await grnRepo.HasAnyStockUsageHistoryAsync([sourceStock.Id]));

        var disabled = await branchService.ToggleBranchStatusAsync(dest.Id, new UpdateBranchStatusRequest { IsActive = false });
        Assert.Equal("Inactive", disabled.Status);
    }

    [Fact]
    public async Task DispatchDuringOpenStocktake_TriggersStocktakeStaleSnapshotConflict()
    {
        var (service, db, tenant) = CreateScope($"trf-int-stocktake-{Guid.NewGuid():N}");
        var (source, dest, _, sourceStock) = await SeedPairAsync(db, tenant.CurrentTenantId, qty: 20m);
        var stocktakeService = new StocktakeService(new StocktakeRepository(db), tenant, new UnitOfWork(db));

        // 1. Start a Draft stocktake on source branch seeing SystemQty = 20
        var draftStocktake = await stocktakeService.CreateAsync(new CreateStocktakeCommand(
            BranchId: source.Id,
            Scope: "LOT",
            CategoryId: null,
            BranchStockIds: [sourceStock.Id],
            ReasonType: "PERIODIC",
            Note: "Kiểm kho sáng",
            CreatedByName: "Chủ tiệm",
            Lines: [new StocktakeLineInputDto(null, sourceStock.ProductId, sourceStock.Id, 19m, null, 20m)],
            CompleteImmediately: false));

        // 2. Transfer dispatches 5 units from sourceStock (20 -> 15)
        var transfer = await service.CreateTransferAsync(
            new CreateTransferRequest(source.Id, dest.Id, null, [new TransferLineRequest(sourceStock.Id, 5m)]),
            CancellationToken.None);
        await service.DispatchTransferAsync(transfer.Id, new DispatchTransferRequest(transfer.RowVersion), CancellationToken.None);

        // 3. Completing stale stocktake MUST throw STOCKTAKE_STALE_SNAPSHOT instead of overwriting stock back to 19
        var ex = await Assert.ThrowsAsync<BusinessException>(() => stocktakeService.CompleteAsync(draftStocktake.Id));
        Assert.Equal("STOCKTAKE_STALE_SNAPSHOT", ex.ErrorCode);
        Assert.Equal(15m, (await db.BranchStocks.SingleAsync(s => s.Id == sourceStock.Id)).QuantityOnHand);
    }
}
