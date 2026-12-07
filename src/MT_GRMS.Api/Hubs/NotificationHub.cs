using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace MT_GRMS.Api.Hubs;

/// <summary>Hub SignalR đẩy sự kiện xác nhận tiền về (PaymentReceived) realtime cho màn thanh toán VietQR POS.</summary>
[Authorize]
public class NotificationHub : Hub
{
    /// <summary>Tạo khóa group theo mã gian hàng (TenantId).</summary>
    public static string BuildTenantGroup(string tenantId)
        => $"tenant:{tenantId}";

    /// <summary>Tạo khóa group đơn hàng có cô lập theo tenant để tránh rò rỉ sự kiện PaymentReceived giữa các cửa hàng.</summary>
    public static string BuildOrderGroup(string tenantId, string orderCode)
        => $"tenant:{tenantId}:order:{orderCode.Trim().ToUpperInvariant()}";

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

    /// <summary>Đăng ký lắng nghe sự kiện PaymentReceived cho một mã đơn hàng cụ thể của gian hàng.</summary>
    public async Task JoinOrderGroup(string orderCode)
    {
        string? tenantId = Context.User?.FindFirst("tenant_id")?.Value;
        if (!string.IsNullOrWhiteSpace(tenantId) && !string.IsNullOrWhiteSpace(orderCode))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, BuildOrderGroup(tenantId, orderCode));
        }
    }

    /// <summary>Hủy đăng ký lắng nghe sự kiện PaymentReceived khi đơn hàng đã thanh toán xong hoặc đóng modal QR.</summary>
    public async Task LeaveOrderGroup(string orderCode)
    {
        string? tenantId = Context.User?.FindFirst("tenant_id")?.Value;
        if (!string.IsNullOrWhiteSpace(tenantId) && !string.IsNullOrWhiteSpace(orderCode))
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, BuildOrderGroup(tenantId, orderCode));
        }
    }
}
