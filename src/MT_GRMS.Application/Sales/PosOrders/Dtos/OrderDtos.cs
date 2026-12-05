using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace MT_GRMS.Application.PosOrders.Dtos;

/// <summary>Bộ lọc truy vấn danh mục sản phẩm bán tại quầy POS (trực tiếp từ Products + ProductUnits + BranchStocks).</summary>
public class PosProductQueryFilter
{
    /// <summary>ID chi nhánh đang mở quầy POS (bắt buộc cho Chủ cửa hàng, tự lấy theo ca/chi nhánh nếu là Nhân viên).</summary>
    public Guid? BranchId { get; set; }

    /// <summary>Từ khóa tìm kiếm theo tên sản phẩm, SKU, mã vạch ĐVT gốc hoặc mã vạch ĐVT quy đổi.</summary>
    [MaxLength(100, ErrorMessage = "Từ khóa tìm kiếm tối đa 100 ký tự.")]
    public string? SearchTerm { get; set; }

    /// <summary>Trang hiện tại (bắt đầu từ 1).</summary>
    [Range(1, int.MaxValue, ErrorMessage = "Số trang phải lớn hơn hoặc bằng 1.")]
    public int PageIndex { get; set; } = 1;

    /// <summary>Số sản phẩm mỗi trang (từ 1 đến 500).</summary>
    [Range(1, 500, ErrorMessage = "Kích thước trang phải từ 1 đến 500.")]
    public int PageSize { get; set; } = 200;
}

/// <summary>Thông tin đơn vị tính bán hàng của một sản phẩm POS (lấy từ ProductUnits).</summary>
public record PosProductUnitDto(
    Guid UnitId,
    string UnitName,
    decimal ConversionRate,
    decimal Price,
    string? Barcode,
    bool IsBaseUnit,
    bool IsPurchaseUnit
);

/// <summary>Thông tin sản phẩm bán tại quầy POS (tổng hợp trực tiếp từ Products, ProductUnits và BranchStocks).</summary>
public record PosProductDto(
    Guid Id,
    Guid BranchId,
    string Sku,
    string Barcode,
    string Name,
    Guid CategoryId,
    string CategoryName,
    string BaseUnit,
    decimal BasePrice,
    decimal CostPrice,
    decimal QuantityOnHand,
    bool HasBatches,
    decimal FefoDiscountPercent,
    string? ImageUrl,
    List<PosProductUnitDto> UnitPrices,
    bool SellRawByWeight = false,
    Guid? MatchedUnitId = null,
    DateTime? NearestExpiryDate = null,
    string? NearestBatchCode = null
);

/// <summary>Kết quả gửi lệnh in hóa đơn nhiệt POS-58.</summary>
public record PosPrintOrderResponse(
    bool Printed,
    string Message
);

/// <summary>Một phần thanh toán độc lập trong đơn hàng kết hợp hoặc trả trước ghi nợ (CASH / BANK / CREDIT).</summary>
public record OrderPaymentSplitDto(
    [property: Required(ErrorMessage = "Phương thức thanh toán thành phần là bắt buộc.")]
    [property: MaxLength(30)]
    string Method,
    [property: Range(0.01, double.MaxValue, ErrorMessage = "Số tiền phân bổ phải lớn hơn 0.")]
    decimal Amount
);

/// <summary>Yêu cầu xác nhận thanh toán cho đơn chờ VietQR (hỗ trợ thu phần thiếu bằng tiền mặt).</summary>
public record ConfirmOrderPaymentRequest(
    [property: MaxLength(20)]
    string RemainingSettlementMethod = "BANK"
);

/// <summary>Yêu cầu ghi nhận thu ngân đã lấy tiền mặt trong két thối lại phần khách chuyển thừa VietQR.</summary>
public record RefundOverpaymentRequest(
    [property: MaxLength(500, ErrorMessage = "Ghi chú tối đa 500 ký tự.")]
    string? Note = null
);

/// <summary>Yêu cầu nhập kho nhanh ngay tại quầy POS cho sản phẩm đã có nhưng đang hết tồn (tự lấy giá vốn từ Products.CostPrice nếu không nhập).</summary>
public record QuickStockInPosProductRequest(
    Guid? BranchId,
    [property: Range(0.001, 1_000_000, ErrorMessage = "Số lượng nhập nhanh phải lớn hơn 0.")]
    decimal Quantity,
    [property: Range(0, 1_000_000_000, ErrorMessage = "Giá vốn nhập không được âm.")]
    decimal? CostPrice = null,
    DateTime? ExpiryDate = null,
    [property: MaxLength(500, ErrorMessage = "Ghi chú tối đa 500 ký tự.")]
    string? Note = null
);

/// <summary>Yêu cầu thêm nhanh hàng hóa ngay tại quầy POS kèm số lượng nhập kho nhanh ban đầu (không cho bán âm).</summary>
public record QuickCreatePosProductRequest(
    Guid? BranchId,
    [property: Required(ErrorMessage = "Tên sản phẩm là bắt buộc.")]
    [property: MaxLength(255, ErrorMessage = "Tên sản phẩm tối đa 255 ký tự.")]
    string Name,
    [property: MaxLength(50, ErrorMessage = "Mã hàng tối đa 50 ký tự.")]
    string? Sku = null,
    [property: MaxLength(50, ErrorMessage = "Mã vạch tối đa 50 ký tự.")]
    string? Barcode = null,
    [property: Required(ErrorMessage = "Đơn vị tính là bắt buộc.")]
    [property: MaxLength(30, ErrorMessage = "Đơn vị tính tối đa 30 ký tự.")]
    string BaseUnit = "Cái",
    [property: Range(0, 1_000_000_000, ErrorMessage = "Giá bán phải từ 0 đến 1 tỷ.")]
    decimal SellingPrice = 0m,
    [property: Range(0, 1_000_000_000, ErrorMessage = "Giá vốn phải từ 0 đến 1 tỷ.")]
    decimal CostPrice = 0m,
    [property: Range(0, 1_000_000, ErrorMessage = "Số lượng nhập ban đầu không hợp lệ.")]
    decimal InitialStock = 0m,
    Guid? CategoryId = null,
    bool HasBatches = false,
    DateTime? ExpiryDate = null,
    bool SellRawByWeight = false
);

/// <summary>Thông tin gợi ý sản phẩm từ dữ liệu chi nhánh khác khi quét mã vạch chưa có tại quầy hiện tại.</summary>
public record PosBarcodeSuggestionDto(
    string Barcode,
    string Name,
    string BaseUnit,
    decimal SellingPrice,
    decimal CostPrice,
    string? ImageUrl,
    bool HasBatches,
    bool SellRawByWeight,
    Guid? CategoryId,
    string? CategoryName
);

/// <summary>Yêu cầu tạo đơn hàng bán lẻ POS.</summary>
public record OrderCreateRequest(
    Guid? BranchId,
    Guid? CustomerId,
    [property: Required(ErrorMessage = "Phương thức thanh toán là bắt buộc.")]
    [property: MaxLength(30, ErrorMessage = "Phương thức thanh toán tối đa 30 ký tự.")]
    string PaymentMethod,
    [property: Required(ErrorMessage = "Giỏ hàng không được để trống.")]
    [property: MinLength(1, ErrorMessage = "Giỏ hàng phải có ít nhất 1 sản phẩm.")]
    List<OrderItemCreateDto> Items,
    [property: Range(0, double.MaxValue, ErrorMessage = "Tiền khách đưa không được âm.")]
    decimal? CashTendered = null,
    [property: Range(0, double.MaxValue, ErrorMessage = "Giảm giá không được âm.")]
    decimal? DiscountAmount = null,
    [property: MaxLength(100)]
    string? ManagerBypassCode = null,
    [property: MaxLength(1000, ErrorMessage = "Ghi chú tối đa 1000 ký tự.")]
    string? Note = null,
    [property: MaxLength(50)]
    string? CreatorRole = null,
    [property: MaxLength(150)]
    string? CashierName = null,
    [property: Range(0, int.MaxValue, ErrorMessage = "Điểm quy đổi không được âm.")]
    int? PointsRedeemed = null,
    Guid? ShiftId = null,
    [property: MaxLength(100)]
    string? VoucherCode = null,
    Guid? AppliedPromotionId = null,
    [property: MaxLength(500)]
    string? AppliedPromotionSummary = null,
    [property: Range(0, double.MaxValue)]
    decimal? PromotionDiscountAmount = null,
    [property: Range(0, double.MaxValue)]
    decimal? VoucherDiscountAmount = null,
    [property: Range(0, double.MaxValue)]
    decimal? PointsDiscountAmount = null,
    bool IsPendingPayment = false,
    List<OrderPaymentSplitDto>? PaymentSplits = null
)
{
    // Hỗ trợ tương thích ngược cho StoreId
    public Guid StoreId => BranchId ?? Guid.Empty;
}

/// <summary>Thông tin từng dòng sản phẩm gửi lên khi tạo đơn hàng POS.</summary>
public record OrderItemCreateDto(
    [property: Required(ErrorMessage = "Mã sản phẩm là bắt buộc.")]
    Guid ProductId,
    [property: Range(0.0001, double.MaxValue, ErrorMessage = "Số lượng sản phẩm phải lớn hơn 0.")]
    decimal Quantity,
    [property: Range(0, double.MaxValue, ErrorMessage = "Đơn giá không được âm.")]
    decimal UnitPrice,
    [property: Range(0, double.MaxValue, ErrorMessage = "Chiết khấu dòng không được âm.")]
    decimal? DiscountAmount = null,
    [property: MaxLength(255)]
    string? ProductName = null,
    Guid? UnitId = null,
    [property: MaxLength(50)]
    string? UnitName = null,
    bool IsGift = false,
    Guid? PromotionId = null,
    [property: Range(0.0001, double.MaxValue, ErrorMessage = "Hệ số quy đổi phải lớn hơn 0.")]
    decimal ConversionRate = 1.00m,
    Guid? BatchId = null
);

public record OrderResponse(
    Guid Id,
    string OrderCode,
    Guid BranchId,
    string? BranchName,
    Guid? CustomerId,
    string? CustomerName,
    DateTime OrderDate,
    decimal TotalAmount,
    decimal DiscountAmount,
    decimal FinalAmount,
    decimal CashTendered,
    decimal ChangeAmount,
    string PaymentMethod,
    string PaymentStatus,
    string Status,
    List<OrderItemResponse> Items,
    string? CustomerPhone = null,
    decimal DepositAmount = 0m,
    string? Note = null,
    Guid? ShiftId = null,
    string? CashierName = null,
    string? FulfilledByCashierName = null,
    DateTime? FulfilledAtUtc = null,
    Guid? AppliedPromotionId = null,
    string? AppliedPromotionSummary = null,
    decimal PromotionDiscountAmount = 0m,
    string? AppliedVoucherCode = null,
    decimal VoucherDiscountAmount = 0m,
    int PointsRedeemed = 0,
    decimal PointsDiscountAmount = 0m,
    string? GiftStockWarning = null,
    decimal ReturnedAmount = 0m,
    DateTime? ExpectedPickupDate = null,
    List<OrderPaymentSplitDto>? PaymentSplits = null,
    decimal DebtAmount = 0m,
    decimal OverpaidAmount = 0m,
    bool OverpaidRefunded = false
)
{
    public Guid StoreId => BranchId;
}

public record OrderItemResponse(
    Guid Id,
    Guid ProductId,
    string ProductName,
    string? Barcode,
    string? UnitName,
    decimal Quantity,
    decimal UnitPrice,
    decimal DiscountAmount,
    decimal ActualPrice,
    decimal CostPriceAtSale,
    decimal TotalLineAmount,
    decimal AppliedVatRate = 0m,
    decimal VatAmount = 0m,
    string? BatchCode = null,
    bool IsGift = false,
    Guid? PromotionId = null,
    Guid? BatchId = null,
    List<OrderStockAllocationDto>? StockAllocations = null,
    decimal ConversionRate = 1m
);

public record OrderStockAllocationDto(Guid BranchStockId, string? BatchCode, decimal QuantityBase, decimal ReturnedBase = 0m, decimal CostPerBase = 0m, bool IsManualSelection = false);

public record OrderFilterRequest(
    Guid? BranchId = null,
    Guid? CustomerId = null,
    string? PaymentMethod = null,
    string? Status = null,
    DateTime? FromDate = null,
    DateTime? ToDate = null,
    int PageNumber = 1,
    int PageSize = 20
);

/// <summary>Yêu cầu in hóa đơn nhiệt POS-58.</summary>
public record PrintOrderRequest(
    [property: MaxLength(100)]
    string? PrinterName = "POS-58",
    [property: Range(0, double.MaxValue)]
    decimal? CashTendered = null,
    [property: MaxLength(150)]
    string? CashierName = null
);

/// <summary>Yêu cầu hủy đơn hàng hoặc đơn chờ chuyển khoản VietQR.</summary>
public record CancelOrderRequest(
    [property: Required(ErrorMessage = "Lý do hủy đơn là bắt buộc.")]
    [property: MaxLength(500, ErrorMessage = "Lý do hủy tối đa 500 ký tự.")]
    string Reason,
    [property: MaxLength(1000, ErrorMessage = "Ghi chú hủy tối đa 1000 ký tự.")]
    string? Note = null,
    [property: MaxLength(50)]
    string? UserRole = null
);

public record ReturnExchangeRequest(
    List<ReturnItemDto> ReturnedItems,
    List<OrderItemCreateDto> NewItems,
    string SettlementMethod = "CASH",
    string? Reason = null,
    string? Note = null,
    string? CashFundSource = null
);

public record ReturnItemDto(
    Guid ProductId,
    decimal Quantity,
    decimal UnitPrice,
    string? Condition = "Restock",
    Guid? OrderDetailId = null,
    bool IsGift = false,
    Guid? BatchId = null
);

public record OrderSummaryResponse(
    int TotalOrders,
    decimal TotalRevenue,
    decimal CashRevenue,
    decimal TransferRevenue,
    int PendingPreOrdersCount,
    int CompletedOrdersCount,
    int CancelledOrdersCount
);



