using System;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.AuditLogs;

namespace MT_GRMS.Application.Common.Interfaces;

public static class AuditScopes
{
    public const string Platform = "PLATFORM";
    public const string Tenant = "TENANT";
}

public static class AuditModules
{
    public const string Auth = "AUTH";
    public const string Order = "ORDER";
    public const string Shift = "SHIFT";
    public const string GoodsReceipt = "GOODS_RECEIPT";
    public const string Stocktake = "STOCKTAKE";
    public const string Transfer = "TRANSFER";
    public const string Cashbook = "CASHBOOK";
    public const string Product = "PRODUCT";
    public const string Employee = "EMPLOYEE";
    public const string Branch = "BRANCH";
    public const string Subscription = "SUBSCRIPTION";
    public const string Tenant = "TENANT";
    public const string Plan = "PLAN";
    public const string System = "SYSTEM";
}

public sealed record AuditLogEntry(
    string Module,
    string ActionType,
    string TargetEntity,
    string? TargetId = null,
    string? Description = null,
    Guid? BranchId = null,
    string Scope = AuditScopes.Tenant,
    object? OldValues = null,
    object? NewValues = null,
    string? TenantIdOverride = null,
    string? ActorIdOverride = null,
    string? ActorNameOverride = null,
    string? ActorRoleOverride = null,
    string? IpAddressOverride = null,
    string? UserAgentOverride = null);

public interface IAuditLogService
{
    /// <summary>
    /// Ghi nhật ký kiểm toán / lịch sử thao tác theo cơ chế an toàn (best-effort, không làm gián đoạn nghiệp vụ chính).
    /// </summary>
    Task TryLogAsync(AuditLogEntry entry, CancellationToken cancellationToken = default);

    /// <summary>
    /// Truy vấn nhật ký kiểm toán toàn hệ thống cho quản trị viên nền tảng.
    /// </summary>
    Task<AdminAuditLogListDto> GetAdminAuditLogsAsync(
        AdminAuditLogQuery query,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Truy vấn nhật ký hoạt động cô lập theo Tenant hiện tại cho chủ cửa hàng.
    /// </summary>
    Task<StoreActivityLogListDto> GetStoreActivityLogsAsync(
        StoreActivityLogQuery query,
        CancellationToken cancellationToken = default);
}
