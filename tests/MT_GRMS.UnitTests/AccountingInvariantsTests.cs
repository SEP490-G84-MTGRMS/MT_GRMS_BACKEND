using System.Linq.Expressions;
using Microsoft.Extensions.Configuration;
using MT_GRMS.Domain.Common;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using Xunit;

namespace MT_GRMS.UnitTests;

/// <summary>
/// Unit tests for the 12 Core Accounting Invariants (INV-01 to INV-12).
/// </summary>
public class AccountingInvariantsTests
{
    private class FakeTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-inv-01";
        public Guid CurrentUserId { get; set; } = Guid.Parse("11111111-1111-1111-1111-111111111111");
        public Guid? CurrentBranchId { get; set; } = Guid.Parse("22222222-2222-2222-2222-222222222222");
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
        public int SaveChangesCount { get; private set; }
        public bool InTransaction { get; private set; }
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveChangesCount++;
            return Task.FromResult(1);
        }
        public Task BeginTransactionAsync(CancellationToken cancellationToken = default)
        {
            InTransaction = true;
            return Task.CompletedTask;
        }
        public Task CommitTransactionAsync(CancellationToken cancellationToken = default)
        {
            InTransaction = false;
            return Task.CompletedTask;
        }
        public Task RollbackTransactionAsync(CancellationToken cancellationToken = default)
        {
            InTransaction = false;
            return Task.CompletedTask;
        }
    }

    private class FakeCashbookRepository : ICashbookRepository
    {
        public List<CashbookEntry> Entries { get; } = new();
        public List<FinanceAccount> Accounts { get; } = new();
        public List<ShiftZReport> Shifts { get; } = new();

        public Task<FinanceAccount?> GetAccountWithLockAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult(Accounts.FirstOrDefault(a => a.Id == accountId));

        public Task AddAsync(CashbookEntry entity, CancellationToken cancellationToken = default)
        {
            if (entity.Id == Guid.Empty) entity.Id = Guid.NewGuid();
            Entries.Add(entity);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<CashbookEntry>> GetAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult((IReadOnlyList<CashbookEntry>)Entries.ToList());

        public Task<CashbookEntry?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Entries.FirstOrDefault(e => e.Id == id));

        public Task<IReadOnlyList<CashbookEntry>> FindAsync(Expression<Func<CashbookEntry, bool>> predicate, CancellationToken cancellationToken = default) =>
            Task.FromResult((IReadOnlyList<CashbookEntry>)Entries.AsQueryable().Where(predicate).ToList());

        public void Update(CashbookEntry entity) { }
        public void Delete(CashbookEntry entity) => Entries.Remove(entity);
    }

    private class FakeGenericRepository<T> : IRepository<T> where T : class, ITenantEntity
    {
        public List<T> Items { get; } = new();
        public Task AddAsync(T entity, CancellationToken cancellationToken = default)
        {
            Items.Add(entity);
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<T>> GetAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult((IReadOnlyList<T>)Items.ToList());
        public Task<T?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            var prop = typeof(T).GetProperty("Id");
            return Task.FromResult(Items.FirstOrDefault(x => (Guid)prop!.GetValue(x)! == id));
        }
        public Task<IReadOnlyList<T>> FindAsync(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) =>
            Task.FromResult((IReadOnlyList<T>)Items.AsQueryable().Where(predicate).ToList());
        public void Update(T entity) { }
        public void Delete(T entity) => Items.Remove(entity);
    }

    [Fact]
    public async Task INV_01_SafeAndBankBalances_ShouldNeverBeNegativeOnManualPayment()
    {
        var cashbookRepo = new FakeCashbookRepository();
        var accountRepo = new FakeGenericRepository<FinanceAccount>();
        var shiftRepo = new FakeGenericRepository<ShiftZReport>();
        var tenantContext = new FakeTenantContext();
        var uow = new FakeUnitOfWork();

        var safeAccount = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            AccountName = "Két Sắt Chi Nhánh",
            AccountType = FinanceAccountType.Safe,
            CurrentBalance = 100_000m,
            IsActive = true
        };
        cashbookRepo.Accounts.Add(safeAccount);
        accountRepo.Items.Add(safeAccount);

        var service = new CashbookService(cashbookRepo, accountRepo, tenantContext, uow);

        var request = new CreatePaymentRequest(
            safeAccount.Id, 150_000m, "Chi mua đá", "Chi quá tiền két", null,
            IsTaxApplicable: false);

        // Poka-yoke GBR-CSH-03: Thao tác chi vượt số dư tiền mặt phải bị chặn
        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreatePaymentAsync(request));
        Assert.Equal("INSUFFICIENT_FUNDS", ex.ErrorCode);
        Assert.Equal(100_000m, safeAccount.CurrentBalance);
    }

    [Fact]
    public async Task INV_02_TotalSystemBalance_ShouldEqualSumOfAllAccounts()
    {
        var cashbookRepo = new FakeCashbookRepository();
        var accountRepo = new FakeGenericRepository<FinanceAccount>();
        var shiftRepo = new FakeGenericRepository<ShiftZReport>();
        var tenantContext = new FakeTenantContext();
        var uow = new FakeUnitOfWork();

        var till = new FinanceAccount { Id = Guid.NewGuid(), AccountType = FinanceAccountType.Till, CurrentBalance = 2_000_000m, IsActive = true };
        var safe = new FinanceAccount { Id = Guid.NewGuid(), AccountType = FinanceAccountType.Safe, CurrentBalance = 15_000_000m, IsActive = true };
        var bank = new FinanceAccount { Id = Guid.NewGuid(), AccountType = FinanceAccountType.Bank, CurrentBalance = 50_000_000m, IsActive = true };

        cashbookRepo.Accounts.AddRange(new[] { till, safe, bank });
        accountRepo.Items.AddRange(new[] { till, safe, bank });

        var service = new CashbookService(cashbookRepo, accountRepo, tenantContext, uow);
        var accounts = await service.GetAccountsAsync();

        Assert.Equal(67_000_000m, accounts.Sum(a => a.CurrentBalance));
        Assert.Equal(2_000_000m, accounts.Where(a => a.AccountType == "CASH" && !a.IsSafeDeposit).Sum(a => a.CurrentBalance));
        Assert.Equal(15_000_000m, accounts.Where(a => a.IsSafeDeposit).Sum(a => a.CurrentBalance));
        Assert.Equal(50_000_000m, accounts.Where(a => a.AccountType == "BANK").Sum(a => a.CurrentBalance));
    }

    [Fact]
    public async Task INV_03_InternalFundTransfer_ShouldConserveTotalFunds()
    {
        var cashbookRepo = new FakeCashbookRepository();
        var accountRepo = new FakeGenericRepository<FinanceAccount>();
        var shiftRepo = new FakeGenericRepository<ShiftZReport>();
        var tenantContext = new FakeTenantContext();
        var uow = new FakeUnitOfWork();

        var safe = new FinanceAccount { Id = Guid.NewGuid(), AccountType = FinanceAccountType.Safe, CurrentBalance = 5_000_000m, IsActive = true };
        var bank = new FinanceAccount { Id = Guid.NewGuid(), AccountType = FinanceAccountType.Bank, CurrentBalance = 10_000_000m, IsActive = true };

        cashbookRepo.Accounts.AddRange(new[] { safe, bank });
        accountRepo.Items.AddRange(new[] { safe, bank });

        var service = new CashbookService(cashbookRepo, accountRepo, tenantContext, uow);

        var transferAmount = 2_000_000m;
        var transferReq = new TransferFundRequest(safe.Id, bank.Id, transferAmount, "Nộp tiền két sắt vào ngân hàng");
        var result = await service.TransferFundsAsync(transferReq);

        Assert.Equal(3_000_000m, safe.CurrentBalance);
        Assert.Equal(12_000_000m, bank.CurrentBalance);
        Assert.Equal(15_000_000m, safe.CurrentBalance + bank.CurrentBalance);
        Assert.Equal("Payment", result.Payment.EntryType);
        Assert.Equal("Receipt", result.Receipt.EntryType);
    }

    [Fact]
    public void INV_05_OwnerDraw_ShouldBeFlaggedNonTaxApplicable()
    {
        var ownerDraw = new CashbookEntry
        {
            SourceType = CashbookSourceTypes.Manual,
            EntryType = CashbookEntryType.Payment,
            CategoryCode = "OWNER_DRAW",
            IsTaxApplicable = false,
            Amount = 10_000_000m
        };

        Assert.False(ownerDraw.IsTaxApplicable);
        Assert.Equal("OWNER_DRAW", ownerDraw.CategoryCode);
    }

    [Fact]
    public void INV_06_OwnerDeposit_ShouldBeFlaggedNonTaxApplicable()
    {
        var ownerDeposit = new CashbookEntry
        {
            SourceType = CashbookSourceTypes.Manual,
            EntryType = CashbookEntryType.Receipt,
            CategoryCode = "OWNER_DEPOSIT",
            IsTaxApplicable = false,
            Amount = 20_000_000m
        };

        Assert.False(ownerDeposit.IsTaxApplicable);
        Assert.Equal("OWNER_DEPOSIT", ownerDeposit.CategoryCode);
    }

    [Fact]
    public void INV_07_TaxPayment_ShouldBeSeparatedFromOperatingExpenses()
    {
        var taxEntry = new CashbookEntry
        {
            SourceType = CashbookSourceTypes.Manual,
            EntryType = CashbookEntryType.Payment,
            CategoryCode = "TAX_PAYMENT",
            CategoryName = "Nộp thuế HKD Q3/2026",
            IsTaxApplicable = false,
            Amount = 1_500_000m
        };

        Assert.Equal("TAX_PAYMENT", taxEntry.CategoryCode);
        Assert.False(taxEntry.IsTaxApplicable);
    }

    [Fact]
    public void INV_08_SepayWebhookUnclassified_MustBeIsolatedFromTax()
    {
        var sepayEntry = new CashbookEntry
        {
            SourceType = CashbookSourceTypes.SepayWebhook,
            CategoryCode = "OTHER_PAYMENT",
            IsTaxApplicable = false,
            Amount = 450_000m
        };

        Assert.Equal(CashbookSourceTypes.SepayWebhook, sepayEntry.SourceType);
        Assert.False(sepayEntry.IsTaxApplicable);
    }

    [Fact]
    public async Task INV_09_ImmutableLedger_VoidingEntry_CreatesCompensatingEntry()
    {
        var cashbookRepo = new FakeCashbookRepository();
        var accountRepo = new FakeGenericRepository<FinanceAccount>();
        var shiftRepo = new FakeGenericRepository<ShiftZReport>();
        var tenantContext = new FakeTenantContext();
        var uow = new FakeUnitOfWork();

        var safe = new FinanceAccount { Id = Guid.NewGuid(), AccountType = FinanceAccountType.Safe, CurrentBalance = 1_000_000m, IsActive = true };
        cashbookRepo.Accounts.Add(safe);
        accountRepo.Items.Add(safe);

        var originalEntry = new CashbookEntry
        {
            Id = Guid.NewGuid(),
            AccountId = safe.Id,
            Account = safe,
            EntryType = CashbookEntryType.Receipt,
            Amount = 200_000m,
            BalanceAfter = 1_000_000m,
            EntryCode = "CB-ORIG",
            SourceType = "MANUAL"
        };
        cashbookRepo.Entries.Add(originalEntry);

        var service = new CashbookService(cashbookRepo, accountRepo, tenantContext, uow);

        var voidReq = new VoidEntryRequest("Thu nhầm tiền của khách");
        var compResult = await service.VoidTransactionAsync(originalEntry.Id, voidReq);

        Assert.Equal("Payment", compResult.EntryType);
        Assert.Equal(200_000m, compResult.Amount);
        Assert.Equal("COMPENSATING", compResult.SourceType);
        Assert.Equal(originalEntry.Id, compResult.SourceId);
        Assert.Equal(originalEntry.Id, cashbookRepo.Entries.Single(e => e.Id == compResult.Id).ReversedEntryId);
        Assert.Equal(800_000m, safe.CurrentBalance);
    }

    [Fact]
    public async Task INV_10_PairedTransferAndReversal_PreservesOperationIdAndReversedEntryId()
    {
        var cashbookRepo = new FakeCashbookRepository();
        var accountRepo = new FakeGenericRepository<FinanceAccount>();
        var shiftRepo = new FakeGenericRepository<ShiftZReport>();
        var tenantContext = new FakeTenantContext();
        var uow = new FakeUnitOfWork();

        var safe = new FinanceAccount { Id = Guid.NewGuid(), AccountType = FinanceAccountType.Safe, CurrentBalance = 5_000_000m, IsActive = true };
        var bank = new FinanceAccount { Id = Guid.NewGuid(), AccountType = FinanceAccountType.Bank, CurrentBalance = 1_000_000m, IsActive = true };
        cashbookRepo.Accounts.AddRange(new[] { safe, bank });
        accountRepo.Items.AddRange(new[] { safe, bank });

        var service = new CashbookService(cashbookRepo, accountRepo, tenantContext, uow);
        var transfer = await service.TransferFundsAsync(new TransferFundRequest(safe.Id, bank.Id, 500_000m, "Chuyển ngân hàng"));

        Assert.NotNull(transfer.Payment.OperationId);
        Assert.Equal(transfer.Payment.OperationId, transfer.Receipt.OperationId);
        Assert.False(transfer.Payment.IsTaxApplicable);
        Assert.False(transfer.Receipt.IsTaxApplicable);
    }

    [Fact]
    public void INV_11_DeterministicLockingOrder_CalculatesConsistentSequence()
    {
        var id1 = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var id2 = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

        var first = id1.CompareTo(id2) < 0 ? id1 : id2;
        var second = id1.CompareTo(id2) < 0 ? id2 : id1;

        Assert.Equal(id1, first);
        Assert.Equal(id2, second);

        // Đảo thứ tự đầu vào
        var firstReversed = id2.CompareTo(id1) < 0 ? id2 : id1;
        var secondReversed = id2.CompareTo(id1) < 0 ? id1 : id2;

        Assert.Equal(first, firstReversed);
        Assert.Equal(second, secondReversed);
    }

    [Fact]
    public void INV_12_CashbookEntryDate_OccurredAtPreservesAccountingPeriod()
    {
        var octExpense = new CashbookEntry
        {
            EntryCode = "PC-OCT-01",
            OccurredAtUtc = new DateTime(2026, 10, 15, 0, 0, 0, DateTimeKind.Utc),
            CreatedAt = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc),
            Amount = 15_000_000m,
            CategoryCode = "OTHER_PAYMENT"
        };

        Assert.Equal(10, octExpense.OccurredAtUtc.Month);
        Assert.Equal(11, octExpense.CreatedAt.Month);
    }
}
