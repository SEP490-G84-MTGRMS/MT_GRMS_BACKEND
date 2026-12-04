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
        public Task<string?> GetDeletionBlockReasonAsync(Guid supplierId, CancellationToken cancellationToken = default)
            => Task.FromResult<string?>(Ledgers.Any(l => l.SupplierId == supplierId) ? "Nhà cung cấp đã có lịch sử công nợ." : null);

        public Task<bool> ExistsByPhoneAsync(string phone, Guid? branchId, Guid? excludeSupplierId = null, CancellationToken cancellationToken = default)
            => Task.FromResult(Suppliers.Any(s => !s.IsDeleted && s.BranchId == branchId && s.Id != excludeSupplierId && MT_GRMS.Domain.Common.VietnamPhoneNumber.Normalize(s.Phone) == MT_GRMS.Domain.Common.VietnamPhoneNumber.Normalize(phone)));
        public Task<bool> ExistsByTaxCodeInBranchAsync(string taxCode, Guid? branchId, Guid? excludeSupplierId = null, CancellationToken cancellationToken = default)
            => Task.FromResult(Suppliers.Any(s => !s.IsDeleted && s.BranchId == branchId && s.Id != excludeSupplierId && s.TaxCode == taxCode));

        public Task<bool> IsActiveBranchAsync(Guid branchId, CancellationToken cancellationToken = default) => Task.FromResult(branchId != Guid.Empty);

        public List<Supplier> Suppliers { get; } = new();
        public List<SupplierDebtHistory> Ledgers { get; } = new();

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
            return Task.FromResult(supplier);
        }

        public Task<bool> ExistsByCodeAsync(string code, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Suppliers.Any(s => s.Code.Equals(code, StringComparison.OrdinalIgnoreCase) && !s.IsDeleted));
        }

        public bool CreationLockAcquired { get; private set; }
        public bool CodeReadUnderLock { get; private set; }
        public Task AcquireCreationLockAsync(CancellationToken cancellationToken = default)
        {
            CreationLockAcquired = true;
            return Task.CompletedTask;
        }

        public Task<int> CountTodayAsync(CancellationToken cancellationToken = default)
        {
            CodeReadUnderLock = CreationLockAcquired;
            return Task.FromResult(Suppliers.Count);
        }

        public Task<(IReadOnlyList<Supplier> Items, int TotalCount)> GetPagedListAsync(
            string? searchTerm,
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
            CancellationToken cancellationToken = default, Guid? branchId = null)
        {
            var query = Suppliers.Where(s => !s.IsDeleted).AsEnumerable();
            if (branchId.HasValue) query = query.Where(s => s.BranchId == branchId);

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

        public Task<SupplierDebtHistory?> GetLedgerByIdempotencyKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Ledgers.FirstOrDefault(l => l.IdempotencyKey == idempotencyKey));
        }

        public Task AddLedgerAsync(SupplierDebtHistory ledger, CancellationToken cancellationToken = default)
        {
            Ledgers.Add(ledger);
            return Task.CompletedTask;
        }

        public Task<(IReadOnlyList<SupplierDebtHistory> Items, int TotalCount)> GetPagedLedgerAsync(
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
            return Task.FromResult(((IReadOnlyList<SupplierDebtHistory>)paged, list.Count));
        }

        public Task<int> CountLedgersByDocNoPrefixAsync(string docNoPrefix, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Ledgers.Count(l => l.DocNo.StartsWith(docNoPrefix, StringComparison.Ordinal)));
        }

        public Dictionary<string, DateTime?> ConfirmedGrnDueDates { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<IReadOnlyList<SupplierDebtHistory>> GetAllLedgersForSupplierAsync(Guid supplierId, CancellationToken cancellationToken = default)
        {
            IReadOnlyList<SupplierDebtHistory> list = Ledgers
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
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Name = "Công ty Thực phẩm Fresh Farm",

            Phone = "0901234567",
            Email = "freshfarm@supplier.vn",

        };

        // ACT
        var result = await service.CreateSupplierAsync(cmd);

        // ASSERT
        Assert.NotNull(result);
        Assert.StartsWith("SUP-", result.Code);
        Assert.True(repo.CodeReadUnderLock);
        Assert.Equal("Công ty Thực phẩm Fresh Farm", result.Name);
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
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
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
    public async Task REQ01_CreateSupplier_EmptyEmail_IsAllowed()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var cmd = new CreateSupplierCommand
        {
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Name = "NCC Thiếu Email",
            Phone = "0912345678",
            Email = "   "
        };

        var result = await service.CreateSupplierAsync(cmd);
        Assert.Null(result.Email);
    }

    [Fact]
    public async Task REQ02_UpdateBasicSupplier_EmptyEmail_ClearsEmail()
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

        var result = await service.UpdateBasicSupplierAsync(suppId, updateCmd);
        Assert.Null(result.Email);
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
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Id = Guid.NewGuid(),
            Code = "SUP-002",
            Name = "NCC Hàng Khai Anh",

            Phone = "0902222222"
        };
        await repo.AddAsync(supplier);

        var updateCmd = new UpdateSupplierCommand
        {
            Name = "NCC Hàng Khai Anh",

            Phone = "0902222222",
            Email = "khaianh@supplier.vn"
        };

        // ACT
        var result = await service.UpdateSupplierAsync(supplier.Id, updateCmd);

        // ASSERT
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
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Id = Guid.NewGuid(),
            Code = "SUP-004",
            Name = "NCC Rau Củ Quả",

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
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Id = Guid.NewGuid(),
            Code = "SUP-005",
            Name = "Công ty Đông Lạnh Frozen Food",

            Status = SupplierStatus.Active,
            Phone = "0905555555"
        };
        await repo.AddAsync(supplier);
        await repo.AddLedgerAsync(new SupplierDebtHistory
        {
            SupplierId = supplier.Id, DocNo = "OPENING", DocType = APDocType.PurchaseInvoice,
            Amount = 15000000, Direction = 1, TransactionDate = DateTime.UtcNow.AddDays(-10)
        });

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
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Id = Guid.NewGuid(),
            Code = "SUP-006",
            Name = "Nhà cung cấp A",

            Phone = "0906666666"
        };
        await repo.AddAsync(supplier);
        await repo.AddLedgerAsync(new SupplierDebtHistory
        {
            SupplierId = supplier.Id, DocNo = "OPENING", DocType = APDocType.PurchaseInvoice,
            Amount = 10000000, Direction = 1, TransactionDate = DateTime.UtcNow.AddDays(-10)
        });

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
        Assert.Equal(15000000, repo.Ledgers.Where(l => l.SupplierId == supplier.Id).Sum(l => l.Amount * l.Direction));
        Assert.Single(repo.Ledgers.Where(l => l.DocNo != "OPENING"));
    }

    [Fact]
    public async Task REQ04_RecordAPTransaction_PaymentVoucher_Overpay_Throws()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var supplier = new Supplier
        {
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Id = Guid.NewGuid(),
            Code = "SUP-PAY-01",
            Name = "NCC Overpay",

            Phone = "0901111222"
        };
        await repo.AddAsync(supplier);
        await repo.AddLedgerAsync(new SupplierDebtHistory
        {
            SupplierId = supplier.Id, DocNo = "OPENING", DocType = APDocType.PurchaseInvoice,
            Amount = 1_000_000, Direction = 1, TransactionDate = DateTime.UtcNow.AddDays(-10)
        });

        var cmd = new RecordAPTransactionCommand
        {
            SupplierId = supplier.Id,
            Amount = 1_500_000,
            Direction = -1,
            DocType = APDocType.PaymentVoucher,
            Description = "Trả vượt",
            PaymentMethod = "CASH",
            PaymentSourceAccountId = Guid.NewGuid(),
            PaymentSourceType = FinanceAccountType.Till,
            IdempotencyKey = "PAY-OVER-1"
        };

        await Assert.ThrowsAsync<BusinessException>(() => service.RecordAPTransactionAsync(cmd));
        Assert.Equal(1_000_000, repo.Ledgers.Where(l => l.SupplierId == supplier.Id).Sum(l => l.Amount * l.Direction));
        Assert.Single(repo.Ledgers);
    }

    [Fact]
    public async Task REQ04_RecordAPTransaction_PaymentVoucher_GeneratesDocNoAndDecreasesDebt()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext(), cashbookService: new Moq.Mock<MT_GRMS.Application.Cashbook.ICashbookService>().Object);

        var supplier = new Supplier
        {
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Id = Guid.NewGuid(),
            Code = "SUP-PAY-02",
            Name = "NCC Pay",

            Phone = "0903333444"
        };
        await repo.AddAsync(supplier);
        await repo.AddLedgerAsync(new SupplierDebtHistory
        {
            SupplierId = supplier.Id, DocNo = "OPENING", DocType = APDocType.PurchaseInvoice,
            Amount = 2_000_000, Direction = 1, TransactionDate = DateTime.UtcNow.AddDays(-10)
        });

        var cmd = new RecordAPTransactionCommand
        {
            SupplierId = supplier.Id,
            Amount = 500_000,
            Direction = -1,
            DocType = APDocType.PaymentVoucher,
            Description = "Thanh toán một phần",
            PaymentMethod = "BANK_TRANSFER",
            PaymentSourceAccountId = Guid.NewGuid(),
            PaymentSourceType = FinanceAccountType.Bank,
            ReferenceNo = "FT001",
            IdempotencyKey = "PAY-OK-1"
        };

        var result = await service.RecordAPTransactionAsync(cmd);

        Assert.StartsWith($"PAY-{DateTime.UtcNow:yyyyMMdd}-", result.DocNo);
        Assert.Equal(1_500_000, result.BalanceAfter);
        Assert.Equal(1_500_000, repo.Ledgers.Where(l => l.SupplierId == supplier.Id).Sum(l => l.Amount * l.Direction));
        Assert.Equal("BANK_TRANSFER", result.PaymentMethod);
        Assert.Equal("FT001", result.ReferenceNo);
        Assert.Single(repo.Ledgers.Where(l => l.DocNo != "OPENING"));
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
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Id = Guid.NewGuid(),
            Code = "SUP-007",
            Name = "Nhà cung cấp B",

            Phone = "0907777777"
        };
        await repo.AddAsync(supplier);
        await repo.AddLedgerAsync(new SupplierDebtHistory
        {
            SupplierId = supplier.Id, DocNo = "OPENING", DocType = APDocType.PurchaseInvoice,
            Amount = 10000000, Direction = 1, TransactionDate = DateTime.UtcNow.AddDays(-10)
        });

        // Đã có transaction trước đó
        await repo.AddLedgerAsync(new SupplierDebtHistory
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
        Assert.Equal(15000000, repo.Ledgers.Where(l => l.SupplierId == supplier.Id).Sum(l => l.Amount * l.Direction));
        Assert.Single(repo.Ledgers.Where(l => l.DocNo != "OPENING")); // Vẫn chỉ có 1 bản ghi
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
    public async Task REQ01_CreateSupplier_WithActiveStatus_PersistsActiveStatus()
    {
        // ARRANGE
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var cmd = new CreateSupplierCommand
        {
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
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
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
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
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Id = suppId,
            Code = "SUP-TAX-01",
            Name = "Công ty TNHH Thuế Mẫu",
            Phone = "0909090909",
            TaxCode = "0100000001",
            Status = SupplierStatus.Active,

        };
        await repo.AddAsync(supplier);
        await repo.AddLedgerAsync(new SupplierDebtHistory
        {
            SupplierId = supplier.Id, DocNo = "OPENING", DocType = APDocType.PurchaseInvoice,
            Amount = 10000000m, Direction = 1, TransactionDate = DateTime.UtcNow.AddDays(-10)
        });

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
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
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
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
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
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Id = suppId,
            Code = "SUP-DEBT-01",
            Name = "NCC Công Nợ Lớn",
            Phone = "0909090909",

        };
        supplier.BranchId = tenantContext.CurrentBranchId;
        await repo.AddAsync(supplier);
        await repo.AddLedgerAsync(new SupplierDebtHistory
        {
            SupplierId = supplier.Id, DocNo = "OPENING", DocType = APDocType.PurchaseInvoice,
            Amount = 500000000m, Direction = 1, TransactionDate = DateTime.UtcNow.AddDays(-10)
        });

        // ACT
        var result = await service.GetByIdAsync(suppId);

        // ASSERT: Employee cannot see debt information (CurrentDebt is masked to 0)
        Assert.NotNull(result);
        Assert.Equal(0m, result.CurrentDebt);
    }

    [Fact]
    public async Task SearchSuggestions_And_Transactions_ShouldWork()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var tenantContext = new FakeTenantContext();
        tenantContext.SetRole("STORE_OWNER");
        var service = new SupplierService(repo, uow, tenantContext);

        // Search suggestions with whitespace
        var emptySug = await service.GetSearchSuggestionsAsync("   ");
        Assert.NotNull(emptySug);

        // Transactions not found
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.GetTransactionsAsync(Guid.NewGuid()));

        // Transactions found
        var suppId = Guid.NewGuid();
        var supp = new Supplier { BranchId = Guid.NewGuid(), Id = suppId, Code = "S01", Name = "Supp One", Status = SupplierStatus.Active };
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
        var supp = new Supplier { Id = suppId, Code = "SUP-DEL", Name = "Supplier To Delete" };
        await repo.AddAsync(supp);

        // 1. Role check: Cashier forbidden
        tenantContext.SetRole("CASHIER");
        var exForbidden = await Assert.ThrowsAsync<BusinessException>(() => service.DeleteSupplierAsync(suppId));
        Assert.Equal("FORBIDDEN", exForbidden.ErrorCode);

        // 2. Owner role: Not found
        tenantContext.SetRole("STORE_OWNER");
        await Assert.ThrowsAsync<NotFoundException>(() => service.DeleteSupplierAsync(Guid.NewGuid()));

        // 3. Current debt > 0: BusinessException
        await repo.AddLedgerAsync(new SupplierDebtHistory { SupplierId = suppId, DocNo = "OPENING", Amount = 500_000m, Direction = 1 });
        var exDebt = await Assert.ThrowsAsync<BusinessException>(() => service.DeleteSupplierAsync(suppId));
        Assert.Equal("SUPPLIER_HAS_HISTORY", exDebt.ErrorCode);

        // 4. Ledger history > 0: BusinessException
        repo.Ledgers.Clear();
        await repo.AddLedgerAsync(new SupplierDebtHistory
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
        var cleanSupp = new Supplier { Id = cleanId, Code = "CLEAN-SUP", Name = "Clean" };
        await repo.AddAsync(cleanSupp);

        await service.DeleteSupplierAsync(cleanId);
        Assert.True(cleanSupp.IsDeleted);
        Assert.True(uow.SaveChangesCallCount > 0);
    }

    [Fact]
    public async Task APLedger_Lifecycle()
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

        };
        await repo.AddAsync(supp);
        await repo.AddLedgerAsync(new SupplierDebtHistory
        {
            SupplierId = supp.Id, DocNo = "OPENING", DocType = APDocType.PurchaseInvoice,
            Amount = 1_500_000m, Direction = 1, TransactionDate = DateTime.UtcNow.AddDays(-10)
        });

        // 1. GetApSummaryAsync
        var summary = await service.GetApSummaryAsync(suppId);
        Assert.Equal(suppId, summary.SupplierId);
        Assert.Equal(1_500_000m, summary.CurrentDebt);
        Assert.Equal(0m, summary.OverdueDebt);

        // 2. GetAPLedgerAsync
        await repo.AddLedgerAsync(new SupplierDebtHistory
        {
            Id = Guid.NewGuid(),
            SupplierId = suppId,
            TransactionDate = DateTime.UtcNow.AddDays(-1),
            DocType = APDocType.PurchaseInvoice,
            DocNo = "INV-001",
            Amount = 1_000_000m
        });
        await repo.AddLedgerAsync(new SupplierDebtHistory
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
                DocNo = "INV-404",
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
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Id = suppId,
            TenantId = "tenant_test_01",
            Code = "SUP-NODEBT",
            Name = "NCC Zero Debt",
            Phone = "0988111222",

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
    public async Task GetApSummaryAsync_CalculatesAgingFromExplicitReceiptDueDates()
    {
        var repo = new FakeSupplierRepository();
        var uow = new FakeUnitOfWork();
        var service = new SupplierService(repo, uow, new FakeTenantContext());

        var today = DateTime.UtcNow.Date;
        var supplier = new Supplier
        {
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Id = Guid.NewGuid(),
            Code = "SUP-AGE-01",
            Name = "NCC Tuổi Nợ",
            Phone = "0901234567",

        };
        await repo.AddAsync(supplier);

        // 5 open invoices across all 5 buckets:
        // GRN-OVER90: due 100 days ago -> >90 (1M)
        // GRN-61-90: due 75 days ago -> 61-90 (2M)
        // GRN-31-60: due 45 days ago -> 31-60 (3M)
        // GRN-1-30: explicit GRN PaymentDueDate = 15 days ago (overrides PaymentTermDays) -> 1-30 (4M)
        // GRN-CURR: tx 2 days ago + term 10 -> due in 8 days -> Current (5M)
        repo.ConfirmedGrnDueDates["GRN-OVER90"] = today.AddDays(-100);
        repo.ConfirmedGrnDueDates["GRN-61-90"] = today.AddDays(-75);
        repo.ConfirmedGrnDueDates["GRN-31-60"] = today.AddDays(-45);
        repo.ConfirmedGrnDueDates["GRN-1-30"] = today.AddDays(-15);

        await repo.AddLedgerAsync(new SupplierDebtHistory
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
        await repo.AddLedgerAsync(new SupplierDebtHistory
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
        await repo.AddLedgerAsync(new SupplierDebtHistory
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
        await repo.AddLedgerAsync(new SupplierDebtHistory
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
        await repo.AddLedgerAsync(new SupplierDebtHistory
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
        Assert.Equal(10_000_000m, (await service.GetApSummaryAsync(supplier.Id)).OverdueDebt);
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
        var service = new SupplierService(repo, uow, new FakeTenantContext(), cashbookService: new Moq.Mock<MT_GRMS.Application.Cashbook.ICashbookService>().Object);

        var today = DateTime.UtcNow.Date;
        var supplier = new Supplier
        {
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Id = Guid.NewGuid(),
            Code = "SUP-FIFO-01",
            Name = "NCC FIFO",
            Phone = "0909876543",

        };
        await repo.AddAsync(supplier);

        repo.ConfirmedGrnDueDates["GRN-OLD"] = today.AddDays(-45);
        // Oldest invoice: overdue 45 days (3M)
        await repo.AddLedgerAsync(new SupplierDebtHistory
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
        await repo.AddLedgerAsync(new SupplierDebtHistory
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
            PaymentSourceAccountId = Guid.NewGuid(),
            PaymentSourceType = FinanceAccountType.Bank,
            ReferenceNo = "FT-FIFO-01",
            Description = "Thanh toán đợt 1",
            IdempotencyKey = "PAY-FIFO-01"
        });

        Assert.Equal(3_000_000m, repo.Ledgers.Where(l => l.SupplierId == supplier.Id).Sum(l => l.Amount * l.Direction));
        Assert.Equal(1_000_000m, (await service.GetApSummaryAsync(supplier.Id)).OverdueDebt);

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
            BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Id = Guid.NewGuid(),
            Code = "SUP-MASK-01",
            Name = "NCC Masked",
            Phone = "0911222333",

        };
        supplier.BranchId = tenantCtx.CurrentBranchId;
        await repo.AddAsync(supplier);
        await repo.AddLedgerAsync(new SupplierDebtHistory
        {
            SupplierId = supplier.Id, DocNo = "OPENING", DocType = APDocType.PurchaseInvoice,
            Amount = 4_000_000m, Direction = 1, TransactionDate = DateTime.UtcNow.AddDays(-10)
        });

        var dto = await service.GetByIdAsync(supplier.Id);

        Assert.NotNull(dto);
        Assert.Equal(0m, dto.CurrentDebt);
        Assert.Equal(0m, dto.OverdueDebt);
    }
}

