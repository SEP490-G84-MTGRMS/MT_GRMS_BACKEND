using MT_GRMS.Application.Common;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;

namespace MT_GRMS.Application.Tax;

/// <summary>Đầu vào nguyên bản từ POS, Sổ quỹ và HĐĐT điều chỉnh để tính thuế động theo năm.</summary>
public sealed record AnnualTaxSourceData(
    IReadOnlyList<TaxOrderRevenueRow> Orders,
    IReadOnlyList<TaxCashbookReceiptRow> CashbookReceipts,
    IReadOnlyList<TaxAdjustmentInvoiceRow> Adjustments,
    IReadOnlyList<TaxPeriodFiling> Filings
);

public sealed record TaxOrderRevenueRow(
    Guid Id,
    Guid BranchId,
    string BranchCode,
    string BranchName,
    DateTime OrderDateUtc,
    decimal GrossAmount,
    decimal DiscountAmount,
    decimal ReturnAmount,
    decimal VatTaxableAmount,
    decimal VatNonTaxableAmount
);

public sealed record TaxCashbookReceiptRow(
    Guid Id,
    Guid? BranchId,
    string BranchCode,
    string BranchName,
    DateTime OccurredAtUtc,
    decimal NetAmount
);

public sealed record TaxAdjustmentInvoiceRow(
    Guid Id,
    Guid BranchId,
    string BranchCode,
    string BranchName,
    DateOnly OriginInvoiceDate,
    Domain.Enums.EInvoiceAdjustmentType AdjustmentType,
    decimal Amount,
    bool VatTaxable
);

public interface IHouseholdTaxRepository
{
    Task<Tenant?> GetCurrentTenantAsync(CancellationToken cancellationToken = default);
    Task<Branch?> GetPrimaryActiveBranchAsync(CancellationToken cancellationToken = default);
    Task<AnnualTaxSourceData> GetAnnualTaxSourceDataAsync(int year, CancellationToken cancellationToken = default);
    Task<PagedResult<TaxRevenueBookRowDto>> GetRevenueBookPageAsync(TaxRevenueBookQuery query, CancellationToken cancellationToken = default);
    Task<Order?> GetOrderByIdForUpdateAsync(Guid orderId, CancellationToken cancellationToken = default);
    Task<bool> HasActiveEInvoiceForOrderAsync(Guid orderId, CancellationToken cancellationToken = default);
    Task<TaxPeriodFiling?> GetPeriodFilingAsync(int year, int quarter, CancellationToken cancellationToken = default);
    Task AddPeriodFilingAsync(TaxPeriodFiling filing, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TaxPeriodFiling>> GetPeriodFilingsByYearAsync(int year, CancellationToken cancellationToken = default);
}
