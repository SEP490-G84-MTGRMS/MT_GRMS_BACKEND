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

    /// <summary>GET tổng hợp công nợ: tính dư nợ thực tế từ SupplierDebtHistories và phân nhóm tuổi nợ FIFO.</summary>
    [HttpGet("{id:guid}/ap/summary")]
    public async Task<IActionResult> GetApSummary(Guid id, CancellationToken cancellationToken)
    {
        var result = await _supplierService.GetApSummaryAsync(id, cancellationToken);
        return Ok(ApiResponse<SupplierApSummaryDto>.Ok(result));
    }

    /// <summary>GET lịch sử nhập hàng (GoodsReceipts) của nhà cung cấp có phân trang.</summary>
    [HttpGet("{id:guid}/transactions")]
    public async Task<IActionResult> GetTransactions(
        Guid id,
        [FromQuery] int pageIndex = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await _supplierService.GetTransactionsAsync(id, pageIndex, pageSize, cancellationToken);
        return Ok(ApiResponse<PagedResult<SupplierTransactionDto>>.Ok(result));
    }

    /// <summary>GET sổ công nợ nhà cung cấp: lọc khoảng ngày, loại chứng từ (nhập hàng, thanh toán, trả hàng, hủy phiếu) và phân trang.</summary>
    [HttpGet("{id:guid}/ap/ledger")]
    public async Task<IActionResult> GetAPLedger(
        Guid id,
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        [FromQuery] string? docType = null,
        [FromQuery] int pageIndex = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await _supplierService.GetAPLedgerAsync(id, fromDate, toDate, pageIndex, pageSize, cancellationToken, docType);
        return Ok(ApiResponse<PagedResult<SupplierAPLedgerDto>>.Ok(result));
    }

    /// <summary>GET danh sách phiếu nhập hàng còn dư nợ thực tế của nhà cung cấp để phân bổ khi thanh toán.</summary>
    [HttpGet("{id:guid}/ap/open-bills")]
    public async Task<IActionResult> GetOpenBills(Guid id, CancellationToken cancellationToken)
    {
        var result = await _supplierService.GetOpenBillsAsync(id, cancellationToken);
        return Ok(ApiResponse<List<SupplierOpenBillDto>>.Ok(result));
    }

    /// <summary>POST ghi nhận giao dịch công nợ thủ công (thanh toán trả nợ, chiết khấu, điều chỉnh) có chống trùng IdempotencyKey và đồng bộ Cashbook.</summary>
    [HttpPost("{id:guid}/ap/transactions")]
    public async Task<IActionResult> RecordAPTransaction(
        Guid id,
        [FromBody] RecordAPTransactionCommand command,
        CancellationToken cancellationToken)
    {
        command.SupplierId = id;
        var result = await _supplierService.RecordAPTransactionAsync(command, cancellationToken);
        return CreatedAtAction(
            nameof(GetAPLedger),
            new { id = result.SupplierId },
            ApiResponse<SupplierAPLedgerDto>.Ok(result, "Ghi nhận biến động công nợ thành công.", statusCode: 201));
    }
}
