using MT_GRMS.Application.Common;
using MT_GRMS.Application.Debt.Dtos;
using MT_GRMS.Domain.Entities.Sales;

namespace MT_GRMS.Application.Debt;

/// <summary>
/// Cổng truy vấn CSDL thuần túy cho Khách hàng và Công nợ (Customers, Orders phát sinh nợ, CashbookEntries thu nợ).
/// </summary>
public interface ICustomerDebtRepository : IRepository<Customer>
{
    Task<Customer?> GetByIdReadOnlyAsync(Guid customerId, CancellationToken ct = default);
    Task<Customer?> GetCustomerWithLockAsync(Guid customerId, CancellationToken ct = default);
    Task<Customer?> GetByCodeWithLockAsync(string tenantId, string customerCode, CancellationToken ct = default)
        => throw new NotSupportedException();
    Task<bool> HasCashbookReferenceAsync(string tenantId, string referenceCode, CancellationToken ct = default)
        => throw new NotSupportedException();
    Task<List<CustomerDebtLedgerItemResponse>> GetLedgerAsync(Guid customerId, int page, int pageSize, CancellationToken ct = default);

    Task<List<Customer>> QueryCustomersAsync(string tenantId, string? keyword, string? normalizedTier, string? debtStatus, bool includeDebtOrderSearch, CancellationToken ct = default)
        => throw new NotSupportedException();
    Task<Dictionary<Guid, CustomerDebtOrderStat>> GetDebtOrderStatsAsync(string tenantId, IReadOnlyCollection<Guid> customerIds, CancellationToken ct = default)
        => throw new NotSupportedException();
    Task<List<CustomerInvoiceSummaryResponse>> GetRecentDebtInvoicesAsync(string tenantId, Guid customerId, int limit = 10, CancellationToken ct = default)
        => throw new NotSupportedException();
    Task<List<CustomerPaymentSummaryResponse>> GetRecentDebtPaymentsAsync(string tenantId, Guid customerId, int limit = 10, CancellationToken ct = default)
        => throw new NotSupportedException();
    Task<CustomerKpiSummaryResponse> GetKpiSummaryAsync(string tenantId, CancellationToken ct = default)
        => throw new NotSupportedException();
    Task<bool> ExistsByPhoneAsync(string tenantId, string phone, CancellationToken ct = default)
        => throw new NotSupportedException();
    Task<Customer?> GetByIdForUpdateAsync(string tenantId, Guid customerId, CancellationToken ct = default)
        => throw new NotSupportedException();
}
