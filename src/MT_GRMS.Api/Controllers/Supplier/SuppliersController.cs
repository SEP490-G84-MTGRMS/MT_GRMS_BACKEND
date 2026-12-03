using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Suppliers;
using MT_GRMS.Application.Suppliers.Dtos;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Api.Controllers;

[ApiController]
[Route("api/suppliers")]
[Authorize]
public class SuppliersController : BaseApiController
{
    private readonly ISupplierService _supplierService;

    public SuppliersController(ISupplierService supplierService)
    {
        _supplierService = supplierService;
    }

    [HttpGet]
    public async Task<IActionResult> GetSuppliers([FromQuery] SupplierQueryFilter filter, CancellationToken cancellationToken)
    {
        var result = await _supplierService.GetSuppliersAsync(filter, cancellationToken);
        return Ok(ApiResponse<PagedResult<SupplierSummaryDto>>.Ok(result));
    }

    [HttpGet("search-suggestions")]
    public async Task<IActionResult> GetSearchSuggestions([FromQuery] string query, [FromQuery] int limit = 10, CancellationToken cancellationToken = default)
    {
        var result = await _supplierService.GetSearchSuggestionsAsync(query, limit, cancellationToken);
        return Ok(ApiResponse<SupplierSearchSuggestionsDto>.Ok(result));
    }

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

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateSupplierCommand command, CancellationToken cancellationToken)
    {
        var result = await _supplierService.CreateSupplierAsync(command, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = result.Id }, ApiResponse<SupplierDetailDto>.Ok(result, "Tạo nhà cung cấp thành công."));
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateSupplierCommand command, CancellationToken cancellationToken)
    {
        var result = await _supplierService.UpdateSupplierAsync(id, command, cancellationToken);
        return Ok(ApiResponse<SupplierDetailDto>.Ok(result, "Cập nhật nhà cung cấp thành công."));
    }

    [HttpPut("{id:guid}/basic")]
    [HttpPatch("{id:guid}/basic")]
    public async Task<IActionResult> UpdateBasic(Guid id, [FromBody] UpdateBasicSupplierCommand command, CancellationToken cancellationToken)
    {
        var result = await _supplierService.UpdateBasicSupplierAsync(id, command, cancellationToken);
        return Ok(ApiResponse<SupplierDetailDto>.Ok(result, "Cập nhật thông tin cơ bản nhà cung cấp thành công."));
    }

    [HttpPut("{id:guid}/bank")]
    public async Task<IActionResult> UpdateBank(Guid id, [FromBody] UpdateSupplierBankCommand command, CancellationToken cancellationToken)
    {
        var result = await _supplierService.UpdateBankAsync(id, command, cancellationToken);
        return Ok(ApiResponse<SupplierDetailDto>.Ok(result, "Cập nhật tài khoản ngân hàng nhà cung cấp thành công."));
    }

    [HttpPut("{id:guid}/vat")]
    public async Task<IActionResult> UpdateVat(Guid id, [FromBody] UpdateSupplierVatCommand command, CancellationToken cancellationToken)
    {
        var result = await _supplierService.UpdateVatAsync(id, command, cancellationToken);
        return Ok(ApiResponse<SupplierDetailDto>.Ok(result, "Cập nhật thông tin hóa đơn VAT nhà cung cấp thành công."));
    }

    [HttpPatch("{id:guid}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] UpdateSupplierStatusRequest request, CancellationToken cancellationToken)
    {
        var result = await _supplierService.UpdateStatusAsync(id, request, cancellationToken);
        return Ok(ApiResponse<SupplierDetailDto>.Ok(result, "Cập nhật trạng thái nhà cung cấp thành công."));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await _supplierService.DeleteSupplierAsync(id, cancellationToken);
        return Ok(ApiResponse<bool>.Ok(true, "Xóa nhà cung cấp thành công."));
    }

    [HttpGet("{id:guid}/ap/summary")]
    public async Task<IActionResult> GetApSummary(Guid id, CancellationToken cancellationToken)
    {
        var result = await _supplierService.GetApSummaryAsync(id, cancellationToken);
        return Ok(ApiResponse<SupplierApSummaryDto>.Ok(result));
    }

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

    [HttpGet("{id:guid}/ap/ledger")]
    public async Task<IActionResult> GetAPLedger(
        Guid id,
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        [FromQuery] APDocType? docType = null,
        [FromQuery] int pageIndex = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await _supplierService.GetAPLedgerAsync(id, fromDate, toDate, pageIndex, pageSize, cancellationToken, docType);
        return Ok(ApiResponse<PagedResult<SupplierAPLedgerDto>>.Ok(result));
    }

    [HttpPost("{id:guid}/ap/transactions")]
    public async Task<IActionResult> RecordAPTransaction(Guid id, [FromBody] RecordAPTransactionCommand command, CancellationToken cancellationToken)
    {
        command.SupplierId = id;
        var result = await _supplierService.RecordAPTransactionAsync(command, cancellationToken);
        return CreatedAtAction(nameof(GetAPLedger), new { id = result.SupplierId }, ApiResponse<SupplierAPLedgerDto>.Ok(result, "Ghi nhận biến động công nợ thành công."));
    }

    [HttpPost("{id:guid}/link-customer")]
    public async Task<IActionResult> LinkCustomer(Guid id, [FromBody] LinkCustomerRequest request, CancellationToken cancellationToken)
    {
        var result = await _supplierService.LinkCustomerAsync(id, request, cancellationToken);
        return Ok(ApiResponse<SupplierDetailDto>.Ok(result, "Liên kết hồ sơ khách hàng thành công."));
    }
}
