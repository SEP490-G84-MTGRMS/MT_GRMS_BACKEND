using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.GoodsReceipts.Dtos;
using MT_GRMS.Application.Suppliers.Dtos;
using MT_GRMS.Application.Suppliers;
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
    [Theory]
    [InlineData("DRAFT", false, true)]
    [InlineData("DRAFT", true, false)]
    [InlineData("COMPLETED", false, true)]
    [InlineData("CANCELLED", false, true)]
    [InlineData("COMPLETED", true, true)]
    public async Task Supplier_Delete_ProtectsReceiptHistory(string status, bool deleted, bool blocked)
    {
        var (db, tenant) = CreateDbContext();
        using (db)
        {
            var supplier = new Supplier { TenantId = TenantId, Code = "DELETE", Name = "Delete test", Phone = "0901234567" };
            db.Suppliers.Add(supplier);
            db.GoodsReceipts.Add(new GoodsReceipt { TenantId = TenantId, SupplierId = supplier.Id, Code = "GRN-DELETE", Status = status, IsDeleted = deleted });
            await db.SaveChangesAsync();
            var service = new SupplierService(new SupplierRepository(db, tenant), new UnitOfWork(db), tenant);
            if (blocked)
            {
                var error = await Assert.ThrowsAsync<MT_GRMS.Domain.Exceptions.BusinessException>(() => service.DeleteSupplierAsync(supplier.Id));
                Assert.Equal("SUPPLIER_HAS_HISTORY", error.ErrorCode);
                Assert.False(supplier.IsDeleted);
            }
            else
            {
                await service.DeleteSupplierAsync(supplier.Id);
                Assert.True(supplier.IsDeleted);
            }
        }
    }

    [Fact]
    public async Task Supplier_Delete_ProtectsSettledAndDeletedDebtHistory()
    {
        var (db, tenant) = CreateDbContext();
        using (db)
        {
            var supplier = new Supplier { TenantId = TenantId, Code = "DELETE-DEBT", Name = "Settled", Phone = "0901234567" };
            db.Suppliers.Add(supplier);
            db.SupplierDebtHistories.AddRange(
                new SupplierDebtHistory { TenantId = TenantId, SupplierId = supplier.Id, DocNo = "INV", Amount = 100, Direction = 1, IsDeleted = true },
                new SupplierDebtHistory { TenantId = TenantId, SupplierId = supplier.Id, DocNo = "PAY", Amount = 100, Direction = -1, IsDeleted = true });
            await db.SaveChangesAsync();
            var repo = new SupplierRepository(db, tenant);
            Assert.NotNull(await repo.GetDeletionBlockReasonAsync(supplier.Id));
        }
    }
    [Fact]
    public async Task Supplier_PhoneUniquenessAndDebt_AreScopedToBranch()
    {
        var (db, tenant) = CreateDbContext();
        using (db)
        {
            var a = new Branch { TenantId = TenantId, BranchCode = "PHONE-A", Name = "A" };
            var b = new Branch { TenantId = TenantId, BranchCode = "PHONE-B", Name = "B" };
            db.Branches.AddRange(a, b);
            await db.SaveChangesAsync();
            var repo = new SupplierRepository(db, tenant);
            var service = new SupplierService(repo, new UnitOfWork(db), tenant);
            var command = new CreateSupplierCommand { BranchId = a.Id, Code = "PHONE-1", Name = "Supplier", Phone = "+84 901 234 567", Email = "a@example.com", TaxCode = "0312345678" };
            var first = await service.CreateSupplierAsync(command);
            Assert.Equal("0901234567", first.Phone);
            Assert.False(await repo.ExistsByPhoneAsync("+84 901 234 567", a.Id, first.Id));
            var unchanged = await service.UpdateBasicSupplierAsync(first.Id, new UpdateBasicSupplierCommand {
                Name = first.Name, Phone = "0901234567", Status = SupplierStatus.Active, Email = "" });
            Assert.Null(unchanged.Email);
            Assert.Null((await service.GetByIdAsync(first.Id))!.Email);
            command.Code = "PHONE-2";
            command.TaxCode = null;
            var duplicate = await Assert.ThrowsAsync<MT_GRMS.Domain.Exceptions.BusinessException>(() => service.CreateSupplierAsync(command));
            Assert.Equal("DUPLICATE_SUPPLIER_PHONE", duplicate.ErrorCode);
            command.BranchId = b.Id;
            command.TaxCode = "0312345678";
            var second = await service.CreateSupplierAsync(command);
            Assert.NotEqual(first.Id, second.Id);
            db.SupplierDebtHistories.AddRange(
                new SupplierDebtHistory { TenantId = TenantId, SupplierId = first.Id, BranchId = a.Id, DocNo = "A", Amount = 1000, Direction = 1 },
                new SupplierDebtHistory { TenantId = TenantId, SupplierId = first.Id, BranchId = b.Id, DocNo = "WRONG-B", Amount = 9000, Direction = 1 },
                new SupplierDebtHistory { TenantId = TenantId, SupplierId = second.Id, BranchId = b.Id, DocNo = "B", Amount = 2000, Direction = 1 });
            await db.SaveChangesAsync();
            // Hồ sơ có lịch sử giao dịch vẫn sửa được, công nợ không thay đổi khi bỏ phân loại NCC.
            var updated = await service.UpdateSupplierAsync(first.Id, new UpdateSupplierCommand {
                Name = "Updated supplier", Phone = first.Phone, Email = "a@example.com" });
            Assert.Equal("Updated supplier", updated.Name);
            Assert.Equal(1000m, (await service.GetApSummaryAsync(first.Id)).CurrentDebt);
            Assert.Equal(2000m, (await service.GetApSummaryAsync(second.Id)).CurrentDebt);
            Assert.Single((await service.GetAPLedgerAsync(first.Id, null, null)).Items);
            var page = await service.GetSuppliersAsync(new SupplierQueryFilter { BranchId = a.Id });
            Assert.Equal(1000m, Assert.Single(page.Items).CurrentDebt);
        }
    }

    [Fact]
    public async Task Supplier_BranchScope_CreateFilterAndEmployeeIsolation()
    {
        var (db, tenant) = CreateDbContext();
        using (db)
        {
            var a = new Branch { TenantId = TenantId, BranchCode = "A", Name = "Branch A" };
            var b = new Branch { TenantId = TenantId, BranchCode = "B", Name = "Branch B" };
            var foreign = new Branch { TenantId = "foreign", BranchCode = "X", Name = "Foreign" };
            var inactive = new Branch { TenantId = TenantId, BranchCode = "OFF", Name = "Inactive", IsActive = false };
            db.Branches.AddRange(a, b, foreign, inactive);
            await db.SaveChangesAsync();
            var service = new SupplierService(new SupplierRepository(db, tenant), new UnitOfWork(db), tenant);
            var created = await service.CreateSupplierAsync(new CreateSupplierCommand {
                BranchId = a.Id, Name = "Supplier A", Phone = "0901234567", Email = "a@example.com" });
            db.Suppliers.Add(new Supplier { TenantId = TenantId, BranchId = b.Id, Code = "SUP-B", Name = "Supplier B", Phone = "0901234567" });
            await db.SaveChangesAsync();
            Assert.Equal(a.Id, created.BranchId);
            Assert.Equal("Branch A", created.BranchName);
            Assert.Equal(2, (await service.GetSuppliersAsync(new SupplierQueryFilter())).TotalItems);
            Assert.Single((await service.GetSuppliersAsync(new SupplierQueryFilter { BranchId = a.Id })).Items);
            await Assert.ThrowsAsync<MT_GRMS.Domain.Exceptions.BusinessException>(() => service.CreateSupplierAsync(new CreateSupplierCommand {
                BranchId = foreign.Id, Name = "Foreign", Phone = "0901234567", Email = "a@example.com" }));
            await Assert.ThrowsAsync<MT_GRMS.Domain.Exceptions.BusinessException>(() => service.CreateSupplierAsync(new CreateSupplierCommand {
                BranchId = inactive.Id, Name = "Inactive branch", Phone = "0901234567", Email = "a@example.com" }));
            await Assert.ThrowsAsync<MT_GRMS.Domain.Exceptions.BusinessException>(() => service.CreateSupplierAsync(new CreateSupplierCommand {
                Name = "Missing branch", Phone = "0901234567", Email = "a@example.com" }));
            tenant.CurrentBranchId = b.Id;
            tenant.SetRole("EMPLOYEE");
            Assert.Equal("SUP-B", Assert.Single((await service.GetSuppliersAsync(new SupplierQueryFilter())).Items).Code);
            Assert.Null(await service.GetByIdAsync(created.Id));
            await Assert.ThrowsAsync<MT_GRMS.Domain.Exceptions.BusinessException>(() => service.GetSuppliersAsync(new SupplierQueryFilter { BranchId = a.Id }));
        }
    }

    [Theory]
    [InlineData(nameof(Supplier.TenantId), 50, false)]
    [InlineData(nameof(Supplier.Code), 50, false)]
    [InlineData(nameof(Supplier.Name), 255, false)]
    [InlineData(nameof(Supplier.TradeName), 255, true)]
    [InlineData(nameof(Supplier.ContactPerson), 150, false)]
    [InlineData(nameof(Supplier.Phone), 30, false)]
    [InlineData(nameof(Supplier.Email), 150, true)]
    [InlineData(nameof(Supplier.Address), 500, true)]
    [InlineData(nameof(Supplier.TaxCode), 50, true)]
    [InlineData(nameof(Supplier.CompanyName), 255, true)]
    [InlineData(nameof(Supplier.InvoiceAddress), 500, true)]
    [InlineData(nameof(Supplier.BankName), 100, true)]
    [InlineData(nameof(Supplier.BankAccount), 50, true)]
    [InlineData(nameof(Supplier.AccountHolder), 150, true)]
    [InlineData(nameof(Supplier.Note), 1000, true)]
    public void Supplier_Annotations_PreserveExistingColumnConstraints(string field, int length, bool nullable)
    {
        // Build the PostgreSQL model without opening a connection. InMemory does
        // not apply relational conventions such as the Table attribute.
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only;Password=model_only")
            .Options;
        var db = new AppDbContext(options, new TestTenantContext());
        using (db)
        {
            var entity = db.Model.FindEntityType(typeof(Supplier))!;
            Assert.Equal("Suppliers", entity.GetTableName());
            Assert.Equal(nameof(Supplier.Id), Assert.Single(entity.FindPrimaryKey()!.Properties).Name);
            var property = entity.FindProperty(field)!;
            Assert.Equal(length, property.GetMaxLength());
            Assert.Equal(nullable, property.IsNullable);
        }
    }

    [Fact]
    public async Task Supplier_CreateThenList_MapsFieldsAndRejectsDuplicates()
    {
        var (db, tenant) = CreateDbContext();
        using (db)
        {
            var service = new SupplierService(new SupplierRepository(db, tenant), new UnitOfWork(db), tenant);
            var branch = new Branch { TenantId = TenantId, BranchCode = "BR-CREATE", Name = "Branch Create" };
            db.Branches.Add(branch);
            await db.SaveChangesAsync();
            var command = new CreateSupplierCommand
            {
                BranchId = branch.Id,
                Code = " NCC-NEW ", Name = " New Supplier ", TradeName = " Trade ",
                Phone = "0901234567", Email = "supplier@example.com", Address = " Address ",
                TaxCode = "0312345678", Notes = " Note ", Status = SupplierStatus.Inactive,
                BankAccountNumber = "123456789", BankAccountHolder = " Holder ", BankName = " Bank "
            };
            var created = await service.CreateSupplierAsync(command);
            var listed = await service.GetSuppliersAsync(new SupplierQueryFilter { Codes = ["NCC-NEW"], PageSize = 15 });
            var item = Assert.Single(listed.Items);
            Assert.Equal(created.Id, item.Id);
            Assert.Equal("NCC-NEW", item.Code);
            Assert.Equal("New Supplier", item.Name);
            Assert.Equal("Trade", item.TradeName);
            Assert.Equal("Address", item.Address);
            Assert.Equal("Note", item.Notes);
            Assert.Equal("Holder", item.BankAccountHolder);
            Assert.Equal(SupplierStatus.Inactive, item.Status);
            Assert.Equal(0m, item.CurrentDebt);
            Assert.Equal(0m, item.OverdueDebt);
            Assert.Equal(1, listed.TotalItems);
            Assert.Empty(await db.SupplierDebtHistories.ToListAsync());
            var duplicate = await Assert.ThrowsAsync<MT_GRMS.Domain.Exceptions.BusinessException>(() => service.CreateSupplierAsync(command));
            Assert.Equal("DUPLICATE_SUPPLIER_CODE", duplicate.ErrorCode);
            command.Code = "NCC-OTHER";
            var taxDuplicate = await Assert.ThrowsAsync<MT_GRMS.Domain.Exceptions.BusinessException>(() => service.CreateSupplierAsync(command));
            Assert.Equal("DUPLICATE_TAX_CODE", taxDuplicate.ErrorCode);
            var entityType = db.Model.FindEntityType(typeof(Supplier))!;
            foreach (var removed in new[] { "PaymentTermDays", "CreditLimit", "CurrentDebt", "OverdueDebt", "Rating", "LinkedCustomerId", "SupplierType" })
                Assert.Null(entityType.FindProperty(removed));
        }
    }

    [Fact]
    public async Task Supplier_List_UsesLedgerAndReceiptDueDates_WithTenantIsolation()
    {
        var (db, tenant) = CreateDbContext();
        using (db)
        {
            var branchId = Guid.NewGuid();
            var supplier = new Supplier { BranchId = branchId, TenantId = TenantId, Code = "NCC-LEDGER", Name = "Ledger", Phone = "0901234567" };
            var other = new Supplier { TenantId = "other-tenant", Code = "OTHER", Name = "Other", Phone = "0901234567" };
            db.Suppliers.AddRange(supplier, other);
            var receipt = new GoodsReceipt { BranchId = branchId, TenantId = TenantId, SupplierId = supplier.Id, Code = "GRN-LIST", Status = "COMPLETED", PaymentDueDate = DateTime.UtcNow.Date.AddDays(-5) };
            db.GoodsReceipts.Add(receipt);
            db.SupplierDebtHistories.AddRange(
                new SupplierDebtHistory { BranchId = branchId, TenantId = TenantId, SupplierId = supplier.Id, DocNo = receipt.Code, DocType = APDocType.PurchaseInvoice, Amount = 1000m, Direction = 1, TransactionDate = DateTime.UtcNow.AddDays(-10) },
                new SupplierDebtHistory { BranchId = branchId, TenantId = TenantId, SupplierId = supplier.Id, DocNo = "PAY", DocType = APDocType.PaymentVoucher, Amount = 300m, Direction = -1 },
                new SupplierDebtHistory { BranchId = branchId, TenantId = TenantId, SupplierId = supplier.Id, DocNo = "DELETED", Amount = 9000m, Direction = 1, IsDeleted = true });
            await db.SaveChangesAsync();
            var service = new SupplierService(new SupplierRepository(db, tenant), new UnitOfWork(db), tenant);
            var listed = await service.GetSuppliersAsync(new SupplierQueryFilter());
            var item = Assert.Single(listed.Items);
            Assert.Equal(700m, item.CurrentDebt);
            Assert.Equal(700m, item.OverdueDebt);
            var summary = await service.GetApSummaryAsync(supplier.Id);
            Assert.Equal(summary.CurrentDebt, item.CurrentDebt);
            Assert.Equal(summary.OverdueDebt, item.OverdueDebt);
            tenant.CurrentBranchId = supplier.BranchId;
            await db.SaveChangesAsync();
            tenant.SetRole("EMPLOYEE");
            var masked = Assert.Single((await service.GetSuppliersAsync(new SupplierQueryFilter())).Items);
            Assert.Equal(0m, masked.CurrentDebt);
            Assert.Equal(0m, masked.OverdueDebt);
            await Assert.ThrowsAsync<MT_GRMS.Domain.Exceptions.BusinessException>(() => service.CreateSupplierAsync(new CreateSupplierCommand()));
        }
    }

    [Theory]
    [InlineData(0, 15)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    public async Task Supplier_List_RejectsInvalidPagination(int page, int size)
    {
        var (db, tenant) = CreateDbContext();
        using (db)
        {
            var service = new SupplierService(new SupplierRepository(db, tenant), new UnitOfWork(db), tenant);
            var ex = await Assert.ThrowsAsync<MT_GRMS.Domain.Exceptions.BusinessException>(() => service.GetSuppliersAsync(new SupplierQueryFilter { PageIndex = page, PageSize = size }));
            Assert.Equal("VALIDATION_ERROR", ex.ErrorCode);
        }
    }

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
                BranchId = Guid.NewGuid(),
                Name = "Công ty CP Thực phẩm ABC",
                ContactPerson = "Nguyen Van A",
                Phone = "0912345678",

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
            var (items, total) = await repo.GetPagedListAsync("ABC", null, null, 1, 10);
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
                BranchId = supplier1.BranchId,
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

                Status = SupplierStatus.Active,
                CreatedAt = DateTime.UtcNow
            };
            await context.Categories.AddAsync(cat);
            await context.Products.AddAsync(prod);
            await context.Suppliers.AddAsync(sup);
            await context.SaveChangesAsync();

            // 1. Supplier Query Filters
            var (s1, c1) = await repo.GetPagedListAsync(null, null, null, 1, 10, supplierIds: new() { sup.Id });
            Assert.Equal(1, c1);

            var (s3, c3) = await repo.GetPagedListAsync(null, null, null, 1, 10, codes: new() { "NCC-FLT" });
            Assert.Equal(1, c3);

            var (s4, c4) = await repo.GetPagedListAsync(null, null, null, 1, 10, names: new() { "Lọc Test" });
            Assert.Equal(1, c4);

            var (s5, c5) = await repo.GetPagedListAsync(null, null, null, 1, 10, contactPersons: new() { "Le Van C" });
            Assert.Equal(1, c5);

            var (s6, c6) = await repo.GetPagedListAsync(null, null, null, 1, 10, phones: new() { "0933445566" });
            Assert.Equal(1, c6);

            var (s7, c7) = await repo.GetPagedListAsync(null, null, null, 1, 10, code: "FLT");
            Assert.Equal(1, c7);

            var (s8, c8) = await repo.GetPagedListAsync(null, null, null, 1, 10, name: "Lọc");
            Assert.Equal(1, c8);

            var (s9, c9) = await repo.GetPagedListAsync(null, null, null, 1, 10, contactPerson: "Le");
            Assert.Equal(1, c9);

            var (s10, c10) = await repo.GetPagedListAsync(null, null, null, 1, 10, phone: "0933");
            Assert.Equal(1, c10);

            var (s12, c12) = await repo.GetPagedListAsync(null, SupplierStatus.Active, null, 1, 10);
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
