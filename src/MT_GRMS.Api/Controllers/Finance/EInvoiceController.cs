using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Api.Filters;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Tax;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Constants;

namespace MT_GRMS.Api.Controllers;

/// <summary>
/// API Hóa đơn điện tử bán hàng HKD (mẫu 2 chuẩn SePay eInvoice Sandbox &amp; NĐ 70/2025).
/// </summary>
[Route("api/tax/einvoices")]
[Authorize(Roles = SystemRoles.StoreOwner)]
public sealed class EInvoiceController : BaseApiController
{
    private readonly IEInvoiceService _eInvoiceService;
    private readonly ITaxExportService? _exportService;

    public EInvoiceController(IEInvoiceService eInvoiceService)
        : this(eInvoiceService, null)
    {
    }

    public EInvoiceController(IEInvoiceService eInvoiceService, ITaxExportService? exportService)
    {
        _eInvoiceService = eInvoiceService;
        _exportService = exportService;
    }

    [HttpGet]
    public async Task<ActionResult<ApiResponse<EInvoicePagedResult>>> GetPage(
        [FromQuery] EInvoiceQuery query,
        CancellationToken ct)
    {
        var result = await _eInvoiceService.GetPageAsync(query, ct);
        return Ok(ApiResponse<EInvoicePagedResult>.Ok(result));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ApiResponse<EInvoiceDetailDto>>> GetById(
        [FromRoute] Guid id,
        CancellationToken ct)
    {
        var result = await _eInvoiceService.GetByIdAsync(id, ct);
        return Ok(ApiResponse<EInvoiceDetailDto>.Ok(result));
    }

    [HttpPost]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<EInvoiceDto>>> CreateFromOrder(
        [FromBody] CreateEInvoiceFromOrderRequest request,
        CancellationToken ct)
    {
        var result = await _eInvoiceService.CreateFromOrderAsync(request, ct);
        return Ok(ApiResponse<EInvoiceDto>.Ok(result, "Đã tạo hóa đơn điện tử từ đơn hàng."));
    }

    [HttpPut("{id:guid}")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<EInvoiceDto>>> UpdateBuyer(
        [FromRoute] Guid id,
        [FromBody] UpdateEInvoiceBuyerRequest request,
        CancellationToken ct)
    {
        var result = await _eInvoiceService.UpdateBuyerAsync(id, request, ct);
        return Ok(ApiResponse<EInvoiceDto>.Ok(result, "Đã cập nhật thông tin hóa đơn điện tử."));
    }

    [HttpPost("adjustments")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<EInvoiceDto>>> CreateAdjustment(
        [FromBody] CreateAdjustmentEInvoiceRequest request,
        CancellationToken ct)
    {
        var result = await _eInvoiceService.CreateAdjustmentAsync(request, ct);
        return Ok(ApiResponse<EInvoiceDto>.Ok(result, "Đã lập hóa đơn điều chỉnh thành công."));
    }

    [HttpPost("mark-submitted")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<EInvoiceDto>>>> MarkSubmitted(
        [FromBody] MarkEInvoicesSubmittedRequest request,
        CancellationToken ct)
    {
        var result = await _eInvoiceService.MarkSubmittedAsync(request, ct);
        return Ok(ApiResponse<IReadOnlyList<EInvoiceDto>>.Ok(result, "Đã xác nhận nộp hóa đơn điện tử."));
    }

    [HttpPost("export-sepay-json")]
    public async Task<ActionResult<ApiResponse<SePayExportBundleDto>>> ExportSePayJson(
        [FromBody] ExportEInvoicesRequest request,
        CancellationToken ct)
    {
        var result = await _eInvoiceService.ExportSePayJsonBundleAsync(request, ct);
        return Ok(ApiResponse<SePayExportBundleDto>.Ok(result, "Xuất gói dữ liệu chuẩn SePay Sandbox thành công."));
    }

    [HttpPost("export-excel")]
    public async Task<IActionResult> ExportExcel(
        [FromBody] ExportEInvoicesRequest request,
        CancellationToken ct)
    {
        if (_exportService is null)
            return StatusCode(500, ApiResponse<object>.Fail("EXPORT_UNAVAILABLE", "Dịch vụ xuất tệp Excel chưa sẵn sàng."));

        var bytes = await _exportService.ExportEInvoicesExcelAsync(request, ct);
        var yearPart = request.Year ?? HouseholdTaxService.ConvertToVietnamDate(DateTime.UtcNow).Year;
        var quarterPart = request.Quarter.HasValue ? $"_Q{request.Quarter.Value}" : string.Empty;
        return File(
            bytes,
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"BangKe_HoaDonDienTu_{yearPart}{quarterPart}.xlsx");
    }

    [HttpDelete("{id:guid}")]
    public async Task<ActionResult<ApiResponse<object>>> DeleteDraft(
        [FromRoute] Guid id,
        CancellationToken ct)
    {
        await _eInvoiceService.DeleteDraftAsync(id, ct);
        return Ok(ApiResponse<object>.Ok(new { Id = id }, "Đã xóa bản nháp hóa đơn điện tử."));
    }
}
