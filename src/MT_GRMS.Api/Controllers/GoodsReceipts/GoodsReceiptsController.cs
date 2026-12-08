using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Application.GoodsReceipts;
using MT_GRMS.Application.GoodsReceipts.Dtos;

namespace MT_GRMS.Api.Controllers;

/// <summary>API quản lý phiếu nhập hàng trực tiếp (GoodsReceipts).</summary>
[ApiController]
[Route("api/v1/goods-receipts")]
[Authorize]
public class GoodsReceiptsController : BaseApiController
{
    private readonly IGoodsReceiptService _goodsReceiptService;

    public GoodsReceiptsController(IGoodsReceiptService goodsReceiptService)
    {
        _goodsReceiptService = goodsReceiptService;
    }

    /// <summary>Lấy danh sách phiếu nhập có phân trang và bộ lọc theo quyền chi nhánh.</summary>
    [HttpGet]
    public async Task<IActionResult> GetPaged([FromQuery] GoodsReceiptQueryFilter filter, CancellationToken ct)
    {
        var result = await _goodsReceiptService.GetPagedAsync(filter, ct);
        return Ok(ApiResponse<PagedResult<GoodsReceiptDto>>.Ok(result));
    }

    /// <summary>Lấy chi tiết 1 phiếu nhập theo ID.</summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        var result = await _goodsReceiptService.GetByIdAsync(id, ct);
        if (result == null)
            return NotFound(ApiResponse<object>.Fail("Không tìm thấy phiếu nhập hàng.", "NOT_FOUND"));

        return Ok(ApiResponse<GoodsReceiptDto>.Ok(result));
    }

    /// <summary>Tạo mới phiếu nhập: IsDraft = true lưu nháp DRAFT, IsDraft = false hoàn tất ngay COMPLETED.</summary>
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateGoodsReceiptRequest request, CancellationToken ct)
    {
        var created = await _goodsReceiptService.CreateAsync(request, ct);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.GoodsReceipt,
            ActionType: created.Status == "COMPLETED" ? "GOODS_RECEIPT_COMPLETED" : "GOODS_RECEIPT_CREATED",
            TargetEntity: "GoodsReceipt",
            TargetId: created.Code,
            Description: $"{(created.Status == "COMPLETED" ? "Tạo và hoàn tất" : "Tạo bản nháp")} phiếu nhập hàng {created.Code} ({created.SupplierName})",
            BranchId: created.BranchId,
            NewValues: new { created.Code, created.SupplierName, created.Status }), ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, ApiResponse<GoodsReceiptDto>.Ok(created));
    }

    /// <summary>Cập nhật phiếu nhập đang ở trạng thái DRAFT.</summary>
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> UpdateDraft(Guid id, [FromBody] UpdateDraftGoodsReceiptRequest request, CancellationToken ct)
    {
        var updated = await _goodsReceiptService.UpdateDraftAsync(id, request, ct);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.GoodsReceipt,
            ActionType: "GOODS_RECEIPT_UPDATED",
            TargetEntity: "GoodsReceipt",
            TargetId: updated.Code,
            Description: $"Cập nhật bản nháp phiếu nhập hàng {updated.Code}",
            BranchId: updated.BranchId,
            NewValues: new { updated.Code, updated.Status }), ct);
        return Ok(ApiResponse<GoodsReceiptDto>.Ok(updated));
    }

    /// <summary>Hoàn tất phiếu nhập từ DRAFT sang COMPLETED (cập nhật tồn kho, giá vốn bình quân, công nợ và sổ quỹ).</summary>
    [HttpPost("{id:guid}/complete")]
    public async Task<IActionResult> Complete(Guid id, [FromBody] CompleteGoodsReceiptRequest? request, CancellationToken ct)
    {
        var completed = await _goodsReceiptService.CompleteAsync(id, request, ct);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.GoodsReceipt,
            ActionType: "GOODS_RECEIPT_COMPLETED",
            TargetEntity: "GoodsReceipt",
            TargetId: completed.Code,
            Description: $"Hoàn tất phiếu nhập hàng {completed.Code} ({completed.SupplierName})",
            BranchId: completed.BranchId,
            NewValues: new { completed.Code, completed.SupplierName, completed.Status }), ct);
        return Ok(ApiResponse<GoodsReceiptDto>.Ok(completed));
    }

    /// <summary>Hủy phiếu nhập (DRAFT hoặc COMPLETED — đảo tồn, hoàn giá vốn, đảo công nợ và hoàn quỹ).</summary>
    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, [FromBody] CancelGoodsReceiptRequest request, CancellationToken ct)
    {
        var cancelled = await _goodsReceiptService.CancelAsync(id, request, ct);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.GoodsReceipt,
            ActionType: "GOODS_RECEIPT_CANCELLED",
            TargetEntity: "GoodsReceipt",
            TargetId: cancelled.Code,
            Description: $"Hủy phiếu nhập hàng {cancelled.Code}",
            BranchId: cancelled.BranchId,
            NewValues: new { cancelled.Code, cancelled.Status }), ct);
        return Ok(ApiResponse<GoodsReceiptDto>.Ok(cancelled));
    }

    /// <summary>Xóa mềm phiếu nhập đang ở trạng thái DRAFT.</summary>
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> DeleteDraft(Guid id, CancellationToken ct)
    {
        await _goodsReceiptService.DeleteDraftAsync(id, ct);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.GoodsReceipt,
            ActionType: "GOODS_RECEIPT_DELETED",
            TargetEntity: "GoodsReceipt",
            TargetId: id.ToString(),
            Description: "Xóa bản nháp phiếu nhập hàng"), ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }
}
