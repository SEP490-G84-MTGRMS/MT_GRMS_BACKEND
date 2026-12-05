using System.Linq.Expressions;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.UnitTests;

public class TaxPaymentCashbookServiceTests
{
    [Fact]
    public async Task CreateTaxPayment_WhenActorIsNotOwnerOrAdmin_RejectsBeforeMutation()
    {
        var tenantContext = new FakeTenantContext { CurrentRole = "EMPLOYEE" };
        var service = CreateService(tenantContext, out _, out _);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.CreatePaymentAsync(
            new CreatePaymentRequest(
                Guid.NewGuid(), 100_000m, "Nộp thuế", "Nộp thuế quý 1", "TAX-REF-001",
                CategoryCode: "TAX_PAYMENT", IsTaxApplicable: false)));
    }

    [Fact]
    public async Task CreateTaxPayment_WhenSourceIsTill_RejectsPayment()
    {
        var tenantContext = new FakeTenantContext();
        var account = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantContext.CurrentTenantId,
            BranchId = tenantContext.CurrentBranchId,
            AccountType = FinanceAccountType.Till,
            AccountName = "Két thu ngân",
            CurrentBalance = 1_000_000m,
            IsActive = true
        };
        var service = CreateService(tenantContext, out var cashbookRepo, out _);
        cashbookRepo.Accounts.Add(account);

        var exception = await Assert.ThrowsAsync<BusinessException>(() => service.CreatePaymentAsync(
            new CreatePaymentRequest(
                account.Id, 100_000m, "Nộp thuế", "Nộp thuế quý 1", "TAX-REF-002",
                CategoryCode: "TAX_PAYMENT", IsTaxApplicable: false)));

        Assert.Equal("TILL_MANUAL_VOUCHER_DENIED", exception.ErrorCode);
        Assert.Equal(1_000_000m, account.CurrentBalance);
    }

    [Fact]
    public async Task CreateTaxPayment_WithoutReferenceCode_RejectsWithEvidenceRequired()
    {
        var tenantContext = new FakeTenantContext();
        var account = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantContext.CurrentTenantId,
            BranchId = tenantContext.CurrentBranchId,
            AccountType = FinanceAccountType.Bank,
            AccountName = "Ngân hàng cửa hàng",
            CurrentBalance = 2_000_000m,
            IsActive = true
        };
        var service = CreateService(tenantContext, out var cashbookRepo, out _);
        cashbookRepo.Accounts.Add(account);

        var exception = await Assert.ThrowsAsync<BusinessException>(() => service.CreatePaymentAsync(
            new CreatePaymentRequest(
                account.Id, 500_000m, "Nộp thuế", "Nộp thuế quý 1", ReferenceCode: null,
                CategoryCode: "TAX_PAYMENT", IsTaxApplicable: false)));

        Assert.Equal("EVIDENCE_REQUIRED", exception.ErrorCode);
        Assert.Equal(2_000_000m, account.CurrentBalance);
        Assert.Empty(cashbookRepo.Entries);
    }

    [Fact]
    public async Task CreateTaxPayment_WithValidBankAndReference_CreatesAppendOnlyTaxPaymentEntry()
    {
        var tenantContext = new FakeTenantContext();
        var account = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantContext.CurrentTenantId,
            BranchId = tenantContext.CurrentBranchId,
            AccountType = FinanceAccountType.Bank,
            AccountName = "Ngân hàng cửa hàng",
            CurrentBalance = 2_000_000m,
            IsActive = true
        };
        var service = CreateService(tenantContext, out var cashbookRepo, out var accountRepo);
        cashbookRepo.Accounts.Add(account);
        accountRepo.Items.Add(account);

        var result = await service.CreatePaymentAsync(new CreatePaymentRequest(
            account.Id,
            500_000m,
            "Nộp thuế nhà nước",
            "Nộp thuế quý 1",
            "TAX-REF-003",
            CategoryCode: "TAX_PAYMENT",
            IsTaxApplicable: false,
            CounterpartyType: "TAX_AUTHORITY",
            CounterpartyName: "Kho bạc Nhà nước"));

        Assert.Equal(1_500_000m, account.CurrentBalance);
        Assert.False(result.IsTaxApplicable);
        Assert.Equal("TAX_PAYMENT", result.CategoryCode);

        var entry = Assert.Single(cashbookRepo.Entries);
        Assert.Equal("MANUAL", entry.SourceType);
        Assert.Equal("TAX_PAYMENT", entry.CategoryCode);
        Assert.False(entry.IsTaxApplicable);
        Assert.Equal(CounterpartyType.TAX_AUTHORITY, entry.CounterpartyType);
        Assert.Equal("Kho bạc Nhà nước", entry.CounterpartyName);
        Assert.Equal("TAX-REF-003", entry.ReferenceCode);
        Assert.Equal(CashbookEntryType.Payment, entry.EntryType);
        Assert.Equal(1_500_000m, entry.BalanceAfter);
    }

    private static CashbookService CreateService(
        FakeTenantContext tenantContext,
        out FakeCashbookRepository cashbookRepo,
        out FakeRepository<FinanceAccount> accountRepo)
    {
        cashbookRepo = new FakeCashbookRepository();
        accountRepo = new FakeRepository<FinanceAccount>();

        return new CashbookService(
            cashbookRepo,
            accountRepo,
            new FakeRepository<ShiftZReport>(),
            tenantContext,
            new FakeUnitOfWork());
    }

    private sealed class FakeTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-tax-payment";
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public Guid? CurrentBranchId { get; set; } = Guid.NewGuid();
        public string CurrentRole { get; set; } = "STORE_OWNER";
        public void SetContext(string tenantId, Guid userId, Guid? branchId) => (CurrentTenantId, CurrentUserId, CurrentBranchId) = (tenantId, userId, branchId);
        public void SetRole(string? role) => CurrentRole = role?.Trim() ?? string.Empty;
    }

    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(1);
    }

    private class FakeRepository<T> : IRepository<T> where T : class, ITenantEntity
    {
        public List<T> Items { get; } = [];
        public Task<T?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(Items.SingleOrDefault(x => x.Id == id));
        public Task<IReadOnlyList<T>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<T>>(Items);
        public Task<IReadOnlyList<T>> FindAsync(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<T>>(Items.AsQueryable().Where(predicate).ToList());
        public Task AddAsync(T entity, CancellationToken cancellationToken = default)
        {
            Items.Add(entity);
            return Task.CompletedTask;
        }
        public void Update(T entity) { }
        public void Delete(T entity) => Items.Remove(entity);
    }

    private sealed class FakeCashbookRepository : FakeRepository<CashbookEntry>, ICashbookRepository
    {
        public List<FinanceAccount> Accounts { get; } = [];
        public List<CashbookEntry> Entries => Items;
        public Task<FinanceAccount?> GetAccountWithLockAsync(Guid accountId, CancellationToken ct = default) => Task.FromResult(Accounts.SingleOrDefault(a => a.Id == accountId));
        public Task<ShiftZReport?> GetActiveShiftByTillIdAsync(Guid tillId, CancellationToken ct = default) => Task.FromResult<ShiftZReport?>(null);
        public Task<ShiftZReport?> GetLastClosedShiftByTillIdAsync(Guid tillId, CancellationToken ct = default) => Task.FromResult<ShiftZReport?>(null);
    }
}
