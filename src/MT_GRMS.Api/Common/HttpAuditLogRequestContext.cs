using System.Security.Claims;
using MT_GRMS.Application.AuditLogs;

namespace MT_GRMS.Api.Common;

public sealed class HttpAuditLogRequestContext(IHttpContextAccessor httpContextAccessor) : IAuditLogRequestContext
{
    public string? TenantId => httpContextAccessor.HttpContext?.User?.FindFirst("tenant_id")?.Value;

    public string? ActorId => httpContextAccessor.HttpContext?.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value
        ?? httpContextAccessor.HttpContext?.User?.FindFirst("sub")?.Value;

    public string? ActorRole => httpContextAccessor.HttpContext?.User?.FindFirst(ClaimTypes.Role)?.Value
        ?? httpContextAccessor.HttpContext?.User?.FindFirst("role")?.Value;

    public string? ActorName => httpContextAccessor.HttpContext?.User?.FindFirst(ClaimTypes.Name)?.Value
        ?? httpContextAccessor.HttpContext?.User?.FindFirst("name")?.Value;

    public string? IpAddress => ResolveIpAddress(httpContextAccessor.HttpContext);

    public string? UserAgent => httpContextAccessor.HttpContext?.Request.Headers.UserAgent.ToString();

    private static string? ResolveIpAddress(HttpContext? http)
    {
        if (http == null) return null;
        var forwarded = http.Request.Headers["X-Forwarded-For"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(forwarded))
        {
            return forwarded.Split(',')[0].Trim();
        }

        return http.Connection.RemoteIpAddress?.ToString();
    }
}
