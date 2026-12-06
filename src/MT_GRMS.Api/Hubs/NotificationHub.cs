using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace MT_GRMS.Api.Hubs;

[Authorize]
public class NotificationHub : Hub
{
    public static string BuildUserGroup(string tenantId, string userId)
        => $"tenant:{tenantId}:user:{userId}";

    public static string BuildTenantGroup(string tenantId)
        => $"tenant:{tenantId}";

    public static string BuildOrderGroup(string orderCode)
        => $"order:{orderCode.Trim().ToUpperInvariant()}";

    public override async Task OnConnectedAsync()
    {
        string? tenantId = Context.User?.FindFirst("tenant_id")?.Value;
        string? userId = Context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value
                      ?? Context.User?.FindFirst("sub")?.Value;

        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, BuildTenantGroup(tenantId));

            if (!string.IsNullOrWhiteSpace(userId))
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, BuildUserGroup(tenantId, userId));
            }
        }

        await base.OnConnectedAsync();
    }

    public async Task JoinOrderGroup(string orderCode)
    {
        if (!string.IsNullOrWhiteSpace(orderCode))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, BuildOrderGroup(orderCode));
        }
    }

    public async Task LeaveOrderGroup(string orderCode)
    {
        if (!string.IsNullOrWhiteSpace(orderCode))
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, BuildOrderGroup(orderCode));
        }
    }
}
