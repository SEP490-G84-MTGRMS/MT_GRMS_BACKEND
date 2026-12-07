using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Api.Filters;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Tax;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Constants;

namespace MT_GRMS.Api.Controllers;

/// <summary>
/// API phân hệ Thuế Hộ kinh doanh tối giản (chuẩn NĐ 141/2026, NĐ 68/2026 &amp; TT 152/2025).
/// mọi số liệu tính động từ Orders + CashbookEntries + EInvoices điều chỉnh.
/// </summary>
[Route("api/tax/household")]
[Authorize(Roles = SystemRoles.StoreOwner)]
public sealed class HouseholdTaxController : BaseApiController
{
    private readonly IHouseholdTaxService _taxService;
    private readonly ITaxExportService _exportService;

    public HouseholdTaxController(IHouseholdTaxService taxService, ITaxExportService exportService)
    {
        _taxService = taxService;
        _exportService = exportService;
    }

    [HttpGet("profile")]
    public async Task<ActionResult<ApiResponse<TaxProfileResponse>>> GetProfile(CancellationToken ct)
    {
        var result = await _taxService.GetTaxProfileAsync(ct);
        return Ok(ApiResponse<TaxProfileResponse>.Ok(result));
    }

    [HttpPut("profile")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<TaxProfileResponse>>> UpdateProfile(
        [FromBody] UpdateTaxProfileRequest request,
        CancellationToken ct)
    {
        var result = await _taxService.UpdateTaxProfileAsync(request, ct);
        return Ok(ApiResponse<TaxProfileResponse>.Ok(result, "Cập nhật hồ sơ thuế thành công."));
    }

    [HttpGet("summary")]
    public async Task<ActionResult<ApiResponse<HouseholdTaxSummaryResponse>>> GetSummary(
        [FromQuery] int? year,
        CancellationToken ct)
    {
        var effectiveYear = year ?? HouseholdTaxService.ConvertToVietnamDate(DateTime.UtcNow).Year;
        var result = await _taxService.GetTaxSummaryAsync(effectiveYear, ct);
        return Ok(ApiResponse<HouseholdTaxSummaryResponse>.Ok(result));
    }

    [HttpGet("revenue-book")]
    public async Task<ActionResult<ApiResponse<PagedResult<TaxRevenueBookRowDto>>>> GetRevenueBook(
        [FromQuery] TaxRevenueBookQuery query,
        CancellationToken ct)
    {
        var normalized = query.Year == 0
            ? query with { Year = HouseholdTaxService.ConvertToVietnamDate(DateTime.UtcNow).Year }
            : query;
        var result = await _taxService.GetRevenueBookPageAsync(normalized, ct);
        return Ok(ApiResponse<PagedResult<TaxRevenueBookRowDto>>.Ok(result));
    }

    [HttpPost("orders/{orderId:guid}/exclude")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<object>>> ExcludeOrder(
        [FromRoute] Guid orderId,
        [FromBody] ExcludeOrderFromTaxRequest request,
        CancellationToken ct)
    {
        await _taxService.ExcludeOrderFromTaxAsync(orderId, request, ct);
        return Ok(ApiResponse<object>.Ok(new { OrderId = orderId }, "Đã loại trừ đơn hàng nội bộ khỏi sổ doanh thu thuế."));
    }

    [HttpPost("orders/{orderId:guid}/restore")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<object>>> RestoreOrder(
        [FromRoute] Guid orderId,
        CancellationToken ct)
    {
        await _taxService.RestoreOrderToTaxAsync(orderId, ct);
        return Ok(ApiResponse<object>.Ok(new { OrderId = orderId }, "Đã khôi phục đơn hàng vào sổ doanh thu thuế."));
    }

    [HttpPut("period-filings")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<TaxPeriodFilingDto>>> UpdatePeriodFiling(
        [FromBody] UpdatePeriodFilingStatusRequest request,
        CancellationToken ct)
    {
        var result = await _taxService.UpdatePeriodFilingStatusAsync(request, ct);
        return Ok(ApiResponse<TaxPeriodFilingDto>.Ok(result, "Đã cập nhật trạng thái nộp tờ khai kỳ tính thuế."));
    }

    [HttpGet("export-excel")]
    public async Task<IActionResult> ExportExcel(
        [FromQuery] int? year,
        [FromQuery] int? quarter,
        CancellationToken ct)
    {
        var effectiveYear = year ?? HouseholdTaxService.ConvertToVietnamDate(DateTime.UtcNow).Year;
        var bytes = await _exportService.ExportTaxReportExcelAsync(effectiveYear, quarter, ct);
        var suffix = quarter.HasValue ? $"Q{quarter.Value}" : "CaNam";
        return File(
            bytes,
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"BaoCaoThue_{effectiveYear}_{suffix}.xlsx");
    }
}
