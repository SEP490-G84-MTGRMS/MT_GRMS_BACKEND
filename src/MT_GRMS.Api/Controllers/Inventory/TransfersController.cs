using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Api.Filters;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Transfers;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Api.Controllers;

/// <summary>REST API controller for single-flow inter-branch stock transfers (FE-15).</summary>
[Route("api/transfers")]
[Authorize(Roles = SystemRoles.HrAllStaffAndOwner)]
public sealed class TransfersController(ITransferService service) : BaseApiController
{
    /// <summary>Lists inter-branch transfers with pagination and branch/status/date filters.</summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<PagedResult<TransferDto>>>> Get(
        [FromQuery] string? search,
        [FromQuery] Guid? fromBranchId,
        [FromQuery] Guid? toBranchId,
        [FromQuery] TransferStatus? status,
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] List<TransferStatus>? statuses = null,
        [FromQuery] string? dateField = null,
        [FromQuery] string? receiveStatus = null,
        CancellationToken ct = default)
        => Ok(ApiResponse<PagedResult<TransferDto>>.Ok(await service.GetTransfersAsync(
            new TransferFilterParams(search, fromBranchId, toBranchId, status, fromDate, toDate, page, pageSize, statuses, dateField, receiveStatus),
            ct)));

    /// <summary>Gets details of a single transfer by ID.</summary>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ApiResponse<TransferDto>>> GetById(Guid id, CancellationToken ct)
        => Ok(ApiResponse<TransferDto>.Ok(await service.GetTransferAsync(id, ct)));

    /// <summary>Gets sellable non-expired stock batches at a branch for transfer creation.</summary>
    [HttpGet("stock-batches")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<TransferStockBatchDto>>>> GetStockBatches(
        [FromQuery] Guid branchId,
        CancellationToken ct)
        => Ok(ApiResponse<IReadOnlyList<TransferStockBatchDto>>.Ok(await service.GetStockBatchesAsync(branchId, ct)));

    /// <summary>Creates a new inter-branch transfer directly in Pending status (Store Owner only).</summary>
    [HttpPost]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<TransferDto>>> Create(
        [FromBody] CreateTransferRequest request,
        CancellationToken ct)
        => Ok(ApiResponse<TransferDto>.Ok(
            await service.CreateTransferAsync(request, ct),
            "Tạo phiếu yêu cầu điều chuyển thành công."));

    /// <summary>Dispatches a Pending transfer from the source branch (deducts stock under FOR UPDATE).</summary>
    [HttpPost("{id:guid}/dispatch")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<TransferDto>>> Dispatch(
        Guid id,
        [FromBody] DispatchTransferRequest? request = null,
        CancellationToken ct = default)
        => Ok(ApiResponse<TransferDto>.Ok(
            await service.DispatchTransferAsync(id, request, ct),
            "Xuất chuyển hàng thành công."));

    /// <summary>Confirms receipt at the destination branch, auto-cloning missing products and recalculating WAC.</summary>
    [HttpPut("{id:guid}/receive")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<TransferDto>>> Receive(
        Guid id,
        [FromBody] ReceiveTransferRequest request,
        CancellationToken ct)
        => Ok(ApiResponse<TransferDto>.Ok(
            await service.ReceiveTransferAsync(id, request, ct),
            "Xác nhận nhận hàng thành công."));

    /// <summary>Cancels a Pending transfer before dispatch.</summary>
    [HttpPost("{id:guid}/cancel")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<TransferDto>>> Cancel(
        Guid id,
        [FromBody] CancelTransferRequest request,
        CancellationToken ct)
        => Ok(ApiResponse<TransferDto>.Ok(
            await service.CancelTransferAsync(id, request, ct),
            "Hủy phiếu điều chuyển thành công."));

    /// <summary>Confirms an InTransit shipment returned to the source branch and restores deducted stock.</summary>
    [HttpPost("{id:guid}/return")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<TransferDto>>> Return(
        Guid id,
        [FromBody] ReturnTransferRequest request,
        CancellationToken ct)
        => Ok(ApiResponse<TransferDto>.Ok(
            await service.ReturnTransferAsync(id, request, ct),
            "Đã xác nhận hàng thực tế quay về chi nhánh nguồn."));
}
