using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;

namespace MT_GRMS.UnitTests;

public class InventoryRepositoryBatchTests
{
    [Fact]
    public async Task GetProductBatchesAsync_ReturnsEveryBranchLotWithItsOwnCurrentStock()
    {
        const string tenantId = "tenant-inventory-lots";
        var branchId = Guid.NewGuid();
        var otherBranchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"inventory-lots-{Guid.NewGuid()}")
            .Options;
        var tenantContext = new FakeTenantContext(tenantId);

        await using var context = new AppDbContext(options, tenantContext);
        context.BranchStocks.AddRange(
            CreateLot(tenantId, branchId, productId, "LOT-EARLY", 20m, DateTime.UtcNow.AddDays(10)),
            CreateLot(tenantId, branchId, productId, "LOT-EMPTY", 0m, DateTime.UtcNow.AddDays(15)),
            CreateLot(tenantId, branchId, productId, "LOT-LATE", 40m, DateTime.UtcNow.AddDays(30)),
            CreateLot(tenantId, otherBranchId, productId, "LOT-OTHER-BRANCH", 99m, DateTime.UtcNow.AddDays(5)));
        await context.SaveChangesAsync();

        var repository = new InventoryRepository(context);
        var result = await repository.GetProductBatchesAsync(tenantId, branchId, productId);

        Assert.Collection(result,
            first =>
            {
                Assert.Equal("LOT-EARLY", first.BatchCode);
                Assert.Equal(20m, first.QuantityOnHand);
                Assert.Equal(0m, first.ReservedQty);
                Assert.Equal(20m, first.AvailableQty);
            },
            second =>
            {
                Assert.Equal("LOT-LATE", second.BatchCode);
                Assert.Equal(40m, second.QuantityOnHand);
                Assert.Equal(0m, second.ReservedQty);
                Assert.Equal(40m, second.AvailableQty);
            });
        Assert.DoesNotContain(result, lot => lot.BatchCode == "LOT-EMPTY");
        Assert.DoesNotContain(result, lot => lot.BatchCode == "LOT-OTHER-BRANCH");
    }

    [Fact]
    public async Task GetPagedStockSummaryAsync_ReadsFromBranchStocksOnlyAndExcludesZeroQtyBatches()
    {
        const string tenantId = "tenant-inventory-branchstock-only";
        var branchId = Guid.NewGuid();
        var stockedProductId = Guid.NewGuid();
        var unstockedProductId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"inventory-branchstock-only-{Guid.NewGuid()}")
            .Options;
        var tenantContext = new FakeTenantContext(tenantId);

        await using var context = new AppDbContext(options, tenantContext);
        context.Categories.Add(new MT_GRMS.Domain.Entities.Catalog.Category
        {
            Id = categoryId,
            TenantId = tenantId,
            Name = "Đồ uống"
        });
        context.Branches.Add(new MT_GRMS.Domain.Entities.SaaS.Branch
        {
            Id = branchId,
            TenantId = tenantId,
            BranchCode = "BR-02",
            Name = "Chi nhánh Đống Đa"
        });
        context.Products.AddRange(
            new MT_GRMS.Domain.Entities.Catalog.Product
            {
                Id = stockedProductId,
                TenantId = tenantId,
                BranchId = branchId,
                CategoryId = categoryId,
                ProductCode = "SP-CO-TON",
                Name = "Nước suối Lavie",
                BaseUnit = "Chai",
                CostPrice = 0m,
                MinStock = 5m
            },
            new MT_GRMS.Domain.Entities.Catalog.Product
            {
                Id = unstockedProductId,
                TenantId = tenantId,
                BranchId = branchId,
                CategoryId = categoryId,
                ProductCode = "SP-CHUA-NHAP",
                Name = "Sản phẩm chưa nhập kho",
                BaseUnit = "Chai",
                CostPrice = 5000m,
                MinStock = 5m
            });
        context.BranchStocks.AddRange(
            CreateLot(tenantId, branchId, stockedProductId, "LOT-ACTIVE", 12m, DateTime.UtcNow.AddDays(60)),
            CreateLot(tenantId, branchId, stockedProductId, "LOT-ZERO", 0m, DateTime.UtcNow.AddDays(40)));
        await context.SaveChangesAsync();

        var repository = new InventoryRepository(context);
        var result = await repository.GetPagedStockSummaryAsync(
            tenantId,
            new MT_GRMS.Application.Inventory.Dtos.InventoryFilterQuery
            {
                BranchId = branchId,
                PageIndex = 1,
                PageSize = 20
            });

        var item = Assert.Single(result.Items);
        Assert.Equal("SP-CO-TON", item.Sku);
        Assert.Equal(12m, item.PhysicalQty);
        Assert.Equal(12m, item.AvailableQty);
        Assert.Equal(0m, item.AvgCost);
        Assert.Equal(0m, item.TotalValue);
        Assert.Equal(1, item.BatchCount);
        Assert.Single(item.Batches);
        Assert.Equal("LOT-ACTIVE", item.Batches[0].BatchCode);
    }

    [Fact]
    public async Task GetPagedStockSummaryAsync_AggregatesAllBranchStockLotsAndReturnsSortedFefoBatches()
    {
        const string tenantId = "tenant-inventory-summary";
        var branchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"inventory-summary-{Guid.NewGuid()}")
            .Options;
        var tenantContext = new FakeTenantContext(tenantId);

        await using var context = new AppDbContext(options, tenantContext);
        context.Categories.Add(new MT_GRMS.Domain.Entities.Catalog.Category
        {
            Id = categoryId,
            TenantId = tenantId,
            Name = "Sữa & Chế phẩm"
        });
        context.Branches.Add(new MT_GRMS.Domain.Entities.SaaS.Branch
        {
            Id = branchId,
            TenantId = tenantId,
            BranchCode = "BR-01",
            Name = "Chi nhánh Cầu Giấy"
        });
        context.Products.Add(new MT_GRMS.Domain.Entities.Catalog.Product
        {
            Id = productId,
            TenantId = tenantId,
            CategoryId = categoryId,
            ProductCode = "AN-SUA-01",
            Barcode = "8936099880059",
            Name = "Sữa tươi Mộc Châu",
            BaseUnit = "Chai",
            CostPrice = 28000m,
            MinStock = 20m
        });
        context.BranchStocks.AddRange(
            CreateLot(tenantId, branchId, productId, "LOT-LATE", 50m, DateTime.UtcNow.AddDays(25)),
            CreateLot(tenantId, branchId, productId, "LOT-EARLY", 30m, DateTime.UtcNow.AddDays(5)));
        await context.SaveChangesAsync();

        var repository = new InventoryRepository(context);
        var result = await repository.GetPagedStockSummaryAsync(
            tenantId,
            new MT_GRMS.Application.Inventory.Dtos.InventoryFilterQuery
            {
                Keyword = "AN-SUA-01",
                PageIndex = 1,
                PageSize = 20
            });

        var item = Assert.Single(result.Items);
        Assert.Equal(80m, item.PhysicalQty);
        Assert.Equal(80m, item.AvailableQty);
        Assert.Collection(item.Batches,
            first =>
            {
                Assert.Equal("LOT-EARLY", first.BatchCode);
                Assert.Equal(30m, first.QuantityOnHand);
                Assert.Equal(0m, first.ReservedQty);
                Assert.Equal(30m, first.AvailableQty);
            },
            second =>
            {
                Assert.Equal("LOT-LATE", second.BatchCode);
                Assert.Equal(50m, second.QuantityOnHand);
                Assert.Equal(0m, second.ReservedQty);
                Assert.Equal(50m, second.AvailableQty);
            });
    }

    private static BranchStock CreateLot(
        string tenantId,
        Guid branchId,
        Guid productId,
        string batchCode,
        decimal quantityOnHand,
        DateTime expiryDate) => new()
        {
            TenantId = tenantId,
            BranchId = branchId,
            ProductId = productId,
            BatchCode = batchCode,
            ExpiryDate = expiryDate,
            QuantityOnHand = quantityOnHand
        };

    private sealed class FakeTenantContext(string tenantId) : ITenantContext
    {
        public string CurrentTenantId { get; set; } = tenantId;
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public Guid? CurrentBranchId { get; set; }
        public string CurrentRole { get; set; } = "STORE_OWNER";
        public void SetContext(string newTenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = newTenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }
        public void SetRole(string? role) => CurrentRole = role ?? string.Empty;
    }
}
