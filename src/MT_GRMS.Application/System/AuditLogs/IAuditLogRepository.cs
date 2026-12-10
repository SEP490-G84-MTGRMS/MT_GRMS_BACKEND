using MT_GRMS.Domain.Entities.System;

namespace MT_GRMS.Application.AuditLogs;

public sealed record AuditActorInfo(string Id, string? FullName, string? UserName);

public sealed record AuditBranchLookup(Guid Id, string Name);

public sealed record AuditTenantMemberLookup(string UserId, string Role);

public sealed record AuditUserDisplayLookup(string Id, string Name);

public sealed record AdminAuditLogQueryFilter(
    string? Keyword,
    string? ActionType,
    string? Module,
    string Scope,
    DateTime? StartUtc,
    DateTime? EndUtc,
    int Page,
    int PageSize);

public sealed record AdminAuditLogQueryData(
    IReadOnlyList<AuditLog> Records,
    int Total,
    int Page,
    int PageSize,
    IReadOnlyList<string> ActionTypes,
    IReadOnlyList<string> Modules,
    IReadOnlyDictionary<string, string> LiveUsers,
    IReadOnlyDictionary<Guid, string> BranchNames);

public sealed record StoreActivityLogQueryFilter(
    string TenantId,
    string? CurrentUserId,
    string? Keyword,
    Guid? BranchId,
    string? ActorId,
    string? Module,
    string? ActionType,
    DateTime? StartUtc,
    DateTime? EndUtc,
    int Page,
    int PageSize);

public sealed record StoreActivityLogQueryData(
    IReadOnlyList<AuditLog> Records,
    int Total,
    int Page,
    int PageSize,
    IReadOnlyList<AuditBranchLookup> StoreBranches,
    IReadOnlyList<AuditTenantMemberLookup> StoreMembers,
    IReadOnlyList<AuditUserDisplayLookup> MemberUsers,
    IReadOnlyList<string> AvailableModules);

public interface IAuditLogRepository
{
    Task<AuditActorInfo?> FindUserByIdAsync(string userId, CancellationToken cancellationToken = default);
    Task<bool> BranchExistsAsync(Guid branchId, CancellationToken cancellationToken = default);
    Task<bool> TenantExistsAsync(string tenantId, CancellationToken cancellationToken = default);
    Task AddAndSaveAsync(AuditLog log, CancellationToken cancellationToken = default);
    void DetachAddedAuditLogs();
    void LogWriteFailure(Exception exception, string actionType, string targetEntity) { }

    Task<AdminAuditLogQueryData> QueryAdminLogsAsync(
        AdminAuditLogQueryFilter filter,
        CancellationToken cancellationToken = default);

    Task<StoreActivityLogQueryData> QueryStoreActivityLogsAsync(
        StoreActivityLogQueryFilter filter,
        CancellationToken cancellationToken = default);
}
