using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Api.Filters;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.PosOrders;
using MT_GRMS.Application.PosOrders.Dtos;

namespace MT_GRMS.Api.Controllers;

/// <summary>
/// Controller quản lý hóa đơn bán lẻ, xem chi tiết đơn hàng, hủy đơn chờ,
/// xử lý đổi/trả hàng, thống kê doanh thu và in lại hóa đơn nhiệt POS-58.
/// </summary>
[ApiController]
[Route("api/orders")]
[Authorize(Policy = "TenantOwnerOrAssignedBranchStaff")]
public class OrdersController : BaseApiController
{
    private const string BranchScopePolicy = "TenantOwnerOrAssignedBranchStaff";

    private readonly IOrderService _orderService;
    private readonly ITenantContext _tenantContext;
    private readonly IAuthorizationService _authorizationService;

    public OrdersController(
        IOrderService orderService,
        ITenantContext tenantContext,
        IAuthorizationService authorizationService)
    {
        _orderService = orderService;
        _tenantContext = tenantContext;
        _authorizationService = authorizationService;
    }

    /// <summary>
    /// Tạo đơn hàng bán lẻ POS (Tiền mặt, VietQR, Ghi nợ, hoặc Thanh toán kết hợp),
    /// tự động trừ kho FEFO, chốt giá vốn và ghi nhận Sổ quỹ.
    /// </summary>
    [HttpPost]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<OrderResponse>>> CreateOrder(
        [FromBody] OrderCreateRequest request,
        CancellationToken cancellationToken)
    {
        if (!await AuthorizeBranchScopeAsync(request.BranchId))
        {
            return Forbid();
        }

        var response = await _orderService.CreateOrderAsync(request, cancellationToken);
        return Ok(ApiResponse<OrderResponse>.Ok(response, "Tạo đơn hàng POS thành công."));
    }

    /// <summary>Lấy thông tin chi tiết một hóa đơn theo ID.</summary>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ApiResponse<OrderResponse>>> GetOrderById(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        var order = await _orderService.GetOrderByIdAsync(id, cancellationToken);
        if (order == null)
        {
            return NotFound(ApiResponse<OrderResponse>.Fail("ORDER_NOT_FOUND", $"Không tìm thấy đơn hàng với ID '{id}'."));
        }

        if (!await AuthorizeBranchScopeAsync(order.BranchId))
        {
            return Forbid();
        }

        return Ok(ApiResponse<OrderResponse>.Ok(order));
    }

    /// <summary>Lấy danh sách hóa đơn bán lẻ có phân trang và bộ lọc theo chi nhánh, ngày, phương thức, trạng thái.</summary>
    [HttpGet]
    public async Task<IActionResult> GetOrders(
        [FromQuery] OrderFilterRequest filter,
        CancellationToken cancellationToken)
    {
        var effectiveBranchId = ResolveEffectiveBranchId(filter.BranchId);
        if (!await AuthorizeBranchScopeAsync(effectiveBranchId))
        {
            return Forbid();
        }

        var effectiveFilter = !User.IsInRole("STORE_OWNER") && !filter.BranchId.HasValue && effectiveBranchId.HasValue
            ? filter with { BranchId = effectiveBranchId }
            : filter;

        var (items, totalCount) = await _orderService.GetOrdersAsync(effectiveFilter, cancellationToken);
        return Ok(new
        {
            items,
            totalCount,
            pageNumber = filter.PageNumber,
            pageSize = filter.PageSize
        });
    }

    /// <summary>Hủy hóa đơn chờ thanh toán và hoàn trả tồn kho về BranchStocks.</summary>
    [HttpPut("{id:guid}/cancel")]
    public async Task<IActionResult> CancelOrder(
        [FromRoute] Guid id,
        [FromBody] CancelOrderRequest request,
        CancellationToken cancellationToken)
    {
        var order = await _orderService.GetOrderByIdAsync(id, cancellationToken);
        if (order == null)
        {
            return NotFound(new { message = $"Không tìm thấy đơn hàng với ID '{id}'." });
        }

        if (!await AuthorizeBranchScopeAsync(order.BranchId))
        {
            return Forbid();
        }

        if (!CanCallerCancelOrder(order))
        {
            return Forbid();
        }

        var userRole = User.FindFirst(ClaimTypes.Role)?.Value
                       ?? User.FindFirst("role")?.Value
                       ?? _tenantContext.CurrentRole;
        var effectiveRequest = request with { UserRole = userRole };
        var response = await _orderService.CancelOrderAsync(id, effectiveRequest, cancellationToken);
        return Ok(response);
    }

    /// <summary>Xử lý Đổi / Trả hàng: hoàn kho hàng trả, trừ kho FEFO hàng đổi mới và bù trừ chênh lệch.</summary>
    [HttpPost("{id:guid}/return-exchange")]
    [RequireIdempotency]
    public async Task<IActionResult> ReturnExchange(
        [FromRoute] Guid id,
        [FromBody] ReturnExchangeRequest request,
        CancellationToken cancellationToken)
    {
        var order = await _orderService.GetOrderByIdAsync(id, cancellationToken);
        if (order == null)
        {
            return NotFound(new { message = $"Không tìm thấy đơn hàng với ID '{id}'." });
        }

        if (!await AuthorizeBranchScopeAsync(order.BranchId))
        {
            return Forbid();
        }

        var response = await _orderService.ProcessReturnExchangeAsync(id, request, cancellationToken);
        return Ok(response);
    }

    /// <summary>Lấy thống kê tổng hợp số lượng đơn và doanh thu theo chi nhánh, khoảng thời gian.</summary>
    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary(
        [FromQuery] Guid? branchId,
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        CancellationToken cancellationToken)
    {
        var effectiveBranchId = ResolveEffectiveBranchId(branchId);
        if (!await AuthorizeBranchScopeAsync(effectiveBranchId))
        {
            return Forbid();
        }

        var summary = await _orderService.GetOrderSummaryAsync(effectiveBranchId, fromDate, toDate, cancellationToken);
        return Ok(summary);
    }

    /// <summary>In hóa đơn nhiệt POS-58 (khổ in 43mm) trực tiếp qua Windows Spooler RAW.</summary>
    [HttpPost("{id:guid}/print")]
    public async Task<IActionResult> PrintOrder(
        [FromRoute] Guid id,
        [FromBody] PrintOrderRequest? printRequest,
        CancellationToken cancellationToken)
    {
        var order = await _orderService.GetOrderByIdAsync(id, cancellationToken);
        if (order == null)
        {
            return NotFound(new { message = $"Không tìm thấy đơn hàng với ID '{id}'." });
        }

        if (!await AuthorizeBranchScopeAsync(order.BranchId))
        {
            return Forbid();
        }

        bool printed = await _orderService.PrintOrderInvoiceAsync(id, printRequest, cancellationToken);
        if (!printed)
        {
            return Ok(new
            {
                success = false,
                message = "Lệnh in đã được gửi nhưng máy in POS-58 chưa sẵn sàng hoặc không kết nối cổng USB. Vui lòng kiểm tra cáp in!"
            });
        }

        return Ok(new
        {
            success = true,
            message = "Đã gửi lệnh in hóa đơn siêu thị mini POS-58 thành công!"
        });
    }

    /// <summary>Xác nhận đơn hàng chờ thanh toán (PendingPayment -> Completed / PAID) khi thanh toán VietQR thành công.</summary>
    [HttpPost("{id:guid}/confirm-payment")]
    public async Task<IActionResult> ConfirmOrderPayment(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        var existingOrder = await _orderService.GetOrderByIdAsync(id, cancellationToken);
        if (existingOrder == null)
        {
            return NotFound(new { message = $"Không tìm thấy đơn hàng với ID '{id}'." });
        }

        if (!await AuthorizeBranchScopeAsync(existingOrder.BranchId))
        {
            return Forbid();
        }

        var response = await _orderService.ConfirmOrderPaymentAsync(id, null, cancellationToken);
        return Ok(ApiResponse<OrderResponse>.Ok(response, "Đã xác nhận thanh toán đơn hàng thành công."));
    }

    /// <summary>Lấy mảng byte ESC/POS nhị phân (khổ in 43mm) của hóa đơn để kiểm thử hoặc in client-side.</summary>
    [HttpGet("{id:guid}/receipt-bytes")]
    public async Task<IActionResult> GetReceiptBytes(
        [FromRoute] Guid id,
        [FromQuery] decimal? cashReceived,
        [FromQuery] string? cashierName,
        CancellationToken cancellationToken)
    {
        var order = await _orderService.GetOrderByIdAsync(id, cancellationToken);
        if (order == null)
        {
            return NotFound(new { message = $"Không tìm thấy đơn hàng với ID '{id}'." });
        }

        if (!await AuthorizeBranchScopeAsync(order.BranchId))
        {
            return Forbid();
        }

        byte[] bytes = await _orderService.GetOrderReceiptEscPosBytesAsync(id, cashReceived, cashierName, cancellationToken);
        return File(bytes, "application/octet-stream", $"invoice_{id}.bin");
    }

    /// <summary>Kiểm tra quyền truy cập của người dùng hiện tại đối với phạm vi tenant và chi nhánh.</summary>
    private async Task<bool> AuthorizeBranchScopeAsync(Guid? branchId)
    {
        var scope = new TenantBranchScope(_tenantContext.CurrentTenantId, branchId);
        var authResult = await _authorizationService.AuthorizeAsync(User, scope, BranchScopePolicy);
        return authResult.Succeeded;
    }

    /// <summary>Xác định chi nhánh áp dụng bộ lọc (nhân viên tự khóa theo chi nhánh được phân công).</summary>
    private Guid? ResolveEffectiveBranchId(Guid? requestedBranchId)
    {
        if (requestedBranchId.HasValue)
        {
            return requestedBranchId;
        }

        if (User.IsInRole("STORE_OWNER"))
        {
            return null;
        }

        return _tenantContext.CurrentBranchId;
    }

    /// <summary>Kiểm tra quyền hủy đơn nhanh ở tầng Controller (nhân viên chỉ được hủy đơn chờ chưa thu tiền).</summary>
    private bool CanCallerCancelOrder(OrderResponse order)
    {
        var isOwnerOrAdmin = User.IsInRole("STORE_OWNER")
            || User.IsInRole("StoreOwner")
            || User.IsInRole("ADMIN")
            || User.IsInRole("Admin");

        if (isOwnerOrAdmin)
        {
            return true;
        }

        return string.Equals(order.Status, "PendingPayment", StringComparison.OrdinalIgnoreCase)
            && order.DepositAmount <= 0m
            && !string.Equals(order.PaymentStatus, "PAID", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(order.PaymentStatus, "PARTIALLY_PAID", StringComparison.OrdinalIgnoreCase);
    }
}
