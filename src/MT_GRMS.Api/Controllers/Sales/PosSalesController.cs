using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Api.Filters;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Application.Finance.Payments;
using MT_GRMS.Application.Finance.Payments.Dtos;
using MT_GRMS.Application.PosOrders;
using MT_GRMS.Application.PosOrders.Dtos;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Api.Controllers;

/// <summary>
/// Controller chuẩn API v1 cho màn Bán hàng (POS Checkout):
/// - Sản phẩm & mã vạch lấy trực tiếp từ Products + ProductUnits + BranchStocks
/// - Tạo đơn, xác nhận VietQR, hủy đơn chờ thanh toán, in hóa đơn
/// - Cấu hình VietQR công khai & polling trạng thái chuyển khoản
/// </summary>
[ApiController]
[Route("api/v1/pos")]
[Authorize(Policy = "TenantOwnerOrAssignedBranchStaff")]
public class PosSalesController : BaseApiController
{
    private readonly IOrderService _orderService;
    private readonly IPosPaymentService _posPaymentService;
    private readonly ITenantContext _tenantContext;

    public PosSalesController(
        IOrderService orderService,
        IPosPaymentService posPaymentService,
        ITenantContext tenantContext)
    {
        _orderService = orderService;
        _posPaymentService = posPaymentService;
        _tenantContext = tenantContext;
    }

    /// <summary>Lấy danh mục sản phẩm đang bán tại quầy POS (từ Products + ProductUnits + BranchStocks).</summary>
    [HttpGet("products")]
    public async Task<ActionResult<ApiResponse<PagedResult<PosProductDto>>>> GetProducts(
        [FromQuery] PosProductQueryFilter filter,
        CancellationToken cancellationToken)
    {
        var result = await _orderService.GetPosProductsAsync(filter, cancellationToken);
        return Ok(ApiResponse<PagedResult<PosProductDto>>.Ok(result));
    }

    /// <summary>Tra cứu 1 sản phẩm đang bán tại chi nhánh theo mã vạch hoặc SKU (khớp cả Product và ProductUnit).</summary>
    [HttpGet("products/barcode/{barcode}")]
    public async Task<ActionResult<ApiResponse<PosProductDto>>> GetProductByBarcode(
        [FromRoute] string barcode,
        [FromQuery] Guid? branchId,
        CancellationToken cancellationToken)
    {
        var result = await _orderService.GetPosProductByBarcodeAsync(branchId, barcode, cancellationToken);
        return Ok(ApiResponse<PosProductDto>.Ok(result));
    }

    /// <summary>Gợi ý thông tin sản phẩm mẫu từ chi nhánh khác khi quét mã vạch chưa có tại quầy hiện tại.</summary>
    [HttpGet("products/suggest-barcode/{barcode}")]
    public async Task<ActionResult<ApiResponse<PosBarcodeSuggestionDto?>>> SuggestProductByBarcode(
        [FromRoute] string barcode,
        [FromQuery] Guid? branchId,
        CancellationToken cancellationToken)
    {
        var result = await _orderService.SuggestProductByBarcodeAsync(branchId, barcode, cancellationToken);
        return Ok(ApiResponse<PosBarcodeSuggestionDto?>.Ok(result));
    }

    /// <summary>Thêm nhanh hàng hóa ngay tại quầy POS kèm tạo lô tồn kho ban đầu (BranchStocks) và phiếu nhập nhanh (GoodsReceipts).</summary>
    [HttpPost("products/quick-create")]
    public async Task<ActionResult<ApiResponse<PosProductDto>>> QuickCreateProduct(
        [FromBody] QuickCreatePosProductRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _orderService.QuickCreatePosProductAsync(request, cancellationToken);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Product,
            ActionType: "PRODUCT_QUICK_CREATED",
            TargetEntity: "Product",
            TargetId: result.Sku,
            Description: $"Thêm nhanh hàng hóa {result.Name} ({result.Sku}) tại quầy POS",
            BranchId: result.BranchId,
            NewValues: new { result.Sku, result.Name, result.BasePrice, result.CostPrice }), cancellationToken);
        return StatusCode(201, ApiResponse<PosProductDto>.Ok(result, "Đã thêm nhanh sản phẩm và nhập tồn kho ban đầu thành công.", statusCode: 201));
    }

    /// <summary>Nhập kho nhanh ngay tại quầy POS cho sản phẩm đã có nhưng đang hết tồn (tự lấy giá vốn từ Products.CostPrice nếu không nhập).</summary>
    [HttpPost("products/{productId:guid}/quick-stock-in")]
    public async Task<ActionResult<ApiResponse<PosProductDto>>> QuickStockInProduct(
        [FromRoute] Guid productId,
        [FromBody] QuickStockInPosProductRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _orderService.QuickStockInPosProductAsync(productId, request, cancellationToken);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.GoodsReceipt,
            ActionType: "GOODS_RECEIPT_QUICK_STOCK_IN",
            TargetEntity: "Product",
            TargetId: result.Sku,
            Description: $"Nhập nhanh tồn kho cho {result.Name} ({result.Sku}) tại quầy POS",
            BranchId: result.BranchId,
            NewValues: new { result.Sku, result.Name, request.Quantity, request.CostPrice }), cancellationToken);
        return Ok(ApiResponse<PosProductDto>.Ok(result, "Đã nhập nhanh tồn kho và tạo phiếu nhập hàng thành công."));
    }

    /// <summary>Lấy danh sách các tab giữ hàng (Status=Draft) đang hoạt động của thu ngân tại chi nhánh.</summary>
    [HttpGet("hold-orders")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<PosHoldOrderResponse>>>> GetHoldOrders(
        [FromQuery] Guid branchId,
        CancellationToken cancellationToken)
    {
        if (branchId != Guid.Empty)
        {
            BranchScopeGuard.EnsureCanAccessBranch(_tenantContext, branchId);
        }
        var result = await _orderService.GetHoldOrdersAsync(branchId, cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<PosHoldOrderResponse>>.Ok(result));
    }

    /// <summary>Tạo mới hoặc cập nhật tab giữ hàng POS (khóa và giữ tồn trên BranchStocks theo FEFO/lô chỉ định).</summary>
    [HttpPut("hold-orders")]
    public async Task<ActionResult<ApiResponse<PosHoldOrderResponse?>>> SaveHoldOrder(
        [FromBody] SavePosHoldOrderRequest request,
        CancellationToken cancellationToken)
    {
        BranchScopeGuard.EnsureCanAccessBranch(_tenantContext, request.BranchId);
        var result = await _orderService.SaveHoldOrderAsync(request, cancellationToken);
        return Ok(ApiResponse<PosHoldOrderResponse?>.Ok(result));
    }

    /// <summary>Giải phóng tab giữ hàng POS (hoàn tồn kho về BranchStocks và đóng đơn Draft).</summary>
    [HttpDelete("hold-orders/{id:guid}")]
    public async Task<ActionResult<ApiResponse<bool>>> ReleaseHoldOrder(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        // Đọc đơn trước để kiểm tra quyền truy cập chi nhánh; nếu đã tự hết hạn 15 phút hoặc máy khác đã chốt thì trả Ok(false) tránh báo lỗi giả
        var existingOrder = await _orderService.GetOrderByIdAsync(id, cancellationToken);
        if (existingOrder == null)
        {
            return Ok(ApiResponse<bool>.Ok(false, "Tab giữ hàng đã được giải phóng trước đó."));
        }
        BranchScopeGuard.EnsureCanAccessBranch(_tenantContext, existingOrder.BranchId);
        var released = await _orderService.ReleaseHoldOrderAsync(id, isSystemTimeout: false, cancellationToken);
        return Ok(ApiResponse<bool>.Ok(released, "Đã giải phóng tab giữ hàng và hoàn trả tồn kho."));
    }

    /// <summary>Tạo đơn hàng bán lẻ POS (Tiền mặt / VietQR / Ghi nợ / Kết hợp), tự động trừ kho FEFO.</summary>
    [HttpPost("orders")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<OrderResponse>>> CreateOrder(
        [FromBody] OrderCreateRequest request,
        CancellationToken cancellationToken)
    {
        var response = await _orderService.CreateOrderAsync(request, cancellationToken);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Order,
            ActionType: "ORDER_CREATED",
            TargetEntity: "Order",
            TargetId: response.OrderCode,
            Description: $"Tạo hóa đơn POS {response.OrderCode} trị giá {response.FinalAmount:N0} đ ({response.PaymentMethod})",
            BranchId: response.BranchId,
            NewValues: new { response.OrderCode, response.FinalAmount, response.DiscountAmount, response.PaymentMethod, response.PaymentStatus }), cancellationToken);
        return StatusCode(201, ApiResponse<OrderResponse>.Ok(response, "Tạo đơn hàng POS thành công.", statusCode: 201));
    }

    /// <summary>Xác nhận thanh toán cho đơn chờ VietQR (hỗ trợ cả thu phần thiếu bằng tiền mặt hoặc chuyển khoản).</summary>
    [HttpPost("orders/{id:guid}/confirm-payment")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<OrderResponse>>> ConfirmOrderPayment(
        [FromRoute] Guid id,
        [FromBody] ConfirmOrderPaymentRequest? request,
        CancellationToken cancellationToken)
    {
        await EnsureOrderBranchAccessAsync(id, cancellationToken);

        var response = await _orderService.ConfirmOrderPaymentAsync(id, request, cancellationToken);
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

    /// <summary>Ghi nhận thu ngân lấy tiền mặt từ két thối lại phần khách chuyển khoản dư (VietQR) và ghi chú vào hóa đơn.</summary>
    [HttpPost("orders/{id:guid}/refund-overpayment")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<OrderResponse>>> RefundOverpayment(
        [FromRoute] Guid id,
        [FromBody] RefundOverpaymentRequest? request,
        CancellationToken cancellationToken)
    {
        await EnsureOrderBranchAccessAsync(id, cancellationToken);

        var response = await _orderService.RefundOverpaymentAsync(id, request, cancellationToken);
        return Ok(ApiResponse<OrderResponse>.Ok(response, "Đã ghi nhận thối lại tiền thừa chuyển khoản cho khách."));
    }

    /// <summary>Hủy đơn chờ chuyển khoản VietQR (hoặc đơn được phép hủy) và hoàn trả tồn kho về BranchStocks.</summary>
    [HttpPut("orders/{id:guid}/cancel")]
    public async Task<ActionResult<ApiResponse<OrderResponse>>> CancelOrder(
        [FromRoute] Guid id,
        [FromBody] CancelOrderRequest request,
        CancellationToken cancellationToken)
    {
        await EnsureOrderBranchAccessAsync(id, cancellationToken);

        var effectiveRequest = request with { UserRole = _tenantContext.CurrentRole };
        var response = await _orderService.CancelOrderAsync(id, effectiveRequest, cancellationToken);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Order,
            ActionType: "ORDER_CANCELLED",
            TargetEntity: "Order",
            TargetId: response.OrderCode,
            Description: $"Hủy hóa đơn {response.OrderCode} ({response.FinalAmount:N0} đ){(string.IsNullOrWhiteSpace(request.Reason) ? string.Empty : $" — Lý do: {request.Reason}")}",
            BranchId: response.BranchId,
            NewValues: new { response.OrderCode, response.FinalAmount, request.Reason }), cancellationToken);
        return Ok(ApiResponse<OrderResponse>.Ok(response, "Đã hủy đơn hàng thành công."));
    }

    /// <summary>Lấy thông tin tài khoản ngân hàng công khai để tạo mã VietQR tại quầy POS.</summary>
    [HttpGet("payments/qr-config")]
    [AllowAnonymous]
    public async Task<ActionResult<ApiResponse<PublicQrConfigResponse>>> GetPublicQrConfig(
        [FromQuery] PublicQrConfigQuery query,
        CancellationToken cancellationToken)
    {
        string? headerTenantId = null;
        if (Request.Headers.TryGetValue("X-Tenant-Id", out var headerValue) && !string.IsNullOrWhiteSpace(headerValue))
        {
            headerTenantId = headerValue.ToString();
        }

        var result = await _posPaymentService.GetPublicQrConfigAsync(query, headerTenantId, cancellationToken);
        return Ok(ApiResponse<PublicQrConfigResponse>.Ok(result));
    }

    /// <summary>Kiểm tra trạng thái thanh toán của đơn VietQR theo OrderCode (phục vụ polling tại POS).</summary>
    [HttpGet("payments/check-order/{orderCode}")]
    public async Task<ActionResult<ApiResponse<OrderPaymentStatusResponse>>> CheckOrderPaymentStatus(
        [FromRoute] string orderCode,
        CancellationToken cancellationToken)
    {
        var result = await _posPaymentService.CheckOrderPaymentStatusAsync(orderCode, cancellationToken);
        return Ok(ApiResponse<OrderPaymentStatusResponse>.Ok(result));
    }

    /// <summary>Kiểm tra hóa đơn tồn tại và người thao tác có quyền truy cập chi nhánh của hóa đơn đó.</summary>
    private async Task EnsureOrderBranchAccessAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var existingOrder = await _orderService.GetOrderByIdAsync(orderId, cancellationToken);
        if (existingOrder == null)
        {
            throw new NotFoundException($"Không tìm thấy đơn hàng với ID '{orderId}'.");
        }

        BranchScopeGuard.EnsureCanAccessBranch(_tenantContext, existingOrder.BranchId);
    }
}
