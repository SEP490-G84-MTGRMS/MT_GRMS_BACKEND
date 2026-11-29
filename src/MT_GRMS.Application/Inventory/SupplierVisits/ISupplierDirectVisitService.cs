using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MT_GRMS.Application.Inventory.SupplierVisits;

public interface ISupplierDirectVisitService
{
    Task<SupplierVisitEligibilityDto> GetEligibilityAsync(CancellationToken cancellationToken = default);

    Task<SupplierVisitScopeDto> GetSupplierScopeAsync(
        Guid supplierId,
        Guid? branchId = null,
        CancellationToken cancellationToken = default);

    Task<SupplierVisitExcelFileDto> ExportExcelTemplateAsync(
        ExportSupplierVisitExcelRequest request,
        CancellationToken cancellationToken = default);

    Task<SupplierVisitPreviewResultDto> PreviewExcelImportAsync(
        Guid supplierId,
        Guid? branchId,
        Stream excelStream,
        CancellationToken cancellationToken = default);

    Task<SupplierVisitPreviewResultDto> PreviewLinesAsync(
        PreviewSupplierVisitLinesRequest request,
        CancellationToken cancellationToken = default);

    Task<ConfirmSupplierVisitResultDto> ConfirmAsync(
        ConfirmSupplierVisitCommand command,
        CancellationToken cancellationToken = default);
}

