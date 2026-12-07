using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.System;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Api.Services;

public sealed class AuditLogService(
    AppDbContext db,
    ITenantContext tenantContext,
    IHttpContextAccessor httpContextAccessor,
    ILogger<AuditLogService> logger) : IAuditLogService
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
            var http = httpContextAccessor.HttpContext;
            var user = http?.User;

            var tenantId = NormalizeOptional(entry.TenantIdOverride)
                ?? NormalizeOptional(tenantContext.CurrentTenantId)
                ?? NormalizeOptional(user?.FindFirst("tenant_id")?.Value);

            var actorId = NormalizeOptional(entry.ActorIdOverride)
                ?? NormalizeOptional(tenantContext.CurrentRawUserId)
                ?? NormalizeOptional(user?.FindFirst(ClaimTypes.NameIdentifier)?.Value)
                ?? NormalizeOptional(user?.FindFirst("sub")?.Value)
                ?? (tenantContext.CurrentUserId != Guid.Empty ? tenantContext.CurrentUserId.ToString() : null);

            var actorRole = NormalizeOptional(entry.ActorRoleOverride)
                ?? NormalizeOptional(tenantContext.CurrentRole)
                ?? NormalizeOptional(user?.FindFirst(ClaimTypes.Role)?.Value)
                ?? NormalizeOptional(user?.FindFirst("role")?.Value);

            var actorName = NormalizeOptional(entry.ActorNameOverride)
                ?? NormalizeOptional(tenantContext.CurrentUserName)
                ?? NormalizeOptional(user?.FindFirst(ClaimTypes.Name)?.Value)
                ?? NormalizeOptional(user?.FindFirst("name")?.Value);

            // Kiểm tra ActorId có tồn tại trong Users không để tránh lỗi FK_AuditLogs_Users_ActorID
            if (!string.IsNullOrWhiteSpace(actorId))
            {
                var actorInfo = await db.Users.AsNoTracking()
                    .Where(u => u.Id == actorId)
                    .Select(u => new { u.Id, u.FullName, u.UserName })
                    .FirstOrDefaultAsync(cancellationToken);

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
                var branchExists = await db.Branches.AsNoTracking()
                    .AnyAsync(b => b.Id == branchId.Value && !b.IsDeleted, cancellationToken);
                if (!branchExists)
                {
                    branchId = null;
                }
            }

            if (!string.IsNullOrWhiteSpace(tenantId))
            {
                var tenantExists = await db.Tenants.AsNoTracking()
                    .AnyAsync(t => t.Id == tenantId, cancellationToken);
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

            var ipAddress = ResolveIpAddress(http);
            var userAgent = Truncate(http?.Request.Headers.UserAgent.ToString(), 500);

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

            await db.AuditLogs.AddAsync(log, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Không thể ghi nhật ký kiểm toán cho hành động {ActionType} ({TargetEntity}).", entry.ActionType, entry.TargetEntity);
            foreach (var added in db.ChangeTracker.Entries<AuditLog>().Where(e => e.State == EntityState.Added).ToList())
            {
                added.State = EntityState.Detached;
            }
        }
    }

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
