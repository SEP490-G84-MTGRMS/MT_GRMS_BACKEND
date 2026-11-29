using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Inventory.SupplierVisits;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Api.Controllers;

[ApiController]
[Route("api/inventory/supplier-visits")]
[Authorize(Policy = "TenantOwnerOrAssignedBranchStaff")]
public class SupplierDirectVisitsController : BaseApiController
{
    private const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private readonly ISupplierDirectVisitService _service;

    public SupplierDirectVisitsController(ISupplierDirectVisitService service)
    {
        _service = service;
    }

    [HttpGet("eligibility")]
    public async Task<IActionResult> GetEligibility(CancellationToken cancellationToken)
    {
        var result = await _service.GetEligibilityAsync(cancellationToken);
        return Ok(ApiResponse<SupplierVisitEligibilityDto>.Ok(result));
    }

    [HttpGet("scope")]
    public async Task<IActionResult> GetSupplierScope(
        [FromQuery] Guid supplierId,
        [FromQuery] Guid? branchId,
        CancellationToken cancellationToken)
    {
        var result = await _service.GetSupplierScopeAsync(supplierId, branchId, cancellationToken);
        return Ok(ApiResponse<SupplierVisitScopeDto>.Ok(result));
    }

    [HttpPost("export-excel")]
    public async Task<IActionResult> ExportExcel(
        [FromBody] ExportSupplierVisitExcelRequest request,
        CancellationToken cancellationToken)
    {
        var file = await _service.ExportExcelTemplateAsync(request, cancellationToken);
        return File(file.Content, XlsxContentType, file.FileName);
    }

    [HttpPost("import-preview")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> ImportPreview(
        [FromForm] Guid supplierId,
        [FromForm] Guid? branchId,
        IFormFile? file,
        CancellationToken cancellationToken)
    {
        if (file == null || file.Length == 0)
        {
            throw new BusinessException("FILE_REQUIRED", "Vui lòng chọn file Excel (.xlsx) để kiểm tra trước khi nhập.");
        }

        await using var stream = file.OpenReadStream();
        var result = await _service.PreviewExcelImportAsync(supplierId, branchId, stream, cancellationToken);
        return Ok(ApiResponse<SupplierVisitPreviewResultDto>.Ok(result));
    }

    [HttpPost("preview-lines")]
    public async Task<IActionResult> PreviewLines(
        [FromBody] PreviewSupplierVisitLinesRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _service.PreviewLinesAsync(request, cancellationToken);
        return Ok(ApiResponse<SupplierVisitPreviewResultDto>.Ok(result));
    }

    [HttpPost("confirm")]
    public async Task<IActionResult> Confirm(
        [FromBody] ConfirmSupplierVisitCommand command,
        CancellationToken cancellationToken)
    {
        var result = await _service.ConfirmAsync(command, cancellationToken);
        return Ok(ApiResponse<ConfirmSupplierVisitResultDto>.Ok(result, "Đã hoàn tất nhập & đổi trả trực tiếp với Sales NCC."));
    }
}

