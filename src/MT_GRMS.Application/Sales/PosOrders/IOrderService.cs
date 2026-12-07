using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.PosOrders.Dtos;

namespace MT_GRMS.Application.PosOrders;

/// <summary>Kênh phát tín hiệu realtime (SignalR) khi tồn kho chi nhánh thay đổi để các máy POS cập nhật tức thì.</summary>
public interface IPosStockRealtimeNotifier
{
    Task NotifyBranchStockChangedAsync(string tenantId, Guid branchId, CancellationToken cancellationToken = default);
}

public interface IOrderService
{
    /// <summary>
    /// Lấy danh mục sản phẩm đang bán tại quầy POS trực tiếp từ Products + ProductUnits + BranchStocks
    /// </summary>
    Task<PagedResult<PosProductDto>> GetPosProductsAsync(PosProductQueryFilter filter, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tra cứu 1 sản phẩm đang bán tại chi nhánh theo mã vạch hoặc SKU (hỗ trợ cả mã vạch ĐVT quy đổi)
    /// </summary>
    Task<PosProductDto> GetPosProductByBarcodeAsync(Guid? branchId, string barcode, CancellationToken cancellationToken = default);

    /// <summary>
    /// Thêm nhanh sản phẩm ngay tại quầy POS kèm tạo lô tồn kho ban đầu (BranchStocks) và phiếu nhập nhanh (GoodsReceipts) để bán ngay mà không bán âm
    /// </summary>
    Task<PosProductDto> QuickCreatePosProductAsync(QuickCreatePosProductRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Nhập kho nhanh ngay tại quầy POS cho sản phẩm đã có (tự lấy giá vốn từ Products.CostPrice nếu không truyền), sinh phiếu GoodsReceipt và tăng BranchStocks
    /// </summary>
    Task<PosProductDto> QuickStockInPosProductAsync(Guid productId, QuickStockInPosProductRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gợi ý thông tin hàng hóa từ dữ liệu mẫu (sản phẩm cùng mã vạch ở chi nhánh khác trong gian hàng) khi quét mã chưa có tại quầy
    /// </summary>
    Task<PosBarcodeSuggestionDto?> SuggestProductByBarcodeAsync(Guid? branchId, string barcode, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tạo đơn hàng bán lẻ POS, tự động trừ kho BranchStocks theo FEFO, cập nhật công nợ và tích điểm
    /// </summary>
    Task<OrderResponse> CreateOrderAsync(OrderCreateRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lấy chi tiết đơn hàng theo ID
    /// </summary>
    Task<OrderResponse?> GetOrderByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lấy danh sách đơn hàng có phân trang và bộ lọc
    /// </summary>
    Task<(IReadOnlyList<OrderResponse> Items, int TotalCount)> GetOrdersAsync(OrderFilterRequest filter, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lấy danh sách đơn hàng theo chi nhánh, khách hàng hoặc khoảng thời gian
    /// </summary>
    Task<List<OrderResponse>> GetOrdersAsync(Guid? branchId = null, Guid? customerId = null, DateTime? fromDate = null, DateTime? toDate = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Hủy hóa đơn chờ thanh toán (và đơn lịch sử được phép hủy), tự động hoàn trả tồn kho về BranchStocks.
    /// </summary>
    Task<OrderResponse> CancelOrderAsync(Guid orderId, CancelOrderRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Xử lý đổi / trả hàng: hoàn kho hàng trả, trừ kho FEFO hàng mới, bù trừ công nợ và dòng tiền.
    /// </summary>
    Task<OrderResponse> ProcessReturnExchangeAsync(Guid orderId, ReturnExchangeRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lấy thống kê tổng hợp số lượng đơn và doanh thu Tiền mặt / Chuyển khoản theo chi nhánh, thời gian.
    /// </summary>
    Task<OrderSummaryResponse> GetOrderSummaryAsync(Guid? branchId, DateTime? fromDate, DateTime? toDate, CancellationToken cancellationToken = default);

    /// <summary>
    /// Xác nhận thanh toán cho đơn hàng đang chờ VietQR (hỗ trợ cả thu phần thiếu bằng tiền mặt hoặc chuyển khoản)
    /// </summary>
    Task<OrderResponse> ConfirmOrderPaymentAsync(Guid orderId, ConfirmOrderPaymentRequest? request = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ghi nhận thu ngân lấy tiền mặt từ két thối lại phần khách chuyển khoản dư (VietQR) và ghi chú lên hóa đơn
    /// </summary>
    Task<OrderResponse> RefundOverpaymentAsync(Guid orderId, RefundOverpaymentRequest? request = null, CancellationToken cancellationToken = default);

    /// <summary>Lấy danh sách các tab giữ hàng (Status=Draft) đang hoạt động của thu ngân tại chi nhánh.</summary>
    Task<IReadOnlyList<PosHoldOrderResponse>> GetHoldOrdersAsync(Guid branchId, CancellationToken cancellationToken = default);

    /// <summary>Tạo mới hoặc cập nhật tab giữ hàng (khóa và trừ/hoàn BranchStocks trong 1 transaction; trả null nếu giỏ rỗng đã nhả hold).</summary>
    Task<PosHoldOrderResponse?> SaveHoldOrderAsync(SavePosHoldOrderRequest request, CancellationToken cancellationToken = default);

    /// <summary>Giải phóng tab giữ hàng (hoàn 100% tồn kho về BranchStocks và đánh dấu xóa mềm đơn Draft).</summary>
    Task<bool> ReleaseHoldOrderAsync(Guid holdOrderId, bool isSystemTimeout = false, CancellationToken cancellationToken = default);
}
