using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace MT_GRMS.Api.Hubs;

/// <summary>Hub SignalR quản lý kết nối realtime theo gian hàng (TenantId).</summary>
[Authorize]
public class NotificationHub : Hub
{
    /// <summary>Tạo khóa group theo mã gian hàng (TenantId).</summary>
    public static string BuildTenantGroup(string tenantId)
        => $"tenant:{tenantId}";

    /// <summary>Tự động đưa kết nối mới vào group của gian hàng theo claim tenant_id.</summary>
    public override async Task OnConnectedAsync()
    {
        string? tenantId = Context.User?.FindFirst("tenant_id")?.Value;
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, BuildTenantGroup(tenantId));
        }

        await base.OnConnectedAsync();
    }
}
