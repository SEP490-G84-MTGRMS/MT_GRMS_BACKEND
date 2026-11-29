using System.Linq.Expressions;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Suppliers;
using MT_GRMS.Application.Suppliers.Dtos;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using Xunit;

namespace MT_GRMS.UnitTests;

public class SupplierManagementTests
{
    private class FakeTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-test-01";
        public Guid CurrentUserId { get; set; } = Guid.Parse("11111111-1111-1111-1111-111111111111");
        public Guid? CurrentBranchId { get; set; } = null;
        public string CurrentRole { get; set; } = "STORE_OWNER";
        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }
        public void SetRole(string? role) => CurrentRole = role?.Trim() ?? string.Empty;
    }

    private class FakeUnitOfWork : IUnitOfWork
    {
        public int SaveChangesCallCount { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveChangesCallCount++;
            return Task.FromResult(1);
        }
    }

    private class FakeSupplierRepository : ISupplierRepository
    {
        public List<Supplier> Suppliers { get; } = new();
        public List<SupplierAPLedger> Ledgers { get; } = new();
        public List<SupplierBlackoutDate> BlackoutDates { get; } = new();
        public List<SupplierReturnPolicy> ReturnPolicies { get; } = new();

        public Task<SupplierReturnPolicy?> GetActiveReturnPolicyAsync(Guid supplierId, CancellationToken cancellationToken = default)
            => Task.FromResult(ReturnPolicies.FirstOrDefault(p => p.SupplierId == supplierId && p.IsActive));
        public Task AddReturnPolicyAsync(SupplierReturnPolicy policy, CancellationToken cancellationToken = default)
        {
            ReturnPolicies.Add(policy);
            return Task.CompletedTask;
        }

        public Task AddAsync(Supplier entity, CancellationToken cancellationToken = default)
        {
            Suppliers.Add(entity);
            return Task.CompletedTask;
        }

        public void Delete(Supplier entity)
        {
            entity.IsDeleted = true;
        }

        public void Update(Supplier entity)
        {
            // in-memory tracking
        }

        public Task<Supplier?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Suppliers.FirstOrDefault(s => s.Id == id && !s.IsDeleted));
        }

        public Task<IReadOnlyList<Supplier>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            IReadOnlyList<Supplier> list = Suppliers.Where(s => !s.IsDeleted).ToList();
            return Task.FromResult(list);
        }

        public Task<IReadOnlyList<Supplier>> FindAsync(Expression<Func<Supplier, bool>> predicate, CancellationToken cancellationToken = default)
        {
            var compiled = predicate.Compile();
            IReadOnlyList<Supplier> list = Suppliers.Where(compiled).ToList();
            return Task.FromResult(list);
        }

        public Task<Supplier?> GetByIdWithDetailsAsync(Guid id, CancellationToken cancellationToken = default)
        {
            var supplier = Suppliers.FirstOrDefault(s => s.Id == id && !s.IsDeleted);
            if (supplier != null)
            {
                supplier.BlackoutDates = BlackoutDates.Where(b => b.SupplierId == id).ToList();
            }
            return Task.FromResult(supplier);
        }

        public Task<bool> ExistsByCodeAsync(string code, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Suppliers.Any(s => s.Code.Equals(code, StringComparison.OrdinalIgnoreCase) && !s.IsDeleted));
        }

        public Task<int> CountTodayAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Suppliers.Count);
        }

        public Task<(IReadOnlyList<Supplier> Items, int TotalCount)> GetPagedListAsync(
            string? searchTerm,
            SupplierType? supplierType,
            SupplierStatus? status,
            Guid? categoryId,
            int pageIndex,
            int pageSize,
            string? code = null,
            string? name = null,
            string? contactPerson = null,
            string? phone = null,
            List<Guid>? supplierIds = null,
            List<Guid>? productIds = null,
            List<string>? contactPersons = null,
            List<string>? phones = null,
            List<string>? codes = null,
            List<string>? names = null,
            string? category = null,
            CancellationToken cancellationToken = default)
        {
            var query = Suppliers.Where(s => !s.IsDeleted).AsEnumerable();

            if (supplierIds != null && supplierIds.Any()) query = query.Where(s => supplierIds.Contains(s.Id));
            if (contactPersons != null && contactPersons.Any()) query = query.Where(s => contactPersons.Any(c => s.ContactPerson.Equals(c, StringComparison.OrdinalIgnoreCase)));
            if (phones != null && phones.Any()) query = query.Where(s => phones.Contains(s.Phone));

            if (!string.IsNullOrWhiteSpace(code)) query = query.Where(s => s.Code.ToLower().Contains(code.ToLower()));
            if (!string.IsNullOrWhiteSpace(name)) query = query.Where(s => s.Name.ToLower().Contains(name.ToLower()));
            if (!string.IsNullOrWhiteSpace(contactPerson)) query = query.Where(s => s.ContactPerson.ToLower().Contains(contactPerson.ToLower()));
            if (!string.IsNullOrWhiteSpace(phone)) query = query.Where(s => s.Phone.Contains(phone));

            if (!string.IsNullOrWhiteSpace(searchTerm))
            {
                var term = searchTerm.ToLower();
                query = query.Where(s => s.Name.ToLower().Contains(term) || s.Code.ToLower().Contains(term) || s.Phone.Contains(term));
            }
            if (supplierType.HasValue) query = query.Where(s => s.SupplierType == supplierType.Value);
            if (status.HasValue) query = query.Where(s => s.Status == status.Value);
            var list = query.ToList();
            var paged = list.Skip((pageIndex - 1) * pageSize).Take(pageSize).ToList();
            return Task.FromResult(((IReadOnlyList<Supplier>)paged, list.Count));
        }

        public Task<SupplierSearchSuggestionsDto> GetSearchSuggestionsAsync(string query, int limit = 10, CancellationToken cancellationToken = default)
        {
            var term = query.ToLower();
            var matched = Suppliers.Where(s => !s.IsDeleted && (s.Name.ToLower().Contains(term) || s.Code.ToLower().Contains(term)))
                .Take(limit)
                .Select(s => new SupplierSuggestionItemDto { Id = s.Id, Code = s.Code, Name = s.Name })
                .ToList();

            return Task.FromResult(new SupplierSearchSuggestionsDto
            {
                Suppliers = matched
            });
        }

        public Task<bool> HasLedgerTransactionsAsync(Guid supplierId, APDocType docType, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Ledgers.Any(l => l.SupplierId == supplierId && l.DocType == docType));
        }

        public Task<SupplierAPLedger?> GetLedgerByIdempotencyKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Ledgers.FirstOrDefault(l => l.IdempotencyKey == idempotencyKey));
        }

        public Task AddLedgerAsync(SupplierAPLedger ledger, CancellationToken cancellationToken = default)
        {
            Ledgers.Add(ledger);
            return Task.CompletedTask;
        }

        public Task<(IReadOnlyList<SupplierAPLedger> Items, int TotalCount)> GetPagedLedgerAsync(
            Guid supplierId,
            DateTime? fromDate,
            DateTime? toDate,
            int pageIndex,
            int pageSize,
            CancellationToken cancellationToken = default,
            APDocType? docType = null)
        {
            var query = Ledgers.Where(l => l.SupplierId == supplierId).AsEnumerable();
            if (fromDate.HasValue) query = query.Where(l => l.TransactionDate >= fromDate.Value);
            if (toDate.HasValue) query = query.Where(l => l.TransactionDate <= toDate.Value);
            if (docType.HasValue) query = query.Where(l => l.DocType == docType.Value);

            var list = query.OrderByDescending(l => l.TransactionDate).ToList();
            var paged = list.Skip((pageIndex - 1) * pageSize).Take(pageSize).ToList();
            return Task.FromResult(((IReadOnlyList<SupplierAPLedger>)paged, list.Count));
        }

        public Task<int> CountLedgersByDocNoPrefixAsync(string docNoPrefix, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Ledgers.Count(l => l.DocNo.StartsWith(docNoPrefix, StringComparison.Ordinal)));
        }

        public Dictionary<string, DateTime?> ConfirmedGrnDueDates { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<IReadOnlyList<SupplierAPLedger>> GetAllLedgersForSupplierAsync(Guid supplierId, CancellationToken cancellationToken = default)
        {
            IReadOnlyList<SupplierAPLedger> list = Ledgers
                .Where(l => l.SupplierId == supplierId)
                .OrderBy(l => l.TransactionDate)
                .ThenBy(l => l.CreatedAt)
                .ToList();
            return Task.FromResult(list);
        }

        public Task<IReadOnlyDictionary<string, DateTime?>> GetConfirmedGrnDueDatesByCodesAsync(
            Guid supplierId,
            IEnumerable<string> grnCodes,
            CancellationToken cancellationToken = default)
        {
            var codeSet = new HashSet<string>(grnCodes, StringComparer.OrdinalIgnoreCase);
            IReadOnlyDictionary<string, DateTime?> result = ConfirmedGrnDueDates
                .Where(kv => codeSet.Contains(kv.Key))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            return Task.FromResult(result);
        }

        public Task<IReadOnlyList<SupplierBlackoutDate>> GetBlackoutDatesAsync(Guid supplierId, CancellationToken cancellationToken = default)
        {
            IReadOnlyList<SupplierBlackoutDate> list = BlackoutDates.Where(b => b.SupplierId == supplierId).ToList();
            return Task.FromResult(list);
        }

        public Task ReplaceBlackoutDatesAsync(Guid supplierId, IEnumerable<SupplierBlackoutDate> blackoutDates, CancellationToken cancellationToken = default)
        {
            BlackoutDates.RemoveAll(b => b.SupplierId == supplierId);
            BlackoutDates.AddRange(blackoutDates);
            return Task.CompletedTask;
        }

        public List<SupplierProduct> SupplierProducts { get; } = new();
        public List<MT_GRMS.Domain.Entities.Catalog.Product> Products { get; } = new();

        public Task<SupplierProduct?> GetSupplierProductAsync(Guid supplierId, Guid productId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(SupplierProducts.FirstOrDefault(sp => sp.SupplierId == supplierId && sp.ProductId == productId));
        }

        public Task<(IReadOnlyList<SupplierProduct> Items, int TotalCount)> GetPagedSupplierProductsAsync(
            Guid supplierId,
            string? searchTerm,
            Guid? categoryId,
            SupplierProductStatus? status,
            int pageIndex,
            int pageSize,
            string? supplierSearch = null,
            string? categoryName = null,
            IReadOnlyList<string>? skus = null,
            IReadOnlyList<string>? names = null,
            IReadOnlyList<string>? supplierCodes = null,
            IReadOnlyList<string>? supplierNames = null,
            CancellationToken cancellationToken = default)
        {
            var query = SupplierProducts.AsEnumerable();
            if (supplierId != Guid.Empty) query = query.Where(sp => sp.SupplierId == supplierId);
            if (status.HasValue) query = query.Where(sp => sp.Status == status.Value);
            var list = query.ToList();
            var paged = list.Skip((pageIndex - 1) * pageSize).Take(pageSize).ToList();
            return Task.FromResult(((IReadOnlyList<SupplierProduct>)paged, list.Count));
        }

        public Task AddSupplierProductAsync(SupplierProduct supplierProduct, CancellationToken cancellationToken = default)
        {
            SupplierProducts.Add(supplierProduct);
            return Task.CompletedTask;
        }

        public Task ClearPrimarySupplierFlagAsync(Guid productId, Guid? excludeSupplierId = null, CancellationToken cancellationToken = default)
        {
            var primaries = SupplierProducts.Where(sp => sp.ProductId == productId && sp.IsPrimarySupplier);
            if (excludeSupplierId.HasValue && excludeSupplierId != Guid.Empty)
            {
                primaries = primaries.Where(sp => sp.SupplierId != excludeSupplierId.Value);
            }
            foreach (var sp in primaries)
            {
                sp.IsPrimarySupplier = false;
            }
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<SupplierProduct>> GetSuppliersForProductAsync(Guid productId, bool onlyActive = false, CancellationToken cancellationToken = default)
        {
            var query = SupplierProducts.Where(sp => sp.ProductId == productId);
            if (onlyActive)
            {
                query = query.Where(sp => sp.Status == SupplierProductStatus.Active);
            }
            return Task.FromResult((IReadOnlyList<SupplierProduct>)query.ToList());
        }

        public Task<bool> ProductExistsAsync(Guid productId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Products.Any(p => p.Id == productId));
        }

        public Task<MT_GRMS.Domain.Entities.Catalog.Product?> GetProductByIdAsync(Guid productId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Products.FirstOrDefault(p => p.Id == productId));
        }

        public List<SupplierBranchAssignment> BranchAssignments { get; } = new();

        public Task<(IReadOnlyList<SupplierBranchAssignment> Items, int TotalCount)> GetPagedBranchAssignmentsAsync(
            string? supplierSearch,
            string? branchSearch,
            IReadOnlyList<string>? supplierCodes,
            IReadOnlyList<string>? supplierNames,
            IReadOnlyList<string>? branchCodes,
            IReadOnlyList<string>? branchNames,
            Guid? supplierId,
            Guid? branchId,
            SupplierStatus? status,
            int pageIndex,
            int pageSize,
            CancellationToken cancellationToken = default)
        {
            var query = BranchAssignments.AsEnumerable();
            if (supplierId.HasValue && supplierId.Value != Guid.Empty)
            {
                query = query.Where(x => x.SupplierId == supplierId.Value);
            }
            if (branchId.HasValue && branchId.Value != Guid.Empty)
            {
                query = query.Where(x => x.BranchId == branchId.Value);
            }
            if (status.HasValue)
            {
                query = query.Where(x => x.Status == status.Value);
            }
            var list = query.ToList();
            var paged = list.Skip((pageIndex - 1) * pageSize).Take(pageSize).ToList();
            return Task.FromResult(((IReadOnlyList<SupplierBranchAssignment>)paged, list.Count));
        }

        public Task<SupplierBranchAssignment?> GetBranchAssignmentAsync(Guid supplierId, Guid branchId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(BranchAssignments.FirstOrDefault(x => x.SupplierId == supplierId && x.BranchId == branchId));
        }

        public Task<bool> BranchAssignmentExistsAsync(Guid supplierId, Guid branchId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(BranchAssignments.Any(x => x.SupplierId == supplierId && x.BranchId == branchId));
        }

        public Task AddBranchAssignmentAsync(SupplierBranchAssignment assignment, CancellationToken cancellationToken = default)
        {
            BranchAssignments.Add(assignment);
            return Task.CompletedTask;
        }

        public Task RemoveBranchAssignmentAsync(Guid supplierId, Guid branchId, CancellationToken cancellationToken = default)
        {
            var item = BranchAssignments.FirstOrDefault(x => x.SupplierId == supplierId && x.BranchId == branchId);
            if (item != null)
            {
                BranchAssignments.Remove(item);
            }
            return Task.CompletedTask;
        }

        public List<MT_GRMS.Domain.Entities.SaaS.Branch> Branches { get; } = new();

        public Task<bool> BranchExistsAsync(Guid branchId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Branches.Any(x => x.Id == branchId));
        }

        public Task<MT_GRMS.Domain.Entities.SaaS.Branch?> GetBranchByIdAsync(Guid branchId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Branches.FirstOrDefault(x => x.Id == branchId));
        }

        public List<MT_GRMS.Domain.Entities.Catalog.BranchProduct> BranchProducts { get; } = new();

        public Task<bool> BranchProductExistsAsync(Guid branchId, Guid productId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(BranchProducts.Any(bp => bp.BranchId == branchId && bp.ProductId == productId && !bp.IsDeleted));
        }

        public Task AddBranchProductAsync(MT_GRMS.Domain.Entities.Catalog.BranchProduct branchProduct, CancellationToken cancellationToken = default)
        {
            BranchProducts.Add(branchProduct);
            return Task.CompletedTask;
        }

        public List<MT_GRMS.Domain.Entities.Inventory.BranchStock> BranchStocks { get; } = new();

        public Task<IReadOnlyList<Guid>> GetActiveBranchIdsForSupplierAsync(Guid supplierId, CancellationToken cancellationToken = default)
        {
            var branchIds = BranchAssignments
                .Where(sba => sba.SupplierId == supplierId && sba.Status == SupplierStatus.Active && !sba.IsDeleted)
                .Select(sba => sba.BranchId)
                .Distinct()
                .ToList();
            return Task.FromResult<IReadOnlyList<Guid>>(branchIds);
        }

        public Task<IReadOnlyList<SupplierProduct>> GetActiveSupplierProductsForSupplierAsync(Guid supplierId, CancellationToken cancellationToken = default)
        {
            var products = SupplierProducts
                .Where(sp => sp.SupplierId == supplierId && sp.Status == SupplierProductStatus.Active && !sp.IsDeleted)
                .ToList();
            return Task.FromResult<IReadOnlyList<SupplierProduct>>(products);
        }

        public Task<IReadOnlyList<SupplierProduct>> GetSupplierProductsForSupplierAsync(Guid supplierId, CancellationToken cancellationToken = default)
        {
            var products = SupplierProducts
                .Where(sp => sp.SupplierId == supplierId && !sp.IsDeleted)
                .ToList();
            return Task.FromResult<IReadOnlyList<SupplierProduct>>(products);
        }

        public Task<bool> BranchStockExistsAsync(Guid branchId, Guid productId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(BranchStocks.Any(bs => bs.BranchId == branchId && bs.ProductId == productId && !bs.IsDeleted));
        }

        public Task AddBranchStockAsync(MT_GRMS.Domain.Entities.Inventory.BranchStock branchStock, CancellationToken cancellationToken = default)
        {
            BranchStocks.Add(branchStock);
            return Task.CompletedTask;
        }
    }



    [Fact]
    public async Task REQ01_CreateSupplier_ValidData_GeneratesCodeAndSucceeds()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var cmd = new CreateSupplierCommand
        {
            Name = "Công ty Thực phẩm Fresh Farm",
            SupplierType = SupplierType.Goods,
            Phone = "0901234567",
            Email = "freshfarm@supplier.vn",
            PaymentTermDays = 30,
            CreditLimit = 50000000
        };

        // ACT
        var result = await service.CreateSupplierAsync(cmd);

        // ASSERT
        Assert.NotNull(result);
        Assert.StartsWith("SUP-", result.Code);
        Assert.Equal("Công ty Thực phẩm Fresh Farm", result.Name);
        Assert.Equal(SupplierType.Goods, result.SupplierType);
        Assert.Equal(0, result.CurrentDebt);
        Assert.Equal(SupplierStatus.Active, result.Status);
        Assert.Equal(1, uow.SaveChangesCallCount);
    }

    [Fact]
    public async Task REQ01_CreateSupplier_DuplicateCode_ThrowsBusinessException()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        await repo.AddAsync(new Supplier
        {
            Code = "SUP-001",
            Name = "Nhà cung cấp hiện có",
            Phone = "0988888888"
        });

        var cmd = new CreateSupplierCommand
        {
            Code = "SUP-001",
            Name = "Nhà cung cấp trùng mã",
            Phone = "0911111111",
            Email = "duplicate@supplier.vn"
        };

        // ACT & ASSERT
        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateSupplierAsync(cmd));
        Assert.Equal("DUPLICATE_SUPPLIER_CODE", ex.ErrorCode);
    }

    [Fact]
    public async Task REQ01_CreateSupplier_EmptyEmail_ThrowsValidationError()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var cmd = new CreateSupplierCommand
        {
            Name = "NCC Thiếu Email",
            Phone = "0912345678",
            Email = "   "
        };

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateSupplierAsync(cmd));
        Assert.Equal("VALIDATION_ERROR", ex.ErrorCode);
        Assert.Contains("Email", ex.Message);
    }

    [Fact]
    public async Task REQ02_UpdateBasicSupplier_EmptyEmail_ThrowsValidationError()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var suppId = Guid.NewGuid();
        await repo.AddAsync(new Supplier
        {
            Id = suppId,
            Code = "SUP-EMAIL-01",
            Name = "NCC Cần Email",
            Phone = "0912345678",
            Email = "old@supplier.vn",
            Status = SupplierStatus.Active
        });

        var updateCmd = new UpdateBasicSupplierCommand
        {
            Name = "NCC Cần Email",
            Phone = "0912345678",
            Email = "",
            Status = SupplierStatus.Active
        };

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.UpdateBasicSupplierAsync(suppId, updateCmd));
        Assert.Equal("VALIDATION_ERROR", ex.ErrorCode);
        Assert.Contains("Email", ex.Message);
    }

    [Fact]
    public async Task REQ02_UpdateSupplier_ExpandGoodsToBoth_Succeeds()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var supplier = new Supplier
        {
            Id = Guid.NewGuid(),
            Code = "SUP-002",
            Name = "NCC Hàng Khai Anh",
            SupplierType = SupplierType.Goods,
            Phone = "0902222222"
        };
        await repo.AddAsync(supplier);

        var updateCmd = new UpdateSupplierCommand
        {
            Name = "NCC Hàng Khai Anh",
            SupplierType = SupplierType.Both,
            Phone = "0902222222",
            Email = "khaianh@supplier.vn"
        };

        // ACT
        var result = await service.UpdateSupplierAsync(supplier.Id, updateCmd);

        // ASSERT
        Assert.Equal(SupplierType.Both, result.SupplierType);
    }

    [Fact]
    public async Task REQ02_UpdateSupplier_NarrowBothToGoods_WhenServiceInvoiceExists_ThrowsBusinessException()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var supplierId = Guid.NewGuid();
        var supplier = new Supplier
        {
            Id = supplierId,
            Code = "SUP-003",
            Name = "Công ty Tiện ích Green",
            SupplierType = SupplierType.Both,
            Phone = "0903333333"
        };
        await repo.AddAsync(supplier);

        // Đã từng phát sinh hóa đơn dịch vụ
        await repo.AddLedgerAsync(new SupplierAPLedger
        {
            SupplierId = supplierId,
            DocType = APDocType.ServiceInvoice,
            DocNo = "SVC-001",
            Amount = 1000000,
            Direction = 1
        });

        var updateCmd = new UpdateSupplierCommand
        {
            Name = "Công ty Tiện ích Green",
            SupplierType = SupplierType.Goods, // Cố gắng thu hẹp về Goods
            Phone = "0903333333",
            Email = "green@supplier.vn"
        };

        // ACT & ASSERT (BR-S07)
        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.UpdateSupplierAsync(supplierId, updateCmd));
        Assert.Equal("INVALID_SUPPLIER_TYPE_NARROWING", ex.ErrorCode);
    }

    [Fact]
    public async Task REQ03_UpdateStatus_ToInactive_WhenDebtIsZero_Succeeds()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var supplier = new Supplier
        {
            Id = Guid.NewGuid(),
            Code = "SUP-004",
            Name = "NCC Rau Củ Quả",
            CurrentDebt = 0,
            Status = SupplierStatus.Active,
            Phone = "0904444444"
        };
        await repo.AddAsync(supplier);

        // ACT
        var result = await service.UpdateStatusAsync(supplier.Id, new UpdateSupplierStatusRequest
        {
            Status = SupplierStatus.Inactive
        });

        // ASSERT
        Assert.Equal(SupplierStatus.Inactive, result.Status);
    }

    [Fact]
    public async Task REQ03_UpdateStatus_ToInactive_WhenDebtExists_SucceedsWithWarningCount()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var supplier = new Supplier
        {
            Id = Guid.NewGuid(),
            Code = "SUP-005",
            Name = "Công ty Đông Lạnh Frozen Food",
            CurrentDebt = 15000000,
            Status = SupplierStatus.Active,
            Phone = "0905555555"
        };
        await repo.AddAsync(supplier);

        var result = await service.UpdateStatusAsync(supplier.Id, new UpdateSupplierStatusRequest
        {
            Status = SupplierStatus.Inactive
        });

        Assert.Equal(SupplierStatus.Inactive, result.Status);
    }

    [Fact]
    public async Task REQ04_RecordAPTransaction_IncreasesDebtAndUpdatesBalanceAfter()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var supplier = new Supplier
        {
            Id = Guid.NewGuid(),
            Code = "SUP-006",
            Name = "Nhà cung cấp A",
            CurrentDebt = 10000000,
            Phone = "0906666666"
        };
        await repo.AddAsync(supplier);

        var cmd = new RecordAPTransactionCommand
        {
            SupplierId = supplier.Id,
            Amount = 5000000,
            Direction = 1, // Tăng nợ
            DocType = APDocType.PurchaseInvoice,
            DocNo = "GRN-20261010-001",
            IdempotencyKey = "GRN-20261010-001"
        };

        // ACT
        var result = await service.RecordAPTransactionAsync(cmd);

        // ASSERT
        Assert.Equal(15000000, result.BalanceAfter);
        Assert.Equal(15000000, supplier.CurrentDebt);
        Assert.Single(repo.Ledgers);
    }

    [Fact]
    public async Task REQ04_RecordAPTransaction_PaymentVoucher_Overpay_Throws()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var supplier = new Supplier
        {
            Id = Guid.NewGuid(),
            Code = "SUP-PAY-01",
            Name = "NCC Overpay",
            CurrentDebt = 1_000_000,
            Phone = "0901111222"
        };
        await repo.AddAsync(supplier);

        var cmd = new RecordAPTransactionCommand
        {
            SupplierId = supplier.Id,
            Amount = 1_500_000,
            Direction = -1,
            DocType = APDocType.PaymentVoucher,
            Description = "Trả vượt",
            PaymentMethod = "CASH",
            IdempotencyKey = "PAY-OVER-1"
        };

        await Assert.ThrowsAsync<BusinessException>(() => service.RecordAPTransactionAsync(cmd));
        Assert.Equal(1_000_000, supplier.CurrentDebt);
        Assert.Empty(repo.Ledgers);
    }

    [Fact]
    public async Task REQ04_RecordAPTransaction_PaymentVoucher_GeneratesDocNoAndDecreasesDebt()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var supplier = new Supplier
        {
            Id = Guid.NewGuid(),
            Code = "SUP-PAY-02",
            Name = "NCC Pay",
            CurrentDebt = 2_000_000,
            Phone = "0903333444"
        };
        await repo.AddAsync(supplier);

        var cmd = new RecordAPTransactionCommand
        {
            SupplierId = supplier.Id,
            Amount = 500_000,
            Direction = -1,
            DocType = APDocType.PaymentVoucher,
            Description = "Thanh toán một phần",
            PaymentMethod = "BANK_TRANSFER",
            ReferenceNo = "FT001",
            IdempotencyKey = "PAY-OK-1"
        };

        var result = await service.RecordAPTransactionAsync(cmd);

        Assert.StartsWith($"PAY-{DateTime.UtcNow:yyyyMMdd}-", result.DocNo);
        Assert.Equal(1_500_000, result.BalanceAfter);
        Assert.Equal(1_500_000, supplier.CurrentDebt);
        Assert.Equal("BANK_TRANSFER", result.PaymentMethod);
        Assert.Equal("FT001", result.ReferenceNo);
        Assert.Single(repo.Ledgers);
    }

    [Fact]
    public async Task REQ04_RecordAPTransaction_DuplicateIdempotencyKey_ReturnsExistingWithoutDoubleCount()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var supplier = new Supplier
        {
            Id = Guid.NewGuid(),
            Code = "SUP-007",
            Name = "Nhà cung cấp B",
            CurrentDebt = 15000000,
            Phone = "0907777777"
        };
        await repo.AddAsync(supplier);

        // Đã có transaction trước đó
        await repo.AddLedgerAsync(new SupplierAPLedger
        {
            Id = Guid.NewGuid(),
            SupplierId = supplier.Id,
            Amount = 5000000,
            Direction = 1,
            BalanceAfter = 15000000,
            DocNo = "GRN-20261010-001",
            IdempotencyKey = "GRN-20261010-001"
        });

        var cmd = new RecordAPTransactionCommand
        {
            SupplierId = supplier.Id,
            Amount = 5000000,
            Direction = 1,
            DocNo = "GRN-20261010-001",
            IdempotencyKey = "GRN-20261010-001"
        };

        // ACT (Retry lại request)
        var result = await service.RecordAPTransactionAsync(cmd);

        // ASSERT (BR-S08: Không cộng dồn thêm tiền, giữ nguyên nợ 15,000,000)
        Assert.Equal(15000000, result.BalanceAfter);
        Assert.Equal(15000000, supplier.CurrentDebt);
        Assert.Single(repo.Ledgers); // Vẫn chỉ có 1 bản ghi
    }

    [Fact]
    public async Task REQ05_LinkCustomer_DualRole_SucceedsWithoutInterferingDebt()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var supplier = new Supplier
        {
            Id = Guid.NewGuid(),
            Code = "SUP-008",
            Name = "Đại lý Bán lẻ & Cung ứng An Bình",
            CurrentDebt = 8000000,
            Phone = "0908888888"
        };
        await repo.AddAsync(supplier);

        var customerId = Guid.NewGuid();

        // ACT
        var result = await service.LinkCustomerAsync(supplier.Id, new LinkCustomerRequest { CustomerId = customerId });

        // ASSERT (BR-S11)
        Assert.Equal(customerId, result.LinkedCustomerId);
        Assert.Equal(8000000, result.CurrentDebt); // Công nợ AP giữ nguyên
    }

    [Fact]
    public void REQDEL01_CalculateEarliestDeliveryDate_AfterCutoffOnFriday_SelectsSaturday()
    {
        // Đơn Thứ Sáu 16:30 (vượt Cutoff 16:00), giao T2–T7
        var orderTime = new DateTime(2026, 10, 16, 16, 30, 0, DateTimeKind.Utc); // Friday
        string cutoffTime = "16:00";
        int weekdaysMask = 63; // Mon–Sat

        var earliest = DeliveryScheduleCalculator.CalculateEarliestDeliveryDate(
            orderTime,
            cutoffTime,
            weekdaysMask,
            blackoutDates: null);

        // Quá cutoff → từ Thứ 7; Thứ 7 vẫn giao → 2026-10-17
        Assert.Equal(DayOfWeek.Saturday, earliest.DayOfWeek);
        Assert.Equal(new DateTime(2026, 10, 17), earliest.Date);
    }

    [Fact]
    public void REQDEL02_CalculateEarliestDeliveryDate_WhenHolidayBlackoutDatesExist_SkipsHolidays()
    {
        // Đặt sau cutoff Thứ 2 → bắt đầu Thứ 3 01/09 nhưng blackout 1–3/9 → 04/09
        var orderTime = new DateTime(2026, 8, 31, 18, 0, 0, DateTimeKind.Utc); // Monday after cutoff
        string cutoffTime = "17:00";
        int weekdaysMask = 127;

        var blackoutDates = new List<SupplierBlackoutDate>
        {
            new()
            {
                StartDate = new DateTime(2026, 9, 1),
                EndDate = new DateTime(2026, 9, 3),
                Reason = "Nghỉ lễ Quốc khánh 2/9",
                IsRecurringAnnual = false
            }
        };

        var earliest = DeliveryScheduleCalculator.CalculateEarliestDeliveryDate(
            orderTime,
            cutoffTime,
            weekdaysMask,
            blackoutDates);

        Assert.Equal(new DateTime(2026, 9, 4), earliest.Date);
        Assert.Equal(DayOfWeek.Friday, earliest.DayOfWeek);
    }

    [Fact]
    public void REQDEL03_CalculateEarliestDeliveryDate_CutoffBoundary_ExactAtCutoff_Vs_AfterCutoff()
    {
        var exactOrderTime = new DateTime(2026, 11, 2, 17, 0, 0, DateTimeKind.Utc); // Monday 17:00
        var earliestExact = DeliveryScheduleCalculator.CalculateEarliestDeliveryDate(
            exactOrderTime,
            cutoffTimeStr: "17:00",
            deliveryWeekdaysMask: 127,
            blackoutDates: null);

        // Đúng giờ cutoff → vẫn cùng ngày
        Assert.Equal(new DateTime(2026, 11, 2), earliestExact.Date);

        var afterCutoffOrderTime = new DateTime(2026, 11, 2, 17, 1, 0, DateTimeKind.Utc); // Monday 17:01
        var earliestAfter = DeliveryScheduleCalculator.CalculateEarliestDeliveryDate(
            afterCutoffOrderTime,
            cutoffTimeStr: "17:00",
            deliveryWeekdaysMask: 127,
            blackoutDates: null);

        Assert.Equal(new DateTime(2026, 11, 3), earliestAfter.Date);
    }

    [Fact]
    public void REQDEL04_CalculateEarliestDeliveryDate_ConsecutiveNonDeliveryDays_SkipsToNextActiveDay()
    {
        var orderTime = new DateTime(2026, 11, 3, 9, 0, 0, DateTimeKind.Utc); // Tuesday
        var earliest = DeliveryScheduleCalculator.CalculateEarliestDeliveryDate(
            orderTime,
            cutoffTimeStr: "17:00",
            deliveryWeekdaysMask: 1, // Only Monday
            blackoutDates: null);

        Assert.Equal(DayOfWeek.Monday, earliest.DayOfWeek);
        Assert.Equal(new DateTime(2026, 11, 9), earliest.Date);
    }

    [Fact]
    public void REQDEL05_CalculateEarliestDeliveryDate_BeforeCutoff_SameDayDelivery()
    {
        var orderTime = new DateTime(2026, 11, 2, 10, 0, 0, DateTimeKind.Utc); // Monday 10:00 AM
        var earliest = DeliveryScheduleCalculator.CalculateEarliestDeliveryDate(
            orderTime,
            cutoffTimeStr: "17:00",
            deliveryWeekdaysMask: 127,
            blackoutDates: null);

        Assert.Equal(new DateTime(2026, 11, 2), earliest.Date);
        Assert.Equal(DayOfWeek.Monday, earliest.DayOfWeek);
    }

    [Fact]
    public async Task REQDEL06_UpdateDeliveryConfig_EmptyDeliveryDays_ThrowsBusinessException()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var supplierId = Guid.NewGuid();
        await repo.AddAsync(new Supplier { Id = supplierId, Name = "NCC Thực Phẩm Sạch", TenantId = "tenant-01" });

        var command = new UpdateSupplierDeliveryConfigCommand
        {
            CutoffTime = "17:00",
            DeliveryDays = [] // Không chọn ngày nào
        };

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.UpdateDeliveryConfigAsync(supplierId, command));

        Assert.Equal("INVALID_DELIVERY_DAYS", ex.ErrorCode);
    }

    [Fact]
    public async Task REQDEL07_UpdateDeliveryConfig_InvalidCutoffFormat_ThrowsBusinessException()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var supplierId = Guid.NewGuid();
        await repo.AddAsync(new Supplier { Id = supplierId, Name = "NCC Nông Sản", TenantId = "tenant-01" });

        var command = new UpdateSupplierDeliveryConfigCommand
        {
            CutoffTime = "25:99", // Giờ không hợp lệ
            DeliveryDays = ["Mon", "Tue"]
        };

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.UpdateDeliveryConfigAsync(supplierId, command));

        Assert.Equal("INVALID_CUTOFF_TIME", ex.ErrorCode);
    }

    [Fact]
    public async Task REQDEL08_UpdateDeliveryConfig_NegativeMoq_ThrowsBusinessException()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var supplierId = Guid.NewGuid();
        await repo.AddAsync(new Supplier { Id = supplierId, Name = "NCC Nông Sản", TenantId = "tenant-01" });

        var command = new UpdateSupplierDeliveryConfigCommand
        {
            MinOrderQuantity = -10, // Âm
            CutoffTime = "17:00",
            DeliveryDays = ["Mon"]
        };

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.UpdateDeliveryConfigAsync(supplierId, command));

        Assert.Equal("INVALID_MOQ", ex.ErrorCode);
    }

    [Fact]
    public async Task REQDEL09_UpdateDeliveryConfig_ValidConfig_PersistsAndReturnsDto()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var supplierId = Guid.NewGuid();
        await repo.AddAsync(new Supplier { Id = supplierId, Name = "NCC Rau Củ Quả", TenantId = "tenant-01" });

        var command = new UpdateSupplierDeliveryConfigCommand
        {
            MinOrderQuantity = 15,
            CutoffTime = "16:30",
            DeliveryDays = ["Mon", "Wed", "Fri"]
        };

        var result = await service.UpdateDeliveryConfigAsync(supplierId, command);

        Assert.NotNull(result);
        Assert.Equal(15, result.MinOrderQuantity);
        Assert.Equal("16:30", result.CutoffTime);
        Assert.Contains("Mon", result.DeliveryDays);
        Assert.Contains("Wed", result.DeliveryDays);
        Assert.Contains("Fri", result.DeliveryDays);
        Assert.DoesNotContain("Tue", result.DeliveryDays);
    }

    [Fact]
    public async Task REQ_SBA01_AssignSupplierToBranches_Success()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var supplier = new Supplier
        {
            Id = Guid.NewGuid(),
            Name = "Vinamilk",
            Code = "SUP-001",
            Status = SupplierStatus.Active,
            TenantId = "tenant-test-01"
        };
        await repo.AddAsync(supplier);

        var branch1 = Guid.NewGuid();
        var branch2 = Guid.NewGuid();

        var cmd = new AssignSupplierToBranchesCommand
        {
            SupplierId = supplier.Id,
            BranchIds = new List<Guid> { branch1, branch2 }
        };

        // ACT
        var result = await service.AssignSupplierToBranchesAsync(cmd);

        // ASSERT
        Assert.Equal(2, result.Count);
        Assert.Equal(2, repo.BranchAssignments.Count);
        Assert.Contains(repo.BranchAssignments, a => a.BranchId == branch1);
        Assert.Contains(repo.BranchAssignments, a => a.BranchId == branch2);
    }

    [Fact]
    public async Task REQ_SBA02_UnassignSupplierBranch_Success()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var supplier = new Supplier
        {
            Id = Guid.NewGuid(),
            Name = "Vinamilk",
            Code = "SUP-001",
            Status = SupplierStatus.Active,
            TenantId = "tenant-test-01"
        };
        await repo.AddAsync(supplier);

        var branchId = Guid.NewGuid();
        await repo.AddBranchAssignmentAsync(new SupplierBranchAssignment
        {
            Id = Guid.NewGuid(),
            SupplierId = supplier.Id,
            BranchId = branchId
        });

        // ACT
        await service.UnassignSupplierBranchAsync(supplier.Id, branchId);

        // ASSERT
        Assert.Empty(repo.BranchAssignments);
    }

    [Fact]
    public async Task UpdateBranchAssignmentStatus_ToInactive_WithoutReason_Throws()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var supplier = new Supplier
        {
            Id = Guid.NewGuid(),
            Name = "Vinamilk",
            Code = "SUP-001",
            Status = SupplierStatus.Active,
            TenantId = "tenant-test-01"
        };
        await repo.AddAsync(supplier);

        var branchId = Guid.NewGuid();
        await repo.AddBranchAssignmentAsync(new SupplierBranchAssignment
        {
            Id = Guid.NewGuid(),
            SupplierId = supplier.Id,
            BranchId = branchId,
            Status = SupplierStatus.Active
        });

        await Assert.ThrowsAsync<BusinessException>(() =>
            service.UpdateBranchAssignmentStatusAsync(supplier.Id, branchId, new UpdateSupplierBranchAssignmentStatusRequest
            {
                Status = SupplierStatus.Inactive
            }));
    }

    [Fact]
    public async Task UpdateBranchAssignmentStatus_ToInactive_WithReason_ThenReactivate_Succeeds()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var supplier = new Supplier
        {
            Id = Guid.NewGuid(),
            Name = "Vinamilk",
            Code = "SUP-001",
            Status = SupplierStatus.Active,
            TenantId = "tenant-test-01"
        };
        await repo.AddAsync(supplier);

        var branchId = Guid.NewGuid();
        await repo.AddBranchAssignmentAsync(new SupplierBranchAssignment
        {
            Id = Guid.NewGuid(),
            SupplierId = supplier.Id,
            BranchId = branchId,
            Status = SupplierStatus.Active
        });

        var inactive = await service.UpdateBranchAssignmentStatusAsync(supplier.Id, branchId, new UpdateSupplierBranchAssignmentStatusRequest
        {
            Status = SupplierStatus.Inactive,
            Reason = "Cửa hàng tạm đóng để sửa chữa"
        });

        Assert.Equal("Inactive", inactive.Status);
        Assert.Equal("Cửa hàng tạm đóng để sửa chữa", inactive.InactiveReason);

        var active = await service.UpdateBranchAssignmentStatusAsync(supplier.Id, branchId, new UpdateSupplierBranchAssignmentStatusRequest
        {
            Status = SupplierStatus.Active
        });

        Assert.Equal("Active", active.Status);
        Assert.Null(active.InactiveReason);
    }

    [Fact]
    public async Task REQ_SEARCH01_GetSearchSuggestions_ReturnsMatchingSuppliers()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var s1 = new Supplier { Id = Guid.NewGuid(), Name = "Công ty CP Sữa Hà Nam", Code = "SUP-HANAM", ContactPerson = "Trần Hà", Phone = "0988111222", Status = SupplierStatus.Active, TenantId = "tenant-01" };
        var s2 = new Supplier { Id = Guid.NewGuid(), Name = "Công ty TNHH Ba Vì", Code = "SUP-BAVI", ContactPerson = "Lê Lan", Phone = "0977333444", Status = SupplierStatus.Active, TenantId = "tenant-01" };
        await repo.AddAsync(s1);
        await repo.AddAsync(s2);

        // ACT
        var suggestions = await service.GetSearchSuggestionsAsync("Hà", 10);

        // ASSERT
        Assert.NotNull(suggestions);
        Assert.Single(suggestions.Suppliers);
        Assert.Equal("SUP-HANAM", suggestions.Suppliers[0].Code);
    }

    [Fact]
    public async Task REQ_SEARCH01_FilterByMultipleSuppliersAndContacts_Success()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var s1 = new Supplier { Id = Guid.NewGuid(), Name = "NCC A", Code = "SUP-A", ContactPerson = "Nguyễn Văn A", Phone = "0911", Status = SupplierStatus.Active, TenantId = "tenant-01" };
        var s2 = new Supplier { Id = Guid.NewGuid(), Name = "NCC B", Code = "SUP-B", ContactPerson = "Trần Thị B", Phone = "0922", Status = SupplierStatus.Active, TenantId = "tenant-01" };
        var s3 = new Supplier { Id = Guid.NewGuid(), Name = "NCC C", Code = "SUP-C", ContactPerson = "Lê C", Phone = "0933", Status = SupplierStatus.Active, TenantId = "tenant-01" };
        await repo.AddAsync(s1);
        await repo.AddAsync(s2);
        await repo.AddAsync(s3);

        // ACT: Lọc theo danh sách 2 NCC (s1, s2)
        var filter = new SupplierQueryFilter
        {
            SupplierIds = new List<Guid> { s1.Id, s2.Id },
            PageIndex = 1,
            PageSize = 10
        };
        var result = await service.GetSuppliersAsync(filter);

        // ASSERT
        Assert.Equal(2, result.TotalItems);
        Assert.Contains(result.Items, x => x.Code == "SUP-A");
        Assert.Contains(result.Items, x => x.Code == "SUP-B");
        Assert.DoesNotContain(result.Items, x => x.Code == "SUP-C");
    }

    [Fact]
    public async Task REQ_SBA01_AssignSuppliersToBranch_Success_WithMultipleSuppliers()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var branch = new MT_GRMS.Domain.Entities.SaaS.Branch
        {
            Id = Guid.NewGuid(),
            BranchCode = "BR-HCM-01",
            Name = "Chi Nhánh Quận 1",
            IsActive = true
        };
        repo.Branches.Add(branch);

        var s1 = new Supplier { Id = Guid.NewGuid(), Name = "NCC A", Code = "SUP-001", Status = SupplierStatus.Active, TenantId = "tenant-01" };
        var s2 = new Supplier { Id = Guid.NewGuid(), Name = "NCC B", Code = "SUP-002", Status = SupplierStatus.Active, TenantId = "tenant-01" };
        await repo.AddAsync(s1);
        await repo.AddAsync(s2);

        // ACT
        var command = new AssignSuppliersToBranchCommand
        {
            BranchId = branch.Id,
            SupplierIds = new List<Guid> { s1.Id, s2.Id }
        };
        var result = await service.AssignSuppliersToBranchAsync(command);

        // ASSERT
        Assert.Equal(2, result.Count);
        Assert.Contains(result, r => r.SupplierId == s1.Id && r.BranchId == branch.Id && r.Status == "Active");
        Assert.Contains(result, r => r.SupplierId == s2.Id && r.BranchId == branch.Id && r.Status == "Active");
        Assert.Equal(2, repo.BranchAssignments.Count);
    }

    [Fact]
    public async Task REQ_SBA01_AssignSuppliersToBranch_ReactivatesInactiveAssignment()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var branch = new MT_GRMS.Domain.Entities.SaaS.Branch
        {
            Id = Guid.NewGuid(),
            BranchCode = "BR-01",
            Name = "Chi nhánh 1",
            IsActive = true
        };
        repo.Branches.Add(branch);

        var supplier = new Supplier { Id = Guid.NewGuid(), Name = "NCC A", Code = "SUP-A", Status = SupplierStatus.Active, TenantId = "tenant-01" };
        await repo.AddAsync(supplier);

        // Đã từng gán nhưng đang Inactive
        var oldAssignment = new SupplierBranchAssignment
        {
            SupplierId = supplier.Id,
            BranchId = branch.Id,
            TenantId = "tenant-01",
            Status = SupplierStatus.Inactive,
            InactiveReason = "Tạm ngưng hợp tác"
        };
        await repo.AddBranchAssignmentAsync(oldAssignment);

        // ACT: Gán lại NCC cho chi nhánh đó
        var command = new AssignSuppliersToBranchCommand
        {
            BranchId = branch.Id,
            SupplierIds = new List<Guid> { supplier.Id }
        };
        var result = await service.AssignSuppliersToBranchAsync(command);

        // ASSERT: Tái kích hoạt thành Active và xóa InactiveReason
        Assert.Single(result);
        Assert.Equal("Active", result[0].Status);
        Assert.Null(oldAssignment.InactiveReason);
        Assert.Equal(SupplierStatus.Active, oldAssignment.Status);
    }

    [Fact]
    public async Task REQ_SBA01_AssignSuppliersToBranch_Throws_WhenBranchInactive()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var branch = new MT_GRMS.Domain.Entities.SaaS.Branch
        {
            Id = Guid.NewGuid(),
            BranchCode = "BR-02",
            Name = "Chi nhánh đóng cửa",
            IsActive = false // Bị vô hiệu hóa
        };
        repo.Branches.Add(branch);

        var supplier = new Supplier { Id = Guid.NewGuid(), Name = "NCC A", Code = "SUP-A", Status = SupplierStatus.Active, TenantId = "tenant-01" };
        await repo.AddAsync(supplier);

        var command = new AssignSuppliersToBranchCommand
        {
            BranchId = branch.Id,
            SupplierIds = new List<Guid> { supplier.Id }
        };

        // ACT & ASSERT: Ném BusinessException
        await Assert.ThrowsAsync<BusinessException>(() => service.AssignSuppliersToBranchAsync(command));
    }

    [Fact]
    public async Task REQ01_CreateSupplier_WithActiveStatus_PersistsActiveStatus()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var cmd = new CreateSupplierCommand
        {
            Name = "NCC Active Test",
            Phone = "0912345678",
            Email = "active@supplier.vn",
            Status = SupplierStatus.Active
        };

        // ACT
        var result = await service.CreateSupplierAsync(cmd);

        // ASSERT
        Assert.NotNull(result);
        Assert.Equal(SupplierStatus.Active, result.Status);
        Assert.Equal("Đang hoạt động", result.StatusName);
    }

    [Fact]
    public async Task REQ01_CreateSupplier_WithInactiveStatus_PersistsInactiveStatus()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var cmd = new CreateSupplierCommand
        {
            Name = "NCC Inactive Test",
            Phone = "0912345679",
            Email = "inactive@supplier.vn",
            Status = SupplierStatus.Inactive
        };

        // ACT
        var result = await service.CreateSupplierAsync(cmd);

        // ASSERT
        Assert.NotNull(result);
        Assert.Equal(SupplierStatus.Inactive, result.Status);
        Assert.Equal("Ngừng giao dịch", result.StatusName);
    }

    [Fact]
    public async Task REQ02_UpdateBasicSupplier_UpdatesOnlyBasicFields_PreservesAllDetailedData()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var originalId = Guid.NewGuid();
        var existing = new Supplier
        {
            Id = originalId,
            Code = "SUP-ORIGINAL",
            Name = "Tên Ban Đầu",
            ContactPerson = "Người Ban Đầu",
            Phone = "0900000001",
            Status = SupplierStatus.Active,
            // Detailed fields that must be preserved
            Email = "original@supplier.vn",
            Address = "123 Đường Cũ, Quận 1",
            TaxCode = "0312345678",
            BankName = "Vietcombank",
            BankAccount = "9876543210",
            AccountHolder = "NGUYEN VAN A",
            CreditLimit = 100000000,
            PaymentTermDays = 45,
            Note = "Ghi chú đặc biệt không được mất"
        };
        await repo.AddAsync(existing);

        var updateCmd = new UpdateBasicSupplierCommand
        {
            Name = "Tên Đã Thay Đổi",
            ContactPerson = "Người Mới",
            Phone = "0999888777",
            Email = "original@supplier.vn",
            Status = SupplierStatus.Inactive
        };

        // ACT
        var result = await service.UpdateBasicSupplierAsync(originalId, updateCmd);

        // ASSERT: Basic fields are updated
        Assert.Equal("Tên Đã Thay Đổi", result.Name);
        Assert.Equal("Người Mới", result.ContactPerson);
        Assert.Equal("0999888777", result.Phone);
        Assert.Equal(SupplierStatus.Inactive, result.Status);
        Assert.Equal("SUP-ORIGINAL", result.Code); // Code remains read-only

        // ASSERT: Detailed fields remain 100% untouched and preserved
        var savedInRepo = await repo.GetByIdAsync(originalId);
        Assert.NotNull(savedInRepo);
        Assert.Equal("original@supplier.vn", savedInRepo.Email);
        Assert.Equal("123 Đường Cũ, Quận 1", savedInRepo.Address);
        Assert.Equal("0312345678", savedInRepo.TaxCode);
        Assert.Equal("Vietcombank", savedInRepo.BankName);
        Assert.Equal("9876543210", savedInRepo.BankAccount);
        Assert.Equal("NGUYEN VAN A", savedInRepo.AccountHolder);
        Assert.Equal(100000000, savedInRepo.CreditLimit);
        Assert.Equal(45, savedInRepo.PaymentTermDays);
        Assert.Equal("Ghi chú đặc biệt không được mất", savedInRepo.Note);
        Assert.Equal(1, uow.SaveChangesCallCount);
    }

    [Fact]
    public async Task REQ02_UpdateBasicSupplier_WithAddressAndNotes_UpdatesThemAndPreservesFinancialData()
    {
        // ARRANGE
        var originalId = Guid.NewGuid();
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenant = new FakeTenantContext();
        var service = new SupplierService(repo, uow, tenant);

        var existing = new Supplier
        {
            Id = originalId,
            Code = "SUP-001",
            Name = "NCC Ban Dau",
            Phone = "0900000000",
            Address = "Dia Chi Cu",
            Note = "Ghi Chu Cu",
            TaxCode = "0101010101",
            BankName = "MBBank",
            BankAccount = "123456",
            CreditLimit = 50000000
        };
        await repo.AddAsync(existing);

        var updateCmd = new UpdateBasicSupplierCommand
        {
            Name = "NCC Moi",
            Phone = "0911111111",
            Email = "nccmoi@supplier.vn",
            Status = SupplierStatus.Active,
            Address = "Dia Chi Kho Moi 999",
            Notes = "Ghi Chu Nhanh Moi 888"
        };

        // ACT
        var result = await service.UpdateBasicSupplierAsync(originalId, updateCmd);

        // ASSERT
        var saved = await repo.GetByIdAsync(originalId);
        Assert.NotNull(saved);
        Assert.Equal("Dia Chi Kho Moi 999", saved.Address);
        Assert.Equal("Ghi Chu Nhanh Moi 888", saved.Note);
        Assert.Equal("0101010101", saved.TaxCode);
        Assert.Equal("MBBank", saved.BankName);
        Assert.Equal("123456", saved.BankAccount);
        Assert.Equal(50000000, saved.CreditLimit);
    }

    [Fact]
    public async Task REQ02_UpdateBasicSupplier_ChangesStatus_ActiveToInactive_AndBackToActive()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var suppId = Guid.NewGuid();
        await repo.AddAsync(new Supplier
        {
            Id = suppId,
            Code = "SUP-TOGGLE",
            Name = "NCC Chuyển Trạng Thái",
            Phone = "0987654321",
            Status = SupplierStatus.Active
        });

        // ACT 1: Active -> Inactive
        var res1 = await service.UpdateBasicSupplierAsync(suppId, new UpdateBasicSupplierCommand
        {
            Name = "NCC Chuyển Trạng Thái",
            Phone = "0987654321",
            Email = "toggle@supplier.vn",
            Status = SupplierStatus.Inactive
        });
        Assert.Equal(SupplierStatus.Inactive, res1.Status);

        // ACT 2: Inactive -> Active
        var res2 = await service.UpdateBasicSupplierAsync(suppId, new UpdateBasicSupplierCommand
        {
            Name = "NCC Chuyển Trạng Thái",
            Phone = "0987654321",
            Email = "toggle@supplier.vn",
            Status = SupplierStatus.Active
        });
        Assert.Equal(SupplierStatus.Active, res2.Status);
    }

    [Fact]
    public async Task REQ02_UpdateBasicSupplier_NonexistentId_ThrowsNotFoundException()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var updateCmd = new UpdateBasicSupplierCommand
        {
            Name = "Không Tồn Tại",
            Phone = "0911223344",
            Email = "notfound@supplier.vn",
            Status = SupplierStatus.Active
        };

        // ACT & ASSERT
        await Assert.ThrowsAsync<NotFoundException>(() => service.UpdateBasicSupplierAsync(Guid.NewGuid(), updateCmd));
    }

    [Fact]
    public async Task REQ02_UpdateBasicSupplier_WithTaxCode_UpdatesTaxCodeProperly()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var suppId = Guid.NewGuid();
        var supplier = new Supplier
        {
            Id = suppId,
            Code = "SUP-TAX-01",
            Name = "Công ty TNHH Thuế Mẫu",
            Phone = "0909090909",
            TaxCode = "0100000001",
            Status = SupplierStatus.Active,
            CurrentDebt = 10000000m
        };
        await repo.AddAsync(supplier);

        // ACT
        var updateCmd = new UpdateBasicSupplierCommand
        {
            Name = "Công ty TNHH Thuế Mẫu Đổi Tên",
            Phone = "0909090909",
            Email = "thuemau@supplier.vn",
            Status = SupplierStatus.Active,
            TaxCode = "0399887766",
            Address = "77 Võ Văn Tần, Q3, TP.HCM",
            Notes = "Cập nhật MST mới"
        };
        var result = await service.UpdateBasicSupplierAsync(suppId, updateCmd);

        // ASSERT
        Assert.Equal("0399887766", result.TaxCode);
        Assert.Equal("77 Võ Văn Tần, Q3, TP.HCM", result.Address);
        Assert.Equal("Cập nhật MST mới", result.Notes);
        Assert.Equal(10000000m, result.CurrentDebt);
    }

    [Fact]
    public async Task REQ02_UpdateBank_And_GetSuppliers_PersistsAndReturnsBankInformation()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var suppId = Guid.NewGuid();
        var supplier = new Supplier
        {
            Id = suppId,
            Code = "SUP-BANK-01",
            Name = "Nhà Cung Cấp Long Nhật",
            Phone = "0986312587",
            Status = SupplierStatus.Active
        };
        await repo.AddAsync(supplier);

        // ACT 1: Save bank account information
        var bankCmd = new UpdateSupplierBankCommand
        {
            BankName = "Vietcombank",
            BankAccountNumber = "0986312587999",
            BankAccountHolder = "NGUYEN LONG NHAT"
        };
        var bankResult = await service.UpdateBankAsync(suppId, bankCmd);

        // ASSERT 1: Detail DTO contains saved bank info
        Assert.Equal("Vietcombank", bankResult.BankName);
        Assert.Equal("0986312587999", bankResult.BankAccountNumber);
        Assert.Equal("NGUYEN LONG NHAT", bankResult.BankAccountHolder);

        // ACT 2: Retrieve list of suppliers (simulating re-entry from list page)
        var listResult = await service.GetSuppliersAsync(new SupplierQueryFilter { PageIndex = 1, PageSize = 10 });
        var targetSummary = listResult.Items.FirstOrDefault(s => s.Id == suppId);

        // ASSERT 2: Summary DTO also preserves and returns bank fields
        Assert.NotNull(targetSummary);
        Assert.Equal("Vietcombank", targetSummary.BankName);
        Assert.Equal("0986312587999", targetSummary.BankAccountNumber);
        Assert.Equal("NGUYEN LONG NHAT", targetSummary.BankAccountHolder);

        // ACT 3: Retrieve by id (simulating direct detail page reload)
        var directResult = await service.GetByIdAsync(suppId);
        Assert.NotNull(directResult);
        Assert.Equal("Vietcombank", directResult.BankName);
        Assert.Equal("0986312587999", directResult.BankAccountNumber);
        Assert.Equal("NGUYEN LONG NHAT", directResult.BankAccountHolder);
    }

    [Fact]
    public async Task REQ02_UpdateVat_PersistsAndReturnsVatInformation()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var suppId = Guid.NewGuid();
        var supplier = new Supplier
        {
            Id = suppId,
            Code = "SUP-VAT-01",
            Name = "Công ty TNHH Mẫu",
            Phone = "0987654321",
            Status = SupplierStatus.Active
        };
        await repo.AddAsync(supplier);

        // ACT 1: Save VAT information
        var vatCmd = new UpdateSupplierVatCommand
        {
            CompanyName = "Công ty TNHH Mẫu Miền Nam",
            TaxCode = "0312345678-001",
            InvoiceAddress = "Tòa nhà Bitexco, Q1, TP.HCM"
        };
        var vatResult = await service.UpdateVatAsync(suppId, vatCmd);

        // ASSERT 1: Detail DTO contains saved VAT info
        Assert.Equal("Công ty TNHH Mẫu Miền Nam", vatResult.CompanyName);
        Assert.Equal("0312345678-001", vatResult.TaxCode);
        Assert.Equal("Tòa nhà Bitexco, Q1, TP.HCM", vatResult.InvoiceAddress);

        // ACT 2: Retrieve by ID and verify persistence
        var directResult = await service.GetByIdAsync(suppId);
        Assert.NotNull(directResult);
        Assert.Equal("Công ty TNHH Mẫu Miền Nam", directResult.CompanyName);
        Assert.Equal("0312345678-001", directResult.TaxCode);
        Assert.Equal("Tòa nhà Bitexco, Q1, TP.HCM", directResult.InvoiceAddress);
    }

    [Fact]
    public async Task REQ02_UpdateBank_EmployeeRole_ThrowsForbiddenException()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantContext = new FakeTenantContext();
        tenantContext.SetRole("EMPLOYEE");
        var service = new SupplierService(repo, uow, tenantContext);

        var suppId = Guid.NewGuid();
        var supplier = new Supplier { Id = suppId, Code = "SUP-01", Name = "NCC Test", Phone = "0909090909" };
        await repo.AddAsync(supplier);

        var bankCmd = new UpdateSupplierBankCommand
        {
            BankName = "MB Bank",
            BankAccountNumber = "123456789",
            BankAccountHolder = "NGUYEN VAN A"
        };

        // ACT & ASSERT: Non-StoreOwner cannot update bank info
        var exBank = await Assert.ThrowsAsync<BusinessException>(() => service.UpdateBankAsync(suppId, bankCmd));
        Assert.Equal("FORBIDDEN", exBank.ErrorCode);
    }

    [Fact]
    public async Task REQ02_UpdateVat_EmployeeRole_ThrowsForbiddenException()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantContext = new FakeTenantContext();
        tenantContext.SetRole("EMPLOYEE");
        var service = new SupplierService(repo, uow, tenantContext);

        var suppId = Guid.NewGuid();
        var supplier = new Supplier { Id = suppId, Code = "SUP-01", Name = "NCC Test", Phone = "0909090909" };
        await repo.AddAsync(supplier);

        var vatCmd = new UpdateSupplierVatCommand
        {
            CompanyName = "Cong ty Test",
            TaxCode = "0100000000",
            InvoiceAddress = "HN"
        };

        // ACT & ASSERT: Non-StoreOwner cannot update VAT info
        var exVat = await Assert.ThrowsAsync<BusinessException>(() => service.UpdateVatAsync(suppId, vatCmd));
        Assert.Equal("FORBIDDEN", exVat.ErrorCode);
    }

    [Fact]
    public async Task REQ02_GetById_EmployeeRole_MasksCurrentDebtToZero()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantContext = new FakeTenantContext();
        tenantContext.SetRole("EMPLOYEE");
        tenantContext.CurrentBranchId = Guid.NewGuid();
        var service = new SupplierService(repo, uow, tenantContext);

        var suppId = Guid.NewGuid();
        var supplier = new Supplier
        {
            Id = suppId,
            Code = "SUP-DEBT-01",
            Name = "NCC Công Nợ Lớn",
            Phone = "0909090909",
            CurrentDebt = 500000000m
        };
        await repo.AddAsync(supplier);

        // ACT
        var result = await service.GetByIdAsync(suppId);

        // ASSERT: Employee cannot see debt information (CurrentDebt is masked to 0)
        Assert.NotNull(result);
        Assert.Equal(0m, result.CurrentDebt);
    }

    [Fact]
    public async Task REQ_SBA_AssignSuppliersToBranch_AutoSyncsActiveProductsToBranchProducts()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantContext = new FakeTenantContext();
        tenantContext.SetRole("STORE_OWNER");
        var service = new SupplierService(repo, uow, tenantContext);

        var branchId = Guid.NewGuid();
        repo.Branches.Add(new MT_GRMS.Domain.Entities.SaaS.Branch
        {
            Id = branchId,
            BranchCode = "BR-HCM-01",
            Name = "Chi nhánh Quận 1",
            IsActive = true
        });

        var supplier = new Supplier
        {
            Id = Guid.NewGuid(),
            Code = "SUP-VNM-01",
            Name = "Vinamilk",
            Phone = "0901234567",
            Status = SupplierStatus.Active
        };
        await repo.AddAsync(supplier);

        var product1Id = Guid.NewGuid();
        var product2Id = Guid.NewGuid();
        repo.SupplierProducts.Add(new SupplierProduct
        {
            Id = Guid.NewGuid(),
            SupplierId = supplier.Id,
            ProductId = product1Id,
            Status = SupplierProductStatus.Active
        });
        repo.SupplierProducts.Add(new SupplierProduct
        {
            Id = Guid.NewGuid(),
            SupplierId = supplier.Id,
            ProductId = product2Id,
            Status = SupplierProductStatus.Active
        });

        var command = new AssignSuppliersToBranchCommand
        {
            BranchId = branchId,
            SupplierIds = new List<Guid> { supplier.Id }
        };

        // ACT
        var result = await service.AssignSuppliersToBranchAsync(command);

        // ASSERT
        Assert.Single(result);
        Assert.Equal(2, repo.BranchProducts.Count);
        Assert.Contains(repo.BranchProducts, bp => bp.BranchId == branchId && bp.ProductId == product1Id && bp.Status == "Active");
        Assert.Contains(repo.BranchProducts, bp => bp.BranchId == branchId && bp.ProductId == product2Id && bp.Status == "Active");
        // Ensure no dummy BranchStocks are created
        Assert.Empty(repo.BranchStocks);
    }

    [Fact]
    public async Task GetBranchAssignmentsAsync_WithVariousFilters_ReturnsExpected()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var suppId = Guid.NewGuid();
        var bId = Guid.NewGuid();
        repo.BranchAssignments.Add(new SupplierBranchAssignment
        {
            SupplierId = suppId,
            BranchId = bId,
            Status = SupplierStatus.Active
        });

        // 1. Filter status Active
        var activeRes = await service.GetBranchAssignmentsAsync(new SupplierBranchAssignmentQueryFilter { Status = "Active" });
        Assert.Single(activeRes.Items);

        // 2. Filter status Inactive
        var inactiveRes = await service.GetBranchAssignmentsAsync(new SupplierBranchAssignmentQueryFilter { Status = "Inactive" });
        Assert.Empty(inactiveRes.Items);

        // 3. Filter status default
        var defaultRes = await service.GetBranchAssignmentsAsync(new SupplierBranchAssignmentQueryFilter { Status = "All" });
        Assert.Single(defaultRes.Items);
    }

    [Fact]
    public async Task AssignSupplierToBranchesAsync_ValidationsAndSuccess()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantContext = new FakeTenantContext();
        tenantContext.SetRole("STORE_OWNER");
        var service = new SupplierService(repo, uow, tenantContext);

        var suppId = Guid.NewGuid();
        var branch1 = Guid.NewGuid();
        var branch2 = Guid.NewGuid();

        // 1. Supplier not found -> NotFoundException
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.AssignSupplierToBranchesAsync(new AssignSupplierToBranchesCommand { SupplierId = suppId, BranchIds = new List<Guid> { branch1 } }));

        // Add supplier
        var supp = new Supplier { Id = suppId, Code = "SUP-01", Name = "Supplier 1", Status = SupplierStatus.Active };
        await repo.AddAsync(supp);

        // 2. Empty branch ids -> returns empty list
        var emptyResult = await service.AssignSupplierToBranchesAsync(new AssignSupplierToBranchesCommand { SupplierId = suppId, BranchIds = new List<Guid>() });
        Assert.Empty(emptyResult);

        // 3. Valid branch ids -> creates assignments
        var validResult = await service.AssignSupplierToBranchesAsync(new AssignSupplierToBranchesCommand { SupplierId = suppId, BranchIds = new List<Guid> { branch1, branch2 } });
        Assert.Equal(2, validResult.Count);
        Assert.Equal(2, repo.BranchAssignments.Count);
    }

    [Fact]
    public async Task AssignSuppliersToBranchAsync_ValidationBranches()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantContext = new FakeTenantContext();
        tenantContext.SetRole("STORE_OWNER");
        var service = new SupplierService(repo, uow, tenantContext);

        // 1. Empty branch ID -> BusinessException
        await Assert.ThrowsAsync<BusinessException>(() =>
            service.AssignSuppliersToBranchAsync(new AssignSuppliersToBranchCommand { BranchId = Guid.Empty }));

        var branchId = Guid.NewGuid();

        // 2. Branch not found -> NotFoundException
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.AssignSuppliersToBranchAsync(new AssignSuppliersToBranchCommand { BranchId = branchId }));

        // Add inactive branch
        repo.Branches.Add(new MT_GRMS.Domain.Entities.SaaS.Branch { Id = branchId, BranchCode = "BR-01", Name = "Branch 1", IsActive = false });

        // 3. Branch inactive -> BusinessException
        await Assert.ThrowsAsync<BusinessException>(() =>
            service.AssignSuppliersToBranchAsync(new AssignSuppliersToBranchCommand { BranchId = branchId }));

        // Make branch active
        repo.Branches[0].IsActive = true;

        // 4. Empty supplier IDs -> BusinessException
        await Assert.ThrowsAsync<BusinessException>(() =>
            service.AssignSuppliersToBranchAsync(new AssignSuppliersToBranchCommand { BranchId = branchId, SupplierIds = new List<Guid>() }));

        var suppId = Guid.NewGuid();

        // 5. Supplier not found -> NotFoundException
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.AssignSuppliersToBranchAsync(new AssignSuppliersToBranchCommand { BranchId = branchId, SupplierIds = new List<Guid> { suppId } }));

        // Add inactive supplier
        var supp = new Supplier { Id = suppId, Code = "SUP-INACT", Name = "Inactive Supp", Status = SupplierStatus.Inactive };
        await repo.AddAsync(supp);

        // 6. Supplier inactive -> BusinessException
        await Assert.ThrowsAsync<BusinessException>(() =>
            service.AssignSuppliersToBranchAsync(new AssignSuppliersToBranchCommand { BranchId = branchId, SupplierIds = new List<Guid> { suppId } }));

        // 7. Valid supplier with Items
        supp.Status = SupplierStatus.Active;
        var cmd = new AssignSuppliersToBranchCommand
        {
            BranchId = branchId,
            Items = new List<AssignSupplierToBranchItemDto>
            {
                new() { SupplierId = suppId, DeliveryDays = new List<string> { "Monday", "Wednesday" } }
            }
        };
        var res = await service.AssignSuppliersToBranchAsync(cmd);
        Assert.Single(res);
    }

    [Fact]
    public async Task BranchAssignment_DeliveryDaysAndCustomerLink_ShouldWork()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantContext = new FakeTenantContext();
        tenantContext.SetRole("STORE_OWNER");
        var service = new SupplierService(repo, uow, tenantContext);

        var suppId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var supp = new Supplier { Id = suppId, Code = "SUP-02", Name = "Supplier 2", Status = SupplierStatus.Active };
        await repo.AddAsync(supp);

        // UpdateBranchAssignmentDeliveryDaysAsync not found
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.UpdateBranchAssignmentDeliveryDaysAsync(suppId, branchId, new UpdateSupplierBranchAssignmentDeliveryDaysRequest { DeliveryDays = new List<string> { "Monday" } }));

        // Add assignment
        var assign = new SupplierBranchAssignment { SupplierId = suppId, BranchId = branchId, Status = SupplierStatus.Active };
        repo.BranchAssignments.Add(assign);

        var updatedDays = await service.UpdateBranchAssignmentDeliveryDaysAsync(suppId, branchId, new UpdateSupplierBranchAssignmentDeliveryDaysRequest { DeliveryDays = new List<string> { "Monday", "Friday" } });
        Assert.NotNull(updatedDays);

        // Link customer not found
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.LinkCustomerAsync(Guid.NewGuid(), new LinkCustomerRequest { CustomerId = Guid.NewGuid() }));

        // Link customer success
        var customerId = Guid.NewGuid();
        var linked = await service.LinkCustomerAsync(suppId, new LinkCustomerRequest { CustomerId = customerId });
        Assert.Equal(customerId, linked.LinkedCustomerId);

        // Unassign branch
        await service.UnassignSupplierBranchAsync(suppId, branchId);
        Assert.Empty(repo.BranchAssignments);
    }

    [Fact]
    public async Task GetSuppliersForProduct_SearchSuggestions_Transactions()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantContext = new FakeTenantContext();
        tenantContext.SetRole("STORE_OWNER");
        var service = new SupplierService(repo, uow, tenantContext);

        var pId = Guid.NewGuid();

        // Product not found
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.GetSuppliersForProductAsync(pId));

        // Add product
        repo.Products.Add(new MT_GRMS.Domain.Entities.Catalog.Product { Id = pId, ProductName = "Milk", SKU = "MILK-01" });
        var suppliers = await service.GetSuppliersForProductAsync(pId, onlyActive: true);
        Assert.Empty(suppliers);

        // Search suggestions with whitespace
        var emptySug = await service.GetSearchSuggestionsAsync("   ");
        Assert.NotNull(emptySug);

        // Transactions not found
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.GetTransactionsAsync(Guid.NewGuid()));

        // Transactions found
        var suppId = Guid.NewGuid();
        var supp = new Supplier { Id = suppId, Code = "S01", Name = "Supp One", Status = SupplierStatus.Active };
        await repo.AddAsync(supp);
        var txs = await service.GetTransactionsAsync(suppId);
        Assert.NotNull(txs);
        Assert.Empty(txs.Items);
    }

    [Fact]
    public async Task DeleteSupplierAsync_ShouldEnforceRole_NotFound_AndHistoryRules()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantContext = new FakeTenantContext();
        var service = new SupplierService(repo, uow, tenantContext);

        var suppId = Guid.NewGuid();
        var supp = new Supplier { Id = suppId, Code = "SUP-DEL", Name = "Supplier To Delete", CurrentDebt = 0 };
        await repo.AddAsync(supp);

        // 1. Role check: Cashier forbidden
        tenantContext.SetRole("CASHIER");
        var exForbidden = await Assert.ThrowsAsync<BusinessException>(() => service.DeleteSupplierAsync(suppId));
        Assert.Equal("FORBIDDEN", exForbidden.ErrorCode);

        // 2. Owner role: Not found
        tenantContext.SetRole("STORE_OWNER");
        await Assert.ThrowsAsync<NotFoundException>(() => service.DeleteSupplierAsync(Guid.NewGuid()));

        // 3. Current debt > 0: BusinessException
        supp.CurrentDebt = 500_000m;
        var exDebt = await Assert.ThrowsAsync<BusinessException>(() => service.DeleteSupplierAsync(suppId));
        Assert.Equal("SUPPLIER_HAS_HISTORY", exDebt.ErrorCode);

        // 4. Ledger history > 0: BusinessException
        supp.CurrentDebt = 0m;
        await repo.AddLedgerAsync(new SupplierAPLedger
        {
            Id = Guid.NewGuid(),
            SupplierId = suppId,
            TransactionDate = DateTime.UtcNow,
            DocType = APDocType.PurchaseInvoice,
            DocNo = "INV-001",
            Amount = 1_000_000m
        });
        var exLedger = await Assert.ThrowsAsync<BusinessException>(() => service.DeleteSupplierAsync(suppId));
        Assert.Equal("SUPPLIER_HAS_HISTORY", exLedger.ErrorCode);

        // 5. Clean supplier: Successful deletion
        var cleanId = Guid.NewGuid();
        var cleanSupp = new Supplier { Id = cleanId, Code = "CLEAN-SUP", Name = "Clean", CurrentDebt = 0 };
        await repo.AddAsync(cleanSupp);

        await service.DeleteSupplierAsync(cleanId);
        Assert.True(cleanSupp.IsDeleted);
        Assert.True(uow.SaveChangesCallCount > 0);
    }

    [Fact]
    public async Task GetDeliveryConfigAsync_ShouldReturnConfig_OrThrowNotFound()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantContext = new FakeTenantContext();
        tenantContext.SetRole("STORE_OWNER");
        var service = new SupplierService(repo, uow, tenantContext);

        // Not found
        await Assert.ThrowsAsync<NotFoundException>(() => service.GetDeliveryConfigAsync(Guid.NewGuid()));

        // Found
        var suppId = Guid.NewGuid();
        var supp = new Supplier
        {
            Id = suppId,
            Code = "DELIV-SUP",
            Name = "Delivery Supp",
            CutoffTime = "14:00",
            DeliveryWeekdaysMask = 31, // Mon-Fri
            MinOrderQuantity = 5,
            UrgentLeadTimeHours = 4
        };
        await repo.AddAsync(supp);

        var config = await service.GetDeliveryConfigAsync(suppId);
        Assert.NotNull(config);
        Assert.Equal(suppId, config.SupplierId);
        Assert.Equal(5, config.MinOrderQuantity);
        Assert.Equal(4, config.UrgentLeadTimeHours);
    }

    [Fact]
    public async Task ReturnPolicy_Lifecycle_And_Validations()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantContext = new FakeTenantContext();
        tenantContext.SetRole("STORE_OWNER");
        var service = new SupplierService(repo, uow, tenantContext);

        var suppId = Guid.NewGuid();
        var supp = new Supplier { Id = suppId, Code = "RP-SUP", Name = "Return Policy Supplier" };
        await repo.AddAsync(supp);

        // 1. GetReturnPolicy when not found supplier
        await Assert.ThrowsAsync<NotFoundException>(() => service.GetReturnPolicyAsync(Guid.NewGuid()));

        // 2. GetReturnPolicy when no active policy exists: returns default
        var defaultPolicy = await service.GetReturnPolicyAsync(suppId);
        Assert.NotNull(defaultPolicy);
        Assert.True(defaultPolicy.AllowReturn);
        Assert.Equal("REDUCE_PAYABLE", defaultPolicy.DefaultResolutionType);

        // 3. Validation errors on UpsertReturnPolicyAsync
        // Null or empty AllowedReturnTypes
        await Assert.ThrowsAsync<BusinessException>(() => service.UpsertReturnPolicyAsync(suppId, new UpdateSupplierReturnPolicyCommand
        {
            AllowedReturnTypes = []
        }));

        // Null or empty AllowedResolutionTypes
        await Assert.ThrowsAsync<BusinessException>(() => service.UpsertReturnPolicyAsync(suppId, new UpdateSupplierReturnPolicyCommand
        {
            AllowedReturnTypes = ["DEFECT"],
            AllowedResolutionTypes = []
        }));

        // DefaultResolutionType not in AllowedResolutionTypes
        await Assert.ThrowsAsync<BusinessException>(() => service.UpsertReturnPolicyAsync(suppId, new UpdateSupplierReturnPolicyCommand
        {
            AllowedReturnTypes = ["DEFECT"],
            AllowedResolutionTypes = ["REFUND"],
            DefaultResolutionType = "EXCHANGE"
        }));

        // CostShareEnabled true but StoreCostSharePercent null
        await Assert.ThrowsAsync<BusinessException>(() => service.UpsertReturnPolicyAsync(suppId, new UpdateSupplierReturnPolicyCommand
        {
            AllowedReturnTypes = ["DEFECT"],
            AllowedResolutionTypes = ["REFUND"],
            DefaultResolutionType = "REFUND",
            CostShareEnabled = true,
            StoreCostSharePercent = null
        }));

        // StoreCostSharePercent out of bounds (< 0 or > 100)
        await Assert.ThrowsAsync<BusinessException>(() => service.UpsertReturnPolicyAsync(suppId, new UpdateSupplierReturnPolicyCommand
        {
            AllowedReturnTypes = ["DEFECT"],
            AllowedResolutionTypes = ["REFUND"],
            DefaultResolutionType = "REFUND",
            CostShareEnabled = true,
            StoreCostSharePercent = 120m
        }));

        // Store + Supplier != 100
        await Assert.ThrowsAsync<BusinessException>(() => service.UpsertReturnPolicyAsync(suppId, new UpdateSupplierReturnPolicyCommand
        {
            AllowedReturnTypes = ["DEFECT"],
            AllowedResolutionTypes = ["REFUND"],
            DefaultResolutionType = "REFUND",
            CostShareEnabled = true,
            StoreCostSharePercent = 40m,
            SupplierCostSharePercent = 40m
        }));

        // CostShareByCategoryEnabled validation: empty category
        var catId1 = Guid.NewGuid();
        await Assert.ThrowsAsync<BusinessException>(() => service.UpsertReturnPolicyAsync(suppId, new UpdateSupplierReturnPolicyCommand
        {
            AllowedReturnTypes = ["DEFECT"],
            AllowedResolutionTypes = ["REFUND"],
            DefaultResolutionType = "REFUND",
            CostShareEnabled = true,
            CostShareByCategoryEnabled = true,
            StoreCostSharePercent = 30m,
            SupplierCostSharePercent = 70m,
            CategoryCostShares = [
                new SupplierReturnPolicyCategoryCostShareDto { CategoryId = Guid.Empty, StoreCostSharePercent = 50, SupplierCostSharePercent = 50 }
            ]
        }));

        // Duplicate category IDs
        await Assert.ThrowsAsync<BusinessException>(() => service.UpsertReturnPolicyAsync(suppId, new UpdateSupplierReturnPolicyCommand
        {
            AllowedReturnTypes = ["DEFECT"],
            AllowedResolutionTypes = ["REFUND"],
            DefaultResolutionType = "REFUND",
            CostShareEnabled = true,
            CostShareByCategoryEnabled = true,
            StoreCostSharePercent = 30m,
            SupplierCostSharePercent = 70m,
            CategoryCostShares = [
                new SupplierReturnPolicyCategoryCostShareDto { CategoryId = catId1, StoreCostSharePercent = 50, SupplierCostSharePercent = 50 },
                new SupplierReturnPolicyCategoryCostShareDto { CategoryId = catId1, StoreCostSharePercent = 50, SupplierCostSharePercent = 50 }
            ]
        }));

        // Invalid sum in category
        await Assert.ThrowsAsync<BusinessException>(() => service.UpsertReturnPolicyAsync(suppId, new UpdateSupplierReturnPolicyCommand
        {
            AllowedReturnTypes = ["DEFECT"],
            AllowedResolutionTypes = ["REFUND"],
            DefaultResolutionType = "REFUND",
            CostShareEnabled = true,
            CostShareByCategoryEnabled = true,
            StoreCostSharePercent = 30m,
            SupplierCostSharePercent = 70m,
            CategoryCostShares = [
                new SupplierReturnPolicyCategoryCostShareDto { CategoryId = catId1, StoreCostSharePercent = 50, SupplierCostSharePercent = 40 }
            ]
        }));

        // 4. Successful insert of new ReturnPolicy with categories
        var catId2 = Guid.NewGuid();
        var upsertCmd = new UpdateSupplierReturnPolicyCommand
        {
            AllowReturn = true,
            AllowedReturnTypes = ["DEFECT", "EXPIRED"],
            AllowedResolutionTypes = ["REFUND", "EXCHANGE"],
            DefaultResolutionType = "REFUND",
            CostShareEnabled = true,
            CostShareByCategoryEnabled = true,
            StoreCostSharePercent = 30m,
            SupplierCostSharePercent = 70m,
            CostShareBase = "REPLACEMENT_VALUE",
            CategoryCostShares = [
                new SupplierReturnPolicyCategoryCostShareDto { CategoryId = catId1, StoreCostSharePercent = 40, SupplierCostSharePercent = 60 },
                new SupplierReturnPolicyCategoryCostShareDto { CategoryId = catId2, StoreCostSharePercent = 20, SupplierCostSharePercent = 80 }
            ],
            Notes = "Custom policy notes"
        };

        var policyResult = await service.UpsertReturnPolicyAsync(suppId, upsertCmd);
        Assert.NotNull(policyResult);
        Assert.Equal("REFUND", policyResult.DefaultResolutionType);
        Assert.Equal(2, policyResult.CategoryCostShares.Count);

        // 5. GetReturnPolicyAsync now returns the configured policy
        var fetchedPolicy = await service.GetReturnPolicyAsync(suppId);
        Assert.NotNull(fetchedPolicy);
        Assert.Equal("REFUND", fetchedPolicy.DefaultResolutionType);
        Assert.Equal(2, fetchedPolicy.CategoryCostShares.Count);

        // 6. Update existing policy to turn off category cost shares
        upsertCmd.CostShareByCategoryEnabled = false;
        var updatedPolicy = await service.UpsertReturnPolicyAsync(suppId, upsertCmd);
        Assert.False(updatedPolicy.CostShareByCategoryEnabled);
        Assert.Empty(updatedPolicy.CategoryCostShares);
    }

    [Fact]
    public async Task APLedger_And_AssignedBranches_Lifecycle()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantContext = new FakeTenantContext();
        tenantContext.SetRole("STORE_OWNER");
        var service = new SupplierService(repo, uow, tenantContext);

        var suppId = Guid.NewGuid();
        var supp = new Supplier
        {
            Id = suppId,
            Code = "SUP-LEDGER",
            Name = "Ledger Supplier",
            CurrentDebt = 1_500_000m,
            OverdueDebt = 500_000m,
            CreditLimit = 10_000_000m
        };
        await repo.AddAsync(supp);

        // 1. GetApSummaryAsync
        var summary = await service.GetApSummaryAsync(suppId);
        Assert.Equal(suppId, summary.SupplierId);
        Assert.Equal(1_500_000m, summary.CurrentDebt);
        Assert.Equal(500_000m, summary.OverdueDebt);

        // 2. GetAPLedgerAsync
        await repo.AddLedgerAsync(new SupplierAPLedger
        {
            Id = Guid.NewGuid(),
            SupplierId = suppId,
            TransactionDate = DateTime.UtcNow.AddDays(-1),
            DocType = APDocType.PurchaseInvoice,
            DocNo = "INV-001",
            Amount = 1_000_000m
        });
        await repo.AddLedgerAsync(new SupplierAPLedger
        {
            Id = Guid.NewGuid(),
            SupplierId = suppId,
            TransactionDate = DateTime.UtcNow,
            DocType = APDocType.PaymentVoucher,
            DocNo = "PAY-001",
            Amount = 500_000m
        });

        var ledgerResult = await service.GetAPLedgerAsync(suppId, null, null, 1, 10, default, APDocType.PaymentVoucher);
        Assert.Equal(1, ledgerResult.TotalItems);
        Assert.Equal("PAY-001", ledgerResult.Items[0].DocNo);

        // 3. GetAssignedBranchesAsync & ReplaceAssignedBranchesAsync
        var b1 = Guid.NewGuid();
        var b2 = Guid.NewGuid();
        var assigned = await service.ReplaceAssignedBranchesAsync(suppId, new ReplaceSupplierBranchesCommand
        {
            BranchIds = [b1, b2, b1] // Duplicate b1 should be de-duped
        });
        Assert.Equal(2, assigned.Count);

        var fetchedBranches = await service.GetAssignedBranchesAsync(suppId);
        Assert.Equal(2, fetchedBranches.Count);

        // Replace with empty list
        var emptyAssigned = await service.ReplaceAssignedBranchesAsync(suppId, new ReplaceSupplierBranchesCommand { BranchIds = [] });
        Assert.Empty(emptyAssigned);
    }

    [Fact]
    public async Task LinkCustomerAsync_Success_And_NotFound()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantCtx = new FakeTenantContext();
        var service = new SupplierService(repo, uow, tenantCtx);

        var suppId = Guid.NewGuid();
        var supplier = new Supplier
        {
            Id = suppId,
            TenantId = "tenant_test_01",
            Code = "SUP-LINK-01",
            Name = "NCC Link Test",
            Phone = "0987654321",
            Status = SupplierStatus.Active
        };
        await repo.AddAsync(supplier);

        // 1. Success
        var custId = Guid.NewGuid();
        var res = await service.LinkCustomerAsync(suppId, new LinkCustomerRequest { CustomerId = custId });
        Assert.NotNull(res);
        Assert.Equal(custId, res.LinkedCustomerId);

        // 2. Not found
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.LinkCustomerAsync(Guid.NewGuid(), new LinkCustomerRequest { CustomerId = custId }));
    }

    [Fact]
    public async Task UpdateBranchAssignmentStatusAsync_InactiveRequiresReason_ActiveClearsReason()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantCtx = new FakeTenantContext();
        var service = new SupplierService(repo, uow, tenantCtx);

        var suppId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var assignment = new SupplierBranchAssignment
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant_test_01",
            SupplierId = suppId,
            BranchId = branchId,
            Status = SupplierStatus.Active
        };
        repo.BranchAssignments.Add(assignment);

        // 1. Inactive without reason throws INACTIVE_REASON_REQUIRED
        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.UpdateBranchAssignmentStatusAsync(suppId, branchId, new UpdateSupplierBranchAssignmentStatusRequest
            {
                Status = SupplierStatus.Inactive,
                Reason = null
            }));
        Assert.Equal("INACTIVE_REASON_REQUIRED", ex.ErrorCode);

        // 2. Inactive with reason succeeds
        var resInactive = await service.UpdateBranchAssignmentStatusAsync(suppId, branchId, new UpdateSupplierBranchAssignmentStatusRequest
        {
            Status = SupplierStatus.Inactive,
            Reason = "Tạm ngưng cung cấp cho chi nhánh này"
        });
        Assert.Equal("Inactive", resInactive.Status);
        Assert.Equal("Tạm ngưng cung cấp cho chi nhánh này", resInactive.InactiveReason);

        // 3. Active again clears reason
        var resActive = await service.UpdateBranchAssignmentStatusAsync(suppId, branchId, new UpdateSupplierBranchAssignmentStatusRequest
        {
            Status = SupplierStatus.Active
        });
        Assert.Equal("Active", resActive.Status);
        Assert.Null(resActive.InactiveReason);

        // 4. Not found throws NotFoundException
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.UpdateBranchAssignmentStatusAsync(suppId, Guid.NewGuid(), new UpdateSupplierBranchAssignmentStatusRequest { Status = SupplierStatus.Active }));
    }

    [Fact]
    public async Task UpdateBranchAssignmentDeliveryDaysAsync_Success_And_NotFound()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantCtx = new FakeTenantContext();
        var service = new SupplierService(repo, uow, tenantCtx);

        var suppId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var supplier = new Supplier
        {
            Id = suppId,
            TenantId = "tenant_test_01",
            Code = "SUP-DAYS-01",
            Name = "NCC Giao Hang",
            Phone = "0988111222",
            Status = SupplierStatus.Active
        };
        await repo.AddAsync(supplier);

        var assignment = new SupplierBranchAssignment
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant_test_01",
            SupplierId = suppId,
            BranchId = branchId,
            Status = SupplierStatus.Active
        };
        repo.BranchAssignments.Add(assignment);

        // 1. Success updating delivery days
        var res = await service.UpdateBranchAssignmentDeliveryDaysAsync(suppId, branchId, new UpdateSupplierBranchAssignmentDeliveryDaysRequest
        {
            DeliveryDays = ["Mon", "Wed"]
        });
        Assert.NotNull(res);
        Assert.Contains("T2", res.DeliveryDaysDisplay);

        // 2. Not found
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.UpdateBranchAssignmentDeliveryDaysAsync(suppId, Guid.NewGuid(), new UpdateSupplierBranchAssignmentDeliveryDaysRequest { DeliveryDays = ["Mon"] }));
    }

    [Fact]
    public async Task UnassignSupplierBranchAsync_RemovesAssignment()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantCtx = new FakeTenantContext();
        var service = new SupplierService(repo, uow, tenantCtx);

        var suppId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var assignment = new SupplierBranchAssignment
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant_test_01",
            SupplierId = suppId,
            BranchId = branchId,
            Status = SupplierStatus.Active
        };
        repo.BranchAssignments.Add(assignment);

        await service.UnassignSupplierBranchAsync(suppId, branchId);
        Assert.Empty(repo.BranchAssignments);
    }

    [Fact]
    public async Task UpdateSupplier_NarrowToService_WhenPurchaseInvoiceExists_ThrowsBusinessException()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantCtx = new FakeTenantContext();
        var service = new SupplierService(repo, uow, tenantCtx);

        var suppId = Guid.NewGuid();
        var supplier = new Supplier
        {
            Id = suppId,
            TenantId = "tenant_test_01",
            Code = "SUP-NARROW",
            Name = "NCC Narrow Test",
            Phone = "0988111222",
            SupplierType = SupplierType.Both,
            Status = SupplierStatus.Active
        };
        await repo.AddAsync(supplier);

        // Add PurchaseInvoice ledger
        repo.Ledgers.Add(new SupplierAPLedger
        {
            Id = Guid.NewGuid(),
            SupplierId = suppId,
            DocType = APDocType.PurchaseInvoice,
            Amount = 100000m
        });

        var cmd = new UpdateSupplierCommand
        {
            Name = "NCC Narrow Test",
            Phone = "0988111222",
            Email = "narrow@supplier.vn",
            SupplierType = SupplierType.Service
        };

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.UpdateSupplierAsync(suppId, cmd));
        Assert.Equal("INVALID_SUPPLIER_TYPE_NARROWING", ex.ErrorCode);
    }

    [Fact]
    public async Task SupplierService_NotFound_Scenarios_ThrowNotFoundException()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantCtx = new FakeTenantContext();
        var service = new SupplierService(repo, uow, tenantCtx);

        var nonexistentId = Guid.NewGuid();

        // 1. UpdateSupplierAsync
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.UpdateSupplierAsync(nonexistentId, new UpdateSupplierCommand { Name = "X", Phone = "0909123456", Email = "x@supplier.vn" }));

        // 2. GetByIdAsync returns null
        var notFound = await service.GetByIdAsync(nonexistentId);
        Assert.Null(notFound);

        // 3. RecordAPTransactionAsync
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.RecordAPTransactionAsync(new RecordAPTransactionCommand
            {
                SupplierId = nonexistentId,
                Amount = 10000m,
                DocType = APDocType.PurchaseInvoice,
                Direction = 1
            }));
    }

    [Fact]
    public async Task RecordAPPayment_WhenCurrentDebtIsZero_ThrowsBusinessException_AP_NO_DEBT()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantCtx = new FakeTenantContext();
        var service = new SupplierService(repo, uow, tenantCtx);

        var suppId = Guid.NewGuid();
        var supplier = new Supplier
        {
            Id = suppId,
            TenantId = "tenant_test_01",
            Code = "SUP-NODEBT",
            Name = "NCC Zero Debt",
            Phone = "0988111222",
            CurrentDebt = 0m,
            Status = SupplierStatus.Active
        };
        await repo.AddAsync(supplier);

        var cmd = new RecordAPTransactionCommand
        {
            SupplierId = suppId,
            Amount = 50000m,
            DocType = APDocType.PaymentVoucher,
            Direction = -1
        };

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.RecordAPTransactionAsync(cmd));
        Assert.Equal("AP_NO_DEBT", ex.ErrorCode);
    }

    [Fact]
    public async Task UpdateDeliveryConfig_WithBlackoutDates_PersistsAndMapsProperly()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantCtx = new FakeTenantContext();
        var service = new SupplierService(repo, uow, tenantCtx);

        var suppId = Guid.NewGuid();
        var supplier = new Supplier
        {
            Id = suppId,
            TenantId = "tenant_test_01",
            Code = "SUP-BO",
            Name = "NCC Blackout",
            Phone = "0988111222",
            Status = SupplierStatus.Active
        };
        await repo.AddAsync(supplier);

        var cmd = new UpdateSupplierDeliveryConfigCommand
        {
            DeliveryDays = ["Mon", "Tue", "Wed"],
            CutoffDayOffset = 1,
            CutoffTime = "17:00",
            MinOrderQuantity = 5,
            BlackoutDates = new List<SupplierBlackoutDateDto>
            {
                new()
                {
                    StartDate = new DateTime(2026, 12, 25),
                    EndDate = new DateTime(2026, 12, 26),
                    Reason = "Nghỉ lễ Giáng sinh",
                    IsRecurringAnnual = true
                }
            }
        };

        var res = await service.UpdateDeliveryConfigAsync(suppId, cmd);
        Assert.NotNull(res);
        Assert.Single(repo.BlackoutDates);

        // Verify GetByIdAsync maps BlackoutDates properly
        var fetched = await service.GetByIdAsync(suppId);
        Assert.NotNull(fetched);
        Assert.Single(fetched.BlackoutDates);
        Assert.Equal("Nghỉ lễ Giáng sinh", fetched.BlackoutDates[0].Reason);
    }

    [Fact]
    public async Task UpdateDeliveryDaysAsync_InvalidDayNames_ThrowsBusinessException()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantCtx = new FakeTenantContext();
        var service = new SupplierService(repo, uow, tenantCtx);

        var suppId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var assignment = new SupplierBranchAssignment
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant_test_01",
            SupplierId = suppId,
            BranchId = branchId,
            Status = SupplierStatus.Active
        };
        repo.BranchAssignments.Add(assignment);

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.UpdateBranchAssignmentDeliveryDaysAsync(suppId, branchId, new UpdateSupplierBranchAssignmentDeliveryDaysRequest
            {
                DeliveryDays = ["NonExistentDay"]
            }));
        Assert.Contains("ít nhất 1 ngày", ex.Message);
    }

    [Fact]
    public async Task GetDeliveryConfigAsync_InvalidJson_FallsBackToMask()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantCtx = new FakeTenantContext();
        var service = new SupplierService(repo, uow, tenantCtx);

        var suppId = Guid.NewGuid();
        var supplier = new Supplier
        {
            Id = suppId,
            TenantId = "tenant_test_01",
            Name = "NCC Test Fallback",
            Status = SupplierStatus.Active,
            DeliveryDaysJson = "{INVALID_JSON}",
            DeliveryWeekdaysMask = 2 // Tuesday
        };
        repo.Suppliers.Add(supplier);

        var config = await service.GetDeliveryConfigAsync(suppId);
        Assert.NotNull(config);
        Assert.Contains("Tue", config.DeliveryDays);
    }

    [Fact]
    public async Task GetSupplierProductsAsync_SupplierNotFound_ThrowsNotFoundException()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantCtx = new FakeTenantContext();
        var service = new SupplierService(repo, uow, tenantCtx);

        var nonExistentId = Guid.NewGuid();
        var filter = new SupplierProductQueryFilter();

        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.GetSupplierProductsAsync(nonExistentId, filter));
    }

    [Fact]
    public async Task GetApSummaryAsync_CalculatesAllAgingBucketsAndSyncsOverdueDebt()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var today = DateTime.UtcNow.Date;
        var supplier = new Supplier
        {
            Id = Guid.NewGuid(),
            Code = "SUP-AGE-01",
            Name = "NCC Tuổi Nợ",
            Phone = "0901234567",
            PaymentTermDays = 10,
            CurrentDebt = 15_000_000m,
            OverdueDebt = 0m
        };
        await repo.AddAsync(supplier);

        // 5 open invoices across all 5 buckets:
        // GRN-OVER90: due 100 days ago -> >90 (1M)
        // GRN-61-90: due 75 days ago -> 61-90 (2M)
        // GRN-31-60: due 45 days ago -> 31-60 (3M)
        // GRN-1-30: explicit GRN PaymentDueDate = 15 days ago (overrides PaymentTermDays) -> 1-30 (4M)
        // GRN-CURR: tx 2 days ago + term 10 -> due in 8 days -> Current (5M)
        repo.ConfirmedGrnDueDates["GRN-1-30"] = today.AddDays(-15);

        await repo.AddLedgerAsync(new SupplierAPLedger
        {
            Id = Guid.NewGuid(),
            SupplierId = supplier.Id,
            DocType = APDocType.PurchaseInvoice,
            DocNo = "GRN-OVER90",
            TransactionDate = today.AddDays(-110),
            Amount = 1_000_000m,
            Direction = 1,
            BalanceAfter = 1_000_000m,
            IdempotencyKey = "GRN-OVER90"
        });
        await repo.AddLedgerAsync(new SupplierAPLedger
        {
            Id = Guid.NewGuid(),
            SupplierId = supplier.Id,
            DocType = APDocType.PurchaseInvoice,
            DocNo = "GRN-61-90",
            TransactionDate = today.AddDays(-85),
            Amount = 2_000_000m,
            Direction = 1,
            BalanceAfter = 3_000_000m,
            IdempotencyKey = "GRN-61-90"
        });
        await repo.AddLedgerAsync(new SupplierAPLedger
        {
            Id = Guid.NewGuid(),
            SupplierId = supplier.Id,
            DocType = APDocType.PurchaseInvoice,
            DocNo = "GRN-31-60",
            TransactionDate = today.AddDays(-55),
            Amount = 3_000_000m,
            Direction = 1,
            BalanceAfter = 6_000_000m,
            IdempotencyKey = "GRN-31-60"
        });
        await repo.AddLedgerAsync(new SupplierAPLedger
        {
            Id = Guid.NewGuid(),
            SupplierId = supplier.Id,
            DocType = APDocType.PurchaseInvoice,
            DocNo = "GRN-1-30",
            TransactionDate = today.AddDays(-2), // without explicit due date this would be Current
            Amount = 4_000_000m,
            Direction = 1,
            BalanceAfter = 10_000_000m,
            IdempotencyKey = "GRN-1-30"
        });
        await repo.AddLedgerAsync(new SupplierAPLedger
        {
            Id = Guid.NewGuid(),
            SupplierId = supplier.Id,
            DocType = APDocType.PurchaseInvoice,
            DocNo = "GRN-CURR",
            TransactionDate = today.AddDays(-2),
            Amount = 5_000_000m,
            Direction = 1,
            BalanceAfter = 15_000_000m,
            IdempotencyKey = "GRN-CURR"
        });

        var summary = await service.GetApSummaryAsync(supplier.Id);

        Assert.Equal(15_000_000m, summary.CurrentDebt);
        Assert.Equal(10_000_000m, summary.OverdueDebt);
        Assert.Equal(10_000_000m, supplier.OverdueDebt);
        Assert.Equal(5_000_000m, summary.Aging.Current);
        Assert.Equal(4_000_000m, summary.Aging.Days1To30);
        Assert.Equal(3_000_000m, summary.Aging.Days31To60);
        Assert.Equal(2_000_000m, summary.Aging.Days61To90);
        Assert.Equal(1_000_000m, summary.Aging.Over90Days);
        Assert.Equal(10_000_000m, summary.Aging.TotalOverdue);
        Assert.Equal(15_000_000m, summary.Aging.TotalDebt);
    }

    [Fact]
    public async Task RecordAPTransactionAsync_PaymentSettlesOldestOverdueFirstViaFifo()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var today = DateTime.UtcNow.Date;
        var supplier = new Supplier
        {
            Id = Guid.NewGuid(),
            Code = "SUP-FIFO-01",
            Name = "NCC FIFO",
            Phone = "0909876543",
            PaymentTermDays = 10,
            CurrentDebt = 5_000_000m,
            OverdueDebt = 3_000_000m
        };
        await repo.AddAsync(supplier);

        // Oldest invoice: overdue 45 days (3M)
        await repo.AddLedgerAsync(new SupplierAPLedger
        {
            Id = Guid.NewGuid(),
            SupplierId = supplier.Id,
            DocType = APDocType.PurchaseInvoice,
            DocNo = "GRN-OLD",
            TransactionDate = today.AddDays(-55),
            Amount = 3_000_000m,
            Direction = 1,
            BalanceAfter = 3_000_000m,
            IdempotencyKey = "GRN-OLD"
        });
        // Newer invoice: current (2M)
        await repo.AddLedgerAsync(new SupplierAPLedger
        {
            Id = Guid.NewGuid(),
            SupplierId = supplier.Id,
            DocType = APDocType.PurchaseInvoice,
            DocNo = "GRN-NEW",
            TransactionDate = today.AddDays(-1),
            Amount = 2_000_000m,
            Direction = 1,
            BalanceAfter = 5_000_000m,
            IdempotencyKey = "GRN-NEW"
        });

        // Pay 2M -> reduces 31-60 overdue bucket from 3M down to 1M
        await service.RecordAPTransactionAsync(new RecordAPTransactionCommand
        {
            SupplierId = supplier.Id,
            DocType = APDocType.PaymentVoucher,
            Amount = 2_000_000m,
            Direction = -1,
            PaymentMethod = "BANK_TRANSFER",
            ReferenceNo = "FT-FIFO-01",
            Description = "Thanh toán đợt 1",
            IdempotencyKey = "PAY-FIFO-01"
        });

        Assert.Equal(3_000_000m, supplier.CurrentDebt);
        Assert.Equal(1_000_000m, supplier.OverdueDebt);

        var summary = await service.GetApSummaryAsync(supplier.Id);
        Assert.Equal(2_000_000m, summary.Aging.Current);
        Assert.Equal(1_000_000m, summary.Aging.Days31To60);
        Assert.Equal(1_000_000m, summary.Aging.TotalOverdue);
    }

    [Fact]
    public async Task GetByIdAsync_NonOwner_MasksCurrentAndOverdueDebt()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantCtx = new FakeTenantContext { CurrentRole = "STAFF", CurrentBranchId = Guid.NewGuid() };
        var service = new SupplierService(repo, uow, tenantCtx);

        var supplier = new Supplier
        {
            Id = Guid.NewGuid(),
            Code = "SUP-MASK-01",
            Name = "NCC Masked",
            Phone = "0911222333",
            CurrentDebt = 4_000_000m,
            OverdueDebt = 1_500_000m
        };
        await repo.AddAsync(supplier);

        var dto = await service.GetByIdAsync(supplier.Id);

        Assert.NotNull(dto);
        Assert.Equal(0m, dto.CurrentDebt);
        Assert.Equal(0m, dto.OverdueDebt);
    }
}



