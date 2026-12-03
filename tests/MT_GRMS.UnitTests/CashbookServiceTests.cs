using System.Linq.Expressions;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Services;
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

        public Task<string> GetLastAuditHashAsync(Guid accountId, CancellationToken ct = default)
        {
            var last = Items.Where(e => e.AccountId == accountId).OrderByDescending(e => e.OccurredAtUtc).FirstOrDefault();
            return Task.FromResult(last?.AuditHash ?? "GENESIS_HASH");
        }

        public Task<ShiftZReport?> GetActiveShiftByTillIdAsync(Guid tillId, CancellationToken ct = default) =>
            Task.FromResult(Shifts.FirstOrDefault(s => s.TillId == tillId && s.Status == ShiftState.Open));

        public Task<ShiftZReport?> GetLastClosedShiftByTillIdAsync(Guid tillId, CancellationToken ct = default) =>
            Task.FromResult(Shifts.Where(s => s.TillId == tillId && s.Status == ShiftState.Closed).OrderByDescending(s => s.ClosedAtUtc).FirstOrDefault());
    }

    private class FakeAuditHashService : IAuditHashService
    {
        public string ComputeEntryHash(string prevHash, CashbookEntry entry) =>
            $"HASH-{prevHash[..Math.Min(8, prevHash.Length)]}-{entry.Amount}-{entry.BalanceAfter}";

        public bool VerifyEntryHash(string prevHash, CashbookEntry entry) => true;
    }

    private readonly FakeCashbookRepository _cashbookRepo = new();
    private readonly FakeGenericRepository<FinanceAccount> _accountRepo = new();
    private readonly FakeGenericRepository<ShiftZReport> _shiftRepo = new();
    private readonly FakeAuditHashService _auditHashService = new();
    private readonly FakeTenantContext _tenantContext = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly CashbookService _service;

    public CashbookServiceTests()
    {
        _service = new CashbookService(
            _cashbookRepo,
            _accountRepo,
            _shiftRepo,
            _auditHashService,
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
    public async Task OpenShiftAsync_WhenNoActiveShift_ShouldSucceedAndSetOpeningFloat()
    {
        var branchId = Guid.NewGuid();
        var till = new FinanceAccount { Id = Guid.NewGuid(), BranchId = branchId, AccountType = FinanceAccountType.Till, AccountName = "Quầy 01", CurrentBalance = 500_000m };
        _cashbookRepo.Accounts.Add(till);
        _accountRepo.Items.Add(till);

        var request = new OpenShiftRequest(till.Id, 500_000m, "Mở ca đầu ngày");
        var response = await _service.OpenShiftAsync(request);

        Assert.NotNull(response);
        Assert.Equal(ShiftState.Open.ToString(), response.Status);
        Assert.Equal(500_000m, response.OpeningFloat);
        Assert.Equal(till.Id, response.TillId);
        Assert.Equal(_shiftRepo.Items.First().Id, till.ActiveShiftId);
    }

    [Fact]
    public async Task OpenShiftAsync_WhenActiveShiftExists_ShouldThrowBusinessException()
    {
        var till = new FinanceAccount { Id = Guid.NewGuid(), BranchId = Guid.NewGuid(), AccountType = FinanceAccountType.Till, AccountName = "Quầy 01", CurrentBalance = 500_000m };
        var activeShift = new ShiftZReport { Id = Guid.NewGuid(), TillId = till.Id, BranchId = till.BranchId!.Value, Status = ShiftState.Open };
        _cashbookRepo.Accounts.Add(till);
        _shiftRepo.Items.Add(activeShift);

        var request = new OpenShiftRequest(till.Id, 500_000m, null);
        var ex = await Assert.ThrowsAsync<BusinessException>(() => _service.OpenShiftAsync(request));
        Assert.Equal("ACTIVE_SHIFT_EXISTS", ex.ErrorCode);
    }

    [Fact]
    public async Task OpenShiftAsync_InheritsRetainedFloatFromLastClosedShift()
    {
        var till = new FinanceAccount { Id = Guid.NewGuid(), BranchId = Guid.NewGuid(), AccountType = FinanceAccountType.Till, AccountName = "Quầy 01", CurrentBalance = 0 };
        var lastClosed = new ShiftZReport { Id = Guid.NewGuid(), TillId = till.Id, Status = ShiftState.Closed, RetainedFloatAmount = 300_000m, ClosedAtUtc = DateTime.UtcNow.AddHours(-1) };
        _cashbookRepo.Accounts.Add(till);
        _cashbookRepo.Shifts.Add(lastClosed);
        _accountRepo.Items.Add(till);

        var request = new OpenShiftRequest(till.Id, 300_000m, "Kế thừa ca trước");
        var response = await _service.OpenShiftAsync(request);

        Assert.Equal(300_000m, response.OpeningFloat);
        Assert.Equal(0, response.Discrepancy);
    }

    [Fact]
    public async Task CloseShiftZReportAsync_WithExactCash_ShouldCloseSuccessfully()
    {
        var till = new FinanceAccount { Id = Guid.NewGuid(), BranchId = Guid.NewGuid(), AccountType = FinanceAccountType.Till, AccountName = "Quầy test", CurrentBalance = 1_500_000m };
        var shift = new ShiftZReport
        {
            Id = Guid.NewGuid(),
            TillId = till.Id,
            OpeningFloat = 500_000m,
            TotalCashIn = 1_000_000m,
            TotalCashOut = 0,
            Status = ShiftState.Open
        };
        _shiftRepo.Items.Add(shift);
        _cashbookRepo.Accounts.Add(till);

        var request = new CloseShiftRequest(shift.Id, 1_500_000m, 300_000m, "Khớp tiền ca");
        var response = await _service.CloseShiftZReportAsync(request);

        Assert.Equal(ShiftState.Closed.ToString(), response.Status);
        Assert.Equal(0, response.Discrepancy);
        Assert.Equal(300_000m, till.CurrentBalance); // Tiền để lại ca sau
        Assert.Null(till.ActiveShiftId);
    }

    [Fact]
    public async Task CloseShiftZReportAsync_WithSurplusCash_ShouldRecordSuspenseEntry()
    {
        var till = new FinanceAccount { Id = Guid.NewGuid(), BranchId = Guid.NewGuid(), AccountType = FinanceAccountType.Till, AccountName = "Quầy test", CurrentBalance = 1_500_000m };
        var shift = new ShiftZReport
        {
            Id = Guid.NewGuid(),
            TillId = till.Id,
            OpeningFloat = 500_000m,
            TotalCashIn = 1_000_000m,
            TotalCashOut = 0,
            Status = ShiftState.Open
        };
        _shiftRepo.Items.Add(shift);
        _cashbookRepo.Accounts.Add(till);

        // Đếm thực tế 1.550.000đ (thừa 50.000đ > dung sai 2.000đ)
        var request = new CloseShiftRequest(shift.Id, 1_550_000m, 300_000m, "Thừa tiền");
        var response = await _service.CloseShiftZReportAsync(request);

        Assert.Equal(50_000m, response.Discrepancy);
        var entry = _cashbookRepo.Items.FirstOrDefault(e => e.SourceType == "CASH_OVER_SUSPENSE");
        Assert.NotNull(entry);
        Assert.Equal(50_000m, entry.Amount);
        Assert.Equal(CashbookEntryType.Receipt, entry.EntryType);
    }

    [Fact]
    public async Task CloseShiftZReportAsync_WithShortageCash_ShouldRecordShortageEntry()
    {
        var till = new FinanceAccount { Id = Guid.NewGuid(), BranchId = Guid.NewGuid(), AccountType = FinanceAccountType.Till, AccountName = "Quầy test", CurrentBalance = 1_500_000m };
        var shift = new ShiftZReport
        {
            Id = Guid.NewGuid(),
            TillId = till.Id,
            OpeningFloat = 500_000m,
            TotalCashIn = 1_000_000m,
            TotalCashOut = 0,
            Status = ShiftState.Open
        };
        _shiftRepo.Items.Add(shift);
        _cashbookRepo.Accounts.Add(till);

        // Đếm thực tế 1.480.000đ (thiếu 20.000đ > dung sai 2.000đ)
        var request = new CloseShiftRequest(shift.Id, 1_480_000m, 300_000m, "Thiếu tiền");
        var response = await _service.CloseShiftZReportAsync(request);

        Assert.Equal(-20_000m, response.Discrepancy);
        var entry = _cashbookRepo.Items.FirstOrDefault(e => e.SourceType == "CASH_SHORTAGE_PENDING");
        Assert.NotNull(entry);
        Assert.Equal(20_000m, entry.Amount);
        Assert.Equal(CashbookEntryType.Payment, entry.EntryType);
    }

    [Fact]
    public async Task ProcessCashDropAsync_WhenTillHasSufficientBalance_ShouldTransferMoneyToSafe()
    {
        var branchId = Guid.NewGuid();
        var till = new FinanceAccount { Id = Guid.NewGuid(), BranchId = branchId, AccountType = FinanceAccountType.Till, AccountName = "Quầy test", CurrentBalance = 2_000_000m };
        var safe = new FinanceAccount { Id = Guid.NewGuid(), BranchId = branchId, AccountType = FinanceAccountType.Safe, AccountName = "Két Sắt Chi Nhánh", CurrentBalance = 5_000_000m };
        var shift = new ShiftZReport { Id = Guid.NewGuid(), TillId = till.Id, Status = ShiftState.Open, DroppedToSafeAmount = 0 };

        _cashbookRepo.Accounts.Add(till);
        _cashbookRepo.Accounts.Add(safe);
        _shiftRepo.Items.Add(shift);
        _accountRepo.Items.Add(safe);

        var request = new CashDropRequest(shift.Id, 1_000_000m, Guid.NewGuid(), "Cash drop giữa ca");
        var result = await _service.ProcessCashDropAsync(request);

        Assert.True(result);
        Assert.Equal(1_000_000m, till.CurrentBalance);
        Assert.Equal(6_000_000m, safe.CurrentBalance);
        Assert.Equal(1_000_000m, shift.DroppedToSafeAmount);
        Assert.Equal(2, _cashbookRepo.Items.Count); // 1 chi quầy + 1 thu két sắt
    }

    [Fact]
    public async Task ProcessCashDropAsync_WhenTillHasInsufficientBalance_ShouldThrowInsufficientStockException()
    {
        var branchId = Guid.NewGuid();
        var till = new FinanceAccount { Id = Guid.NewGuid(), BranchId = branchId, AccountType = FinanceAccountType.Till, AccountName = "Quầy test", CurrentBalance = 200_000m };
        var shift = new ShiftZReport { Id = Guid.NewGuid(), TillId = till.Id, Status = ShiftState.Open };

        _cashbookRepo.Accounts.Add(till);
        _shiftRepo.Items.Add(shift);

        var request = new CashDropRequest(shift.Id, 500_000m, Guid.NewGuid(), "Drop quá tay");
        await Assert.ThrowsAsync<InsufficientStockException>(() => _service.ProcessCashDropAsync(request));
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
        Assert.StartsWith("HASH-", response.AuditHash);
        Assert.Single(_cashbookRepo.Items);
    }

    [Fact]
    public async Task ReceiveCashAsync_ShouldIncreaseBalanceAndComputeAuditHash()
    {
        var safe = new FinanceAccount { Id = Guid.NewGuid(), BranchId = Guid.NewGuid(), AccountType = FinanceAccountType.Safe, AccountName = "Két test", CurrentBalance = 1_000_000m };
        _cashbookRepo.Accounts.Add(safe);
        _accountRepo.Items.Add(safe);

        var response = await _service.ReceiveCashAsync(safe.Id, FinanceAccountType.Safe, 500_000m, "CAPITAL", Guid.NewGuid(), "REF03", "Chủ rót thêm vốn");

        Assert.NotNull(response);
        Assert.Equal(1_500_000m, safe.CurrentBalance);
        Assert.Equal(1_500_000m, response.BalanceAfter);
        Assert.StartsWith("HASH-", response.AuditHash);
        Assert.Single(_cashbookRepo.Items);
    }

    [Fact]
    public async Task GetEntriesAsync_ShouldFilterAndPageCorrectly()
    {
        var accountId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        _cashbookRepo.Items.Add(new CashbookEntry { Id = Guid.NewGuid(), AccountId = accountId, BranchId = branchId, OccurredAtUtc = DateTime.UtcNow.AddMinutes(-10), AuditHash = "H1", EntryCode = "C1", Description = "D1" });
        _cashbookRepo.Items.Add(new CashbookEntry { Id = Guid.NewGuid(), AccountId = accountId, BranchId = branchId, OccurredAtUtc = DateTime.UtcNow.AddMinutes(-5), AuditHash = "H2", EntryCode = "C2", Description = "D2" });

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
        var till = new FinanceAccount { Id = Guid.NewGuid(), AccountType = FinanceAccountType.Till, AccountName = "Quầy test", CurrentBalance = 5_000_000m };
        var safe = new FinanceAccount { Id = Guid.NewGuid(), AccountType = FinanceAccountType.Safe, AccountName = "Két test", CurrentBalance = 10_000_000m };

        _cashbookRepo.Accounts.Add(till);
        _cashbookRepo.Accounts.Add(safe);
        _accountRepo.Items.Add(till);
        _accountRepo.Items.Add(safe);

        // Chuyển 2.000.000đ từ Két quầy sang Két sắt
        var request = new TransferFundRequest(till.Id, safe.Id, 2_000_000m, "Chuyển tiền dư ca về két sắt");
        var response = await _service.TransferFundsAsync(request);

        Assert.NotNull(response.Payment);
        Assert.NotNull(response.Receipt);
        Assert.Equal(3_000_000m, till.CurrentBalance);
        Assert.Equal(12_000_000m, safe.CurrentBalance);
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
    public async Task VerifyChainIntegrityAsync_WhenEmptyOrValid_ShouldReturnTrue()
    {
        var accountId = Guid.NewGuid();
        var isValid = await _service.VerifyChainIntegrityAsync(accountId);
        Assert.True(isValid);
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
            Id = Guid.NewGuid(), BranchId = Guid.NewGuid(), AccountType = FinanceAccountType.Till,
            AccountName = "Két test", CurrentBalance = 1_000_000m
        };
        _accountRepo.Items.Add(account);
        _cashbookRepo.Accounts.Add(account);

        var response = await _service.CreateReceiptAsync(new CreateReceiptRequest(
            account.Id, 250_000m, "Thu bán hàng ngoài POS", "Bán lẻ ngoài POS", null,
            "OFF_POS_SALE", CashbookTaxTreatment.TaxableRevenue));

        Assert.Equal("OFF_POS_SALE", response.CategoryCode);
        Assert.Equal(CashbookTaxTreatment.TaxableRevenue, response.TaxTreatment);
        Assert.Equal(FinancialNature.OtherIncome, response.FinancialNature);
    }

    [Fact]
    public async Task CreateReceiptAsync_OtherIncomeWithoutTaxChoice_IsRejected()
    {
        var account = new FinanceAccount
        {
            Id = Guid.NewGuid(), AccountType = FinanceAccountType.Till,
            AccountName = "Két test", CurrentBalance = 1_000_000m
        };
        _accountRepo.Items.Add(account);
        _cashbookRepo.Accounts.Add(account);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => _service.CreateReceiptAsync(
            new CreateReceiptRequest(account.Id, 100_000m, "Thu nhập khác", "Khoản thu khác", null, "OTHER_INCOME")));

        Assert.Equal("TAX_TREATMENT_REQUIRED", ex.ErrorCode);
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
                "OTHER_PAYMENT", CashbookTaxTreatment.DeductibleExpense)));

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
        Assert.Equal(FinancialNature.OperatingExpense, expenseEntry.FinancialNature);
        Assert.Equal(CashbookTaxTreatment.DeductibleExpense, expenseEntry.TaxTreatment);

        var debtEntry = new CashbookEntry
        {
            Id = Guid.NewGuid(), AccountId = till.Id, SourceType = "DEBT", EntryType = CashbookEntryType.Receipt,
            Amount = 50_000m, OccurredAtUtc = DateTime.UtcNow, AuditHash = "H1"
        };
        var refundEntry = new CashbookEntry
        {
            Id = Guid.NewGuid(), AccountId = till.Id, SourceType = "RETURN_REFUND", EntryType = CashbookEntryType.Payment,
            Amount = 50_000m, OccurredAtUtc = DateTime.UtcNow, AuditHash = "H2"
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
            AuditHash = "H1", EntryCode = "C1", Description = "Late evening VN"
        });

        var dateOnly = new DateTime(2026, 11, 24, 0, 0, 0, DateTimeKind.Unspecified);
        var entries = await _service.GetEntriesAsync(accountId, branchId, dateOnly, dateOnly, 1, 10);
        Assert.Single(entries);
    }

    private sealed class AlwaysLockedTaxGuard : MT_GRMS.Application.Tax.ITaxPeriodLockGuard
    {
        public Task<bool> IsPeriodFinalizedAsync(DateTime dateUtc, Guid? branchId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task ValidateTaxPeriodUnlockedAsync(DateTime dateUtc, string actionDescription, Guid? branchId = null, CancellationToken cancellationToken = default) =>
            throw new BusinessException("TAX_PERIOD_FINALIZED", $"Kỳ thuế đã khóa sổ, không thể {actionDescription}.");
    }

    [Fact]
    public async Task FinalizedTaxPeriod_DoesNotBlockReceiptPaymentTransferOrVoid()
    {
        var branchId = Guid.NewGuid();
        var acc1 = new FinanceAccount
        {
            Id = Guid.NewGuid(), BranchId = branchId, AccountType = FinanceAccountType.Till,
            AccountName = "Két 1", CurrentBalance = 1_000_000m, IsActive = true
        };
        var acc2 = new FinanceAccount
        {
            Id = Guid.NewGuid(), BranchId = branchId, AccountType = FinanceAccountType.Safe,
            AccountName = "Két sắt", CurrentBalance = 500_000m, IsActive = true
        };
        var manualEntry = new CashbookEntry
        {
            Id = Guid.NewGuid(), AccountId = acc1.Id, BranchId = branchId, SourceType = "MANUAL",
            EntryType = CashbookEntryType.Receipt, Amount = 100_000m, OccurredAtUtc = DateTime.UtcNow, AuditHash = "H1"
        };
        _accountRepo.Items.AddRange(new[] { acc1, acc2 });
        _cashbookRepo.Accounts.AddRange(new[] { acc1, acc2 });
        _cashbookRepo.Items.Add(manualEntry);

        var service = new CashbookService(
            _cashbookRepo,
            _accountRepo,
            _shiftRepo,
            _auditHashService,
            _tenantContext,
            _unitOfWork,
            taxPeriodLockGuard: new AlwaysLockedTaxGuard());

        var receipt = await service.CreateReceiptAsync(new CreateReceiptRequest(acc1.Id, 50_000m, "Nạp vốn", "Nạp vốn đầu kỳ", "PT-1", "OWNER_DEPOSIT", CashbookTaxTreatment.NonTaxableReceipt));
        var payment = await service.CreatePaymentAsync(new CreatePaymentRequest(acc1.Id, 50_000m, "Rút vốn", "Rút vốn chủ", "PC-1", "OWNER_DRAW", CashbookTaxTreatment.NonDeductibleExpense));
        var transfer = await service.TransferFundsAsync(new TransferFundRequest(acc1.Id, acc2.Id, 50_000m, "Chuyển quỹ"));
        var voidEntry = await service.VoidTransactionAsync(manualEntry.Id, new VoidEntryRequest("Hủy sai"));

        Assert.Equal(50_000m, receipt.Amount);
        Assert.Equal(50_000m, payment.Amount);
        Assert.Equal(50_000m, transfer.Payment.Amount);
        Assert.Equal("COMPENSATING", voidEntry.SourceType);
    }

    [Fact]
    public async Task DisburseExpense_WhenVoucherIsNonDeductible_ClassifiesAsNonDeductibleExpense()
    {
        var expenseRepo = new FakeGenericRepository<ExpenseVoucher>();
        var voucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            BranchId = Guid.NewGuid(),
            VoucherCode = "EXP-ND-01",
            Category = "Phạt hành chính",
            BeneficiaryName = "Cơ quan chức năng",
            Amount = 200_000m,
            Nature = FinancialNature.OperatingExpense,
            IsTaxDeductible = false
        };
        expenseRepo.Items.Add(voucher);

        var till = new FinanceAccount
        {
            Id = Guid.NewGuid(), BranchId = voucher.BranchId, AccountType = FinanceAccountType.Till,
            AccountName = "Két quầy", CurrentBalance = 1_000_000m, IsActive = true
        };
        _accountRepo.Items.Add(till);
        _cashbookRepo.Accounts.Add(till);

        var serviceWithExpenses = new CashbookService(
            _cashbookRepo,
            _accountRepo,
            _shiftRepo,
            _auditHashService,
            _tenantContext,
            _unitOfWork,
            expenseVoucherRepo: expenseRepo);

        var entry = await serviceWithExpenses.DisburseCashAsync(
            till.Id, FinanceAccountType.Till, voucher.Amount, "EXPENSE", voucher.Id, voucher.VoucherCode, "Chi phạt");

        Assert.Equal(FinancialNature.OperatingExpense, entry.FinancialNature);
        Assert.Equal(CashbookTaxTreatment.NonDeductibleExpense, entry.TaxTreatment);
    }

    [Fact]
    public async Task GetEntriesPageAsync_WhenExpenseReversedFromExpenseModule_MarksOriginalVoidedAndBlocksDirectCashbookVoid()
    {
        var expenseRepo = new FakeGenericRepository<ExpenseVoucher>();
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

        var voucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            VoucherCode = "EXP-2026-99",
            Category = "Tiền điện",
            BeneficiaryName = "EVN",
            Amount = 300_000m,
            ExpenseDate = DateTime.UtcNow,
            Nature = FinancialNature.OperatingExpense,
            IsTaxDeductible = true,
            Status = ExpenseVoucherStatus.Paid,
            PaymentSourceAccountId = till.Id,
            PaymentSourceType = FinanceAccountType.Till
        };
        expenseRepo.Items.Add(voucher);

        var serviceWithExpenses = new CashbookService(
            _cashbookRepo,
            _accountRepo,
            _shiftRepo,
            _auditHashService,
            _tenantContext,
            _unitOfWork,
            expenseVoucherRepo: expenseRepo);

        var expenseEntry = await serviceWithExpenses.DisburseCashAsync(
            till.Id, FinanceAccountType.Till, voucher.Amount, "EXPENSE", voucher.Id, voucher.VoucherCode, "Chi điện");
        Assert.Equal(700_000m, till.CurrentBalance);

        // Direct void from Cashbook must be blocked; reversal must originate from Service Expenses module
        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            serviceWithExpenses.VoidTransactionAsync(expenseEntry.Id, new VoidEntryRequest("Thử đảo trực tiếp từ sổ quỹ")));
        Assert.Equal("CANNOT_VOID_SYSTEM_ENTRY", ex.ErrorCode);

        // When Service Expenses reverses the voucher and posts EXPENSE_REVERSAL to Cashbook:
        await serviceWithExpenses.ReceiveCashAsync(
            till.Id, FinanceAccountType.Till, voucher.Amount, "EXPENSE_REVERSAL", voucher.Id, "REV-" + voucher.VoucherCode, "Hoàn tiền từ FE-07");
        Assert.Equal(1_000_000m, till.CurrentBalance);

        // Cashbook reflects original EXPENSE as IsVoided and EXPENSE_REVERSAL as COMPENSATING
        var voidedPage = await serviceWithExpenses.GetEntriesPageAsync(
            till.Id, branchId, null, null, 1, 20, status: "VOIDED");
        var voidedItem = Assert.Single(voidedPage.Items);
        Assert.Equal(expenseEntry.Id, voidedItem.Id);
        Assert.True(voidedItem.IsVoided);

        var compPage = await serviceWithExpenses.GetEntriesPageAsync(
            till.Id, branchId, null, null, 1, 20, status: "COMPENSATING");
        var compItem = Assert.Single(compPage.Items);
        Assert.Equal("EXPENSE_REVERSAL", compItem.SourceType);

        var activePage = await serviceWithExpenses.GetEntriesPageAsync(
            till.Id, branchId, null, null, 1, 20, status: "ACTIVE");
        Assert.Empty(activePage.Items);
    }

    [Theory]
    [InlineData("EXPENSE")]
    [InlineData("SALARY")]
    [InlineData("SALARY_ADVANCE")]
    [InlineData("PREORDER_DEPOSIT")]
    [InlineData("BUSINESS_DAY_CLOSE")]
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
            OccurredAtUtc = DateTime.UtcNow,
            AuditHash = "H-SYS"
        };
        _cashbookRepo.Items.Add(sysEntry);

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.VoidTransactionAsync(sysEntry.Id, new VoidEntryRequest("Thử đảo nguồn hệ thống")));
        Assert.Equal("CANNOT_VOID_SYSTEM_ENTRY", ex.ErrorCode);
    }

    [Fact]
    public async Task AutomaticClassification_MapsSalaryPreorderEodAndRefundCleanly_WithoutReviewRequired()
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
        var preorderEntry = await _service.ReceiveCashAsync(
            till.Id, FinanceAccountType.Till, 300_000m, "PREORDER_DEPOSIT", Guid.NewGuid(), "PO-DEP-01", "Thu cọc");
        var eodEntry = await _service.ReceiveCashAsync(
            till.Id, FinanceAccountType.Till, 1_000_000m, "BUSINESS_DAY_CLOSE", Guid.NewGuid(), "EOD-01", "Chốt doanh thu ngày");

        Assert.Equal(FinancialNature.OperatingExpense, salaryEntry.FinancialNature);
        Assert.Equal(CashbookTaxTreatment.DeductibleExpense, salaryEntry.TaxTreatment);

        Assert.Equal(FinancialNature.OperatingExpense, advanceEntry.FinancialNature);
        Assert.Equal(CashbookTaxTreatment.DeductibleExpense, advanceEntry.TaxTreatment);

        Assert.Equal(FinancialNature.OtherIncome, refundEntry.FinancialNature);
        Assert.Equal(CashbookTaxTreatment.NonTaxableReceipt, refundEntry.TaxTreatment);

        Assert.Equal(FinancialNature.OtherIncome, preorderEntry.FinancialNature);
        Assert.Equal(CashbookTaxTreatment.TaxableRevenue, preorderEntry.TaxTreatment);

        Assert.Equal(FinancialNature.OtherIncome, eodEntry.FinancialNature);
        Assert.Equal(CashbookTaxTreatment.TaxableRevenue, eodEntry.TaxTreatment);
    }
}
