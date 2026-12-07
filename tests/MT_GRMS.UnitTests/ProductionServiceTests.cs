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
using MT_GRMS.Infrastructure.Repositories;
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

            // Lot A expires sooner (FEFO first): 3 Kg; Lot B expires later: 5 Kg (cost taken from Product.CostPrice = 20,000)
            var lotA = new BranchStock
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.CurrentTenantId,
                BranchId = branchId,
                ProductId = rawFlourId,
                BatchCode = "LOT-FEFO-1",
                QuantityOnHand = 3m,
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
                ExpiryDate = DateTime.UtcNow.AddDays(30),
                CreatedAt = DateTime.UtcNow.AddDays(-1)
            };
            db.BranchStocks.AddRange(lotA, lotB);
            await db.SaveChangesAsync();

            var service = new ProductionService(new ProductionRepository(db), new UnitOfWork(db), tenant);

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
            // Total cost = 5 Kg * 20,000 (Product.CostPrice) = 100,000
            Assert.Equal(100000m, result.TotalCost);

            Assert.Equal(0m, lotA.QuantityOnHand);
            Assert.Equal(3m, lotB.QuantityOnHand);

            var cakeStock = await db.BranchStocks.SingleAsync(bs => bs.ProductId == finishedCakeId && bs.BranchId == branchId);
            Assert.Equal(10m, cakeStock.QuantityOnHand);
            Assert.Equal(10000m, cake.CostPrice);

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

            var service = new ProductionService(new ProductionRepository(db), new UnitOfWork(db), tenant);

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

    [Fact]
    public async Task UpdateAsync_UpdatesOnlyCreatedAtAndNote_AndPreservesStockAndQuantity()
    {
        var (db, tenant) = CreateDb();
        await using (db)
        {
            var branchId = Guid.NewGuid();
            var rawId = Guid.NewGuid();
            var parentId = Guid.NewGuid();

            db.Branches.Add(new Branch
            {
                Id = branchId,
                TenantId = tenant.CurrentTenantId,
                BranchCode = "BR-03",
                Name = "Chi nhánh 3",
                IsActive = true
            });
            db.Products.AddRange(
                new Product
                {
                    Id = rawId,
                    TenantId = tenant.CurrentTenantId,
                    ProductCode = "NL-003",
                    Name = "Sữa đặc",
                    BaseUnit = "Lon",
                    CostPrice = 15000m,
                    IsRawMaterial = true
                },
                new Product
                {
                    Id = parentId,
                    TenantId = tenant.CurrentTenantId,
                    ProductCode = "SX-003",
                    Name = "Cà phê sữa",
                    BaseUnit = "Ly",
                    ProductType = "MANUFACTURED"
                });
            db.BranchStocks.Add(new BranchStock
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.CurrentTenantId,
                BranchId = branchId,
                ProductId = rawId,
                QuantityOnHand = 10m
            });
            await db.SaveChangesAsync();

            var service = new ProductionService(new ProductionRepository(db), new UnitOfWork(db), tenant);
            var created = await service.CreateAsync(new CreateProductionOrderRequest
            {
                BranchId = branchId,
                ProductId = parentId,
                Quantity = 4m,
                Note = "Ghi chú ban đầu",
                Components = new List<CreateProductionComponentItem>
                {
                    new() { ProductId = rawId, PerUnitQty = 1m }
                }
            });

            var updatedDate = new DateTime(2026, 12, 1, 8, 30, 0, DateTimeKind.Utc);
            var updated = await service.UpdateAsync(created.Id, new UpdateProductionOrderRequest
            {
                CreatedAt = updatedDate,
                Note = "Ghi chú đã sửa"
            });

            Assert.Equal(updatedDate, updated.CreatedAt);
            Assert.Equal("Ghi chú đã sửa", updated.Note);
            Assert.Equal(4m, updated.Quantity);

            var rawStock = await db.BranchStocks.SingleAsync(bs => bs.ProductId == rawId);
            var parentStock = await db.BranchStocks.SingleAsync(bs => bs.ProductId == parentId);
            Assert.Equal(6m, rawStock.QuantityOnHand);
            Assert.Equal(4m, parentStock.QuantityOnHand);
        }
    }

    [Fact]
    public async Task SoftDeleteAsync_MarksIsDeletedTrue_RestoresComponentStock_AndResetsParentStock()
    {
        var (db, tenant) = CreateDb();
        await using (db)
        {
            var branchId = Guid.NewGuid();
            var rawId = Guid.NewGuid();
            var parentId = Guid.NewGuid();

            db.Branches.Add(new Branch
            {
                Id = branchId,
                TenantId = tenant.CurrentTenantId,
                BranchCode = "BR-04",
                Name = "Chi nhánh 4",
                IsActive = true
            });
            db.Products.AddRange(
                new Product
                {
                    Id = rawId,
                    TenantId = tenant.CurrentTenantId,
                    ProductCode = "NL-004",
                    Name = "Trà khô",
                    BaseUnit = "Kg",
                    CostPrice = 50000m,
                    IsRawMaterial = true
                },
                new Product
                {
                    Id = parentId,
                    TenantId = tenant.CurrentTenantId,
                    ProductCode = "SX-004",
                    Name = "Trà đào",
                    BaseUnit = "Ly",
                    ProductType = "MANUFACTURED"
                });
            db.BranchStocks.Add(new BranchStock
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.CurrentTenantId,
                BranchId = branchId,
                ProductId = rawId,
                QuantityOnHand = 5m
            });
            await db.SaveChangesAsync();

            var service = new ProductionService(new ProductionRepository(db), new UnitOfWork(db), tenant);
            var created = await service.CreateAsync(new CreateProductionOrderRequest
            {
                BranchId = branchId,
                ProductId = parentId,
                Quantity = 5m,
                Components = new List<CreateProductionComponentItem>
                {
                    new() { ProductId = rawId, PerUnitQty = 0.2m }
                }
            });

            await service.SoftDeleteAsync(created.Id);

            var paged = await service.GetPagedAsync(new ProductionOrderFilter { BranchId = branchId });
            Assert.Equal(0, paged.TotalItems);

            var persisted = await db.ProductionOrders
                .IgnoreQueryFilters()
                .Include(po => po.Components)
                .SingleAsync(po => po.Id == created.Id);
            Assert.True(persisted.IsDeleted);
            Assert.Equal("Cancelled", persisted.Status);
            Assert.All(persisted.Components, c => Assert.True(c.IsDeleted));

            // Tồn kho nguyên liệu được hoàn trả về 5 Kg, tồn thành phẩm được trừ về 0 Ly
            var rawStock = await db.BranchStocks.SingleAsync(bs => bs.ProductId == rawId);
            var parentStock = await db.BranchStocks.SingleAsync(bs => bs.ProductId == parentId);
            Assert.Equal(5m, rawStock.QuantityOnHand);
            Assert.Equal(0m, parentStock.QuantityOnHand);

            // Tạo lại phiếu sản xuất lần 2 trong cùng ngày sau khi đã xóa mềm phiếu 1 -> mã phải tăng lên -002 (không trùng -001)
            var secondOrder = await service.CreateAsync(new CreateProductionOrderRequest
            {
                BranchId = branchId,
                ProductId = parentId,
                Quantity = 5m,
                Components = new List<CreateProductionComponentItem>
                {
                    new() { ProductId = rawId, PerUnitQty = 0.2m }
                }
            });
            Assert.NotEqual(created.Code, secondOrder.Code);
            Assert.EndsWith("-002", secondOrder.Code);
        }
    }

    [Fact]
    public async Task SoftDeleteAsync_WhenParentStockAlreadySold_ThrowsBusinessException()
    {
        var (db, tenant) = CreateDb();
        await using (db)
        {
            var branchId = Guid.NewGuid();
            var rawId = Guid.NewGuid();
            var parentId = Guid.NewGuid();

            db.Branches.Add(new Branch
            {
                Id = branchId,
                TenantId = tenant.CurrentTenantId,
                BranchCode = "BR-05",
                Name = "Chi nhánh 5",
                IsActive = true
            });
            db.Products.AddRange(
                new Product
                {
                    Id = rawId,
                    TenantId = tenant.CurrentTenantId,
                    ProductCode = "NL-005",
                    Name = "Bột cacao",
                    BaseUnit = "Kg",
                    CostPrice = 100000m,
                    IsRawMaterial = true
                },
                new Product
                {
                    Id = parentId,
                    TenantId = tenant.CurrentTenantId,
                    ProductCode = "SX-005",
                    Name = "Cacao đá",
                    BaseUnit = "Ly",
                    ProductType = "MANUFACTURED"
                });
            db.BranchStocks.Add(new BranchStock
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.CurrentTenantId,
                BranchId = branchId,
                ProductId = rawId,
                QuantityOnHand = 10m
            });
            await db.SaveChangesAsync();

            var service = new ProductionService(new ProductionRepository(db), new UnitOfWork(db), tenant);
            var created = await service.CreateAsync(new CreateProductionOrderRequest
            {
                BranchId = branchId,
                ProductId = parentId,
                Quantity = 5m,
                Components = new List<CreateProductionComponentItem>
                {
                    new() { ProductId = rawId, PerUnitQty = 0.5m }
                }
            });

            // Giả lập đã bán 3 ly -> chỉ còn 2 ly < 5 ly đã sản xuất
            var parentStock = await db.BranchStocks.SingleAsync(bs => bs.ProductId == parentId);
            parentStock.QuantityOnHand = 2m;
            await db.SaveChangesAsync();

            var ex = await Assert.ThrowsAsync<BusinessException>(() => service.SoftDeleteAsync(created.Id));
            Assert.Equal("INSUFFICIENT_PARENT_STOCK_TO_DELETE", ex.ErrorCode);
        }
    }
}
