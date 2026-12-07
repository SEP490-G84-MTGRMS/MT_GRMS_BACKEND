using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Domain.Entities.GoodsReceipts;

/// <summary>
/// Bảng GoodsReceiptReturns (Phiếu trả hàng nhập cho Nhà cung cấp, kế thừa từ phiếu nhập gốc).
/// </summary>
[Table("GoodsReceiptReturns")]
public class GoodsReceiptReturn : ITenantEntity
{
    /// <summary>Khóa chính định danh phiếu trả hàng nhập (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã gian hàng (Tenant) sở hữu phiếu trả; phục vụ Global Query Filter multi-tenant.</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Mã phiếu trả hàng nhập duy nhất trong Tenant (VD: GRR-20261206-0001).</summary>
    [Required, MaxLength(50)]
    public string Code { get; set; } = string.Empty;

    /// <summary>Khóa ngoại trỏ tới phiếu nhập gốc phát sinh trả hàng (GoodsReceipts.Id); null nếu lập phiếu trả trực tiếp theo tồn kho/lô.</summary>
    public Guid? GoodsReceiptId { get; set; }

    /// <summary>Khóa ngoại trỏ tới Chi nhánh xuất trả hàng (kế thừa từ phiếu nhập gốc).</summary>
    [Required]
    public Guid BranchId { get; set; }

    /// <summary>Khóa ngoại trỏ tới Nhà cung cấp nhận lại hàng trả (kế thừa từ phiếu nhập gốc).</summary>
    [Required]
    public Guid SupplierId { get; set; }

    /// <summary>Trạng thái phiếu trả hàng: COMPLETED (đã hoàn tất trừ tồn/giá vốn/công nợ) hoặc CANCELLED.</summary>
    [Required, MaxLength(30)]
    public string Status { get; set; } = "COMPLETED";

    /// <summary>Tổng giá trị hàng hóa trả lại NCC (= SUM LineAmount của các dòng chi tiết).</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal TotalReturnAmount { get; set; } = 0.00m;

    /// <summary>Số tiền NCC hoàn lại ngay tại thời điểm trả hàng (0 = giảm trừ toàn bộ vào công nợ NCC).</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal RefundAmount { get; set; } = 0.00m;

    /// <summary>Phương thức nhận tiền hoàn từ NCC: CASH (tiền mặt), BANK_TRANSFER (chuyển khoản), hoặc null nếu RefundAmount = 0.</summary>
    [MaxLength(30)]
    public string? RefundMethod { get; set; }

    /// <summary>Lý do / ghi chú trả hàng nhập.</summary>
    [MaxLength(1000)]
    public string? Note { get; set; }

    /// <summary>Số phiên bản bản ghi kiểm soát cập nhật đồng thời (Optimistic Concurrency).</summary>
    public int RowVersion { get; set; } = 1;

    /// <summary>ID người dùng lập phiếu trả hàng nhập.</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm lập / hoàn tất phiếu trả hàng nhập (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật bản ghi gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm (true = đã xóa logic).</summary>
    public bool IsDeleted { get; set; } = false;

    // Navigations
    /// <summary>Phiếu nhập hàng gốc được tham chiếu.</summary>
    [ForeignKey(nameof(GoodsReceiptId))]
    public GoodsReceipt? GoodsReceipt { get; set; }

    /// <summary>Chi nhánh thực hiện trả hàng.</summary>
    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    /// <summary>Nhà cung cấp nhận lại hàng.</summary>
    [ForeignKey(nameof(SupplierId))]
    public Supplier.Supplier? Supplier { get; set; }

    /// <summary>Danh sách các dòng hàng hóa / lô hàng được trả trong phiếu.</summary>
    public ICollection<GoodsReceiptReturnDetail> Lines { get; set; } = new List<GoodsReceiptReturnDetail>();
}
