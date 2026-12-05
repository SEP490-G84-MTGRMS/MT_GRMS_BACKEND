using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Suppliers;
using MT_GRMS.Application.Suppliers.Dtos;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Api.Controllers;

[ApiController]
[Route("api/v1/suppliers")]
[Authorize]
public class SuppliersController : BaseApiController
{
    private readonly ISupplierService _supplierService;

    /// <summary>Nhận service xử lý nhà cung cấp qua dependency injection.</summary>
    public SuppliersController(ISupplierService supplierService)
    {
        _supplierService = supplierService;
    }

    /// <summary>GET danh sách: nhận query filter, gọi service và trả danh sách phân trang với HTTP 200.</summary>
    [HttpGet]
    public async Task<IActionResult> GetSuppliers([FromQuery] SupplierQueryFilter filter, CancellationToken cancellationToken)
    {
        var result = await _supplierService.GetSuppliersAsync(filter, cancellationToken);
        return Ok(ApiResponse<PagedResult<SupplierSummaryDto>>.Ok(result));
    }

    /// <summary>GET gợi ý: nhận từ khóa và giới hạn số gợi ý, gọi service rồi trả các nhóm kết quả.</summary>
    [HttpGet("search-suggestions")]
    public async Task<IActionResult> GetSearchSuggestions([FromQuery] string query, [FromQuery] int limit = 10, CancellationToken cancellationToken = default)
    {
        var result = await _supplierService.GetSearchSuggestionsAsync(query, limit, cancellationToken);
        return Ok(ApiResponse<SupplierSearchSuggestionsDto>.Ok(result));
    }

    /// <summary>GET chi tiết: gọi service theo ID; trả HTTP 404 khi không tìm thấy hoặc không được xem.</summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var result = await _supplierService.GetByIdAsync(id, cancellationToken);
        if (result == null)
        {
            return NotFound(ApiResponse<object>.Fail("NOT_FOUND", $"Không tìm thấy nhà cung cấp với ID: {id}"));
        }
        return Ok(ApiResponse<SupplierDetailDto>.Ok(result));
    }

    /// <summary>POST thêm mới: nhận CreateSupplierCommand, gọi service và trả HTTP 201 cùng đường dẫn xem chi tiết.</summary>
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateSupplierCommand command, CancellationToken cancellationToken)
    {
        var result = await _supplierService.CreateSupplierAsync(command, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = result.Id }, ApiResponse<SupplierDetailDto>.Ok(result, "Tạo nhà cung cấp thành công.", statusCode: 201));
    }

    /// <summary>PUT cập nhật đầy đủ: chuyển ID và command sang service rồi trả DTO sau cập nhật.</summary>
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateSupplierCommand command, CancellationToken cancellationToken)
    {
        var result = await _supplierService.UpdateSupplierAsync(id, command, cancellationToken);
        return Ok(ApiResponse<SupplierDetailDto>.Ok(result, "Cập nhật nhà cung cấp thành công."));
    }

    /// <summary>PUT/PATCH thông tin cơ bản: gọi service cập nhật các trường thuộc hồ sơ cơ bản.</summary>
    [HttpPut("{id:guid}/basic")]
    [HttpPatch("{id:guid}/basic")]
    public async Task<IActionResult> UpdateBasic(Guid id, [FromBody] UpdateBasicSupplierCommand command, CancellationToken cancellationToken)
    {
        var result = await _supplierService.UpdateBasicSupplierAsync(id, command, cancellationToken);
        return Ok(ApiResponse<SupplierDetailDto>.Ok(result, "Cập nhật thông tin cơ bản nhà cung cấp thành công."));
    }

    /// <summary>PUT ngân hàng: gọi service cập nhật thông tin tài khoản NCC.</summary>
    [HttpPut("{id:guid}/bank")]
    public async Task<IActionResult> UpdateBank(Guid id, [FromBody] UpdateSupplierBankCommand command, CancellationToken cancellationToken)
    {
        var result = await _supplierService.UpdateBankAsync(id, command, cancellationToken);
        return Ok(ApiResponse<SupplierDetailDto>.Ok(result, "Cập nhật tài khoản ngân hàng nhà cung cấp thành công."));
    }

    /// <summary>PUT VAT: gọi service cập nhật thông tin xuất hóa đơn NCC.</summary>
    [HttpPut("{id:guid}/vat")]
    public async Task<IActionResult> UpdateVat(Guid id, [FromBody] UpdateSupplierVatCommand command, CancellationToken cancellationToken)
    {
        var result = await _supplierService.UpdateVatAsync(id, command, cancellationToken);
        return Ok(ApiResponse<SupplierDetailDto>.Ok(result, "Cập nhật thông tin hóa đơn VAT nhà cung cấp thành công."));
    }

    /// <summary>PATCH trạng thái: gọi service kiểm tra quyền và đổi trạng thái NCC.</summary>
    [HttpPatch("{id:guid}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] UpdateSupplierStatusRequest request, CancellationToken cancellationToken)
    {
        var result = await _supplierService.UpdateStatusAsync(id, request, cancellationToken);
        return Ok(ApiResponse<SupplierDetailDto>.Ok(result, "Cập nhật trạng thái nhà cung cấp thành công."));
    }

    /// <summary>DELETE: yêu cầu service xóa mềm NCC nếu đủ điều kiện, trả kết quả thành công.</summary>
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await _supplierService.DeleteSupplierAsync(id, cancellationToken);
        return Ok(ApiResponse<bool>.Ok(true, "Xóa nhà cung cấp thành công."));
    }
}
