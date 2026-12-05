using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Productions;

namespace MT_GRMS.Api.Controllers;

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

    [HttpGet]
    public async Task<IActionResult> GetProductions(
        [FromQuery] ProductionOrderFilter filter,
        CancellationToken cancellationToken)
    {
        var result = await _productionService.GetPagedAsync(filter, cancellationToken);
        return Ok(ApiResponse<PagedResult<ProductionOrderDto>>.Ok(result));
    }

    [HttpPost]
    public async Task<IActionResult> CreateProduction(
        [FromBody] CreateProductionOrderRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _productionService.CreateAsync(request, cancellationToken);
        return Ok(ApiResponse<ProductionOrderDto>.Ok(result, "Tạo phiếu sản xuất thành công."));
    }
}
