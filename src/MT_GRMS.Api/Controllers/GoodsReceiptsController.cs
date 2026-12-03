using Microsoft.AspNetCore.Authorization;
using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.GoodsReceipts;
using MT_GRMS.Application.GoodsReceipts.Dtos;

namespace MT_GRMS.Api.Controllers;

[ApiController]
[Route("api/goods-receipts")]
[Authorize]
public class GoodsReceiptsController : BaseApiController
{
    private readonly IGoodsReceiptService _goodsReceiptService;

    public GoodsReceiptsController(IGoodsReceiptService goodsReceiptService)
    {
        _goodsReceiptService = goodsReceiptService;
    }

    /// <summary>
    /// Lấy danh sách phiếu nhập kho GRN có phân trang & lọc
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetGoodsReceipts([FromQuery] GoodsReceiptFilterQuery query, CancellationToken cancellationToken)
    {
        var result = await _goodsReceiptService.GetGoodsReceiptsAsync(query, cancellationToken);
        return Ok(ApiResponse<PagedResult<GoodsReceiptDto>>.Ok(result));
    }

    /// <summary>
    /// Lấy chi tiết một phiếu nhập kho GRN theo ID
    /// </summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var result = await _goodsReceiptService.GetGoodsReceiptByIdAsync(id, cancellationToken);
        return Ok(ApiResponse<GoodsReceiptDto>.Ok(result));
    }

    /// <summary>
    /// Tạo mới phiếu nhập kho trực tiếp từ nhà cung cấp (Lưu nháp hoặc Hoàn tất ngay)
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> CreateGoodsReceipt([FromBody] CreateGoodsReceiptCommand command, CancellationToken cancellationToken)
    {
        var result = await _goodsReceiptService.CreateGoodsReceiptAsync(command, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = result.Id }, ApiResponse<GoodsReceiptDto>.Ok(result));
    }

    /// <summary>
    /// Cập nhật dòng kiểm đếm phiếu nháp (giữ nguyên mã GRN).
    /// </summary>
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> UpdateDraft(Guid id, [FromBody] CreateGoodsReceiptCommand command, CancellationToken cancellationToken)
    {
        var result = await _goodsReceiptService.UpdateDraftGoodsReceiptAsync(id, command, cancellationToken);
        return Ok(ApiResponse<GoodsReceiptDto>.Ok(result));
    }

    /// <summary>
    /// Hoàn tất phiếu nhập kho: cập nhật tồn kho chi nhánh & công nợ nhà cung cấp
    /// </summary>
    [HttpPost("{id:guid}/complete")]
    [HttpPut("{id:guid}/confirm")]
    public async Task<IActionResult> CompleteGoodsReceipt(Guid id, [FromBody] CompleteGoodsReceiptCommand command, CancellationToken cancellationToken)
    {
        var result = await _goodsReceiptService.CompleteGoodsReceiptAsync(id, command, cancellationToken);
        return Ok(ApiResponse<GoodsReceiptDto>.Ok(result));
    }

    /// <summary>
    /// Hủy phiếu nhập kho DRAFT
    /// </summary>
    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> CancelGoodsReceipt(Guid id, [FromBody] CancelGoodsReceiptCommand command, CancellationToken cancellationToken)
    {
        var result = await _goodsReceiptService.CancelGoodsReceiptAsync(id, command, cancellationToken);
        return Ok(ApiResponse<GoodsReceiptDto>.Ok(result));
    }
}
