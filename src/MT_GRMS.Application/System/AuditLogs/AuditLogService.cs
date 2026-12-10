using System.Text.Json;
using System.Text.Json.Serialization;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.System;

namespace MT_GRMS.Application.AuditLogs;

public sealed class AuditLogService(
    IAuditLogRepository repository,
    ITenantContext tenantContext,
    IAuditLogRequestContext? requestContext = null) : IAuditLogService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReferenceHandler = ReferenceHandler.IgnoreCycles,
        WriteIndented = false
    };

    public async Task TryLogAsync(AuditLogEntry entry, CancellationToken cancellationToken = default)
    {
        try
        {
            var tenantId = NormalizeOptional(entry.TenantIdOverride)
                ?? NormalizeOptional(tenantContext.CurrentTenantId)
                ?? NormalizeOptional(requestContext?.TenantId);

            var actorId = NormalizeOptional(entry.ActorIdOverride)
                ?? NormalizeOptional(tenantContext.CurrentRawUserId)
                ?? NormalizeOptional(requestContext?.ActorId)
                ?? (tenantContext.CurrentUserId != Guid.Empty ? tenantContext.CurrentUserId.ToString() : null);

            var actorRole = NormalizeOptional(entry.ActorRoleOverride)
                ?? NormalizeOptional(tenantContext.CurrentRole)
                ?? NormalizeOptional(requestContext?.ActorRole);

            var actorName = NormalizeOptional(entry.ActorNameOverride)
                ?? NormalizeOptional(tenantContext.CurrentUserName)
                ?? NormalizeOptional(requestContext?.ActorName);

            // Kiểm tra ActorId có tồn tại trong Users không để tránh lỗi FK_AuditLogs_Users_ActorID
            if (!string.IsNullOrWhiteSpace(actorId))
            {
                var actorInfo = await repository.FindUserByIdAsync(actorId, cancellationToken);
                if (actorInfo != null)
                {
                    if (string.IsNullOrWhiteSpace(actorName))
                    {
                        actorName = !string.IsNullOrWhiteSpace(actorInfo.FullName)
                            ? actorInfo.FullName.Trim()
                            : actorInfo.UserName?.Trim();
                    }
                }
                else
                {
                    actorId = null;
                }
            }

            var branchId = entry.BranchId ?? tenantContext.CurrentBranchId;
            if (branchId == Guid.Empty)
            {
                branchId = null;
            }
            else if (branchId.HasValue)
            {
                var branchExists = await repository.BranchExistsAsync(branchId.Value, cancellationToken);
                if (!branchExists)
                {
                    branchId = null;
                }
            }

            if (!string.IsNullOrWhiteSpace(tenantId))
            {
                var tenantExists = await repository.TenantExistsAsync(tenantId, cancellationToken);
                if (!tenantExists)
                {
                    tenantId = null;
                }
            }

            var scope = string.IsNullOrWhiteSpace(entry.Scope)
                ? (string.Equals(actorRole, SystemRoles.Admin, StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(tenantId)
                    ? AuditScopes.Platform
                    : AuditScopes.Tenant)
                : entry.Scope.Trim().ToUpperInvariant();

            var ipAddress = NormalizeOptional(entry.IpAddressOverride) ?? NormalizeOptional(requestContext?.IpAddress);
            var userAgent = Truncate(entry.UserAgentOverride ?? requestContext?.UserAgent, 500);

            var log = new AuditLog
            {
                TenantId = tenantId,
                BranchId = branchId,
                ActorId = actorId,
                ActorName = Truncate(actorName, 150),
                ActorRole = Truncate(actorRole, 50),
                Module = Truncate(string.IsNullOrWhiteSpace(entry.Module) ? AuditModules.System : entry.Module.Trim().ToUpperInvariant(), 50)!,
                Scope = Truncate(scope, 20)!,
                ActionType = Truncate(entry.ActionType.Trim().ToUpperInvariant(), 100)!,
                TargetEntity = Truncate(entry.TargetEntity.Trim(), 100)!,
                TargetId = Truncate(entry.TargetId, 100),
                Description = Truncate(entry.Description, 500),
                OldValuesJson = SerializeSafe(entry.OldValues),
                NewValuesJson = SerializeSafe(entry.NewValues),
                IpAddress = Truncate(ipAddress, 100),
                UserAgent = userAgent,
                CreatedAt = DateTime.UtcNow
            };

            await repository.AddAndSaveAsync(log, cancellationToken);
        }
        catch (Exception ex)
        {
            repository.LogWriteFailure(ex, entry.ActionType, entry.TargetEntity);
            repository.DetachAddedAuditLogs();
        }
    }

    public async Task<AdminAuditLogListDto> GetAdminAuditLogsAsync(
        AdminAuditLogQuery query,
        CancellationToken cancellationToken = default)
    {
        var range = AuditLogDisplayHelper.ResolveDateRangeUtc(query.DateRange);
        var filter = new AdminAuditLogQueryFilter(
            Keyword: query.Keyword,
            ActionType: query.ActionType,
            Module: query.Module,
            Scope: query.Scope,
            StartUtc: range?.StartUtc,
            EndUtc: range?.EndUtc,
            Page: query.Page,
            PageSize: query.PageSize);

        var data = await repository.QueryAdminLogsAsync(filter, cancellationToken);

        var items = data.Records.Select(x =>
        {
            var liveName = !string.IsNullOrWhiteSpace(x.ActorId) && data.LiveUsers.TryGetValue(x.ActorId, out var resolved)
                ? resolved
                : x.ActorName ?? x.ActorId ?? "Hệ thống";
            var branchName = x.BranchId.HasValue && data.BranchNames.TryGetValue(x.BranchId.Value, out var bn) ? bn : null;

            return new AdminAuditLogItemDto(
                Id: x.Id,
                Timestamp: DateTime.SpecifyKind(x.CreatedAt, DateTimeKind.Utc),
                ActorId: x.ActorId ?? "",
                ActorName: liveName,
                ActorRole: x.ActorRole ?? "—",
                ActorRoleLabel: AuditLogDisplayHelper.GetRoleLabel(x.ActorRole),
                ActorEmail: "",
                Module: x.Module ?? AuditModules.System,
                ModuleLabel: AuditLogDisplayHelper.GetModuleLabel(x.Module),
                Scope: x.Scope ?? AuditScopes.Tenant,
                ActionType: x.ActionType,
                ActionTitle: AuditLogDisplayHelper.GetActionLabel(x.ActionType),
                TargetType: x.TargetEntity,
                TargetName: x.TargetEntity,
                TargetId: x.TargetId ?? "",
                Description: x.Description ?? "",
                TenantId: x.TenantId,
                BranchId: x.BranchId,
                BranchName: branchName ?? "",
                IpAddress: x.IpAddress ?? "—",
                UserAgent: x.UserAgent ?? "",
                Location: branchName ?? "",
                Reason: x.Description ?? "",
                Details: new AuditLogDetailsDto(
                    OldValue: AuditLogDisplayHelper.SanitizeJson(x.OldValuesJson),
                    NewValue: AuditLogDisplayHelper.SanitizeJson(x.NewValuesJson)));
        }).ToList();

        var modules = data.Modules
            .Select(m => new AuditModuleOptionDto(m, AuditLogDisplayHelper.GetModuleLabel(m)))
            .ToList();

        return new AdminAuditLogListDto(
            Items: items,
            Total: data.Total,
            Page: data.Page,
            PageSize: data.PageSize,
            ActionTypes: data.ActionTypes,
            Modules: modules);
    }

    public async Task<StoreActivityLogListDto> GetStoreActivityLogsAsync(
        StoreActivityLogQuery query,
        CancellationToken cancellationToken = default)
    {
        var range = AuditLogDisplayHelper.ResolveDateRangeUtc(query.DateRange);
        var currentUserId = NormalizeOptional(query.CurrentUserId);

        var filter = new StoreActivityLogQueryFilter(
            TenantId: query.TenantId,
            CurrentUserId: currentUserId,
            Keyword: query.Keyword,
            BranchId: query.BranchId,
            ActorId: query.ActorId,
            Module: query.Module,
            ActionType: query.ActionType,
            StartUtc: range?.StartUtc,
            EndUtc: range?.EndUtc,
            Page: query.Page,
            PageSize: query.PageSize);

        var data = await repository.QueryStoreActivityLogsAsync(filter, cancellationToken);

        var branchMap = data.StoreBranches.ToDictionary(b => b.Id, b => b.Name);

        var roleByUserId = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var member in data.StoreMembers)
        {
            if (!roleByUserId.ContainsKey(member.UserId))
            {
                roleByUserId[member.UserId] = member.Role;
            }
        }

        if (!string.IsNullOrWhiteSpace(currentUserId) && !roleByUserId.ContainsKey(currentUserId))
        {
            roleByUserId[currentUserId] = SystemRoles.StoreOwner;
        }

        var userNameMap = data.MemberUsers.ToDictionary(u => u.Id, u => u.Name);

        var orderedActors = data.MemberUsers
            .OrderByDescending(u => !string.IsNullOrWhiteSpace(currentUserId) && string.Equals(u.Id, currentUserId, StringComparison.Ordinal))
            .ThenByDescending(u =>
            {
                var role = roleByUserId.GetValueOrDefault(u.Id);
                return string.Equals(role, SystemRoles.StoreOwner, StringComparison.OrdinalIgnoreCase);
            })
            .ThenBy(u => u.Name)
            .Select(u =>
            {
                var isMe = !string.IsNullOrWhiteSpace(currentUserId) && string.Equals(u.Id, currentUserId, StringComparison.Ordinal);
                var role = roleByUserId.GetValueOrDefault(u.Id);
                return new StoreActivityActorOptionDto(
                    Id: u.Id,
                    Name: u.Name,
                    RoleLabel: AuditLogDisplayHelper.GetRoleLabel(role),
                    IsCurrentUser: isMe);
            })
            .ToList();

        var items = data.Records.Select(x =>
        {
            var liveName = !string.IsNullOrWhiteSpace(x.ActorId) && userNameMap.TryGetValue(x.ActorId, out var resolved)
                ? resolved
                : x.ActorName ?? "Hệ thống";
            var branchName = x.BranchId.HasValue && branchMap.TryGetValue(x.BranchId.Value, out var bn)
                ? bn
                : "Toàn cửa hàng";

            return new StoreActivityLogItemDto(
                Id: x.Id,
                Timestamp: DateTime.SpecifyKind(x.CreatedAt, DateTimeKind.Utc),
                ActorId: x.ActorId ?? "",
                ActorName: liveName,
                ActorRole: x.ActorRole ?? "",
                ActorRoleLabel: AuditLogDisplayHelper.GetRoleLabel(x.ActorRole),
                Module: x.Module ?? AuditModules.System,
                ModuleLabel: AuditLogDisplayHelper.GetModuleLabel(x.Module),
                ActionType: x.ActionType,
                ActionTitle: AuditLogDisplayHelper.GetActionLabel(x.ActionType),
                TargetEntity: x.TargetEntity,
                TargetId: x.TargetId ?? "",
                Description: !string.IsNullOrWhiteSpace(x.Description)
                    ? x.Description
                    : $"{AuditLogDisplayHelper.GetActionLabel(x.ActionType)} ({x.TargetEntity})",
                BranchId: x.BranchId,
                BranchName: branchName,
                IpAddress: x.IpAddress ?? "—",
                Details: new AuditLogDetailsDto(
                    OldValue: AuditLogDisplayHelper.SanitizeJson(x.OldValuesJson),
                    NewValue: AuditLogDisplayHelper.SanitizeJson(x.NewValuesJson)));
        }).ToList();

        var filters = new StoreActivityFiltersDto(
            Branches: data.StoreBranches.Select(b => new StoreActivityBranchOptionDto(b.Id, b.Name)).ToList(),
            Actors: orderedActors,
            Modules: data.AvailableModules.Select(m => new AuditModuleOptionDto(m, AuditLogDisplayHelper.GetModuleLabel(m))).ToList());

        return new StoreActivityLogListDto(
            Items: items,
            Total: data.Total,
            Page: data.Page,
            PageSize: data.PageSize,
            Filters: filters);
    }

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private static string? SerializeSafe(object? value)
    {
        if (value == null) return null;
        if (value is string s) return string.IsNullOrWhiteSpace(s) ? null : s;
        return JsonSerializer.Serialize(value, JsonOptions);
    }
}
