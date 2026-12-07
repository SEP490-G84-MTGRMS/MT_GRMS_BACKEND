using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Api.Filters;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Application.GoodsReceipts;
using MT_GRMS.Application.GoodsReceipts.Dtos;

namespace MT_GRMS.Api.Controllers;

/// <summary>API quản lý phiếu trả hàng nhập cho Nhà cung cấp (GoodsReceiptReturns).</summary>
[ApiController]
[Route("api/v1/goods-receipt-returns")]
[Authorize]
public class GoodsReceiptReturnsController : BaseApiController
{
    private readonly IGoodsReceiptReturnService _returnService;

    public GoodsReceiptReturnsController(IGoodsReceiptReturnService returnService)
    {
        _returnService = returnService;
    }

    /// <summary>Lấy danh sách phiếu trả hàng nhập có phân trang và lọc theo quyền chi nhánh.</summary>
    [HttpGet]
    public async Task<IActionResult> GetPaged([FromQuery] GoodsReceiptReturnQueryFilter filter, CancellationToken ct)
    {
        var result = await _returnService.GetPagedAsync(filter, ct);
        return Ok(ApiResponse<PagedResult<GoodsReceiptReturnDto>>.Ok(result));
    }

    /// <summary>Lấy danh sách sản phẩm &amp; lô còn tồn đã từng nhập (COMPLETED) từ đúng Nhà cung cấp tại chi nhánh.</summary>
    [HttpGet("returnable-stocks")]
    public async Task<IActionResult> GetReturnableStocks(
        [FromQuery] Guid branchId,
        [FromQuery] Guid supplierId,
        CancellationToken ct)
    {
        var result = await _returnService.GetReturnableStocksAsync(branchId, supplierId, ct);
        return Ok(ApiResponse<System.Collections.Generic.IReadOnlyList<SupplierReturnableStockDto>>.Ok(result));
    }

    /// <summary>Lấy chi tiết 1 phiếu trả hàng nhập theo ID.</summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        var result = await _returnService.GetByIdAsync(id, ct);
        if (result == null)
            return NotFound(ApiResponse<object>.Fail("Không tìm thấy phiếu trả hàng nhập.", "NOT_FOUND"));

        return Ok(ApiResponse<GoodsReceiptReturnDto>.Ok(result));
    }

    /// <summary>
    /// Lập và hoàn tất phiếu trả hàng nhập (bắt buộc header Idempotency-Key chống gửi trùng T01/T09;
    /// tự động đối soát 2 lớp trần tồn kho, đảo giá vốn bình quân, trừ BranchStocks, cập nhật công nợ &amp; sổ quỹ).
    /// </summary>
    [HttpPost]
    [RequireIdempotency]
    public async Task<IActionResult> Create([FromBody] CreateGoodsReceiptReturnRequest request, CancellationToken ct)
    {
        var created = await _returnService.CreateAsync(request, ct);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.GoodsReceipt,
            ActionType: "GOODS_RECEIPT_RETURN_CREATED",
            TargetEntity: "GoodsReceiptReturn",
            TargetId: created.Code,
            Description: $"Lập phiếu trả hàng NCC {created.Code} ({created.SupplierName})",
            BranchId: created.BranchId,
            NewValues: new { created.Code, created.GoodsReceiptCode, created.SupplierName }), ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, ApiResponse<GoodsReceiptReturnDto>.Ok(created));
    }
}
