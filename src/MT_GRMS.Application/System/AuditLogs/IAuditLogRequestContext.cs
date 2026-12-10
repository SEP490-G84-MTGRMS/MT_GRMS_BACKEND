namespace MT_GRMS.Application.AuditLogs;

/// <summary>
/// Ngữ cảnh HTTP/request mỏng dùng cho AuditLogService tại tầng Application
/// mà không phụ thuộc trực tiếp vào ASP.NET Core HttpContext.
/// </summary>
public interface IAuditLogRequestContext
{
    string? TenantId { get; }
    string? ActorId { get; }
    string? ActorRole { get; }
    string? ActorName { get; }
    string? IpAddress { get; }
    string? UserAgent { get; }
}
