using FluentValidation;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Debt;
using MT_GRMS.Application.Debt.Dtos;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using System.Linq.Expressions;
using Xunit;

namespace MT_GRMS.UnitTests;

public class CustomerDebtServiceTests
{
    private sealed class Tenant : ITenantContext
    {
        public string CurrentTenantId => "tenant-test";
        public Guid CurrentUserId => Guid.NewGuid();
        public Guid? CurrentBranchId => null;
        public string CurrentRole { get; private set; } = "STORE_OWNER";
        public void SetContext(string tenantId, Guid userId, Guid? branchId) { }
        public void SetRole(string? role) => CurrentRole = role ?? "";
    }

    private sealed class UnitOfWork : IUnitOfWork
    {
        public int SaveCount { get; private set; }
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveCount++;
            return Task.FromResult(1);
        }
    }

    private sealed class Customers : ICustomerDebtRepository
    {
        public Customer? Customer { get; set; }
        public HashSet<string> RecordedRefs { get; } = new(StringComparer.Ordinal);
        public Task<Customer?> GetByIdReadOnlyAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Customer?.Id == id ? Customer : null);
        public Task<Customer?> GetCustomerWithLockAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Customer?.Id == id ? Customer : null);
        public Task<Customer?> GetByCodeWithLockAsync(string tenantId, string customerCode, CancellationToken ct = default)
            => Task.FromResult(Customer != null && string.Equals(Customer.CustomerCode, customerCode, StringComparison.OrdinalIgnoreCase) ? Customer : null);
        public Task<bool> HasCashbookReferenceAsync(string tenantId, string referenceCode, CancellationToken ct = default)
            => Task.FromResult(RecordedRefs.Contains(referenceCode));
        public Task<List<CustomerDebtLedgerItemResponse>> GetLedgerAsync(Guid id, int page, int pageSize, CancellationToken ct = default)
            => Task.FromResult(new List<CustomerDebtLedgerItemResponse>());
        public Task<Customer?> GetByIdAsync(Guid id, CancellationToken ct = default) => GetCustomerWithLockAsync(id, ct);
        public Task<IReadOnlyList<Customer>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Customer>>(Customer == null ? [] : [Customer]);
        public Task<IReadOnlyList<Customer>> FindAsync(Expression<Func<Customer, bool>> predicate, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Customer>>(Customer == null ? [] : [Customer]);
        public Task AddAsync(Customer entity, CancellationToken ct = default) { Customer = entity; return Task.CompletedTask; }
        public void Update(Customer entity) => Customer = entity;
        public void Delete(Customer entity) => Customer = null;
    }

    private sealed class Cashbook : ICashbookService
    {
        public decimal Received { get; private set; }
        public SystemCashReceiptRequest? LastRequest { get; private set; }
        public FinanceAccountType SimulatedAccountType { get; set; } = FinanceAccountType.Safe;
        public SepayConnectionStatus SimulatedSepayStatus { get; set; } = SepayConnectionStatus.NotConfigured;

        public Task<CashbookEntryResponse> ReceiveCashAsync(SystemCashReceiptRequest request, CancellationToken ct = default)
        {
            if (request.DisallowTill && SimulatedAccountType == FinanceAccountType.Till)
                throw new BusinessException("TILL_DEBT_REPAYMENT_DENIED", "Két quầy chỉ dùng cho bán hàng trong ca nhân viên.");
            if (request.DisallowConnectedSepayBank && SimulatedAccountType == FinanceAccountType.Bank && SimulatedSepayStatus == SepayConnectionStatus.Connected)
                throw new BusinessException("SEPAY_BANK_MANUAL_REPAYMENT_BLOCKED", "Tài khoản đang bật SePay tự động.");

            LastRequest = request;
            Received += request.Amount;
            return Task.FromResult(new CashbookEntryResponse(
                Guid.NewGuid(), "PT-001", request.AccountId, SimulatedAccountType.ToString(),
                null, "Receipt", request.Amount, request.Amount, request.SourceType,
                request.SourceId, request.ReferenceCode, request.Description, DateTime.UtcNow,
                CounterpartyType: request.CounterpartyType?.ToString(),
                CounterpartyName: request.CounterpartyName));
        }

        public Task<CashbookEntryResponse> ReceiveCashAsync(Guid accountId, FinanceAccountType accountType, decimal amount, string sourceType, Guid? sourceId, string referenceCode, string description, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<CashbookEntryResponse> DisburseCashAsync(Guid accountId, FinanceAccountType accountType, decimal amount, string sourceType, Guid? sourceId, string referenceCode, string description, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<CashbookEntryResponse>> GetEntriesAsync(Guid? accountId, Guid? branchId, DateTime? fromDate, DateTime? toDate, int page = 1, int pageSize = 50, CashbookEntryType? entryType = null, string? sourceType = null, string? keyword = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<FinanceAccount> GetOrCreateTillAsync(Guid branchId, string tillName, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<FinanceAccount> GetOrCreateSafeAsync(Guid branchId, CancellationToken ct = default) => throw new NotImplementedException();
    }

    [Fact]
    public async Task Repayment_UpdatesTotalDebtAndCreatesReceiptWithCustomerCounterparty()
    {
        var customer = new Customer { Id = Guid.NewGuid(), Name = "Nguyễn Văn A", TotalDebt = 700_000m };
        var cashbook = new Cashbook();
        var uow = new UnitOfWork();
        var service = new CustomerDebtService(new Customers { Customer = customer }, cashbook, new Tenant(), uow);

        var result = await service.RepayDebtAsync(new RepayDebtRequest(customer.Id, 250_000m, Guid.NewGuid()));

        Assert.Equal(450_000m, customer.TotalDebt);
        Assert.Equal(250_000m, cashbook.Received);
        Assert.Equal(customer.Id, cashbook.LastRequest?.SourceId);
        Assert.Equal(CounterpartyType.CUSTOMER, cashbook.LastRequest?.CounterpartyType);
        Assert.Equal("Nguyễn Văn A", cashbook.LastRequest?.CounterpartyName);
        Assert.True(cashbook.LastRequest?.DisallowTill);
        Assert.True(cashbook.LastRequest?.DisallowConnectedSepayBank);
        Assert.Equal(450_000m, result.RemainingDebt);
        Assert.Equal(1, uow.SaveCount);
    }

    [Fact]
    public async Task Repayment_ToTill_IsBlockedByTwoDrawerRule()
    {
        var customer = new Customer { Id = Guid.NewGuid(), Name = "Khách", TotalDebt = 500_000m };
        var cashbook = new Cashbook { SimulatedAccountType = FinanceAccountType.Till };
        var service = new CustomerDebtService(new Customers { Customer = customer }, cashbook, new Tenant(), new UnitOfWork());

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.RepayDebtAsync(new RepayDebtRequest(customer.Id, 200_000m, Guid.NewGuid())));

        Assert.Equal("TILL_DEBT_REPAYMENT_DENIED", ex.ErrorCode);
        Assert.Equal(0m, cashbook.Received);
    }

    [Fact]
    public async Task ManualRepayment_ToConnectedSepayBank_IsBlockedToPreventDoubleCounting()
    {
        var customer = new Customer { Id = Guid.NewGuid(), Name = "Khách", TotalDebt = 500_000m };
        var cashbook = new Cashbook
        {
            SimulatedAccountType = FinanceAccountType.Bank,
            SimulatedSepayStatus = SepayConnectionStatus.Connected
        };
        var service = new CustomerDebtService(new Customers { Customer = customer }, cashbook, new Tenant(), new UnitOfWork());

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.RepayDebtAsync(new RepayDebtRequest(customer.Id, 200_000m, Guid.NewGuid())));

        Assert.Equal("SEPAY_BANK_MANUAL_REPAYMENT_BLOCKED", ex.ErrorCode);
        Assert.Equal(0m, cashbook.Received);
    }

    [Fact]
    public async Task SepayAutoRepayment_AppliesDebtAndSeparatesOverpaymentAndBlocksReplay()
    {
        var customer = new Customer { Id = Guid.NewGuid(), CustomerCode = "KH001", Name = "Nguyễn Văn A", TotalDebt = 300_000m };
        var repo = new Customers { Customer = customer };
        var cashbook = new Cashbook
        {
            SimulatedAccountType = FinanceAccountType.Bank,
            SimulatedSepayStatus = SepayConnectionStatus.Connected
        };
        var service = new CustomerDebtService(repo, cashbook, new Tenant(), new UnitOfWork());

        var result = await service.ApplySepayDebtRepaymentAsync(
            "tenant-test", Guid.NewGuid(), "KH001", 450_000m, "SEPAY-IN-999", "SePay thu nợ", DateTime.UtcNow);

        Assert.True(result.MatchedCustomer);
        Assert.False(result.IsIdempotentReplay);
        Assert.Equal(300_000m, result.AppliedAmount);
        Assert.Equal(150_000m, result.OverpaidAmount);
        Assert.Equal(0m, result.RemainingDebt);
        Assert.Equal(0m, customer.TotalDebt);
        Assert.Equal(300_000m, cashbook.Received);

        // Replay cùng mã giao dịch SePay -> bỏ qua an toàn
        repo.RecordedRefs.Add("SEPAY-IN-999");
        var replay = await service.ApplySepayDebtRepaymentAsync(
            "tenant-test", Guid.NewGuid(), "KH001", 450_000m, "SEPAY-IN-999", "SePay thu nợ", DateTime.UtcNow);
        Assert.True(replay.IsIdempotentReplay);
        Assert.Equal(300_000m, cashbook.Received);
    }

    [Fact]
    public async Task Repayment_ExceedingBalance_DoesNotChangeDebt()
    {
        var customer = new Customer { Id = Guid.NewGuid(), TotalDebt = 100_000m };
        var cashbook = new Cashbook();
        var service = new CustomerDebtService(new Customers { Customer = customer }, cashbook, new Tenant(), new UnitOfWork());
        var request = new RepayDebtRequest(customer.Id, 150_000m, Guid.NewGuid());

        var error = await Assert.ThrowsAsync<BusinessException>(() => service.RepayDebtAsync(request));

        Assert.Equal("REPAYMENT_EXCEEDS_DEBT", error.ErrorCode);
        Assert.Equal(100_000m, customer.TotalDebt);
        Assert.Equal(0m, cashbook.Received);
    }

    [Fact]
    public async Task Repayment_InvalidAmount_FailsFluentValidation()
    {
        var service = new CustomerDebtService(new Customers(), new Cashbook(), new Tenant(), new UnitOfWork());
        await Assert.ThrowsAsync<ValidationException>(() =>
            service.RepayDebtAsync(new RepayDebtRequest(Guid.NewGuid(), 0m, Guid.NewGuid())));
    }

    [Fact]
    public async Task Repayment_MissingCustomer_ThrowsCleanVietnameseNotFoundWithoutGuid()
    {
        var customerId = Guid.NewGuid();
        var service = new CustomerDebtService(new Customers(), new Cashbook(), new Tenant(), new UnitOfWork());
        var ex = await Assert.ThrowsAsync<NotFoundException>(() =>
            service.RepayDebtAsync(new RepayDebtRequest(customerId, 50_000m, Guid.NewGuid())));

        Assert.DoesNotContain(customerId.ToString(), ex.Message);
    }

    [Fact]
    public async Task Repayment_RequiresStoreOwner()
    {
        var tenant = new Tenant();
        tenant.SetRole("Cashier");
        var service = new CustomerDebtService(new Customers(), new Cashbook(), tenant, new UnitOfWork());
        var request = new RepayDebtRequest(Guid.NewGuid(), 1m, Guid.NewGuid());

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.RepayDebtAsync(request));
    }
}
