using System;
using System.Collections.Generic;

namespace MT_GRMS.Application.GoodsReceipts.Dtos;

/// <summary>Request tạo mới phiếu nhập hàng (lưu nháp DRAFT hoặc hoàn tất ngay COMPLETED).</summary>
public class CreateGoodsReceiptRequest
{
    /// <summary>Chi nhánh nhận hàng.</summary>
    public Guid BranchId { get; set; }

    /// <summary>Nhà cung cấp giao hàng.</summary>
    public Guid SupplierId { get; set; }

    /// <summary>Số hóa đơn / chứng từ đầu vào của NCC (không bắt buộc).</summary>
    public string? InvoiceNo { get; set; }

    /// <summary>Giảm giá toàn phiếu (HeaderDiscount), phải nằm trong [0, SubTotal].</summary>
    public decimal DiscountAmount { get; set; } = 0m;

    /// <summary>Số tiền thanh toán ngay tại thời điểm hoàn thành phiếu (0 = ghi nợ toàn bộ).</summary>
    public decimal PaidAmount { get; set; } = 0m;

    /// <summary>Phương thức thanh toán ngay: CASH | BANK_TRANSFER | null (khi PaidAmount == 0). Cấm dùng AP.</summary>
    public string? PaymentMethod { get; set; }

    /// <summary>ID tài khoản quỹ/ngân hàng cụ thể để chi tiền (nếu null, BE tự resolve theo PaymentMethod).</summary>
    public Guid? CashbookAccountId { get; set; }

    /// <summary>Ghi chú chung của phiếu nhập.</summary>
    public string? Note { get; set; }

    /// <summary>true = Lưu tạm DRAFT (chưa tác động tồn/giá vốn/công nợ), false = Hoàn tất ngay COMPLETED.</summary>
    public bool IsDraft { get; set; } = false;

    /// <summary>Danh sách dòng hàng hóa thực nhận (mỗi lô hàng tách thành 1 dòng riêng).</summary>
    public List<CreateGoodsReceiptLineRequest> Lines { get; set; } = new();
}

/// <summary>Request cập nhật phiếu nhập đang ở trạng thái DRAFT.</summary>
public class UpdateDraftGoodsReceiptRequest : CreateGoodsReceiptRequest
{
    /// <summary>Phiên bản bản ghi để kiểm soát cập nhật đồng thời (Optimistic Concurrency).</summary>
    public int RowVersion { get; set; }
}

/// <summary>Thông tin từng dòng hàng hóa trong phiếu nhập.</summary>
public class CreateGoodsReceiptLineRequest
{
    /// <summary>ID sản phẩm nhập kho.</summary>
    public Guid ProductId { get; set; }

    /// <summary>ID đơn vị nhập (null = dùng đơn vị cơ sở của sản phẩm).</summary>
    public Guid? UnitId { get; set; }

    /// <summary>Số lượng thực nhận theo đơn vị nhập (hỗ trợ decimal 3 chữ số lẻ cho hàng cân ký).</summary>
    public decimal ReceivedQty { get; set; }

    /// <summary>Đơn giá nhập theo đơn vị nhập (đã bao gồm VAT; bằng 0 đối với hàng tặng).</summary>
    public decimal UnitPrice { get; set; }

    /// <summary>Số tiền giảm giá trực tiếp trên dòng hàng.</summary>
    public decimal DiscountAmount { get; set; } = 0m;

    /// <summary>Mã lô hàng (nếu quản lý theo lô / FEFO).</summary>
    public string? BatchCode { get; set; }

    /// <summary>Hạn sử dụng.</summary>
    public DateTime? ExpiryDate { get; set; }

    /// <summary>Ghi chú riêng của dòng hàng.</summary>
    public string? Note { get; set; }
}

/// <summary>Request hoàn tất một phiếu nhập đang ở trạng thái DRAFT.</summary>
public class CompleteGoodsReceiptRequest
{
    /// <summary>RowVersion hiện tại để chống hoàn tất trùng/lỗi đồng thời.</summary>
    public int? RowVersion { get; set; }

    /// <summary>Số tiền thanh toán ngay (nếu muốn cập nhật lại lúc hoàn tất).</summary>
    public decimal? PaidAmount { get; set; }

    /// <summary>Phương thức thanh toán ngay: CASH | BANK_TRANSFER | null.</summary>
    public string? PaymentMethod { get; set; }

    /// <summary>ID tài khoản quỹ/ngân hàng để ghi phiếu chi.</summary>
    public Guid? CashbookAccountId { get; set; }

    /// <summary>Ghi chú bổ sung khi hoàn tất.</summary>
    public string? Note { get; set; }
}

/// <summary>Request hủy phiếu nhập (DRAFT hoặc COMPLETED).</summary>
public class CancelGoodsReceiptRequest
{
    /// <summary>Lý do hủy phiếu (bắt buộc).</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>RowVersion hiện tại để chống xung đột đồng thời.</summary>
    public int? RowVersion { get; set; }

    /// <summary>
    /// Áp dụng khi phiếu COMPLETED đã thanh toán ngay (PaidAmount &gt; 0):
    /// true (mặc định) = NCC hoàn tiền ngay vào Sổ quỹ Cashbook + ghi bút toán PaymentReversal;
    /// false = NCC chưa hoàn tiền ngay (chỉ đảo công nợ để ghi nhận NCC nợ ngược cửa hàng, không tự tăng tiền trong Sổ quỹ).
    /// </summary>
    public bool RefundToCashbook { get; set; } = true;

    /// <summary>
    /// Tùy chọn chỉ định rõ tài khoản quỹ nhận tiền hoàn cho phiếu nhập dữ liệu cũ thiếu bút toán chi GOODS_RECEIPT gốc.
    /// </summary>
    public Guid? RefundCashbookAccountId { get; set; }
}

/// <summary>Bộ lọc truy vấn danh sách phiếu nhập có phân trang.</summary>
public class GoodsReceiptQueryFilter
{
    public Guid? BranchId { get; set; }
    public Guid? SupplierId { get; set; }
    public string? Status { get; set; }
    public string? Keyword { get; set; }
    public DateTime? FromDate { get; set; }
    public DateTime? ToDate { get; set; }
    public int PageIndex { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

/// <summary>DTO trả về chi tiết / danh sách phiếu nhập hàng.</summary>
public class GoodsReceiptDto
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public Guid BranchId { get; set; }
    public string BranchName { get; set; } = string.Empty;
    public Guid? SupplierId { get; set; }
    public string SupplierCode { get; set; } = string.Empty;
    public string SupplierName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? InvoiceNo { get; set; }
    public decimal SubTotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal GrandTotal { get; set; }
    public decimal PaidAmount { get; set; }

    /// <summary>Công nợ phát sinh từ phiếu nhập (= GrandTotal - PaidAmount; 0 nếu là phiếu nhập nhanh không gắn NCC).</summary>
    public decimal DebtAmount => SupplierId.HasValue ? Math.Max(0m, GrandTotal - PaidAmount) : 0m;

    public string? PaymentMethod { get; set; }
    public string? Note { get; set; }
    public int RowVersion { get; set; }
    public Guid? CreatedBy { get; set; }

    /// <summary>Họ tên người nhận / người lập phiếu nhập hàng.</summary>
    public string? CreatedByName { get; set; }

    /// <summary>Thời điểm hoàn thành nhập hàng / tạo phiếu nhập chính thức (UTC).</summary>
    public DateTime CreatedAt { get; set; }

    public DateTime? UpdatedAt { get; set; }
    public string? CancelledByUserId { get; set; }
    public DateTime? CancelledAtUtc { get; set; }
    public string? CancellationReason { get; set; }
    public List<GoodsReceiptLineDto> Lines { get; set; } = new();
}

/// <summary>Đơn vị tính hợp lệ của sản phẩm (dùng cho quy đổi khi trả hàng nhập khác ĐVT).</summary>
public record GoodsReceiptProductUnitOptionDto(
    Guid? UnitId,
    string UnitName,
    decimal ConversionRate,
    bool IsBaseUnit);

/// <summary>DTO trả về chi tiết từng dòng hàng hóa của phiếu nhập.</summary>
public class GoodsReceiptLineDto
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public string ProductCode { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string BaseUnit { get; set; } = string.Empty;
    public bool HasBatches { get; set; }
    public bool SellRawByWeight { get; set; }
    public Guid? UnitId { get; set; }
    public string UnitName { get; set; } = string.Empty;
    public decimal ConversionRate { get; set; }
    public decimal ReceivedQty { get; set; }

    /// <summary>Số lượng quy đổi về đơn vị cơ sở (= ReceivedQty * ConversionRate).</summary>
    public decimal BaseQty => ReceivedQty * ConversionRate;

    public decimal UnitPrice { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal LineAmount { get; set; }

    /// <summary>Giá vốn thực tế theo 1 đơn vị cơ sở (đã phân bổ giảm giá toàn phiếu).</summary>
    public decimal PurchaseUnitCost { get; set; }

    public string? BatchCode { get; set; }
    public DateTime? ExpiryDate { get; set; }
    public Guid? BranchStockId { get; set; }
    public string? Note { get; set; }

    /// <summary>Tổng số lượng đã trả lại NCC trước đó (theo ĐVT nhập) từ các phiếu trả COMPLETED.</summary>
    public decimal ReturnedQty { get; set; }

    /// <summary>Tổng số lượng đã trả lại NCC quy đổi về đơn vị cơ sở (SUM(ReturnQty * ReturnConversionRate)).</summary>
    public decimal ReturnedBaseQty { get; set; }

    /// <summary>Số lượng tối đa còn lại trên phiếu gốc được phép trả (= max(0, ReceivedQty - ReturnedQty)).</summary>
    public decimal ReturnableQty => Math.Max(0m, ReceivedQty - ReturnedQty);

    /// <summary>Số lượng tối đa còn lại trên phiếu gốc theo đơn vị cơ sở (= max(0, BaseQty - ReturnedBaseQty)).</summary>
    public decimal ReturnableBaseQty => Math.Max(0m, BaseQty - ReturnedBaseQty);

    /// <summary>Tồn khả dụng thực tế hiện tại (QuantityOnHand) của lớp BranchStock tương ứng theo BaseUnit.</summary>
    public decimal? AvailableStockBaseQty { get; set; }

    /// <summary>Danh sách ĐVT hợp lệ của sản phẩm để cho phép chọn đơn vị trả hàng (Hộp / Lốc / Thùng...).</summary>
    public List<GoodsReceiptProductUnitOptionDto> AvailableUnits { get; set; } = new();
}
