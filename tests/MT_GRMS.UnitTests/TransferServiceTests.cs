using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Notifications;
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

namespace MT_GRMS.UnitTests;

public class TransferServiceTests
{
    private sealed class TestTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-trf-unit";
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

    private static (TransferService Service, AppDbContext Db, TestTenantContext Tenant, Branch From, Branch To, Product SourceProduct, BranchStock SourceStock)
        CreateHarness(bool hasBatches = true, bool sellRawByWeight = false, decimal costPrice = 10000m, decimal onHand = 20m)
    {
        var tenant = new TestTenantContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"trf-unit-{Guid.NewGuid():N}")
            .Options;
        var db = new AppDbContext(options, tenant);

        var from = new Branch { TenantId = tenant.CurrentTenantId, BranchCode = "CN1", Name = "Chi nhánh 1", IsActive = true };
        var to = new Branch { TenantId = tenant.CurrentTenantId, BranchCode = "CN2", Name = "Chi nhánh 2", IsActive = true };
        var category = new Category { TenantId = tenant.CurrentTenantId, CategoryCode = "CAT1", Name = "Nước giải khát" };
        var sourceProduct = new Product
        {
            TenantId = tenant.CurrentTenantId,
            BranchId = from.Id,
            CategoryId = category.Id,
            ProductCode = "COCA-01",
            Barcode = "8934588012112",
            Name = "Coca Cola 330ml",
            BaseUnit = "Lon",
            CostPrice = costPrice,
            HasBatches = hasBatches,
            SellRawByWeight = sellRawByWeight,
            Status = ProductStatus.Active
        };
        sourceProduct.Units.Add(new ProductUnit
        {
            TenantId = tenant.CurrentTenantId,
            ProductId = sourceProduct.Id,
            UnitName = "Lon",
            ConversionRate = 1m,
            Price = 15000m,
            IsBaseUnit = true
        });
        sourceProduct.Units.Add(new ProductUnit
        {
            TenantId = tenant.CurrentTenantId,
            ProductId = sourceProduct.Id,
            UnitName = "Thùng",
            ConversionRate = 24m,
            Price = 340000m,
            IsBaseUnit = false
        });

        var expiry = hasBatches ? DateTime.UtcNow.Date.AddMonths(6) : (DateTime?)null;
        var stockId = Domain.Common.Uuid7.NewGuid();
        var (normExp, normCode) = Application.Inventory.BranchStockAvailability.ResolveLotIdentity(hasBatches, expiry, stockId);
        var sourceStock = new BranchStock
        {
            Id = stockId,
            TenantId = tenant.CurrentTenantId,
            BranchId = from.Id,
            ProductId = sourceProduct.Id,
            BatchCode = normCode,
            ExpiryDate = normExp,
            QuantityOnHand = onHand
        };

        db.Branches.AddRange(from, to);
        db.Categories.Add(category);
        db.Products.Add(sourceProduct);
        db.BranchStocks.Add(sourceStock);
        db.SaveChanges();

        var service = new TransferService(
            new GenericRepository<Transfer>(db),
            new GenericRepository<TransferDetail>(db),
            new GenericRepository<BranchStock>(db),
            new GenericRepository<Branch>(db),
            new TransferRepository(db),
            tenant,
            new UnitOfWork(db),
            new NotificationOutbox(new GenericRepository<OutboxMessage>(db)),
            new UserRepository(db));

        return (service, db, tenant, from, to, sourceProduct, sourceStock);
    }

    [Fact]
    public async Task Create_StartsInPending_And_EnqueuesDispatchNotification()
    {
        var (service, db, _, from, to, _, stock) = CreateHarness();

        var created = await service.CreateTransferAsync(
            new CreateTransferRequest(from.Id, to.Id, "Điều chuyển cuối tuần", [new TransferLineRequest(stock.Id, 5m)]),
            CancellationToken.None);

        Assert.Equal("Pending", created.Status);
        Assert.Equal(1, created.RowVersion);
        Assert.Equal(50000m, created.TotalAmount);
        Assert.Single(created.Items);
        Assert.Equal(stock.Id, created.Items[0].SourceBranchStockId);
        Assert.Equal(20m, (await db.BranchStocks.SingleAsync(s => s.Id == stock.Id)).QuantityOnHand);
        Assert.True(await db.OutboxMessages.AnyAsync(m =>
            m.Type == NotificationOutbox.MessageType &&
            m.PayloadJson.Contains(BusinessNotificationTypes.TransferDispatchRequired)));
    }

    [Fact]
    public async Task Create_RejectsSameBranch_And_FractionalQuantityWhenNotSoldByWeight()
    {
        var (service, _, _, from, to, _, stock) = CreateHarness(sellRawByWeight: false);

        var sameBranchEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.CreateTransferAsync(
                new CreateTransferRequest(from.Id, from.Id, null, [new TransferLineRequest(stock.Id, 1m)]),
                CancellationToken.None));
        Assert.Equal("SAME_BRANCH_NOT_ALLOWED", sameBranchEx.ErrorCode);

        var decimalEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.CreateTransferAsync(
                new CreateTransferRequest(from.Id, to.Id, null, [new TransferLineRequest(stock.Id, 1.5m)]),
                CancellationToken.None));
        Assert.Equal("DECIMAL_QTY_NOT_ALLOWED", decimalEx.ErrorCode);
    }

    [Fact]
    public async Task Create_RejectsExpiredLot_And_DuplicateSourceLot()
    {
        var (service, db, _, from, to, _, stock) = CreateHarness(hasBatches: true);

        var dupEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.CreateTransferAsync(
                new CreateTransferRequest(from.Id, to.Id, null,
                [
                    new TransferLineRequest(stock.Id, 2m),
                    new TransferLineRequest(stock.Id, 3m)
                ]),
                CancellationToken.None));
        Assert.Equal("DUPLICATE_TRANSFER_LOT", dupEx.ErrorCode);

        stock.ExpiryDate = DateTime.UtcNow.Date.AddDays(-2);
        await db.SaveChangesAsync();

        var expiredEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.CreateTransferAsync(
                new CreateTransferRequest(from.Id, to.Id, null, [new TransferLineRequest(stock.Id, 2m)]),
                CancellationToken.None));
        Assert.Equal("BATCH_EXPIRED", expiredEx.ErrorCode);
    }

    [Theory]
    [InlineData("Thùng", true)]
    [InlineData("Lon", false)]
    public async Task Create_BlocksProductConfigMismatchAcrossBranches(string destBaseUnit, bool destHasBatches)
    {
        var (service, db, tenant, from, to, sourceProduct, stock) = CreateHarness(hasBatches: true);
        db.Products.Add(new Product
        {
            TenantId = tenant.CurrentTenantId,
            BranchId = to.Id,
            CategoryId = sourceProduct.CategoryId,
            ProductCode = sourceProduct.ProductCode,
            Barcode = sourceProduct.Barcode,
            Name = sourceProduct.Name,
            BaseUnit = destBaseUnit,
            HasBatches = destHasBatches,
            CostPrice = 12000m,
            Status = ProductStatus.Active
        });
        await db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.CreateTransferAsync(
                new CreateTransferRequest(from.Id, to.Id, null, [new TransferLineRequest(stock.Id, 2m)]),
                CancellationToken.None));

        Assert.Equal("PRODUCT_CONFIG_MISMATCH", ex.ErrorCode);
    }

    [Fact]
    public async Task Dispatch_SnapshotsLatestSourceCost_DeductsStock_And_EnforcesRowVersion()
    {
        var (service, db, tenant, from, to, sourceProduct, stock) = CreateHarness(costPrice: 10000m, onHand: 20m);
        var created = await service.CreateTransferAsync(
            new CreateTransferRequest(from.Id, to.Id, null, [new TransferLineRequest(stock.Id, 5m)]),
            CancellationToken.None);

        // Simulate a GRN raising source WAC between Create and Dispatch
        sourceProduct.CostPrice = 11250.5000m;
        await db.SaveChangesAsync();

        var staleEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.DispatchTransferAsync(created.Id, new DispatchTransferRequest(ExpectedRowVersion: 99), CancellationToken.None));
        Assert.Equal("CONCURRENCY_CONFLICT", staleEx.ErrorCode);

        var sourceStaffId = Guid.NewGuid();
        tenant.SetContext(tenant.CurrentTenantId, sourceStaffId, from.Id);
        tenant.SetRole(SystemRoles.Staff);

        var dispatched = await service.DispatchTransferAsync(created.Id, new DispatchTransferRequest(created.RowVersion), CancellationToken.None);

        Assert.Equal("InTransit", dispatched.Status);
        Assert.Equal(sourceStaffId, dispatched.DispatchedBy);
        Assert.NotNull(dispatched.DispatchedAt);
        // Staff must have costs hidden (BR-TRF-02)
        Assert.Equal(0m, dispatched.TotalAmount);
        Assert.Equal(0m, dispatched.Items[0].UnitCost);

        var persistedDetail = await db.TransferDetails.SingleAsync(d => d.TransferId == created.Id);
        Assert.Equal(11250.5000m, persistedDetail.UnitCost);
        Assert.Equal(15m, (await db.BranchStocks.SingleAsync(s => s.Id == stock.Id)).QuantityOnHand);
    }

    [Fact]
    public async Task Receive_AutoClonesMissingDestinationProduct_And_SetsCostPrice()
    {
        var (service, db, tenant, from, to, sourceProduct, stock) = CreateHarness(costPrice: 10500.25m, onHand: 20m);
        var created = await service.CreateTransferAsync(
            new CreateTransferRequest(from.Id, to.Id, null, [new TransferLineRequest(stock.Id, 6m)]),
            CancellationToken.None);
        var dispatched = await service.DispatchTransferAsync(created.Id, new DispatchTransferRequest(created.RowVersion), CancellationToken.None);

        var destStaffId = Guid.NewGuid();
        tenant.SetContext(tenant.CurrentTenantId, destStaffId, to.Id);
        tenant.SetRole(SystemRoles.Employee);

        var received = await service.ReceiveTransferAsync(
            created.Id,
            new ReceiveTransferRequest(null, [new ReceiveTransferLineRequest(dispatched.Items[0].Id, 6m)], dispatched.RowVersion),
            CancellationToken.None);

        Assert.Equal("Completed", received.Status);
        Assert.False(received.HasDiscrepancy);
        Assert.Equal(destStaffId, received.ReceivedBy);
        Assert.NotNull(received.CompletedAt);
        Assert.Equal(0m, received.TotalAmount); // Hidden for EMPLOYEE

        var clonedProduct = await db.Products
            .Include(p => p.Units)
            .SingleAsync(p => p.BranchId == to.Id && p.ProductCode == sourceProduct.ProductCode);
        Assert.NotEqual(sourceProduct.Id, clonedProduct.Id);
        Assert.Equal(10500.2500m, clonedProduct.CostPrice);
        Assert.Equal(2, clonedProduct.Units.Count);

        var destStock = await db.BranchStocks.SingleAsync(s => s.BranchId == to.Id && s.ProductId == clonedProduct.Id);
        Assert.Equal(6m, destStock.QuantityOnHand);
        Assert.Equal(stock.BatchCode, destStock.BatchCode);
        Assert.Equal(destStock.Id, received.Items[0].DestinationBranchStockId);
    }

    [Fact]
    public async Task Receive_ExistingDestinationProduct_RecalculatesWeightedAverageCost()
    {
        var (service, db, tenant, from, to, sourceProduct, stock) = CreateHarness(costPrice: 10000m, onHand: 20m);
        var destProduct = new Product
        {
            TenantId = tenant.CurrentTenantId,
            BranchId = to.Id,
            CategoryId = sourceProduct.CategoryId,
            ProductCode = sourceProduct.ProductCode,
            Barcode = sourceProduct.Barcode,
            Name = sourceProduct.Name,
            BaseUnit = sourceProduct.BaseUnit,
            HasBatches = sourceProduct.HasBatches,
            CostPrice = 12000m,
            Status = ProductStatus.Active
        };
        var destStockId = Domain.Common.Uuid7.NewGuid();
        var (normExp, normCode) = Application.Inventory.BranchStockAvailability.ResolveLotIdentity(true, stock.ExpiryDate, destStockId);
        db.Products.Add(destProduct);
        db.BranchStocks.Add(new BranchStock
        {
            Id = destStockId,
            TenantId = tenant.CurrentTenantId,
            BranchId = to.Id,
            ProductId = destProduct.Id,
            BatchCode = normCode,
            ExpiryDate = normExp,
            QuantityOnHand = 10m
        });
        await db.SaveChangesAsync();

        var created = await service.CreateTransferAsync(
            new CreateTransferRequest(from.Id, to.Id, null, [new TransferLineRequest(stock.Id, 10m)]),
            CancellationToken.None);
        var dispatched = await service.DispatchTransferAsync(created.Id, null, CancellationToken.None);
        await service.ReceiveTransferAsync(
            created.Id,
            new ReceiveTransferRequest("Thiếu 2 lon", [new ReceiveTransferLineRequest(dispatched.Items[0].Id, 8m, "Vỡ 2 lon")]),
            CancellationToken.None);

        // WAC = (10 * 12000 + 8 * 10000) / 18 = 200000 / 18 = 11111.1111
        var updatedDestProduct = await db.Products.SingleAsync(p => p.Id == destProduct.Id);
        Assert.Equal(11111.1111m, updatedDestProduct.CostPrice);
        Assert.Equal(18m, (await db.BranchStocks.SingleAsync(s => s.Id == destStockId)).QuantityOnHand);
    }

    [Fact]
    public async Task Cancel_And_Return_FollowStrictStateTransitions()
    {
        var (service, db, _, from, to, _, stock) = CreateHarness(sellRawByWeight: true, onHand: 10m);

        var t1 = await service.CreateTransferAsync(
            new CreateTransferRequest(from.Id, to.Id, null, [new TransferLineRequest(stock.Id, 1.255m)]),
            CancellationToken.None);
        var cancelled = await service.CancelTransferAsync(t1.Id, new CancelTransferRequest("Đổi kế hoạch", t1.RowVersion), CancellationToken.None);
        Assert.Equal("Cancelled", cancelled.Status);
        Assert.Equal(10m, (await db.BranchStocks.SingleAsync(s => s.Id == stock.Id)).QuantityOnHand);

        var t2 = await service.CreateTransferAsync(
            new CreateTransferRequest(from.Id, to.Id, null, [new TransferLineRequest(stock.Id, 1.255m)]),
            CancellationToken.None);
        var dispatched = await service.DispatchTransferAsync(t2.Id, new DispatchTransferRequest(t2.RowVersion), CancellationToken.None);
        Assert.Equal(8.745m, (await db.BranchStocks.SingleAsync(s => s.Id == stock.Id)).QuantityOnHand);

        var returned = await service.ReturnTransferAsync(t2.Id, new ReturnTransferRequest("Xe hỏng quay đầu", dispatched.RowVersion), CancellationToken.None);
        Assert.Equal("Returned", returned.Status);
        Assert.Equal(10.000m, (await db.BranchStocks.SingleAsync(s => s.Id == stock.Id)).QuantityOnHand);
    }

    [Fact]
    public async Task GetTransfers_InvalidStatusEnum_ThrowsBusinessException()
    {
        var (service, _, _, _, _, _, _) = CreateHarness();

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.GetTransfersAsync(new TransferFilterParams(Status: (TransferStatus)99), CancellationToken.None));

        Assert.Equal("INVALID_FILTER", ex.ErrorCode);
    }
}
