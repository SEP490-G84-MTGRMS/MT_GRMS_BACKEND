using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Identity;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Domain.Entities.Supplier;

/// <summary>
/// Bảng GoodsReceipts (Phiếu nhập kho trực tiếp từ Nhà cung cấp).
/// </summary>
public class GoodsReceipt : ITenantEntity
{
    /// <summary>Khóa chính định danh phiếu nhập hàng (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã gian hàng (Tenant) sở hữu phiếu nhập; phục vụ phân tách dữ liệu multi-tenant.</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Mã phiếu nhập hàng duy nhất trong Tenant (VD: GRN-20261205-001).</summary>
    [Required, MaxLength(50)]
    public string Code { get; set; } = string.Empty;

    /// <summary>Khóa ngoại trỏ tới Nhà cung cấp giao hàng.</summary>
    public Guid SupplierId { get; set; }

    /// <summary>Khóa ngoại trỏ tới Chi nhánh nhận hàng vào kho.</summary>
    public Guid BranchId { get; set; }

    /// <summary>Trạng thái phiếu: DRAFT (lưu nháp), COMPLETED (đã hoàn thành), CANCELLED (đã hủy).</summary>
    [Required, MaxLength(30)]
    public string Status { get; set; } = "DRAFT";

    /// <summary>Số hóa đơn / chứng từ đầu vào của Nhà cung cấp (nếu có).</summary>
    [MaxLength(100)]
    public string? InvoiceNo { get; set; }

    /// <summary>ID người dùng thực hiện hoàn thành phiếu nhập kho.</summary>
    [MaxLength(50)]
    public string? CompletedByUserId { get; set; }

    /// <summary>Thời điểm hoàn thành phiếu nhập kho (UTC) — dùng làm mốc thời gian ghi nhận tồn kho, giá vốn, công nợ và báo cáo.</summary>
    public DateTime? CompletedAtUtc { get; set; }

    /// <summary>Tổng tiền hàng sau khi đã trừ giảm giá từng dòng hàng.</summary>
    public decimal SubTotal { get; set; } = 0.00m;

    /// <summary>Số tiền giảm giá áp dụng trên toàn phiếu nhập.</summary>
    public decimal DiscountAmount { get; set; } = 0.00m;

    /// <summary>Chi phí nhập hàng phải trả cho Nhà cung cấp (VD: phí giao hàng, bốc xếp do NCC thu thêm).</summary>
    public decimal SupplierExpenseAmount { get; set; } = 0.00m;

    /// <summary>Tổng tiền cuối cùng phải trả NCC (= SubTotal - DiscountAmount + SupplierExpenseAmount).</summary>
    public decimal GrandTotal { get; set; } = 0.00m;

    /// <summary>Số tiền thanh toán ngay tại thời điểm hoàn thành phiếu (snapshot thanh toán ban đầu; công nợ phát sinh = GrandTotal - PaidAmount, không cập nhật khi trả nợ sau).</summary>
    public decimal PaidAmount { get; set; } = 0.00m;

    /// <summary>Phương thức thanh toán ngay: CASH (tiền mặt), BANK_TRANSFER (chuyển khoản), OTHER (khác), hoặc null nếu không thanh toán ngay (PaidAmount = 0).</summary>
    [MaxLength(30)]
    public string? PaymentMethod { get; set; }

    /// <summary>Ghi chú chung của phiếu nhập hàng.</summary>
    [MaxLength(1000)]
    public string? Note { get; set; }

    /// <summary>ID người dùng thực hiện hủy phiếu nhập.</summary>
    [MaxLength(50)]
    public string? CancelledByUserId { get; set; }

    /// <summary>Thời điểm hủy phiếu nhập (UTC).</summary>
    public DateTime? CancelledAtUtc { get; set; }

    /// <summary>Lý do hủy phiếu nhập hàng.</summary>
    [MaxLength(500)]
    public string? CancellationReason { get; set; }

    /// <summary>Số phiên bản bản ghi để kiểm soát cập nhật đồng thời (Optimistic Concurrency).</summary>
    public int RowVersion { get; set; } = 1;

    /// <summary>ID người dùng tạo bản ghi.</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm tạo bản ghi (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật bản ghi gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm (true = đã xóa logic).</summary>
    public bool IsDeleted { get; set; } = false;

    // Navigations
    /// <summary>Thông tin Nhà cung cấp của phiếu nhập.</summary>
    [ForeignKey(nameof(SupplierId))]
    public Supplier? Supplier { get; set; }

    /// <summary>Thông tin Chi nhánh nhận hàng.</summary>
    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    /// <summary>Thông tin tài khoản người dùng đã hoàn thành phiếu.</summary>
    [ForeignKey(nameof(CompletedByUserId))]
    public User? CompletedByUser { get; set; }

    /// <summary>Thông tin tài khoản người dùng đã hủy phiếu.</summary>
    [ForeignKey(nameof(CancelledByUserId))]
    public User? CancelledByUser { get; set; }

    /// <summary>Danh sách các dòng chi tiết hàng hóa thuộc phiếu nhập.</summary>
    public ICollection<GoodsReceiptDetail> Lines { get; set; } = new List<GoodsReceiptDetail>();
}
