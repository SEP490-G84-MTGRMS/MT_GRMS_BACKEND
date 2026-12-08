using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Debt;
using MT_GRMS.Application.Debt.Dtos;
using MT_GRMS.Domain.Constants;

namespace MT_GRMS.Api.Controllers;

/// <summary>Controller quản lý hồ sơ khách hàng, điểm tích lũy và tổng hợp công nợ phải thu.</summary>
[ApiController]
[Route("api/[controller]")]
[Authorize]
public class CustomersController : BaseApiController
{
    private readonly ICustomerDebtService _customerService;

    /// <summary>Khởi tạo controller quản lý khách hàng.</summary>
    public CustomersController(ICustomerDebtService customerService)
    {
        _customerService = customerService;
    }

    /// <summary>Lấy danh sách khách hàng của gian hàng theo từ khóa tìm kiếm và trạng thái công nợ.</summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<List<CustomerResponse>>>> GetCustomers(
        [FromQuery] CustomerListQuery query, CancellationToken ct)
    {
        var result = await _customerService.GetCustomersAsync(query, ct);
        return Ok(ApiResponse<List<CustomerResponse>>.Ok(result));
    }

    /// <summary>Xem chi tiết một khách hàng kèm lịch sử hóa đơn nợ và phiếu thu nợ gần nhất (chỉ Chủ cửa hàng thấy công nợ).</summary>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ApiResponse<CustomerResponse>>> GetCustomerById(Guid id, CancellationToken ct)
    {
        var result = await _customerService.GetCustomerByIdAsync(id, ct);
        return Ok(ApiResponse<CustomerResponse>.Ok(result));
    }

    /// <summary>Tạo mới hồ sơ khách hàng sau khi kiểm tra định dạng SĐT, email và chống trùng SĐT trong gian hàng.</summary>
    [HttpPost]
    public async Task<ActionResult<ApiResponse<CustomerResponse>>> CreateCustomer(
        [FromBody] CreateCustomerRequest request, CancellationToken ct)
    {
        var result = await _customerService.CreateCustomerAsync(request, ct);
        return Ok(ApiResponse<CustomerResponse>.Ok(result, "Tạo khách hàng thành công."));
    }

    /// <summary>Cập nhật thông tin hồ sơ khách hàng (chỉ Chủ cửa hàng được phép sửa).</summary>
    [HttpPut("{id:guid}")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<CustomerResponse>>> UpdateCustomer(
        Guid id, [FromBody] UpdateCustomerRequest request, CancellationToken ct)
    {
        var result = await _customerService.UpdateCustomerAsync(id, request, ct);
        return Ok(ApiResponse<CustomerResponse>.Ok(result, "Cập nhật khách hàng thành công."));
    }
}
