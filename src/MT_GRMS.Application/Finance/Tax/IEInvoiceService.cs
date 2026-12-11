using MT_GRMS.Application.Common;
using MT_GRMS.Application.Tax.Dtos;

namespace MT_GRMS.Application.Tax;

public interface IEInvoiceService
{
    Task<EInvoicePagedResult> GetPageAsync(EInvoiceQuery query, CancellationToken cancellationToken = default);
    Task<EInvoiceDetailDto> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<EInvoiceDto> CreateFromOrderAsync(CreateEInvoiceFromOrderRequest request, CancellationToken cancellationToken = default);
    Task<EInvoiceDto> UpdateBuyerAsync(Guid id, UpdateEInvoiceBuyerRequest request, CancellationToken cancellationToken = default);
    Task<EInvoiceDto> CreateAdjustmentAsync(CreateAdjustmentEInvoiceRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EInvoiceDto>> MarkSubmittedAsync(MarkEInvoicesSubmittedRequest request, CancellationToken cancellationToken = default);
    Task<SePayExportBundleDto> ExportSePayJsonBundleAsync(ExportEInvoicesRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EInvoiceDetailDto>> GetValidatedDetailsForExportAsync(ExportEInvoicesRequest request, CancellationToken cancellationToken = default);
    Task DeleteDraftAsync(Guid id, CancellationToken cancellationToken = default);
}
