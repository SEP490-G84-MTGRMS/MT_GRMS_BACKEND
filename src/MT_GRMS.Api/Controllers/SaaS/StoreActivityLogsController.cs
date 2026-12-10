using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Application.AuditLogs;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;

namespace MT_GRMS.Api.Controllers;

/// <summary>
/// API Lịch sử thao tác dành riêng cho Chủ cửa hàng (xem toàn bộ hoạt động của chủ cửa hàng và nhân viên thuộc chi nhánh trong Tenant hiện tại).
/// </summary>
[ApiController]
[Route("api/store-owner/activity-logs")]
[Authorize(Policy = "StoreOwnerOnly")]
public class StoreActivityLogsController(
    IAuditLogService auditLogService,
    ITenantContext tenantContext) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(
        [FromQuery, StringLength(200)] string? keyword,
        [FromQuery] Guid? branchId,
        [FromQuery, StringLength(50)] string? actorId,
        [FromQuery, StringLength(50)] string? module,
        [FromQuery, StringLength(100)] string? actionType,
        [FromQuery, RegularExpression("^(all|today|7d|30d)$")] string dateRange = "all",
        [FromQuery, Range(1, 1000000)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var tenantId = !string.IsNullOrWhiteSpace(tenantContext.CurrentTenantId)
            ? tenantContext.CurrentTenantId
            : User.FindFirst("tenant_id")?.Value;

        if (string.IsNullOrWhiteSpace(tenantId))
            return Forbid();

        var currentUserId = !string.IsNullOrWhiteSpace(tenantContext.CurrentRawUserId)
            ? tenantContext.CurrentRawUserId.Trim()
            : (User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                ?? User.FindFirst("sub")?.Value)?.Trim();

        var data = await auditLogService.GetStoreActivityLogsAsync(
            new StoreActivityLogQuery(
                TenantId: tenantId,
                CurrentUserId: currentUserId,
                Keyword: keyword,
                BranchId: branchId,
                ActorId: actorId,
                Module: module,
                ActionType: actionType,
                DateRange: dateRange,
                Page: page,
                PageSize: pageSize),
            cancellationToken);

        return Ok(new
        {
            success = true,
            data
        });
    }
}
