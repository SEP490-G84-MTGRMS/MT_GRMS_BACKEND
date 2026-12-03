using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Productions;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Services;
using Xunit;

namespace MT_GRMS.UnitTests;

public class ProductionServiceTests
{
    private sealed class TestTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-prod-01";
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public Guid? CurrentBranchId { get; set; }
        public string CurrentRole { get; set; } = "STORE_OWNER";
        public string CurrentUserName => "Chủ cửa hàng test";

        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }

        public void SetRole(string? role) => CurrentRole = role ?? string.Empty;
    }

    private static (AppDbContext Db, TestTenantContext Tenant) CreateDb()
    {
        var tenant = new TestTenantContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"ProdTestDb_{Guid.NewGuid()}")
            .Options;
        return (new AppDbContext(options, tenant), tenant);
    }

    [Fact]
    public async Task CreateAsync_DeductsRawMaterialFefo_UpdatesFinishedStockAndCost_AndAppearsInPagedList()
    {
        var (db, tenant) = CreateDb();
        await using (db)
        {
            var branchId = Guid.NewGuid();
            var rawFlourId = Guid.NewGuid();
            var finishedCakeId = Guid.NewGuid();

            db.Branches.Add(new Branch
            {
                Id = branchId,
                TenantId = tenant.CurrentTenantId,
                BranchCode = "BR-01",
                Name = "Chi nhánh chính",
                IsActive = true
            });

            var flour = new Product
            {
                Id = rawFlourId,
                TenantId = tenant.CurrentTenantId,
                ProductCode = "NL-001",
                Name = "Bột mì đa dụng",
                BaseUnit = "Kg",
                CostPrice = 20000m,
                IsRawMaterial = true,
                Status = ProductStatus.Active
            };
            var cake = new Product
            {
                Id = finishedCakeId,
                TenantId = tenant.CurrentTenantId,
                ProductCode = "SX-001",
                Name = "Bánh mì tươi",
                BaseUnit = "Ổ",
                CostPrice = 0m,
                SellingPrice = 15000m,
                ProductType = "MANUFACTURED",
                Status = ProductStatus.Active,
                Components = new List<ProductComponent>
                {
                    new()
                    {
                        Id = Guid.NewGuid(),
                        TenantId = tenant.CurrentTenantId,
                        ComponentProductId = rawFlourId,
                        Quantity = 0.5m
                    }
                }
            };
            db.Products.AddRange(flour, cake);

            // Lot A expires sooner (FEFO first): 3 Kg @ 18,000; Lot B expires later: 5 Kg @ 22,000
            var lotA = new BranchStock
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.CurrentTenantId,
                BranchId = branchId,
                ProductId = rawFlourId,
                BatchCode = "LOT-FEFO-1",
                QuantityOnHand = 3m,
                LandedCostPerUnit = 18000m,
                ExpiryDate = DateTime.UtcNow.AddDays(5),
                CreatedAt = DateTime.UtcNow.AddDays(-2)
            };
            var lotB = new BranchStock
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.CurrentTenantId,
                BranchId = branchId,
                ProductId = rawFlourId,
                BatchCode = "LOT-FEFO-2",
                QuantityOnHand = 5m,
                LandedCostPerUnit = 22000m,
                ExpiryDate = DateTime.UtcNow.AddDays(30),
                CreatedAt = DateTime.UtcNow.AddDays(-1)
            };
            db.BranchStocks.AddRange(lotA, lotB);
            await db.SaveChangesAsync();

            var service = new ProductionService(db, tenant);

            // Produce 10 cakes -> requires 0.5 * 10 = 5 Kg flour (3 Kg from lotA + 2 Kg from lotB)
            var result = await service.CreateAsync(new CreateProductionOrderRequest
            {
                BranchId = branchId,
                ProductId = finishedCakeId,
                Quantity = 10m,
                Note = "Mẻ sáng"
            });

            Assert.StartsWith("SX-", result.Code);
            Assert.Equal(10m, result.Quantity);
            Assert.Equal(0m, result.ProductStockBefore);
            Assert.Equal(10m, result.ProductStockAfter);
            // Total cost = 3 * 18,000 + 2 * 22,000 = 54,000 + 44,000 = 98,000
            Assert.Equal(98000m, result.TotalCost);

            Assert.Equal(0m, lotA.QuantityOnHand);
            Assert.Equal(3m, lotB.QuantityOnHand);

            var cakeStock = await db.BranchStocks.SingleAsync(bs => bs.ProductId == finishedCakeId && bs.BranchId == branchId);
            Assert.Equal(10m, cakeStock.QuantityOnHand);
            Assert.Equal(9800m, cakeStock.LandedCostPerUnit);
            Assert.Equal(9800m, cake.CostPrice);
            Assert.True(await db.BranchProducts.AnyAsync(bp => bp.BranchId == branchId && bp.ProductId == finishedCakeId));

            var paged = await service.GetPagedAsync(new ProductionOrderFilter
            {
                BranchId = branchId,
                SearchTerm = "Bánh mì"
            });
            Assert.Equal(1, paged.TotalItems);
            Assert.Single(paged.Items[0].Components);
            Assert.Equal(8m, paged.Items[0].Components[0].StockBefore);
            Assert.Equal(3m, paged.Items[0].Components[0].StockAfter);
        }
    }

    [Fact]
    public async Task CreateAsync_InsufficientComponentStock_ThrowsBusinessException()
    {
        var (db, tenant) = CreateDb();
        await using (db)
        {
            var branchId = Guid.NewGuid();
            var rawSugarId = Guid.NewGuid();
            var finishedTeaId = Guid.NewGuid();

            db.Branches.Add(new Branch
            {
                Id = branchId,
                TenantId = tenant.CurrentTenantId,
                BranchCode = "BR-02",
                Name = "Chi nhánh 2",
                IsActive = true
            });
            db.Products.AddRange(
                new Product
                {
                    Id = rawSugarId,
                    TenantId = tenant.CurrentTenantId,
                    ProductCode = "NL-002",
                    Name = "Đường cát",
                    BaseUnit = "Kg",
                    IsRawMaterial = true
                },
                new Product
                {
                    Id = finishedTeaId,
                    TenantId = tenant.CurrentTenantId,
                    ProductCode = "SX-002",
                    Name = "Trà tắc",
                    BaseUnit = "Ly",
                    ProductType = "MANUFACTURED"
                });
            db.BranchStocks.Add(new BranchStock
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.CurrentTenantId,
                BranchId = branchId,
                ProductId = rawSugarId,
                QuantityOnHand = 1m
            });
            await db.SaveChangesAsync();

            var service = new ProductionService(db, tenant);

            var ex = await Assert.ThrowsAsync<BusinessException>(() =>
                service.CreateAsync(new CreateProductionOrderRequest
                {
                    BranchId = branchId,
                    ProductId = finishedTeaId,
                    Quantity = 20m,
                    Components = new List<CreateProductionComponentItem>
                    {
                        new() { ProductId = rawSugarId, PerUnitQty = 0.2m } // needs 4 Kg, only 1 Kg on hand
                    }
                }));

            Assert.Equal("INSUFFICIENT_COMPONENT_STOCK", ex.ErrorCode);
        }
    }
}
