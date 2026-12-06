using System.Linq.Expressions;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using Xunit;

namespace MT_GRMS.UnitTests;

public class CashbookServiceTests
{
    private class FakeTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-test-01";
        public Guid CurrentUserId { get; set; } = Guid.Parse("11111111-1111-1111-1111-111111111111");
        public Guid? CurrentBranchId { get; set; } = Guid.Parse("22222222-2222-2222-2222-222222222222");
        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }
        public string CurrentRole { get; set; } = "STORE_OWNER";
        public void SetRole(string? role) => CurrentRole = role?.Trim() ?? string.Empty;
    }

    private class FakeUnitOfWork : IUnitOfWork
    {
        public int SaveChangesCount { get; private set; }
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveChangesCount++;
            return Task.FromResult(1);
        }
    }

    private class FakeGenericRepository<T> : IRepository<T> where T : class, MT_GRMS.Domain.Common.ITenantEntity
    {
        public List<T> Items { get; } = new();

        public Task<T?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Items.FirstOrDefault(x => x.Id == id));

        public Task<IReadOnlyList<T>> GetAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult((IReadOnlyList<T>)Items.ToList());

        public Task<IReadOnlyList<T>> FindAsync(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) =>
            Task.FromResult((IReadOnlyList<T>)Items.AsQueryable().Where(predicate).ToList());

        public Task AddAsync(T entity, CancellationToken cancellationToken = default)
        {
            if (entity.Id == Guid.Empty) entity.Id = Guid.NewGuid();
            Items.Add(entity);
            return Task.CompletedTask;
        }

        public void Update(T entity) { }
        public void Delete(T entity) => Items.Remove(entity);
    }

    private class FakeCashbookRepository : FakeGenericRepository<CashbookEntry>, ICashbookRepository
    {
        public List<FinanceAccount> Accounts { get; } = new();
        public List<ShiftZReport> Shifts { get; } = new();

        public Task<FinanceAccount?> GetAccountWithLockAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult(Accounts.FirstOrDefault(a => a.Id == accountId));

        public Task<ShiftZReport?> GetActiveShiftByTillIdAsync(Guid tillId, CancellationToken ct = default) =>
            Task.FromResult(Shifts.FirstOrDefault(s => s.TillId == tillId && s.Status == ShiftState.Open));

        public Task<ShiftZReport?> GetLastClosedShiftByTillIdAsync(Guid tillId, CancellationToken ct = default) =>
            Task.FromResult(Shifts.Where(s => s.TillId == tillId && s.Status == ShiftState.Closed).OrderByDescending(s => s.ClosedAtUtc).FirstOrDefault());
    }

    private readonly FakeCashbookRepository _cashbookRepo = new();
    private readonly FakeGenericRepository<FinanceAccount> _accountRepo = new();
    private readonly FakeGenericRepository<ShiftZReport> _shiftRepo = new();
    private readonly FakeTenantContext _tenantContext = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly CashbookService _service;

    public CashbookServiceTests()
    {
        _service = new CashbookService(
            _cashbookRepo,
            _accountRepo,
            _tenantContext,
            _unitOfWork
        );
    }

    [Fact]
    public async Task GetAccounts_PreservesBankQrIdentityAndDefaultFlag()
    {
        var bankId = Guid.NewGuid();
        _accountRepo.Items.Add(new FinanceAccount
        {
            Id = bankId, TenantId = _tenantContext.CurrentTenantId,
            AccountType = FinanceAccountType.Bank, IsActive = true,
            BankCode = "MB", BankName = "MBBank", AccountNumber = "123456789",
            AccountHolderName = "TEST HOLDER", IsDefaultForVietQr = true
        });
        var account = Assert.Single((await _service.GetAccountsAsync()).Where(a => a.Id == bankId));
        Assert.Equal("MB", account.BankCode);
        Assert.Equal("TEST HOLDER", account.AccountHolderName);
        Assert.Equal("123456789", account.AccountNumber);
        Assert.True(account.IsDefaultForVietQr);
    }

    [Fact]
    public async Task GetOrCreateBankAccountAsync_MustNotReuseAnotherBranchLedger()
    {
        var branchA = Guid.NewGuid();
        var branchB = Guid.NewGuid();
        _accountRepo.Items.Add(new FinanceAccount
        {
            Id = Guid.NewGuid(), TenantId = _tenantContext.CurrentTenantId,
            BranchId = branchA, AccountType = FinanceAccountType.Bank,
            AccountName = "Bank A", CurrentBalance = 1_000_000m, IsActive = true
        });

        var branchBBank = await _service.GetOrCreateBankAccountAsync(branchB);

        Assert.Equal(branchB, branchBBank.BranchId);
        Assert.NotEqual(_accountRepo.Items.Single(x => x.BranchId == branchA).Id, branchBBank.Id);
        Assert.Equal(2, _accountRepo.Items.Count(x => x.AccountType == FinanceAccountType.Bank));
    }

    [Fact]
    public async Task DisburseCashAsync_WhenTillHasInsufficientBalance_ShouldThrowInsufficientStockException()
    {
        var till = new FinanceAccount { Id = Guid.NewGuid(), BranchId = Guid.NewGuid(), AccountType = FinanceAccountType.Till, AccountName = "Quầy test", CurrentBalance = 100_000m };
        _cashbookRepo.Accounts.Add(till);

        // Chi 150k trong khi két chỉ có 100k -> Chống âm két tức thì
        await Assert.ThrowsAsync<InsufficientStockException>(() =>
            _service.DisburseCashAsync(till.Id, FinanceAccountType.Till, 150_000m, "EXPENSE", Guid.NewGuid(), "REF01", "Chi tiền thừa"));
    }

    [Fact]
    public async Task DisburseCashAsync_WhenSufficientBalance_ShouldDecreaseBalanceAndComputeAuditHash()
    {
        var till = new FinanceAccount { Id = Guid.NewGuid(), BranchId = Guid.NewGuid(), AccountType = FinanceAccountType.Till, AccountName = "Quầy test", CurrentBalance = 500_000m };
        _cashbookRepo.Accounts.Add(till);
        _accountRepo.Items.Add(till);

        var response = await _service.DisburseCashAsync(till.Id, FinanceAccountType.Till, 200_000m, "EXPENSE", Guid.NewGuid(), "REF02", "Mua băng keo");

        Assert.NotNull(response);
        Assert.Equal(300_000m, till.CurrentBalance);
        Assert.Equal(300_000m, response.BalanceAfter);
        Assert.Single(_cashbookRepo.Items);
    }

    [Fact]
    public async Task ReceiveCashAsync_ShouldIncreaseBalanceAndRecordEntry()
    {
        var safe = new FinanceAccount { Id = Guid.NewGuid(), BranchId = Guid.NewGuid(), AccountType = FinanceAccountType.Safe, AccountName = "Két test", CurrentBalance = 1_000_000m };
        _cashbookRepo.Accounts.Add(safe);
        _accountRepo.Items.Add(safe);

        var response = await _service.ReceiveCashAsync(safe.Id, FinanceAccountType.Safe, 500_000m, "CAPITAL", Guid.NewGuid(), "REF03", "Chủ rót thêm vốn");

        Assert.NotNull(response);
        Assert.Equal(1_500_000m, safe.CurrentBalance);
        Assert.Equal(1_500_000m, response.BalanceAfter);
        Assert.Single(_cashbookRepo.Items);
    }

    [Fact]
    public async Task GetEntriesAsync_ShouldFilterAndPageCorrectly()
    {
        var accountId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        _cashbookRepo.Items.Add(new CashbookEntry { Id = Guid.NewGuid(), AccountId = accountId, BranchId = branchId, OccurredAtUtc = DateTime.UtcNow.AddMinutes(-10), EntryCode = "C1", Description = "D1" });
        _cashbookRepo.Items.Add(new CashbookEntry { Id = Guid.NewGuid(), AccountId = accountId, BranchId = branchId, OccurredAtUtc = DateTime.UtcNow.AddMinutes(-5), EntryCode = "C2", Description = "D2" });

        var entries = await _service.GetEntriesAsync(accountId, branchId, null, null, 1, 10);
        Assert.Equal(2, entries.Count);
    }

    [Fact]
    public async Task GetOrCreateTillAndSafe_ShouldWorkCorrectly()
    {
        var branchId = Guid.NewGuid();
        var till = await _service.GetOrCreateTillAsync(branchId, "Quầy VIP");
        Assert.NotNull(till);
        Assert.Equal("Quầy VIP", till.AccountName);

        var existingTill = await _service.GetOrCreateTillAsync(branchId, "Quầy VIP");
        Assert.Equal(till.Id, existingTill.Id);

        var safe = await _service.GetOrCreateSafeAsync(branchId);
        Assert.NotNull(safe);
        var existingSafe = await _service.GetOrCreateSafeAsync(branchId);
        Assert.Equal(safe.Id, existingSafe.Id);
    }

    [Fact]
    public async Task DisburseAndReceive_FromBankAndSafe_ShouldUpdateBalances()
    {
        var bank = new FinanceAccount { Id = Guid.NewGuid(), AccountType = FinanceAccountType.Bank, AccountName = "Ngân hàng", CurrentBalance = 10_000_000m };
        var safe = new FinanceAccount { Id = Guid.NewGuid(), AccountType = FinanceAccountType.Safe, AccountName = "Két test", CurrentBalance = 5_000_000m };
        _cashbookRepo.Accounts.Add(bank);
        _cashbookRepo.Accounts.Add(safe);
        _accountRepo.Items.Add(bank);
        _accountRepo.Items.Add(safe);

        var disburseSafe = await _service.DisburseCashAsync(safe.Id, FinanceAccountType.Safe, 1_000_000m, "RENT", null, "REF-R", "Trả tiền thuê nhà");
        Assert.Equal(4_000_000m, safe.CurrentBalance);

        var disburseBank = await _service.DisburseCashAsync(bank.Id, FinanceAccountType.Bank, 2_000_000m, "TAX", null, "REF-T", "Nộp thuế điện tử");
        Assert.Equal(8_000_000m, bank.CurrentBalance);

        var receiveBank = await _service.ReceiveCashAsync(bank.Id, FinanceAccountType.Bank, 3_000_000m, "TRANSFER", null, "REF-B", "Chuyển khoản nộp tiền");
        Assert.Equal(11_000_000m, bank.CurrentBalance);
    }

    [Fact]
    public async Task TransferFundsAsync_StandardTransfer_ShouldTransferBalancesCorrectly()
    {
        var safe = new FinanceAccount { Id = Guid.NewGuid(), AccountType = FinanceAccountType.Safe, AccountName = "Két test", CurrentBalance = 5_000_000m };
        var bank = new FinanceAccount { Id = Guid.NewGuid(), AccountType = FinanceAccountType.Bank, AccountName = "Ngân hàng test", CurrentBalance = 10_000_000m };

        _cashbookRepo.Accounts.Add(safe);
        _cashbookRepo.Accounts.Add(bank);
        _accountRepo.Items.Add(safe);
        _accountRepo.Items.Add(bank);

        // Chuyển 2.000.000đ từ Két sắt vào Ngân hàng (Safe <-> Bank)
        var request = new TransferFundRequest(safe.Id, bank.Id, 2_000_000m, "Nộp tiền két sắt vào ngân hàng");
        var response = await _service.TransferFundsAsync(request);

        Assert.NotNull(response.Payment);
        Assert.NotNull(response.Receipt);
        Assert.Equal(3_000_000m, safe.CurrentBalance);
        Assert.Equal(12_000_000m, bank.CurrentBalance);
    }

    [Fact]
    public async Task TransferFundsAsync_WhenFromAndToAccountsAreSame_ShouldThrowBusinessException()
    {
        var sameAccountId = Guid.NewGuid();
        var request = new TransferFundRequest(sameAccountId, sameAccountId, 1_000_000m, "Chuyển tiền cùng tài khoản");

        var ex = await Assert.ThrowsAsync<BusinessException>(() => _service.TransferFundsAsync(request));
        Assert.Equal("INVALID_ACCOUNTS", ex.ErrorCode);
    }

    [Fact]
    public async Task TransferFundsAsync_WhenAmountIsZeroOrNegative_ShouldThrowBusinessException()
    {
        var fromId = Guid.NewGuid();
        var toId = Guid.NewGuid();
        var request = new TransferFundRequest(fromId, toId, 0m, "Chuyển 0đ");

        var ex = await Assert.ThrowsAsync<BusinessException>(() => _service.TransferFundsAsync(request));
        Assert.Equal("INVALID_AMOUNT", ex.ErrorCode);
    }

    [Fact]
    public async Task VoidTransactionAsync_WhenUserHasUnauthorizedRole_ShouldThrowUnauthorizedAccessException()
    {
        _tenantContext.SetRole("Cashier");
        var entryId = Guid.NewGuid();
        var request = new VoidEntryRequest("Gạch nhầm phiếu");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _service.VoidTransactionAsync(entryId, request));
    }

    [Fact]
    public async Task GetAccounts_WhenOnlyTillConfigured_DoesNotInventBankOrRequireBranch()
    {
        var branchId = Guid.NewGuid();
        _tenantContext.SetContext("tenant-test-01", Guid.NewGuid(), branchId);
        var till = await _service.GetOrCreateTillAsync(branchId, "Két quầy chính");
        var savesBefore = _unitOfWork.SaveChangesCount;
        var accounts = await _service.GetAccountsAsync();
        Assert.Equal(till.Id, Assert.Single(accounts).Id);
        Assert.DoesNotContain(accounts, a => a.AccountType == "BANK");
        Assert.Equal(savesBefore, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task CreateReceiptAsync_OffPosSale_PersistsTaxableRevenueClassification()
    {
        var account = new FinanceAccount
        {
            Id = Guid.NewGuid(), BranchId = Guid.NewGuid(), AccountType = FinanceAccountType.Safe,
            AccountName = "Két sắt test", CurrentBalance = 1_000_000m
        };
        _accountRepo.Items.Add(account);
        _cashbookRepo.Accounts.Add(account);

        var response = await _service.CreateReceiptAsync(new CreateReceiptRequest(
            account.Id, 250_000m, "Thu bán hàng ngoài POS", "Bán lẻ ngoài POS", null,
            "OFF_POS_SALE", true));

        Assert.Equal("OFF_POS_SALE", response.CategoryCode);
        Assert.True(response.IsTaxApplicable);
    }

    [Fact]
    public async Task CreatePaymentAsync_TaxPaymentMarkedAsTaxApplicable_IsRejected()
    {
        var account = new FinanceAccount
        {
            Id = Guid.NewGuid(), AccountType = FinanceAccountType.Safe,
            AccountName = "Két sắt test", CurrentBalance = 1_000_000m
        };
        _accountRepo.Items.Add(account);
        _cashbookRepo.Accounts.Add(account);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => _service.CreatePaymentAsync(
            new CreatePaymentRequest(account.Id, 100_000m, "Nộp thuế", "Nộp thuế Q1", "GNT-01", "TAX_PAYMENT", true)));

        Assert.Equal("INVALID_TAX_FLAG", ex.ErrorCode);
    }

    [Fact]
    public async Task CreatePaymentAsync_DeductibleExpenseWithoutEvidence_IsRejected()
    {
        var account = new FinanceAccount
        {
            Id = Guid.NewGuid(), AccountType = FinanceAccountType.Till,
            AccountName = "Két test", CurrentBalance = 1_000_000m
        };
        _accountRepo.Items.Add(account);
        _cashbookRepo.Accounts.Add(account);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => _service.CreatePaymentAsync(
            new CreatePaymentRequest(account.Id, 100_000m, "Chi khác", "Văn phòng phẩm", null,
                "OTHER_PAYMENT", true)));

        Assert.Equal("EVIDENCE_REQUIRED", ex.ErrorCode);
    }

    [Fact]
    public async Task InactiveAccount_CannotRecordMovementAndIsExcludedFromGetAccounts()
    {
        var inactiveTill = new FinanceAccount
        {
            Id = Guid.NewGuid(), BranchId = Guid.NewGuid(), AccountType = FinanceAccountType.Till,
            AccountName = "Két cũ ngừng hoạt động", CurrentBalance = 1_000_000m, IsActive = false
        };
        _accountRepo.Items.Add(inactiveTill);
        _cashbookRepo.Accounts.Add(inactiveTill);

        var accounts = await _service.GetAccountsAsync();
        Assert.DoesNotContain(accounts, a => a.Id == inactiveTill.Id);

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.DisburseCashAsync(inactiveTill.Id, FinanceAccountType.Till, 100_000m, "EXPENSE", null, "REF", "Test"));
        Assert.Equal("ACCOUNT_INACTIVE", ex.ErrorCode);
    }

    [Fact]
    public async Task DisburseExpense_ClassifiesAsOperatingExpenseAndBlocksVoidingDebtOrReturnRefund()
    {
        var till = new FinanceAccount
        {
            Id = Guid.NewGuid(), BranchId = Guid.NewGuid(), AccountType = FinanceAccountType.Till,
            AccountName = "Két quầy", CurrentBalance = 1_000_000m, IsActive = true
        };
        _accountRepo.Items.Add(till);
        _cashbookRepo.Accounts.Add(till);

        var expenseEntry = await _service.DisburseCashAsync(till.Id, FinanceAccountType.Till, 100_000m, "EXPENSE", Guid.NewGuid(), "EXP-01", "Chi điện");
        Assert.True(expenseEntry.IsTaxApplicable);

        var debtEntry = new CashbookEntry
        {
            Id = Guid.NewGuid(), AccountId = till.Id, SourceType = "DEBT", EntryType = CashbookEntryType.Receipt,
            Amount = 50_000m, OccurredAtUtc = DateTime.UtcNow
        };
        var refundEntry = new CashbookEntry
        {
            Id = Guid.NewGuid(), AccountId = till.Id, SourceType = "RETURN_REFUND", EntryType = CashbookEntryType.Payment,
            Amount = 50_000m, OccurredAtUtc = DateTime.UtcNow
        };
        _cashbookRepo.Items.Add(debtEntry);
        _cashbookRepo.Items.Add(refundEntry);

        var exDebt = await Assert.ThrowsAsync<BusinessException>(() => _service.VoidTransactionAsync(debtEntry.Id, new VoidEntryRequest("Test")));
        var exRefund = await Assert.ThrowsAsync<BusinessException>(() => _service.VoidTransactionAsync(refundEntry.Id, new VoidEntryRequest("Test")));
        Assert.Equal("CANNOT_VOID_SYSTEM_ENTRY", exDebt.ErrorCode);
        Assert.Equal("CANNOT_VOID_SYSTEM_ENTRY", exRefund.ErrorCode);
    }

    [Fact]
    public async Task GetEntriesAsync_WithDateOnlyToDate_IncludesFullVietnamDay()
    {
        var accountId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        // 2026-11-24 22:00 VN == 2026-11-24 15:00 UTC
        _cashbookRepo.Items.Add(new CashbookEntry
        {
            Id = Guid.NewGuid(), AccountId = accountId, BranchId = branchId,
            OccurredAtUtc = new DateTime(2026, 11, 24, 15, 0, 0, DateTimeKind.Utc),
            EntryCode = "C1", Description = "Late evening VN"
        });

        var dateOnly = new DateTime(2026, 11, 24, 0, 0, 0, DateTimeKind.Unspecified);
        var entries = await _service.GetEntriesAsync(accountId, branchId, dateOnly, dateOnly, 1, 10);
        Assert.Single(entries);
    }

    private sealed class AlwaysLockedTaxGuard : MT_GRMS.Application.Tax.ITaxPeriodLockGuard
    {
        public Task<bool> IsPeriodFinalizedAsync(DateTime dateUtc, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task ValidateTaxPeriodUnlockedAsync(DateTime dateUtc, string actionDescription, CancellationToken cancellationToken = default) =>
            throw new BusinessException("TAX_PERIOD_LOCKED", $"Kỳ tính thuế đã nộp nên không thể {actionDescription}.");
    }

    [Fact]
    public async Task FinalizedTaxPeriod_BlocksTaxApplicableEntries_WhileAllowingNonTaxTransfersAndOwnerCapital()
    {
        var branchId = Guid.NewGuid();
        var acc1 = new FinanceAccount
        {
            Id = Guid.NewGuid(), BranchId = branchId, AccountType = FinanceAccountType.Safe,
            AccountName = "Két sắt", CurrentBalance = 1_000_000m, IsActive = true
        };
        var acc2 = new FinanceAccount
        {
            Id = Guid.NewGuid(), BranchId = branchId, AccountType = FinanceAccountType.Bank,
            AccountName = "Ngân hàng", CurrentBalance = 500_000m, IsActive = true
        };
        var taxManualEntry = new CashbookEntry
        {
            Id = Guid.NewGuid(), AccountId = acc1.Id, BranchId = branchId, SourceType = "MANUAL",
            EntryType = CashbookEntryType.Receipt, CategoryCode = "OFF_POS_SALE", IsTaxApplicable = true,
            Amount = 100_000m, OccurredAtUtc = DateTime.UtcNow
        };
        var nonTaxManualEntry = new CashbookEntry
        {
            Id = Guid.NewGuid(), AccountId = acc1.Id, BranchId = branchId, SourceType = "MANUAL",
            EntryType = CashbookEntryType.Receipt, CategoryCode = "OWNER_DEPOSIT", IsTaxApplicable = false,
            Amount = 100_000m, OccurredAtUtc = DateTime.UtcNow
        };
        _accountRepo.Items.AddRange(new[] { acc1, acc2 });
        _cashbookRepo.Accounts.AddRange(new[] { acc1, acc2 });
        _cashbookRepo.Items.AddRange(new[] { taxManualEntry, nonTaxManualEntry });

        var service = new CashbookService(
            _cashbookRepo,
            _accountRepo,
            _tenantContext,
            _unitOfWork,
            taxPeriodLockGuard: new AlwaysLockedTaxGuard());

        // Bút toán phi doanh thu / không tính thuế vẫn hoạt động bình thường
        var receipt = await service.CreateReceiptAsync(new CreateReceiptRequest(acc1.Id, 50_000m, "Nạp vốn", "Nạp vốn đầu kỳ", "PT-1", "OWNER_DEPOSIT", false));
        var payment = await service.CreatePaymentAsync(new CreatePaymentRequest(acc1.Id, 50_000m, "Rút vốn", "Rút vốn chủ", "PC-1", "OWNER_DRAW", false));
        var transfer = await service.TransferFundsAsync(new TransferFundRequest(acc1.Id, acc2.Id, 50_000m, "Chuyển quỹ"));
        var voidNonTax = await service.VoidTransactionAsync(nonTaxManualEntry.Id, new VoidEntryRequest("Hủy sai"));

        Assert.Equal(50_000m, receipt.Amount);
        Assert.Equal(50_000m, payment.Amount);
        Assert.Equal(50_000m, transfer.Payment.Amount);
        Assert.Equal("COMPENSATING", voidNonTax.SourceType);

        // T1: Lập hoặc đảo bút toán có tính thuế vào kỳ đã nộp phải bị chặn TAX_PERIOD_LOCKED
        var lockReceiptEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.CreateReceiptAsync(new CreateReceiptRequest(acc1.Id, 200_000m, "Thu ngoài POS", "Bán sỉ", "PT-2", "OFF_POS_SALE", true)));
        Assert.Equal("TAX_PERIOD_LOCKED", lockReceiptEx.ErrorCode);

        var lockVoidEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.VoidTransactionAsync(taxManualEntry.Id, new VoidEntryRequest("Thử đảo kỳ cũ")));
        Assert.Equal("TAX_PERIOD_LOCKED", lockVoidEx.ErrorCode);

        // T3: Chặn bypass cờ tính thuế cho OWNER_DRAW
        var bypassEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.CreatePaymentAsync(new CreatePaymentRequest(acc1.Id, 50_000m, "Rút vốn", "Bypass thuế", "PC-2", "OWNER_DRAW", true)));
        Assert.Equal("INVALID_TAX_FLAG", bypassEx.ErrorCode);
    }

    [Fact]
    public async Task GetEntriesPageAsync_WhenExpenseReversedFromExpenseModule_MarksOriginalVoidedAndBlocksDirectCashbookVoid()
    {
        var branchId = Guid.NewGuid();
        var till = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            AccountType = FinanceAccountType.Till,
            AccountName = "Két quầy",
            CurrentBalance = 1_000_000m,
            IsActive = true
        };
        _accountRepo.Items.Add(till);
        _cashbookRepo.Accounts.Add(till);

        var sourceId = Guid.NewGuid();
        var refCode = "EXP-2026-99";
        var amount = 300_000m;

        var service = new CashbookService(
            _cashbookRepo,
            _accountRepo,
            _tenantContext,
            _unitOfWork);

        var expenseEntry = await service.DisburseCashAsync(
            till.Id, FinanceAccountType.Till, amount, "EXPENSE", sourceId, refCode, "Chi điện");
        Assert.Equal(700_000m, till.CurrentBalance);

        // Direct void from Cashbook must be blocked; reversal must originate from the source module
        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.VoidTransactionAsync(expenseEntry.Id, new VoidEntryRequest("Thử đảo trực tiếp từ sổ quỹ")));
        Assert.Equal("CANNOT_VOID_SYSTEM_ENTRY", ex.ErrorCode);

        // When source module reverses and posts EXPENSE_REVERSAL to Cashbook:
        await service.ReceiveCashAsync(
            till.Id, FinanceAccountType.Till, amount, "EXPENSE_REVERSAL", sourceId, "REV-" + refCode, "Hoàn tiền từ phân hệ gốc");
        Assert.Equal(1_000_000m, till.CurrentBalance);

        // Cashbook reflects original EXPENSE as IsVoided and EXPENSE_REVERSAL as COMPENSATING
        var voidedPage = await service.GetEntriesPageAsync(
            new CashbookEntryQuery(AccountId: till.Id, BranchId: branchId, Page: 1, PageSize: 20, Status: "VOIDED"));
        var voidedItem = Assert.Single(voidedPage.Items);
        Assert.Equal(expenseEntry.Id, voidedItem.Id);
        Assert.True(voidedItem.IsVoided);

        var compPage = await service.GetEntriesPageAsync(
            new CashbookEntryQuery(AccountId: till.Id, BranchId: branchId, Page: 1, PageSize: 20, Status: "COMPENSATING"));
        var compItem = Assert.Single(compPage.Items);
        Assert.Equal("EXPENSE_REVERSAL", compItem.SourceType);

        var activePage = await service.GetEntriesPageAsync(
            new CashbookEntryQuery(AccountId: till.Id, BranchId: branchId, Page: 1, PageSize: 20, Status: "ACTIVE"));
        Assert.Empty(activePage.Items);
    }

    [Theory]
    [InlineData("EXPENSE")]
    [InlineData("SALARY")]
    [InlineData("SALARY_ADVANCE")]
    [InlineData("RETURN_REFUND")]
    [InlineData("OVERPAYMENT_REFUND")]
    [InlineData("POS_SALE")]
    [InlineData("TAX_PAYMENT")]
    public async Task VoidTransactionAsync_NonManualSystemSources_ThrowsCannotVoidSystemEntry(string sourceType)
    {
        var till = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            BranchId = Guid.NewGuid(),
            AccountType = FinanceAccountType.Till,
            AccountName = "Két quầy",
            CurrentBalance = 1_000_000m,
            IsActive = true
        };
        _accountRepo.Items.Add(till);
        _cashbookRepo.Accounts.Add(till);

        var sysEntry = new CashbookEntry
        {
            Id = Guid.NewGuid(),
            AccountId = till.Id,
            BranchId = till.BranchId,
            SourceType = sourceType,
            EntryType = CashbookEntryType.Payment,
            Amount = 100_000m,
            OccurredAtUtc = DateTime.UtcNow
        };
        _cashbookRepo.Items.Add(sysEntry);

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.VoidTransactionAsync(sysEntry.Id, new VoidEntryRequest("Thử đảo nguồn hệ thống")));
        Assert.Equal("CANNOT_VOID_SYSTEM_ENTRY", ex.ErrorCode);
    }

    [Fact]
    public async Task AutomaticClassification_MapsSalaryPosAndRefundCleanly_WithoutReviewRequired()
    {
        var till = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            BranchId = Guid.NewGuid(),
            AccountType = FinanceAccountType.Till,
            AccountName = "Két quầy",
            CurrentBalance = 5_000_000m,
            IsActive = true
        };
        _accountRepo.Items.Add(till);
        _cashbookRepo.Accounts.Add(till);

        var salaryEntry = await _service.DisburseCashAsync(
            till.Id, FinanceAccountType.Till, 500_000m, "SALARY", Guid.NewGuid(), "SAL-01", "Trả lương");
        var advanceEntry = await _service.DisburseCashAsync(
            till.Id, FinanceAccountType.Till, 200_000m, "SALARY_ADVANCE", Guid.NewGuid(), "ADV-01", "Tạm ứng");
        var refundEntry = await _service.DisburseCashAsync(
            till.Id, FinanceAccountType.Till, 150_000m, "RETURN_REFUND", Guid.NewGuid(), "RET-01", "Hoàn tiền trả hàng");
        var overpaymentEntry = await _service.DisburseCashAsync(
            till.Id, FinanceAccountType.Till, 50_000m, "OVERPAYMENT_REFUND", Guid.NewGuid(), "OVP-01", "Thối tiền thừa VietQR");
        var posSaleEntry = await _service.ReceiveCashAsync(
            till.Id, FinanceAccountType.Till, 1_000_000m, "POS_SALE", Guid.NewGuid(), "POS-01", "Bán hàng POS");

        Assert.True(salaryEntry.IsTaxApplicable);
        Assert.True(advanceEntry.IsTaxApplicable);
        Assert.False(refundEntry.IsTaxApplicable);
        Assert.False(overpaymentEntry.IsTaxApplicable);
        Assert.Equal("OVERPAYMENT_REFUND", overpaymentEntry.CategoryCode);
        Assert.Equal("Hoàn tiền thối thừa VietQR", overpaymentEntry.Category);
        Assert.True(posSaleEntry.IsTaxApplicable);
    }
}
