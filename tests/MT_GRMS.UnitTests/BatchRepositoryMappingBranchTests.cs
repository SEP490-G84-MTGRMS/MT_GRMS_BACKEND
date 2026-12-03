using System.Reflection;
using MT_GRMS.Application.Batches.Dtos;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Infrastructure.Repositories;

namespace MT_GRMS.UnitTests;

public class BatchRepositoryMappingBranchTests
{
    private static BatchListItemDto Map(
        BranchStock stock,
        IReadOnlyDictionary<Guid, Product> products,
        IReadOnlyDictionary<Guid, Branch> branches,
        IReadOnlyDictionary<Guid, Supplier> suppliers,
        DateTime now,
        bool? isBatchManaged = null,
        decimal? initialQty = null,
        decimal packagedQty = 0,
        int packageCount = 0,
        string? inboundUnitOverride = null)
    {
        var method = typeof(BatchRepository).GetMethod(
            "MapBranchStockToListItem",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return Assert.IsType<BatchListItemDto>(method.Invoke(null, new object?[]
        {
            stock, products, branches, suppliers, now, "GRN-TEST", isBatchManaged,
            Guid.NewGuid(), initialQty, packagedQty, packageCount, inboundUnitOverride
        }));
    }

    [Fact]
    public void MapBranchStock_CoversMissingReferencesAndNonBatchFallbacks()
    {
        var now = new DateTime(2026, 11, 18);
        var stock = new BranchStock
        {
            Id = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            BranchId = Guid.NewGuid(),
            QuantityOnHand = 5,
            QuantityReserved = 10,
            QuantityQuarantined = 2,
            LandedCostPerUnit = 0,
            BatchCode = null
        };

        var result = Map(stock,
            new Dictionary<Guid, Product>(),
            new Dictionary<Guid, Branch>(),
            new Dictionary<Guid, Supplier>(),
            now,
            isBatchManaged: false);

        Assert.Equal(9999, result.DaysLeft);
        Assert.Equal("Normal", result.Status);
        Assert.Equal(0, result.QtyAvailable);
        Assert.Equal(5, result.QtyInitial);
        Assert.False(result.IsWeightProduct);
        Assert.Equal(0, result.PackageCount);
    }

    [Fact]
    public void MapBranchStock_CoversExpiredAndFutureBatchSupplierAndUnitBranches()
    {
        var now = new DateTime(2026, 11, 18);
        var productId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var product = new Product
        {
            Id = productId,
            ProductCode = "SKU-BATCH",
            Name = "Batch product",
            BaseUnit = "Piece",
            HasBatches = true,
            CostPrice = 12,
            Units = new List<ProductUnit>
            {
                new() { UnitName = "Carton", ConversionRate = 0, IsPurchaseUnit = true },
                new() { UnitName = "Piece", ConversionRate = 1, IsBaseUnit = true, IsDeleted = true }
            }
        };
        var products = new Dictionary<Guid, Product> { [productId] = product };
        var branches = new Dictionary<Guid, Branch>
        {
            [branchId] = new() { Id = branchId, Name = "Branch mapped" }
        };
        var suppliers = new Dictionary<Guid, Supplier>
        {
            [supplierId] = new() { Id = supplierId, Name = "Supplier mapped" }
        };
        var stock = new BranchStock
        {
            Id = Guid.NewGuid(),
            ProductId = productId,
            BranchId = branchId,
            SupplierId = supplierId,
            BatchCode = "LOT-EXPIRED",
            ExpiryDate = now.AddDays(-1),
            QuantityOnHand = 8,
            QuantityReserved = 1,
            QuantityQuarantined = 1,
            LandedCostPerUnit = 0
        };
        var expired = Map(stock, products, branches, suppliers, now, true, 20, 4, 3, "Unknown unit");
        Assert.Equal("Expired", expired.Status);
        Assert.Equal(0, expired.QtyAvailable);
        Assert.Equal(20, expired.QtyInitial);
        Assert.Equal("Supplier mapped", expired.SupplierName);
        Assert.Equal("Unknown unit", expired.Unit);
        Assert.Equal(1, expired.PurchaseToStockRate);

        stock.ExpiryDate = now.AddDays(100);
        stock.LandedCostPerUnit = 15;
        var future = Map(stock, products, branches, suppliers, now, null, 0, inboundUnitOverride: null);
        Assert.Equal("Normal", future.Status);
        Assert.Equal(6, future.QtyAvailable);
        Assert.Equal(8, future.QtyInitial);
        Assert.Equal(15, future.CostPrice);
        Assert.Equal("Carton", future.Unit);
    }

    [Fact]
    public void MapBranchStock_CoversWeightProductPackagingBranches()
    {
        var now = new DateTime(2026, 11, 18);
        var productId = Guid.NewGuid();
        var product = new Product
        {
            Id = productId,
            ProductCode = "WEIGHT",
            Name = "Weight product",
            BaseUnit = "kg",
            HasBatches = false,
            AllowRepack = false,
            Units = new List<ProductUnit>()
        };
        var stock = new BranchStock
        {
            Id = Guid.NewGuid(), ProductId = productId, BranchId = Guid.NewGuid(),
            QuantityOnHand = 10, QuantityReserved = 1, QuantityQuarantined = 2
        };

        var result = Map(stock,
            new Dictionary<Guid, Product> { [productId] = product },
            new Dictionary<Guid, Branch>(),
            new Dictionary<Guid, Supplier>(),
            now,
            isBatchManaged: false,
            packagedQty: -5,
            packageCount: 4);

        Assert.True(result.IsWeightProduct);
        Assert.False(result.AllowRepack);
        Assert.Equal(0, result.PackagedQty);
        Assert.Equal(4, result.PackageCount);
    }
}
