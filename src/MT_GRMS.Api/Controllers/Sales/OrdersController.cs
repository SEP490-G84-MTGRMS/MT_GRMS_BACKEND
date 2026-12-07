using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Api.Filters;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Application.PosOrders;
using MT_GRMS.Application.PosOrders.Dtos;

namespace MT_GRMS.Api.Controllers;

/// <summary>
/// Controller quản lý hóa đơn bán lẻ, xem chi tiết đơn hàng, hủy đơn chờ,
/// xử lý đổi/trả hàng và thống kê doanh thu.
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

    /// <summary>Khởi tạo controller quản lý hóa đơn bán lẻ.</summary>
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
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Order,
            ActionType: "ORDER_CREATED",
            TargetEntity: "Order",
            TargetId: response.OrderCode,
            Description: $"Tạo hóa đơn {response.OrderCode} trị giá {response.FinalAmount:N0} đ ({response.PaymentMethod})",
            BranchId: response.BranchId,
            NewValues: new { response.OrderCode, response.FinalAmount, response.DiscountAmount, response.PaymentMethod, response.PaymentStatus }), cancellationToken);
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
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Order,
            ActionType: "ORDER_CANCELLED",
            TargetEntity: "Order",
            TargetId: order.OrderCode,
            Description: $"Hủy hóa đơn {order.OrderCode} ({order.FinalAmount:N0} đ){(string.IsNullOrWhiteSpace(request.Reason) ? string.Empty : $" — Lý do: {request.Reason}")}",
            BranchId: order.BranchId,
            NewValues: new { order.OrderCode, order.FinalAmount, request.Reason }), cancellationToken);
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
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Order,
            ActionType: "ORDER_RETURN_EXCHANGE",
            TargetEntity: "Order",
            TargetId: order.OrderCode,
            Description: $"Đổi / Trả hàng cho hóa đơn {order.OrderCode}",
            BranchId: order.BranchId,
            NewValues: new { order.OrderCode, request.Reason }), cancellationToken);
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
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Order,
            ActionType: "ORDER_PAYMENT_CONFIRMED",
            TargetEntity: "Order",
            TargetId: response.OrderCode,
            Description: $"Xác nhận thanh toán hóa đơn {response.OrderCode} ({response.FinalAmount:N0} đ)",
            BranchId: response.BranchId,
            NewValues: new { response.OrderCode, response.FinalAmount, response.PaymentStatus }), cancellationToken);
        return Ok(ApiResponse<OrderResponse>.Ok(response, "Đã xác nhận thanh toán đơn hàng thành công."));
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
