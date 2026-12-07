using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.GoodsReceipts;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Supplier;

/// <summary>
/// Lịch sử nhập hàng và biến động công nợ phải trả Nhà cung cấp.
/// </summary>
[Table("SupplierDebtHistories")]
public class SupplierDebtHistory : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required]
    public Guid SupplierId { get; set; }

    public Guid? BranchId { get; set; } // Chi nhánh của giao dịch; null chỉ dành cho lịch sử cũ chưa đối soát.

    /// <summary>Liên kết tới phiếu nhập kho (nếu giao dịch phát sinh từ nhập hàng).</summary>
    public Guid? GoodsReceiptId { get; set; }

    [Required]
    public DateTime TransactionDate { get; set; } = DateTime.UtcNow;

    [Required]
    public APDocType DocType { get; set; }

    [Required, MaxLength(100)]
    public string DocNo { get; set; } = string.Empty;

    [Required, MaxLength(500)]
    public string Description { get; set; } = string.Empty;

    [Required]
    [Column(TypeName = "decimal(18,2)")]
    [Range(typeof(decimal), "0.01", "9999999999999999.99")]
    public decimal Amount { get; set; }

    /// <summary>1: tăng nợ (nhập hàng), -1: giảm nợ (thanh toán).</summary>
    [Required]
    [Range(-1, 1)]
    public int Direction { get; set; } = 1;

    [Required]
    [Column(TypeName = "decimal(18,2)")]
    public decimal BalanceAfter { get; set; }

    [Required, MaxLength(150)]
    public string CreatedByName { get; set; } = string.Empty;

    [MaxLength(150)]
    public string? IdempotencyKey { get; set; }

    /// <summary>CASH | BANK_TRANSFER | OTHER — dùng cho PaymentVoucher.</summary>
    [MaxLength(30)]
    public string? PaymentMethod { get; set; }

    /// <summary>Mã giao dịch chuyển khoản / số phiếu giấy.</summary>
    [MaxLength(100)]
    public string? ReferenceNo { get; set; }

    public Guid? CreatedBy { get; set; }

    [Required]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? UpdatedAt { get; set; }

    public bool IsDeleted { get; set; } = false;

    [ForeignKey(nameof(SupplierId))]
    public Supplier? Supplier { get; set; }

    [ForeignKey(nameof(GoodsReceiptId))]
    public GoodsReceipt? GoodsReceipt { get; set; }
}
