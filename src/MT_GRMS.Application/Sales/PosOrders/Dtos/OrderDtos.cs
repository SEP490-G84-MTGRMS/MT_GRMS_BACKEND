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

/// <summary>Một phần thanh toán độc lập trong đơn hàng kết hợp hoặc trả trước ghi nợ (CASH / BANK / CREDIT).</summary>
public record OrderPaymentSplitDto(
    [Required(ErrorMessage = "Phương thức thanh toán thành phần là bắt buộc.")]
    [MaxLength(30)]
    string Method,
    [Range(0.01, double.MaxValue, ErrorMessage = "Số tiền phân bổ phải lớn hơn 0.")]
    decimal Amount
);

/// <summary>Yêu cầu xác nhận thanh toán cho đơn chờ VietQR (hỗ trợ thu phần thiếu bằng tiền mặt).</summary>
public record ConfirmOrderPaymentRequest(
    [MaxLength(20)]
    string RemainingSettlementMethod = "BANK"
);

/// <summary>Yêu cầu ghi nhận thu ngân đã lấy tiền mặt trong két thối lại phần khách chuyển thừa VietQR.</summary>
public record RefundOverpaymentRequest(
    [MaxLength(500, ErrorMessage = "Ghi chú tối đa 500 ký tự.")]
    string? Note = null
);

/// <summary>Yêu cầu nhập kho nhanh ngay tại quầy POS cho sản phẩm đã có nhưng đang hết tồn (tự lấy giá vốn từ Products.CostPrice nếu không nhập).</summary>
public record QuickStockInPosProductRequest(
    Guid? BranchId,
    [Range(0.001, 1_000_000, ErrorMessage = "Số lượng nhập nhanh phải lớn hơn 0.")]
    decimal Quantity,
    [Range(0, 1_000_000_000, ErrorMessage = "Giá vốn nhập không được âm.")]
    decimal? CostPrice = null,
    DateTime? ExpiryDate = null,
    [MaxLength(500, ErrorMessage = "Ghi chú tối đa 500 ký tự.")]
    string? Note = null
);

/// <summary>Yêu cầu thêm nhanh hàng hóa ngay tại quầy POS kèm số lượng nhập kho nhanh ban đầu (không cho bán âm).</summary>
public record QuickCreatePosProductRequest(
    Guid? BranchId,
    [Required(ErrorMessage = "Tên sản phẩm là bắt buộc.")]
    [MaxLength(255, ErrorMessage = "Tên sản phẩm tối đa 255 ký tự.")]
    string Name,
    [MaxLength(50, ErrorMessage = "Mã hàng tối đa 50 ký tự.")]
    string? Sku = null,
    [MaxLength(50, ErrorMessage = "Mã vạch tối đa 50 ký tự.")]
    string? Barcode = null,
    [Required(ErrorMessage = "Đơn vị tính là bắt buộc.")]
    [MaxLength(30, ErrorMessage = "Đơn vị tính tối đa 30 ký tự.")]
    string BaseUnit = "Cái",
    [Range(0, 1_000_000_000, ErrorMessage = "Giá bán phải từ 0 đến 1 tỷ.")]
    decimal SellingPrice = 0m,
    [Range(0, 1_000_000_000, ErrorMessage = "Giá vốn phải từ 0 đến 1 tỷ.")]
    decimal CostPrice = 0m,
    [Range(0, 1_000_000, ErrorMessage = "Số lượng nhập ban đầu không hợp lệ.")]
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
    [Required(ErrorMessage = "Phương thức thanh toán là bắt buộc.")]
    [MaxLength(30, ErrorMessage = "Phương thức thanh toán tối đa 30 ký tự.")]
    string PaymentMethod,
    [Required(ErrorMessage = "Giỏ hàng không được để trống.")]
    [MinLength(1, ErrorMessage = "Giỏ hàng phải có ít nhất 1 sản phẩm.")]
    List<OrderItemCreateDto> Items,
    [Range(0, double.MaxValue, ErrorMessage = "Tiền khách đưa không được âm.")]
    decimal? CashTendered = null,
    [Range(0, double.MaxValue, ErrorMessage = "Giảm giá không được âm.")]
    decimal? DiscountAmount = null,
    [MaxLength(100)]
    string? ManagerBypassCode = null,
    [MaxLength(1000, ErrorMessage = "Ghi chú tối đa 1000 ký tự.")]
    string? Note = null,
    [MaxLength(50)]
    string? CreatorRole = null,
    [MaxLength(150)]
    string? CashierName = null,
    [Range(0, int.MaxValue, ErrorMessage = "Điểm quy đổi không được âm.")]
    int? PointsRedeemed = null,
    Guid? ShiftId = null,
    [MaxLength(100)]
    string? VoucherCode = null,
    Guid? AppliedPromotionId = null,
    [MaxLength(500)]
    string? AppliedPromotionSummary = null,
    [Range(0, double.MaxValue)]
    decimal? PromotionDiscountAmount = null,
    [Range(0, double.MaxValue)]
    decimal? VoucherDiscountAmount = null,
    [Range(0, double.MaxValue)]
    decimal? PointsDiscountAmount = null,
    bool IsPendingPayment = false,
    List<OrderPaymentSplitDto>? PaymentSplits = null,
    Guid? HoldOrderId = null
)
{
    // Hỗ trợ tương thích ngược cho StoreId
    public Guid StoreId => BranchId ?? Guid.Empty;
}

/// <summary>Thông tin từng dòng sản phẩm gửi lên khi tạo đơn hàng POS.</summary>
public record OrderItemCreateDto(
    [Required(ErrorMessage = "Mã sản phẩm là bắt buộc.")]
    Guid ProductId,
    [Range(0.0001, double.MaxValue, ErrorMessage = "Số lượng sản phẩm phải lớn hơn 0.")]
    decimal Quantity,
    [Range(0, double.MaxValue, ErrorMessage = "Đơn giá không được âm.")]
    decimal UnitPrice,
    [Range(0, double.MaxValue, ErrorMessage = "Chiết khấu dòng không được âm.")]
    decimal? DiscountAmount = null,
    [MaxLength(255)]
    string? ProductName = null,
    Guid? UnitId = null,
    [MaxLength(50)]
    string? UnitName = null,
    bool IsGift = false,
    Guid? PromotionId = null,
    [Range(0.0001, double.MaxValue, ErrorMessage = "Hệ số quy đổi phải lớn hơn 0.")]
    decimal ConversionRate = 1.00m,
    Guid? BatchId = null
);

/// <summary>Thông tin hóa đơn trả ra cho màn POS, Quản lý hóa đơn và Chi tiết đơn hàng.</summary>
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
    bool OverpaidRefunded = false,
    string? CustomerAddress = null,
    int CustomerLoyaltyPoints = 0
)
{
    public Guid StoreId => BranchId;
}

/// <summary>Chi tiết từng dòng mặt hàng trong hóa đơn bán lẻ.</summary>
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

/// <summary>Phân bổ xuất kho theo từng lô FEFO và số lượng đã trả lại trên lô đó (theo ĐVT cơ sở).</summary>
public record OrderStockAllocationDto(
    Guid BranchStockId,
    string? BatchCode,
    decimal QuantityBase,
    decimal ReturnedBase = 0m,
    decimal CostPerBase = 0m,
    bool IsManualSelection = false
);

/// <summary>Bộ lọc truy vấn danh sách hóa đơn bán lẻ có phân trang.</summary>
public record OrderFilterRequest(
    Guid? BranchId = null,
    Guid? CustomerId = null,
    [MaxLength(30)]
    string? PaymentMethod = null,
    [MaxLength(30)]
    string? Status = null,
    DateTime? FromDate = null,
    DateTime? ToDate = null,
    [Range(1, int.MaxValue)]
    int PageNumber = 1,
    [Range(1, 500)]
    int PageSize = 20
);

/// <summary>Yêu cầu hủy đơn hàng hoặc đơn chờ chuyển khoản VietQR.</summary>
public record CancelOrderRequest(
    [Required(ErrorMessage = "Lý do hủy đơn là bắt buộc.")]
    [MaxLength(500, ErrorMessage = "Lý do hủy tối đa 500 ký tự.")]
    string Reason,
    [MaxLength(1000, ErrorMessage = "Ghi chú hủy tối đa 1000 ký tự.")]
    string? Note = null,
    [MaxLength(50)]
    string? UserRole = null
);

/// <summary>Yêu cầu xử lý Đổi / Trả hàng cho một hóa đơn đã hoàn thành.</summary>
public record ReturnExchangeRequest(
    List<ReturnItemDto> ReturnedItems,
    List<OrderItemCreateDto> NewItems,
    [Required(ErrorMessage = "Phương thức bù trừ là bắt buộc.")]
    [MaxLength(30)]
    string SettlementMethod = "CASH",
    [MaxLength(100)]
    string? Reason = null,
    [MaxLength(500, ErrorMessage = "Ghi chú đổi/trả hàng tối đa 500 ký tự.")]
    string? Note = null,
    [MaxLength(20)]
    string? CashFundSource = null
);

/// <summary>Chi tiết một dòng hàng khách trả lại trong yêu cầu Đổi/Trả.</summary>
public record ReturnItemDto(
    Guid ProductId,
    [Range(0.001, double.MaxValue, ErrorMessage = "Số lượng trả phải lớn hơn 0.")]
    decimal Quantity,
    [Range(0, double.MaxValue, ErrorMessage = "Đơn giá hàng trả không được âm.")]
    decimal UnitPrice,
    [MaxLength(30)]
    string? Condition = "Restock",
    Guid? OrderDetailId = null,
    bool IsGift = false,
    Guid? BatchId = null
);

/// <summary>Số liệu tổng hợp số lượng hóa đơn và doanh thu theo phương thức thanh toán.</summary>
public record OrderSummaryResponse(
    int TotalOrders,
    decimal TotalRevenue,
    decimal CashRevenue,
    decimal TransferRevenue,
    int PendingPreOrdersCount,
    int CompletedOrdersCount,
    int CancelledOrdersCount
);

/// <summary>Yêu cầu tạo mới hoặc cập nhật tab giữ hàng (Status=Draft trên bảng Orders) để đồng bộ tồn kho giữa nhiều máy POS.</summary>
public record SavePosHoldOrderRequest(
    Guid BranchId,
    [MaxLength(150)]
    string TabName,
    List<OrderItemCreateDto> Items,
    Guid? HoldOrderId = null,
    Guid? CustomerId = null,
    [MaxLength(30)]
    string? PaymentMethod = null,
    [MaxLength(100)]
    string? CouponCode = null,
    [MaxLength(1000)]
    string? Note = null
);

/// <summary>Thông tin một tab giữ hàng đang hoạt động (Status=Draft) trả về cho màn POS khi mở lại hoặc đổi máy.</summary>
public record PosHoldOrderResponse(
    Guid Id,
    string OrderCode,
    Guid BranchId,
    string TabName,
    Guid? CustomerId,
    string? CustomerName,
    string PaymentMethod,
    string? AppliedVoucherCode,
    string? Note,
    DateTime UpdatedAt,
    List<OrderItemResponse> Items
);
