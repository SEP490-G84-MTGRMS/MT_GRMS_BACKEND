using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MT_GRMS.Application.AuditLogs;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Domain.Entities.System;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public sealed class AuditLogRepository(
    AppDbContext context,
    ILogger<AuditLogRepository>? logger = null) : IAuditLogRepository
{
    public Task<AuditActorInfo?> FindUserByIdAsync(string userId, CancellationToken cancellationToken = default)
        => context.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new AuditActorInfo(u.Id, u.FullName, u.UserName))
            .FirstOrDefaultAsync(cancellationToken);

    public Task<bool> BranchExistsAsync(Guid branchId, CancellationToken cancellationToken = default)
        => context.Branches.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(b => b.Id == branchId && !b.IsDeleted, cancellationToken);

    public Task<bool> TenantExistsAsync(string tenantId, CancellationToken cancellationToken = default)
        => context.Tenants.AsNoTracking()
            .AnyAsync(t => t.Id == tenantId, cancellationToken);

    public async Task AddAndSaveAsync(AuditLog log, CancellationToken cancellationToken = default)
    {
        await context.AuditLogs.AddAsync(log, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
    }

    public void DetachAddedAuditLogs()
    {
        foreach (var added in context.ChangeTracker.Entries<AuditLog>().Where(e => e.State == EntityState.Added).ToList())
        {
            added.State = EntityState.Detached;
        }
    }

    public void LogWriteFailure(Exception exception, string actionType, string targetEntity)
    {
        logger?.LogWarning(
            exception,
            "Không thể ghi nhật ký kiểm toán cho hành động {ActionType} ({TargetEntity}).",
            actionType,
            targetEntity);
    }

    public async Task<AdminAuditLogQueryData> QueryAdminLogsAsync(
        AdminAuditLogQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        var baseQuery = context.AuditLogs.AsNoTracking().Where(x => !x.IsDeleted);
        var query = baseQuery;

        if (!string.IsNullOrWhiteSpace(filter.Scope) && !string.Equals(filter.Scope, "ALL", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.Scope == filter.Scope);

        if (!string.IsNullOrWhiteSpace(filter.Module) && !string.Equals(filter.Module, "ALL", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.Module == filter.Module);

        var actionTypes = await baseQuery.Select(x => x.ActionType).Distinct()
            .OrderBy(x => x).ToListAsync(cancellationToken);
        var modules = await baseQuery.Select(x => x.Module).Distinct()
            .OrderBy(x => x).ToListAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(filter.Keyword))
        {
            var term = filter.Keyword.Trim().ToLower();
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

        if (!string.IsNullOrWhiteSpace(filter.ActionType) && !string.Equals(filter.ActionType, "ALL", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.ActionType == filter.ActionType);

        if (filter.StartUtc.HasValue && filter.EndUtc.HasValue)
            query = query.Where(x => x.CreatedAt >= filter.StartUtc.Value && x.CreatedAt <= filter.EndUtc.Value);

        var total = await query.CountAsync(cancellationToken);
        var page = Math.Min(filter.Page, Math.Max(1, (int)Math.Ceiling(total / (double)filter.PageSize)));

        var records = await query
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Skip((page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(cancellationToken);

        var actorIds = records
            .Where(r => !string.IsNullOrWhiteSpace(r.ActorId))
            .Select(r => r.ActorId!)
            .Distinct()
            .ToList();

        var liveUsers = actorIds.Count == 0
            ? new Dictionary<string, string>()
            : await context.Users.AsNoTracking()
                .Where(u => actorIds.Contains(u.Id))
                .ToDictionaryAsync(
                    u => u.Id,
                    u => !string.IsNullOrWhiteSpace(u.FullName) ? u.FullName.Trim() : u.UserName.Trim(),
                    cancellationToken);

        var branchIds = records
            .Where(r => r.BranchId.HasValue)
            .Select(r => r.BranchId!.Value)
            .Distinct()
            .ToList();

        var branchNames = branchIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await context.Branches.IgnoreQueryFilters().AsNoTracking()
                .Where(b => branchIds.Contains(b.Id))
                .ToDictionaryAsync(b => b.Id, b => b.Name, cancellationToken);

        return new AdminAuditLogQueryData(
            Records: records,
            Total: total,
            Page: page,
            PageSize: filter.PageSize,
            ActionTypes: actionTypes,
            Modules: modules,
            LiveUsers: liveUsers,
            BranchNames: branchNames);
    }

    public async Task<StoreActivityLogQueryData> QueryStoreActivityLogsAsync(
        StoreActivityLogQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        // Cô lập tuyệt đối theo TenantId hiện tại và chỉ hiển thị log nghiệp vụ cửa hàng (không lộ thao tác nội bộ Platform Admin)
        var baseQuery = context.AuditLogs.AsNoTracking()
            .Where(x => !x.IsDeleted && x.TenantId == filter.TenantId && x.Scope == AuditScopes.Tenant);

        var query = baseQuery;

        if (filter.BranchId.HasValue && filter.BranchId.Value != Guid.Empty)
            query = query.Where(x => x.BranchId == filter.BranchId.Value);

        if (!string.IsNullOrWhiteSpace(filter.ActorId) && !string.Equals(filter.ActorId, "ALL", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.ActorId == filter.ActorId.Trim());

        if (!string.IsNullOrWhiteSpace(filter.Module) && !string.Equals(filter.Module, "ALL", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.Module == filter.Module.Trim().ToUpperInvariant());

        if (!string.IsNullOrWhiteSpace(filter.ActionType) && !string.Equals(filter.ActionType, "ALL", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.ActionType == filter.ActionType.Trim().ToUpperInvariant());

        if (!string.IsNullOrWhiteSpace(filter.Keyword))
        {
            var term = filter.Keyword.Trim().ToLower();
            var tenantUserIds = await context.TenantUsers.AsNoTracking()
                .Where(tu => tu.TenantId == filter.TenantId)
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

        if (filter.StartUtc.HasValue && filter.EndUtc.HasValue)
            query = query.Where(x => x.CreatedAt >= filter.StartUtc.Value && x.CreatedAt <= filter.EndUtc.Value);

        var total = await query.CountAsync(cancellationToken);
        var page = Math.Min(filter.Page, Math.Max(1, (int)Math.Ceiling(total / (double)filter.PageSize)));

        var records = await query
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Skip((page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(cancellationToken);

        var storeBranches = await context.Branches.AsNoTracking()
            .Where(b => b.TenantId == filter.TenantId && !b.IsDeleted)
            .OrderByDescending(b => b.IsHeadquarter)
            .ThenBy(b => b.Name)
            .Select(b => new AuditBranchLookup(b.Id, b.Name))
            .ToListAsync(cancellationToken);

        var storeMembers = await context.TenantUsers.AsNoTracking()
            .Where(tu => tu.TenantId == filter.TenantId)
            .Select(tu => new AuditTenantMemberLookup(tu.UserId, tu.Role))
            .ToListAsync(cancellationToken);

        // Gồm cả những người dùng đã có log trong cửa hàng (kể cả chủ cửa hàng hoặc nhân sự cũ)
        var loggedActorIds = await baseQuery
            .Where(x => x.ActorId != null && x.ActorId != "")
            .Select(x => x.ActorId!)
            .Distinct()
            .ToListAsync(cancellationToken);

        var distinctMemberIds = storeMembers
            .Select(m => m.UserId)
            .Concat(string.IsNullOrWhiteSpace(filter.CurrentUserId) ? [] : [filter.CurrentUserId])
            .Concat(loggedActorIds)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var memberUsers = distinctMemberIds.Count == 0
            ? new List<AuditUserDisplayLookup>()
            : await context.Users.AsNoTracking()
                .Where(u => distinctMemberIds.Contains(u.Id))
                .Select(u => new AuditUserDisplayLookup(
                    u.Id,
                    !string.IsNullOrWhiteSpace(u.FullName) ? u.FullName.Trim() : u.UserName.Trim()))
                .ToListAsync(cancellationToken);

        var availableModules = await baseQuery.Select(x => x.Module).Distinct()
            .OrderBy(x => x).ToListAsync(cancellationToken);

        return new StoreActivityLogQueryData(
            Records: records,
            Total: total,
            Page: page,
            PageSize: filter.PageSize,
            StoreBranches: storeBranches,
            StoreMembers: storeMembers,
            MemberUsers: memberUsers,
            AvailableModules: availableModules);
    }
}
