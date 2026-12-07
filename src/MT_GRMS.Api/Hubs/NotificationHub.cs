using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using MT_GRMS.Application.PosOrders;

namespace MT_GRMS.Api.Hubs;

/// <summary>Adapter phát tín hiệu SignalR khi tồn kho chi nhánh đổi để các máy POS cập nhật tức thì.</summary>
public sealed class PosStockRealtimeNotifier(IHubContext<NotificationHub> hubContext) : IPosStockRealtimeNotifier
{
    public async Task NotifyBranchStockChangedAsync(string tenantId, Guid branchId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId) || branchId == Guid.Empty)
        {
            return;
        }
        try
        {
            await hubContext.Clients
                .Group(NotificationHub.BuildTenantGroup(tenantId))
                .SendAsync("BranchStockUpdated", new { branchId, timestamp = DateTime.UtcNow }, cancellationToken);
        }
        catch
        {
            // Không làm gián đoạn nghiệp vụ POS nếu kết nối SignalR tạm thời gián đoạn
        }
    }
}

[Authorize]
public class NotificationHub : Hub
{
    public static string BuildUserGroup(string tenantId, string userId)
        => $"tenant:{tenantId}:user:{userId}";

    public static string BuildTenantGroup(string tenantId)
        => $"tenant:{tenantId}";

    /// <summary>Tạo khóa group đơn hàng có cô lập theo tenant để tránh rò rỉ sự kiện PaymentReceived giữa các cửa hàng.</summary>
    public static string BuildOrderGroup(string tenantId, string orderCode)
        => $"tenant:{tenantId}:order:{orderCode.Trim().ToUpperInvariant()}";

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
        string? tenantId = Context.User?.FindFirst("tenant_id")?.Value;
        if (!string.IsNullOrWhiteSpace(tenantId) && !string.IsNullOrWhiteSpace(orderCode))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, BuildOrderGroup(tenantId, orderCode));
        }
    }

    public async Task LeaveOrderGroup(string orderCode)
    {
        string? tenantId = Context.User?.FindFirst("tenant_id")?.Value;
        if (!string.IsNullOrWhiteSpace(tenantId) && !string.IsNullOrWhiteSpace(orderCode))
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, BuildOrderGroup(tenantId, orderCode));
        }
    }
}
