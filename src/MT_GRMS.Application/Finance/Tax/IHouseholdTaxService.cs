using MT_GRMS.Application.Common;
using MT_GRMS.Application.Tax.Dtos;

namespace MT_GRMS.Application.Tax;

public interface IHouseholdTaxService
{
    Task<TaxProfileResponse> GetTaxProfileAsync(CancellationToken cancellationToken = default);
    Task<TaxProfileResponse> UpdateTaxProfileAsync(UpdateTaxProfileRequest request, CancellationToken cancellationToken = default);
    Task<HouseholdTaxSummaryResponse> GetTaxSummaryAsync(int year, CancellationToken cancellationToken = default);
    Task<PagedResult<TaxRevenueBookRowDto>> GetRevenueBookPageAsync(TaxRevenueBookQuery query, CancellationToken cancellationToken = default);
    Task ExcludeOrderFromTaxAsync(Guid orderId, ExcludeOrderFromTaxRequest request, CancellationToken cancellationToken = default);
    Task RestoreOrderToTaxAsync(Guid orderId, CancellationToken cancellationToken = default);
    Task<TaxPeriodFilingDto> UpdatePeriodFilingStatusAsync(UpdatePeriodFilingStatusRequest request, CancellationToken cancellationToken = default);
}
