using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Debt;
using MT_GRMS.Application.Debt.Dtos;
using MT_GRMS.Domain.Constants;

namespace MT_GRMS.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class CustomersController : BaseApiController
{
    private readonly ICustomerDebtService _customerService;

    public CustomersController(ICustomerDebtService customerService)
    {
        _customerService = customerService;
    }

    [HttpGet]
    public async Task<ActionResult<ApiResponse<List<CustomerResponse>>>> GetCustomers(
        [FromQuery] CustomerListQuery query, CancellationToken ct)
    {
        var result = await _customerService.GetCustomersAsync(query, ct);
        return Ok(ApiResponse<List<CustomerResponse>>.Ok(result));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ApiResponse<CustomerResponse>>> GetCustomerById(Guid id, CancellationToken ct)
    {
        var result = await _customerService.GetCustomerByIdAsync(id, ct);
        return Ok(ApiResponse<CustomerResponse>.Ok(result));
    }

    [HttpPost]
    public async Task<ActionResult<ApiResponse<CustomerResponse>>> CreateCustomer(
        [FromBody] CreateCustomerRequest request, CancellationToken ct)
    {
        var result = await _customerService.CreateCustomerAsync(request, ct);
        return Ok(ApiResponse<CustomerResponse>.Ok(result, "Tạo khách hàng thành công."));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<CustomerResponse>>> UpdateCustomer(
        Guid id, [FromBody] UpdateCustomerRequest request, CancellationToken ct)
    {
        var result = await _customerService.UpdateCustomerAsync(id, request, ct);
        return Ok(ApiResponse<CustomerResponse>.Ok(result, "Cập nhật khách hàng thành công."));
    }

    [HttpGet("debts/summary")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<CustomerKpiSummaryResponse>>> GetDebtsSummary(CancellationToken ct)
    {
        var result = await _customerService.GetDebtsSummaryAsync(ct);
        return Ok(ApiResponse<CustomerKpiSummaryResponse>.Ok(result));
    }
}
