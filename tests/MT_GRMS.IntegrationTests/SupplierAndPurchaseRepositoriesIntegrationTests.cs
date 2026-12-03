using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.GoodsReceipts.Dtos;
using MT_GRMS.Application.Suppliers.Dtos;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using Xunit;

namespace MT_GRMS.IntegrationTests;

public class SupplierAndPurchaseRepositoriesIntegrationTests
{
    private const string TenantId = "tenant-sup-repo-01";

    private class TestTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = TenantId;
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public Guid? CurrentBranchId { get; set; } = null;
        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }
        public string CurrentRole { get; set; } = "ADMIN";
        public void SetRole(string? role) => CurrentRole = role ?? string.Empty;
    }

    private (AppDbContext Context, TestTenantContext Tenant) CreateDbContext()
    {
        var tenant = new TestTenantContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"SupRepoDb_{Guid.NewGuid()}")
            .Options;

        return (new AppDbContext(options, tenant), tenant);
    }

    [Fact]
    public async Task SupplierRepository_AllMethods_ShouldWork()
    {
        var (context, tenant) = CreateDbContext();
        using (context)
        {
            var repo = new SupplierRepository(context, tenant);

            var supplier1 = new Supplier
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                Code = "NCC01",
                Name = "Công ty CP Thực phẩm ABC",
                ContactPerson = "Nguyen Van A",
                Phone = "0912345678",
                SupplierType = SupplierType.Goods,
                Status = SupplierStatus.Active,
                CreatedAt = DateTime.UtcNow
            };
            var supplier2 = new Supplier
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                Code = "NCC02",
                Name = "Đại lý phân phối XYZ",
                ContactPerson = "Tran Van B",
                Phone = "0987654321",
                SupplierType = SupplierType.Service,
                Status = SupplierStatus.Inactive,
                CreatedAt = DateTime.UtcNow
            };
            await repo.AddAsync(supplier1);
            await repo.AddAsync(supplier2);
            await context.SaveChangesAsync();

            // 1. ExistsByCodeAsync
            Assert.True(await repo.ExistsByCodeAsync("NCC01"));
            Assert.False(await repo.ExistsByCodeAsync("NCC99"));

            // 2. CountTodayAsync
            Assert.Equal(2, await repo.CountTodayAsync());

            // 3. GetByIdWithDetailsAsync
            var found = await repo.GetByIdWithDetailsAsync(supplier1.Id);
            Assert.NotNull(found);
            Assert.Equal("NCC01", found!.Code);

            // 4. GetPagedListAsync
            var (items, total) = await repo.GetPagedListAsync("ABC", null, null, null, 1, 10);
            Assert.Equal(1, total);
            Assert.Single(items);

            // 5. GetSearchSuggestionsAsync
            var emptySuggestions = await repo.GetSearchSuggestionsAsync("");
            Assert.Empty(emptySuggestions.Suppliers);

            var supSuggestions = await repo.GetSearchSuggestionsAsync("ABC");
            Assert.NotEmpty(supSuggestions.Suppliers);

            var phoneSuggestions = await repo.GetSearchSuggestionsAsync("0912");
            Assert.NotEmpty(phoneSuggestions.Phones);

            var contactSuggestions = await repo.GetSearchSuggestionsAsync("Nguyen");
            Assert.NotEmpty(contactSuggestions.ContactPersons);

            // 6. Ledger methods
            var ledger = new SupplierDebtHistory
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                SupplierId = supplier1.Id,
                DocNo = "DOC-001",
                DocType = APDocType.PurchaseInvoice,
                IdempotencyKey = "key-001",
                Amount = 100000,
                Direction = 1,
                BalanceAfter = 100000,
                TransactionDate = DateTime.UtcNow
            };
            await repo.AddLedgerAsync(ledger);
            await context.SaveChangesAsync();

            Assert.True(await repo.HasLedgerTransactionsAsync(supplier1.Id, APDocType.PurchaseInvoice));
            Assert.False(await repo.HasLedgerTransactionsAsync(supplier1.Id, APDocType.PaymentVoucher));
            Assert.NotNull(await repo.GetLedgerByIdempotencyKeyAsync("key-001"));
            Assert.Null(await repo.GetLedgerByIdempotencyKeyAsync("key-unknown"));

            var (ledgers, ledgerCount) = await repo.GetPagedLedgerAsync(supplier1.Id, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1), 1, 10, default, APDocType.PurchaseInvoice);
            Assert.Equal(1, ledgerCount);
            Assert.Single(ledgers);

            var docCount = await repo.CountLedgersByDocNoPrefixAsync("DOC");
            Assert.Equal(1, docCount);

            // 7. Products
            var cat = new Category
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                CategoryCode = "CAT-SUP",
                Name = "Gia vị",
                CreatedAt = DateTime.UtcNow
            };
            var prod = new Product
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                ProductCode = "SP-SUP-01",
                Name = "Nước mắm",
                CategoryId = cat.Id,
                BaseUnit = "Chai",
                Status = ProductStatus.Active,
                SellingPrice = 30000,
                CostPrice = 20000,
                CreatedAt = DateTime.UtcNow
            };
            await context.Categories.AddAsync(cat);
            await context.Products.AddAsync(prod);
            await context.SaveChangesAsync();

            // 8. Branch
            var branch = new Branch
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchCode = "BR-SUP",
                Name = "Chi nhánh Quận 1",
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            };
            await context.Branches.AddAsync(branch);
            await context.SaveChangesAsync();

            // 9. BranchProduct & BranchStock
            var bp = new BranchProduct
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchId = branch.Id,
                ProductId = prod.Id,
                Status = "Active",
                CreatedAt = DateTime.UtcNow
            };
            await context.BranchProducts.AddAsync(bp);
            await context.SaveChangesAsync();
            Assert.True(await context.BranchProducts.AnyAsync(x => x.BranchId == branch.Id && x.ProductId == prod.Id));

            var bs = new BranchStock
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchId = branch.Id,
                ProductId = prod.Id,
                QuantityOnHand = 50,
                CreatedAt = DateTime.UtcNow
            };
            await context.BranchStocks.AddAsync(bs);
            await context.SaveChangesAsync();
            Assert.True(await context.BranchStocks.AnyAsync(x => x.BranchId == branch.Id && x.ProductId == prod.Id));
        }
    }

    [Fact]
    public async Task SupplierRepository_QueryFilters_ShouldFilterCorrectly()
    {
        var (context, tenant) = CreateDbContext();
        using (context)
        {
            var repo = new SupplierRepository(context, tenant);

            var cat = new Category
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                CategoryCode = "CAT-FD",
                Name = "Thực phẩm",
                CreatedAt = DateTime.UtcNow
            };
            var prod = new Product
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                ProductCode = "SKU-PROD-01",
                Barcode = "BAR-01",
                Name = "Sản phẩm test",
                Category = cat,
                CategoryId = cat.Id,
                CreatedAt = DateTime.UtcNow
            };
            var sup = new Supplier
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                Code = "NCC-FLT",
                Name = "Công ty CP Lọc Test",
                ContactPerson = "Le Van C",
                Phone = "0933445566",
                SupplierType = SupplierType.Goods,
                Status = SupplierStatus.Active,
                CreatedAt = DateTime.UtcNow
            };
            await context.Categories.AddAsync(cat);
            await context.Products.AddAsync(prod);
            await context.Suppliers.AddAsync(sup);
            await context.SaveChangesAsync();

            // 1. Supplier Query Filters
            var (s1, c1) = await repo.GetPagedListAsync(null, null, null, null, 1, 10, supplierIds: new() { sup.Id });
            Assert.Equal(1, c1);

            var (s3, c3) = await repo.GetPagedListAsync(null, null, null, null, 1, 10, codes: new() { "NCC-FLT" });
            Assert.Equal(1, c3);

            var (s4, c4) = await repo.GetPagedListAsync(null, null, null, null, 1, 10, names: new() { "Lọc Test" });
            Assert.Equal(1, c4);

            var (s5, c5) = await repo.GetPagedListAsync(null, null, null, null, 1, 10, contactPersons: new() { "Le Van C" });
            Assert.Equal(1, c5);

            var (s6, c6) = await repo.GetPagedListAsync(null, null, null, null, 1, 10, phones: new() { "0933445566" });
            Assert.Equal(1, c6);

            var (s7, c7) = await repo.GetPagedListAsync(null, null, null, null, 1, 10, code: "FLT");
            Assert.Equal(1, c7);

            var (s8, c8) = await repo.GetPagedListAsync(null, null, null, null, 1, 10, name: "Lọc");
            Assert.Equal(1, c8);

            var (s9, c9) = await repo.GetPagedListAsync(null, null, null, null, 1, 10, contactPerson: "Le");
            Assert.Equal(1, c9);

            var (s10, c10) = await repo.GetPagedListAsync(null, null, null, null, 1, 10, phone: "0933");
            Assert.Equal(1, c10);

            var (s11, c11) = await repo.GetPagedListAsync(null, SupplierType.Goods, null, null, 1, 10);
            Assert.Equal(1, c11);

            var (s12, c12) = await repo.GetPagedListAsync(null, null, SupplierStatus.Active, null, 1, 10);
            Assert.Equal(1, c12);
        }
    }

    [Fact]
    public async Task GoodsReceiptRepository_AllMethods_ShouldWork()
    {
        var (context, tenant) = CreateDbContext();
        using (context)
        {
            var repo = new GoodsReceiptRepository(context);

            var supplier = new Supplier
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                Code = "NCC-GRN",
                Name = "NCC GRN",
                CreatedAt = DateTime.UtcNow
            };
            var branch = new Branch
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchCode = "BR-GRN",
                Name = "Chi nhánh GRN",
                CreatedAt = DateTime.UtcNow
            };
            var cat = new Category
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                CategoryCode = "CAT-GRN",
                Name = "Thực phẩm",
                CreatedAt = DateTime.UtcNow
            };
            var product = new Product
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                ProductCode = "SP-GRN",
                Name = "Dầu ăn",
                CategoryId = cat.Id,
                BaseUnit = "Chai",
                CreatedAt = DateTime.UtcNow
            };
            var grn = new GoodsReceipt
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                Code = "GRN001",
                BranchId = branch.Id,
                SupplierId = supplier.Id,
                Status = "COMPLETED",
                Supplier = supplier,
                Branch = branch,
                ReceivedAtUtc = DateTime.UtcNow,
                Lines = new List<GoodsReceiptDetail>
                {
                    new()
                    {
                        Id = Guid.NewGuid(),
                        TenantId = TenantId,
                        ProductId = product.Id,
                        Product = product,
                        UnitName = "Chai",
                        ConversionRate = 1m,
                        DeliveredQty = 9,
                        AcceptedQty = 8,
                        UnitPrice = 25000,
                        CreatedAt = DateTime.UtcNow
                    }
                },
                CreatedAt = DateTime.UtcNow
            };
            await context.Suppliers.AddAsync(supplier);
            await context.Branches.AddAsync(branch);
            await context.Categories.AddAsync(cat);
            await context.Products.AddAsync(product);
            await repo.AddAsync(grn);
            await context.SaveChangesAsync();

            // 1. GetByIdAsync
            var found = await repo.GetByIdAsync(TenantId, grn.Id);
            Assert.NotNull(found);
            Assert.Equal("GRN001", found!.Code);

            // 2. GenerateCodeAsync
            var code = await repo.GenerateCodeAsync(TenantId);
            Assert.NotNull(code);

            // 3. GetPagedAsync with various filters
            var paged = await repo.GetPagedAsync(TenantId, new GoodsReceiptFilterQuery
            {
                Keyword = "GRN001",
                PageIndex = 1,
                PageSize = 10
            });
            Assert.Equal(1, paged.TotalItems);
            Assert.NotEmpty(paged.Items[0].Lines);

            var pagedBranch = await repo.GetPagedAsync(TenantId, new GoodsReceiptFilterQuery { BranchId = branch.Id });
            Assert.Equal(1, pagedBranch.TotalItems);

            var pagedSupplier = await repo.GetPagedAsync(TenantId, new GoodsReceiptFilterQuery { SupplierId = supplier.Id });
            Assert.Equal(1, pagedSupplier.TotalItems);

            var pagedStatus = await repo.GetPagedAsync(TenantId, new GoodsReceiptFilterQuery { Status = "COMPLETED" });
            Assert.Equal(1, pagedStatus.TotalItems);

            var pagedDates = await repo.GetPagedAsync(TenantId, new GoodsReceiptFilterQuery
            {
                FromDate = DateTime.UtcNow.AddDays(-1),
                ToDate = DateTime.UtcNow.AddDays(1)
            });
            Assert.Equal(1, pagedDates.TotalItems);

            // 4. Branch stock & batch
            var bStock = new BranchStock
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchId = branch.Id,
                ProductId = product.Id,
                BatchCode = "LOT-GRN-1",
                QuantityOnHand = 100,
                CreatedAt = DateTime.UtcNow
            };
            await repo.AddBranchStockAsync(bStock);

            await context.SaveChangesAsync();

            var foundStock = await repo.GetBranchStockAsync(TenantId, branch.Id, product.Id, "LOT-GRN-1");
            Assert.NotNull(foundStock);

            var productNoBatch = new Product
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                ProductCode = "SP-NOBATCH",
                Name = "Gạo ST25",
                CategoryId = cat.Id,
                BaseUnit = "Kg",
                CreatedAt = DateTime.UtcNow
            };
            await context.Products.AddAsync(productNoBatch);

            var nonBatchStock = new BranchStock
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchId = branch.Id,
                ProductId = productNoBatch.Id,
                BatchCode = null,
                QuantityOnHand = 50,
                CreatedAt = DateTime.UtcNow
            };
            await repo.AddBranchStockAsync(nonBatchStock);
            await context.SaveChangesAsync();

            var foundNonBatch = await repo.GetBranchStockAsync(TenantId, branch.Id, productNoBatch.Id, null);
            Assert.NotNull(foundNonBatch);
            Assert.Equal(50, foundNonBatch.QuantityOnHand);

            var totalStock = await repo.GetTotalProductStockAsync(TenantId, product.Id);
            Assert.Equal(100, totalStock);

            // 5. Product by Id & by multiple IDs
            var prodMap = await repo.GetProductsByIdsAsync(new[] { product.Id });
            Assert.Single(prodMap);

            var emptyProdMap = await repo.GetProductsByIdsAsync(Array.Empty<Guid>());
            Assert.Empty(emptyProdMap);

            var fetchedProd = await repo.GetProductByIdAsync(TenantId, product.Id);
            Assert.NotNull(fetchedProd);

            // 6. Supplier & Ledger
            var fetchedSup = await repo.GetSupplierByIdAsync(TenantId, supplier.Id);
            Assert.NotNull(fetchedSup);

            var supLedger = new SupplierDebtHistory
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                SupplierId = supplier.Id,
                DocNo = "DOC-GRN-01",
                DocType = APDocType.PurchaseInvoice,
                Amount = 500000,
                CreatedAt = DateTime.UtcNow
            };
            await repo.AddSupplierLedgerAsync(supLedger);
            await context.SaveChangesAsync();

            // 7. UserExists & UpdateAsync
            Assert.False(await repo.UserExistsAsync(""));
            Assert.False(await repo.UserExistsAsync("unknown-user"));

            grn.Status = "Completed";
            await repo.UpdateAsync(grn);
        }
    }
}
