using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Api.Controllers;

[ApiController]
[Route("api/admin/audit-logs")]
[Authorize(Roles = SystemRoles.Admin)]
public class AdminAuditLogsController(AppDbContext context) : ControllerBase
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
        var baseQuery = context.AuditLogs.AsNoTracking().Where(x => !x.IsDeleted);
        var query = baseQuery;

        if (!string.Equals(scope, "ALL", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.Scope == scope);

        if (!string.IsNullOrWhiteSpace(module) && !string.Equals(module, "ALL", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.Module == module);

        var actionTypes = await baseQuery.Select(x => x.ActionType).Distinct()
            .OrderBy(x => x).ToListAsync(cancellationToken);
        var modules = await baseQuery.Select(x => x.Module).Distinct()
            .OrderBy(x => x).ToListAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var term = keyword.Trim().ToLower();
            var matchedActorIds = await context.Users.AsNoTracking()
                .Where(u =>
                    (u.FullName != null && u.FullName.ToLower().Contains(term)) ||
                    (u.UserName != null && u.UserName.ToLower().Contains(term)))
                .Select(u => u.Id)
                .ToListAsync(cancellationToken);

            query = query.Where(x =>
                (x.ActorId != null && matchedActorIds.Contains(x.ActorId)) ||
                (x.ActorName != null && x.ActorName.ToLower().Contains(term)) ||
                (x.ActorId != null && x.ActorId.ToLower().Contains(term)) ||
                (x.Description != null && x.Description.ToLower().Contains(term)) ||
                x.ActionType.ToLower().Contains(term) ||
                x.TargetEntity.ToLower().Contains(term) ||
                (x.TargetId != null && x.TargetId.ToLower().Contains(term)) ||
                (x.IpAddress != null && x.IpAddress.Contains(term)));
        }

        if (!string.IsNullOrWhiteSpace(actionType) && !string.Equals(actionType, "ALL", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.ActionType == actionType);

        var range = AuditLogDisplayHelper.ResolveDateRangeUtc(dateRange);
        if (range.HasValue)
            query = query.Where(x => x.CreatedAt >= range.Value.StartUtc && x.CreatedAt <= range.Value.EndUtc);

        var total = await query.CountAsync(cancellationToken);
        page = Math.Min(page, Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)));
        var records = await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new
            {
                x.Id, x.CreatedAt, x.ActorId, x.ActorName, x.ActorRole,
                x.Module, x.Scope, x.ActionType, x.TargetEntity, x.TargetId,
                x.Description, x.TenantId, x.BranchId,
                x.IpAddress, x.UserAgent, x.OldValuesJson, x.NewValuesJson
            }).ToListAsync(cancellationToken);

        var actorIds = records.Where(r => !string.IsNullOrWhiteSpace(r.ActorId)).Select(r => r.ActorId!).Distinct().ToList();
        var liveUsers = actorIds.Count == 0
            ? new Dictionary<string, string>()
            : await context.Users.AsNoTracking()
                .Where(u => actorIds.Contains(u.Id))
                .ToDictionaryAsync(
                    u => u.Id,
                    u => !string.IsNullOrWhiteSpace(u.FullName) ? u.FullName.Trim() : u.UserName.Trim(),
                    cancellationToken);

        var branchIds = records.Where(r => r.BranchId.HasValue).Select(r => r.BranchId!.Value).Distinct().ToList();
        var branchNames = branchIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await context.Branches.AsNoTracking()
                .Where(b => branchIds.Contains(b.Id))
                .ToDictionaryAsync(b => b.Id, b => b.Name, cancellationToken);

        return Ok(new
        {
            success = true,
            data = new
            {
                items = records.Select(x =>
                {
                    var liveName = !string.IsNullOrWhiteSpace(x.ActorId) && liveUsers.TryGetValue(x.ActorId, out var resolved)
                        ? resolved
                        : x.ActorName ?? x.ActorId ?? "Hệ thống";
                    var branchName = x.BranchId.HasValue && branchNames.TryGetValue(x.BranchId.Value, out var bn) ? bn : null;

                    return new
                    {
                        id = x.Id,
                        timestamp = DateTime.SpecifyKind(x.CreatedAt, DateTimeKind.Utc),
                        actorId = x.ActorId ?? "",
                        actorName = liveName,
                        actorRole = x.ActorRole ?? "—",
                        actorRoleLabel = AuditLogDisplayHelper.GetRoleLabel(x.ActorRole),
                        actorEmail = "",
                        module = x.Module ?? AuditModules.System,
                        moduleLabel = AuditLogDisplayHelper.GetModuleLabel(x.Module),
                        scope = x.Scope ?? AuditScopes.Tenant,
                        actionType = x.ActionType,
                        actionTitle = AuditLogDisplayHelper.GetActionLabel(x.ActionType),
                        targetType = x.TargetEntity,
                        targetName = x.TargetEntity,
                        targetId = x.TargetId ?? "",
                        description = x.Description ?? "",
                        tenantId = x.TenantId,
                        branchId = x.BranchId,
                        branchName = branchName ?? "",
                        ipAddress = x.IpAddress ?? "—",
                        userAgent = x.UserAgent ?? "",
                        location = branchName ?? "",
                        reason = x.Description ?? "",
                        details = new
                        {
                            oldValue = AuditLogDisplayHelper.SanitizeJson(x.OldValuesJson),
                            newValue = AuditLogDisplayHelper.SanitizeJson(x.NewValuesJson)
                        }
                    };
                }),
                total,
                page,
                pageSize,
                actionTypes,
                modules = modules.Select(m => new { value = m, label = AuditLogDisplayHelper.GetModuleLabel(m) })
            }
        });
    }
}
