using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace MT_GRMS.Application.AuditLogs;

public sealed record AdminAuditLogQuery(
    string? Keyword,
    string? ActionType,
    string? Module,
    string Scope = "ALL",
    string DateRange = "all",
    int Page = 1,
    int PageSize = 20);

public sealed record StoreActivityLogQuery(
    string TenantId,
    string? CurrentUserId,
    string? Keyword,
    Guid? BranchId,
    string? ActorId,
    string? Module,
    string? ActionType,
    string DateRange = "all",
    int Page = 1,
    int PageSize = 20);

public sealed record AuditLogDetailsDto(
    [property: JsonPropertyName("oldValue")] JsonNode? OldValue,
    [property: JsonPropertyName("newValue")] JsonNode? NewValue);

public sealed record AuditModuleOptionDto(
    [property: JsonPropertyName("value")] string Value,
    [property: JsonPropertyName("label")] string Label);

public sealed record AdminAuditLogItemDto(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("timestamp")] DateTime Timestamp,
    [property: JsonPropertyName("actorId")] string ActorId,
    [property: JsonPropertyName("actorName")] string ActorName,
    [property: JsonPropertyName("actorRole")] string ActorRole,
    [property: JsonPropertyName("actorRoleLabel")] string ActorRoleLabel,
    [property: JsonPropertyName("actorEmail")] string ActorEmail,
    [property: JsonPropertyName("module")] string Module,
    [property: JsonPropertyName("moduleLabel")] string ModuleLabel,
    [property: JsonPropertyName("scope")] string Scope,
    [property: JsonPropertyName("actionType")] string ActionType,
    [property: JsonPropertyName("actionTitle")] string ActionTitle,
    [property: JsonPropertyName("targetType")] string TargetType,
    [property: JsonPropertyName("targetName")] string TargetName,
    [property: JsonPropertyName("targetId")] string TargetId,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("tenantId")] string? TenantId,
    [property: JsonPropertyName("branchId")] Guid? BranchId,
    [property: JsonPropertyName("branchName")] string BranchName,
    [property: JsonPropertyName("ipAddress")] string IpAddress,
    [property: JsonPropertyName("userAgent")] string UserAgent,
    [property: JsonPropertyName("location")] string Location,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("details")] AuditLogDetailsDto Details);

public sealed record AdminAuditLogListDto(
    [property: JsonPropertyName("items")] IReadOnlyList<AdminAuditLogItemDto> Items,
    [property: JsonPropertyName("total")] int Total,
    [property: JsonPropertyName("page")] int Page,
    [property: JsonPropertyName("pageSize")] int PageSize,
    [property: JsonPropertyName("actionTypes")] IReadOnlyList<string> ActionTypes,
    [property: JsonPropertyName("modules")] IReadOnlyList<AuditModuleOptionDto> Modules);

public sealed record StoreActivityBranchOptionDto(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("name")] string Name);

public sealed record StoreActivityActorOptionDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("roleLabel")] string RoleLabel,
    [property: JsonPropertyName("isCurrentUser")] bool IsCurrentUser);

public sealed record StoreActivityFiltersDto(
    [property: JsonPropertyName("branches")] IReadOnlyList<StoreActivityBranchOptionDto> Branches,
    [property: JsonPropertyName("actors")] IReadOnlyList<StoreActivityActorOptionDto> Actors,
    [property: JsonPropertyName("modules")] IReadOnlyList<AuditModuleOptionDto> Modules);

public sealed record StoreActivityLogItemDto(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("timestamp")] DateTime Timestamp,
    [property: JsonPropertyName("actorId")] string ActorId,
    [property: JsonPropertyName("actorName")] string ActorName,
    [property: JsonPropertyName("actorRole")] string ActorRole,
    [property: JsonPropertyName("actorRoleLabel")] string ActorRoleLabel,
    [property: JsonPropertyName("module")] string Module,
    [property: JsonPropertyName("moduleLabel")] string ModuleLabel,
    [property: JsonPropertyName("actionType")] string ActionType,
    [property: JsonPropertyName("actionTitle")] string ActionTitle,
    [property: JsonPropertyName("targetEntity")] string TargetEntity,
    [property: JsonPropertyName("targetId")] string TargetId,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("branchId")] Guid? BranchId,
    [property: JsonPropertyName("branchName")] string BranchName,
    [property: JsonPropertyName("ipAddress")] string IpAddress,
    [property: JsonPropertyName("details")] AuditLogDetailsDto Details);

public sealed record StoreActivityLogListDto(
    [property: JsonPropertyName("items")] IReadOnlyList<StoreActivityLogItemDto> Items,
    [property: JsonPropertyName("total")] int Total,
    [property: JsonPropertyName("page")] int Page,
    [property: JsonPropertyName("pageSize")] int PageSize,
    [property: JsonPropertyName("filters")] StoreActivityFiltersDto Filters);
