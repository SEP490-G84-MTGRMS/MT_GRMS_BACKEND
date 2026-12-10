using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Application.AuditLogs;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Domain.Constants;

namespace MT_GRMS.Api.Controllers;

[ApiController]
[Route("api/admin/audit-logs")]
[Authorize(Roles = SystemRoles.Admin)]
public class AdminAuditLogsController(IAuditLogService auditLogService) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(
        [FromQuery, StringLength(200)] string? keyword,
        [FromQuery, StringLength(100)] string? actionType,
        [FromQuery, StringLength(50)] string? module,
        [FromQuery, RegularExpression("^(ALL|PLATFORM|TENANT)$")] string scope = "ALL",
        [FromQuery, RegularExpression("^(all|today|7d|30d)$")] string dateRange = "all",
        [FromQuery, Range(1, 1000000)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        // AuditLog is a global entity. Only platform administrators may query across tenants.
        var data = await auditLogService.GetAdminAuditLogsAsync(
            new AdminAuditLogQuery(keyword, actionType, module, scope, dateRange, page, pageSize),
            cancellationToken);

        return Ok(new
        {
            success = true,
            data
        });
    }
}
