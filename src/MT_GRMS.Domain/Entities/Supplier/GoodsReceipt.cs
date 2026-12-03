using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Identity;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Domain.Entities.Supplier;

/// <summary>
/// Bảng GoodsReceipts (Phiếu nhập kho trực tiếp từ Nhà cung cấp)
/// </summary>
public class GoodsReceipt : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string Code { get; set; } = string.Empty;

    public Guid SupplierId { get; set; }
    public Guid BranchId { get; set; }

    [Required, MaxLength(30)]
    public string Status { get; set; } = "DRAFT";

    public DateTime ReceivedAtUtc { get; set; } = DateTime.UtcNow;

    [MaxLength(100)]
    public string? InvoiceNo { get; set; }

    [Required, MaxLength(50)]
    public string ReceiverUserId { get; set; } = string.Empty;

    [MaxLength(50)]
    public string? ConfirmedByUserId { get; set; }

    public DateTime? ConfirmedAtUtc { get; set; }

    [MaxLength(50)]
    public string? RejectedByUserId { get; set; }

    public DateTime? RejectedAtUtc { get; set; }

    [MaxLength(500)]
    public string? RejectionReason { get; set; }

    public decimal SubTotal { get; set; } = 0.00m;
    public decimal DiscountAmount { get; set; } = 0.00m;
    public decimal VatPercent { get; set; } = 0.00m;
    public decimal VatAmount { get; set; } = 0.00m;
    public decimal GrandTotal { get; set; } = 0.00m;

    [Required, MaxLength(30)]
    public string PaymentMethod { get; set; } = "AP";

    public DateTime? PaymentDueDate { get; set; }
    public bool CreateApOnConfirm { get; set; } = true;
    public string? AttachmentUrlsJson { get; set; }

    [MaxLength(1000)]
    public string? Note { get; set; }

    public int RowVersion { get; set; } = 1;

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigations
    [ForeignKey(nameof(SupplierId))]
    public Supplier? Supplier { get; set; }

    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    [ForeignKey(nameof(ReceiverUserId))]
    public User? ReceiverUser { get; set; }

    [ForeignKey(nameof(ConfirmedByUserId))]
    public User? ConfirmedByUser { get; set; }

    [ForeignKey(nameof(RejectedByUserId))]
    public User? RejectedByUser { get; set; }

    public ICollection<GoodsReceiptDetail> Lines { get; set; } = new List<GoodsReceiptDetail>();
}
