using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Productions;

namespace MT_GRMS.Api.Controllers;

/// <summary>
/// API quản lý phiếu sản xuất / chế biến sản phẩm tại chi nhánh.
/// </summary>
[ApiController]
[Route("api/productions")]
[Authorize]
public class ProductionsController : BaseApiController
{
    private readonly IProductionService _productionService;

    public ProductionsController(IProductionService productionService)
    {
        _productionService = productionService;
    }

    /// <summary>Lấy danh sách phiếu sản xuất có lọc theo chi nhánh, từ khóa và phân trang.</summary>
    [HttpGet]
    public async Task<IActionResult> GetProductions(
        [FromQuery] ProductionOrderFilter filter,
        CancellationToken cancellationToken)
    {
        PagedResult<ProductionOrderDto> result = await _productionService.GetPagedAsync(filter, cancellationToken);
        return Ok(ApiResponse<PagedResult<ProductionOrderDto>>.Ok(result));
    }

    /// <summary>Tạo mới phiếu sản xuất (tăng tồn thành phẩm cha, giảm tồn nguyên liệu con).</summary>
    [HttpPost]
    public async Task<IActionResult> CreateProduction(
        [FromBody] CreateProductionOrderRequest request,
        CancellationToken cancellationToken)
    {
        ProductionOrderDto result = await _productionService.CreateAsync(request, cancellationToken);
        return Ok(ApiResponse<ProductionOrderDto>.Ok(result, "Tạo phiếu sản xuất thành công."));
    }

    /// <summary>Cập nhật phiếu sản xuất (chỉ cho phép cập nhật ngày tạo và ghi chú).</summary>
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> UpdateProduction(
        Guid id,
        [FromBody] UpdateProductionOrderRequest request,
        CancellationToken cancellationToken)
    {
        ProductionOrderDto result = await _productionService.UpdateAsync(id, request, cancellationToken);
        return Ok(ApiResponse<ProductionOrderDto>.Ok(result, "Cập nhật phiếu sản xuất thành công."));
    }

    /// <summary>Xóa mềm phiếu sản xuất (chỉ đánh dấu IsDeleted = true, không xóa cứng).</summary>
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> SoftDeleteProduction(
        Guid id,
        CancellationToken cancellationToken)
    {
        await _productionService.SoftDeleteAsync(id, cancellationToken);
        return Ok(ApiResponse<object>.Ok(new { id }, "Đã xóa phiếu sản xuất."));
    }
}
