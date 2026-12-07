using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Application.Stocktakes;
using MT_GRMS.Application.Stocktakes.Dtos;

namespace MT_GRMS.Api.Controllers;

[ApiController]
[Route("api/stocktakes")]
[Authorize(Policy = "TenantOwnerOrAssignedBranchStaff")]
public class StocktakesController : BaseApiController
{
    private readonly IStocktakeService _service;
    private readonly ITenantContext _tenantContext;
    private readonly IAuthorizationService _authorizationService;

    public StocktakesController(
        IStocktakeService service,
        ITenantContext tenantContext,
        IAuthorizationService authorizationService)
    {
        _service = service;
        _tenantContext = tenantContext;
        _authorizationService = authorizationService;
    }

    [HttpGet]
    [Authorize(Policy = "TenantOwnerOrAssignedBranchStaff")]
    public async Task<IActionResult> GetPaged(
        [FromQuery] StocktakeFilterQuery query,
        CancellationToken cancellationToken)
    {
        var effectiveBranchId = query.BranchId ?? (User.IsInRole("STORE_OWNER") ? null : _tenantContext.CurrentBranchId);
        var scope = new TenantBranchScope(_tenantContext.CurrentTenantId, effectiveBranchId);
        var authResult = await _authorizationService.AuthorizeAsync(User, scope, "TenantOwnerOrAssignedBranchStaff");
        if (!authResult.Succeeded) return Forbid();

        var result = await _service.GetPagedAsync(query, cancellationToken);
        return Ok(ApiResponse<PagedResult<StocktakeListItemDto>>.Ok(result));
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = "TenantOwnerOrAssignedBranchStaff")]
    public async Task<IActionResult> GetById(
        Guid id,
        CancellationToken cancellationToken)
    {
        var result = await _service.GetByIdAsync(id, cancellationToken);
        var scope = new TenantBranchScope(_tenantContext.CurrentTenantId, result.BranchId);
        var authResult = await _authorizationService.AuthorizeAsync(User, scope, "TenantOwnerOrAssignedBranchStaff");
        if (!authResult.Succeeded) return Forbid();

        return Ok(ApiResponse<StocktakeDetailDto>.Ok(result));
    }

    [HttpPost]
    [Authorize(Policy = "TenantOwnerOrAssignedBranchStaff")]
    public async Task<IActionResult> Create(
        [FromBody] CreateStocktakeCommand command,
        CancellationToken cancellationToken)
    {
        var scope = new TenantBranchScope(_tenantContext.CurrentTenantId, command.BranchId);
        var authResult = await _authorizationService.AuthorizeAsync(User, scope, "TenantOwnerOrAssignedBranchStaff");
        if (!authResult.Succeeded) return Forbid();

        var result = await _service.CreateAsync(command, cancellationToken);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Stocktake,
            ActionType: result.Status == "COMPLETED" ? "STOCKTAKE_COMPLETED" : "STOCKTAKE_CREATED",
            TargetEntity: "Stocktake",
            TargetId: result.Code,
            Description: result.Status == "COMPLETED"
                ? $"Tạo và cân bằng tồn kho phiếu kiểm kê {result.Code} ({result.Lines.Count} dòng)"
                : $"Lưu tạm phiếu kiểm kê {result.Code} ({result.Lines.Count} dòng)",
            BranchId: result.BranchId,
            NewValues: new { result.Code, result.Status, lineCount = result.Lines.Count, discrepancyLines = result.Lines.Count(l => l.VarianceQty != 0) }), cancellationToken);
        var msg = result.Status == "COMPLETED"
            ? "Đã tạo phiếu kiểm kê và cân bằng tồn kho thành công!"
            : "Đã lưu tạm phiếu kiểm kê hàng hóa thành công!";
        return CreatedAtAction(
            nameof(GetById),
            new { id = result.Id },
            ApiResponse<StocktakeDetailDto>.Ok(result, msg));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = "TenantOwnerOrAssignedBranchStaff")]
    public async Task<IActionResult> Update(
        Guid id,
        [FromBody] UpdateStocktakeCommand command,
        CancellationToken cancellationToken)
    {
        var existing = await _service.GetByIdAsync(id, cancellationToken);
        var scope = new TenantBranchScope(_tenantContext.CurrentTenantId, existing.BranchId);
        var authResult = await _authorizationService.AuthorizeAsync(User, scope, "TenantOwnerOrAssignedBranchStaff");
        if (!authResult.Succeeded) return Forbid();

        var result = await _service.UpdateAsync(id, command, cancellationToken);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Stocktake,
            ActionType: result.Status == "COMPLETED" ? "STOCKTAKE_COMPLETED" : "STOCKTAKE_UPDATED",
            TargetEntity: "Stocktake",
            TargetId: result.Code,
            Description: result.Status == "COMPLETED"
                ? $"Cập nhật và cân bằng tồn kho phiếu kiểm kê {result.Code}"
                : $"Cập nhật phiếu kiểm kê {result.Code}",
            BranchId: result.BranchId,
            NewValues: new { result.Code, result.Status, lineCount = result.Lines.Count }), cancellationToken);
        var msg = result.Status == "COMPLETED"
            ? "Đã cập nhật và cân bằng tồn kho thành công!"
            : "Đã cập nhật phiếu kiểm kê thành công.";
        return Ok(ApiResponse<StocktakeDetailDto>.Ok(result, msg));
    }

    [HttpPost("{id:guid}/complete")]
    [Authorize(Policy = "TenantOwnerOrAssignedBranchStaff")]
    public async Task<IActionResult> Complete(
        Guid id,
        CancellationToken cancellationToken)
    {
        var existing = await _service.GetByIdAsync(id, cancellationToken);
        var scope = new TenantBranchScope(_tenantContext.CurrentTenantId, existing.BranchId);
        var authResult = await _authorizationService.AuthorizeAsync(User, scope, "TenantOwnerOrAssignedBranchStaff");
        if (!authResult.Succeeded) return Forbid();

        var result = await _service.CompleteAsync(id, cancellationToken);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Stocktake,
            ActionType: "STOCKTAKE_COMPLETED",
            TargetEntity: "Stocktake",
            TargetId: result.Code,
            Description: $"Hoàn thành và cân bằng tồn kho phiếu kiểm kê {result.Code} ({result.Lines.Count} dòng)",
            BranchId: result.BranchId,
            NewValues: new { result.Code, result.Status, lineCount = result.Lines.Count, discrepancyLines = result.Lines.Count(l => l.VarianceQty != 0) }), cancellationToken);
        return Ok(ApiResponse<StocktakeDetailDto>.Ok(result, "Đã hoàn thành phiếu kiểm kê và cân bằng tồn kho thành công."));
    }
}
