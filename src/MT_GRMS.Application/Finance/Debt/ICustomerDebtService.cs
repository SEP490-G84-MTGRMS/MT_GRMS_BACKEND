using MT_GRMS.Application.Debt.Dtos;

namespace MT_GRMS.Application.Debt;

/// <summary>
/// Dịch vụ quản lý Khách hàng và Công nợ phải thu (chuẩn 3 tầng).
/// </summary>
public interface ICustomerDebtService
{
    Task<RepaymentResultResponse> RepayDebtAsync(RepayDebtRequest request, CancellationToken ct = default);
    Task<List<CustomerDebtLedgerItemResponse>> GetLedgerAsync(Guid customerId, int page = 1, int pageSize = 50, CancellationToken ct = default);

    Task<SepayDebtRepaymentResult> ApplySepayDebtRepaymentAsync(
        string tenantId,
        Guid bankAccountId,
        string customerCode,
        decimal incomingAmount,
        string referenceCode,
        string description,
        DateTime occurredAtUtc,
        CancellationToken ct = default) => throw new NotSupportedException();

    Task<List<CustomerResponse>> GetCustomersAsync(CustomerListQuery query, CancellationToken ct = default)
        => throw new NotSupportedException();
    Task<CustomerResponse> GetCustomerByIdAsync(Guid id, CancellationToken ct = default)
        => throw new NotSupportedException();
    Task<CustomerResponse> CreateCustomerAsync(CreateCustomerRequest request, CancellationToken ct = default)
        => throw new NotSupportedException();
    Task<CustomerResponse> UpdateCustomerAsync(Guid id, UpdateCustomerRequest request, CancellationToken ct = default)
        => throw new NotSupportedException();
    Task<CustomerKpiSummaryResponse> GetDebtsSummaryAsync(CancellationToken ct = default)
        => throw new NotSupportedException();
}
