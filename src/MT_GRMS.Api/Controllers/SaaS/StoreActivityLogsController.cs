using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Api.Controllers;

/// <summary>
/// API Lịch sử thao tác dành riêng cho Chủ cửa hàng (xem toàn bộ hoạt động của chủ cửa hàng và nhân viên thuộc chi nhánh trong Tenant hiện tại).
/// </summary>
[ApiController]
[Route("api/store-owner/activity-logs")]
[Authorize(Policy = "StoreOwnerOnly")]
public class StoreActivityLogsController(
    AppDbContext context,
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

        // Cô lập tuyệt đối theo TenantId hiện tại và chỉ hiển thị log nghiệp vụ cửa hàng (không lộ thao tác nội bộ Platform Admin)
        var baseQuery = context.AuditLogs.AsNoTracking()
            .Where(x => !x.IsDeleted && x.TenantId == tenantId && x.Scope == AuditScopes.Tenant);

        var query = baseQuery;

        if (branchId.HasValue && branchId.Value != Guid.Empty)
            query = query.Where(x => x.BranchId == branchId.Value);

        if (!string.IsNullOrWhiteSpace(actorId) && !string.Equals(actorId, "ALL", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.ActorId == actorId.Trim());

        if (!string.IsNullOrWhiteSpace(module) && !string.Equals(module, "ALL", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.Module == module.Trim().ToUpperInvariant());

        if (!string.IsNullOrWhiteSpace(actionType) && !string.Equals(actionType, "ALL", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.ActionType == actionType.Trim().ToUpperInvariant());

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var term = keyword.Trim().ToLower();
            var tenantUserIds = await context.TenantUsers.AsNoTracking()
                .Where(tu => tu.TenantId == tenantId)
                .Select(tu => tu.UserId)
                .Distinct()
                .ToListAsync(cancellationToken);

            var matchedActorIds = tenantUserIds.Count == 0
                ? new List<string>()
                : await context.Users.AsNoTracking()
                    .Where(u => tenantUserIds.Contains(u.Id) && (
                        (u.FullName != null && u.FullName.ToLower().Contains(term)) ||
                        (u.UserName != null && u.UserName.ToLower().Contains(term))))
                    .Select(u => u.Id)
                    .ToListAsync(cancellationToken);

            query = query.Where(x =>
                (x.ActorId != null && matchedActorIds.Contains(x.ActorId)) ||
                (x.ActorName != null && x.ActorName.ToLower().Contains(term)) ||
                (x.Description != null && x.Description.ToLower().Contains(term)) ||
                x.ActionType.ToLower().Contains(term) ||
                x.TargetEntity.ToLower().Contains(term) ||
                (x.TargetId != null && x.TargetId.ToLower().Contains(term)));
        }

        var range = AuditLogDisplayHelper.ResolveDateRangeUtc(dateRange);
        if (range.HasValue)
            query = query.Where(x => x.CreatedAt >= range.Value.StartUtc && x.CreatedAt <= range.Value.EndUtc);

        var total = await query.CountAsync(cancellationToken);
        page = Math.Min(page, Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)));

        var records = await query
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new
            {
                x.Id, x.CreatedAt, x.ActorId, x.ActorName, x.ActorRole,
                x.Module, x.ActionType, x.TargetEntity, x.TargetId,
                x.Description, x.BranchId, x.IpAddress,
                x.OldValuesJson, x.NewValuesJson
            })
            .ToListAsync(cancellationToken);

        var currentUserId = !string.IsNullOrWhiteSpace(tenantContext.CurrentRawUserId)
            ? tenantContext.CurrentRawUserId.Trim()
            : (User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                ?? User.FindFirst("sub")?.Value)?.Trim();

        // Nạp danh sách chi nhánh và toàn bộ người dùng (chủ cửa hàng + nhân viên) thuộc cửa hàng
        var storeBranches = await context.Branches.AsNoTracking()
            .Where(b => b.TenantId == tenantId && !b.IsDeleted)
            .OrderByDescending(b => b.IsHeadquarter).ThenBy(b => b.Name)
            .Select(b => new { b.Id, b.Name })
            .ToListAsync(cancellationToken);
        var branchMap = storeBranches.ToDictionary(b => b.Id, b => b.Name);

        var storeMemberIds = await context.TenantUsers.AsNoTracking()
            .Where(tu => tu.TenantId == tenantId)
            .Select(tu => new { tu.UserId, tu.Role })
            .ToListAsync(cancellationToken);

        var roleByUserId = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var member in storeMemberIds)
        {
            if (!roleByUserId.ContainsKey(member.UserId))
            {
                roleByUserId[member.UserId] = member.Role;
            }
        }

        if (!string.IsNullOrWhiteSpace(currentUserId) && !roleByUserId.ContainsKey(currentUserId))
        {
            roleByUserId[currentUserId] = "STORE_OWNER";
        }

        // Gồm cả những người dùng đã có log trong cửa hàng (kể cả chủ cửa hàng hoặc nhân sự cũ)
        var loggedActorIds = await baseQuery
            .Where(x => x.ActorId != null && x.ActorId != "")
            .Select(x => x.ActorId!)
            .Distinct()
            .ToListAsync(cancellationToken);

        var distinctMemberIds = roleByUserId.Keys
            .Concat(loggedActorIds)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var memberUsers = distinctMemberIds.Count == 0
            ? new List<StoreActorLookup>()
            : await context.Users.AsNoTracking()
                .Where(u => distinctMemberIds.Contains(u.Id))
                .Select(u => new StoreActorLookup(
                    u.Id,
                    !string.IsNullOrWhiteSpace(u.FullName) ? u.FullName.Trim() : u.UserName.Trim()))
                .ToListAsync(cancellationToken);

        var userNameMap = memberUsers.ToDictionary(u => u.Id, u => u.Name);

        var orderedActors = memberUsers
            .OrderByDescending(u => !string.IsNullOrWhiteSpace(currentUserId) && string.Equals(u.Id, currentUserId, StringComparison.Ordinal))
            .ThenByDescending(u =>
            {
                var role = roleByUserId.GetValueOrDefault(u.Id);
                return string.Equals(role, "STORE_OWNER", StringComparison.OrdinalIgnoreCase);
            })
            .ThenBy(u => u.Name)
            .Select(u =>
            {
                var isMe = !string.IsNullOrWhiteSpace(currentUserId) && string.Equals(u.Id, currentUserId, StringComparison.Ordinal);
                var role = roleByUserId.GetValueOrDefault(u.Id);
                return new
                {
                    id = u.Id,
                    name = u.Name,
                    roleLabel = AuditLogDisplayHelper.GetRoleLabel(role),
                    isCurrentUser = isMe
                };
            })
            .ToList();

        var availableModules = await baseQuery.Select(x => x.Module).Distinct()
            .OrderBy(x => x).ToListAsync(cancellationToken);

        return Ok(new
        {
            success = true,
            data = new
            {
                items = records.Select(x =>
                {
                    var liveName = !string.IsNullOrWhiteSpace(x.ActorId) && userNameMap.TryGetValue(x.ActorId, out var resolved)
                        ? resolved
                        : x.ActorName ?? "Hệ thống";
                    var branchName = x.BranchId.HasValue && branchMap.TryGetValue(x.BranchId.Value, out var bn)
                        ? bn
                        : "Toàn cửa hàng";

                    return new
                    {
                        id = x.Id,
                        timestamp = DateTime.SpecifyKind(x.CreatedAt, DateTimeKind.Utc),
                        actorId = x.ActorId ?? "",
                        actorName = liveName,
                        actorRole = x.ActorRole ?? "",
                        actorRoleLabel = AuditLogDisplayHelper.GetRoleLabel(x.ActorRole),
                        module = x.Module ?? AuditModules.System,
                        moduleLabel = AuditLogDisplayHelper.GetModuleLabel(x.Module),
                        actionType = x.ActionType,
                        actionTitle = AuditLogDisplayHelper.GetActionLabel(x.ActionType),
                        targetEntity = x.TargetEntity,
                        targetId = x.TargetId ?? "",
                        description = !string.IsNullOrWhiteSpace(x.Description)
                            ? x.Description
                            : $"{AuditLogDisplayHelper.GetActionLabel(x.ActionType)} ({x.TargetEntity})",
                        branchId = x.BranchId,
                        branchName,
                        ipAddress = x.IpAddress ?? "—",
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
                filters = new
                {
                    branches = storeBranches.Select(b => new { id = b.Id, name = b.Name }),
                    actors = orderedActors,
                    modules = availableModules.Select(m => new
                    {
                        value = m,
                        label = AuditLogDisplayHelper.GetModuleLabel(m)
                    })
                }
            }
        });
    }

    private sealed record StoreActorLookup(string Id, string Name);
}
