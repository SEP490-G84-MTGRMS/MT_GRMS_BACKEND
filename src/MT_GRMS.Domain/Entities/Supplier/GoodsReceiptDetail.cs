using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;

namespace MT_GRMS.Domain.Entities.Supplier;

/// <summary>
/// Bảng GoodsReceiptDetails (Chi tiết dòng hàng nhập kho trực tiếp)
/// </summary>
[Table("GoodsReceiptDetails")]
public class GoodsReceiptDetail : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required]
    public Guid GoodsReceiptId { get; set; }

    [Required]
    public Guid ProductId { get; set; }

    public Guid? UnitId { get; set; }

    [Required, MaxLength(50)]
    public string UnitName { get; set; } = string.Empty;

    [Column(TypeName = "decimal(18,4)")]
    public decimal ConversionRate { get; set; } = 1.0000m;

    [Column(TypeName = "decimal(18,3)")]
    public decimal DeliveredQty { get; set; } = 0.000m;

    [Column(TypeName = "decimal(18,3)")]
    public decimal AcceptedQty { get; set; } = 0.000m;

    [Column(TypeName = "decimal(18,2)")]
    public decimal UnitPrice { get; set; } = 0.00m;

    [Column(TypeName = "decimal(18,2)")]
    public decimal LineAmount { get; set; } = 0.00m;

    [MaxLength(100)]
    public string? BatchCode { get; set; }

    public DateTime? ManufactureDate { get; set; }
    public DateTime? ExpiryDate { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal DiscountAllocated { get; set; } = 0.00m;

    [Column(TypeName = "decimal(18,2)")]
    public decimal VatAllocated { get; set; } = 0.00m;

    [Column(TypeName = "decimal(18,2)")]
    public decimal PurchaseUnitCost { get; set; } = 0.00m;

    [Required, MaxLength(30)]
    public string QualityStatus { get; set; } = "ACCEPTED";

    public Guid? BranchStockId { get; set; }

    [MaxLength(500)]
    public string? Note { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigations
    [ForeignKey(nameof(GoodsReceiptId))]
    public GoodsReceipt? GoodsReceipt { get; set; }

    [ForeignKey(nameof(ProductId))]
    public Product? Product { get; set; }

    [ForeignKey(nameof(BranchStockId))]
    public BranchStock? BranchStock { get; set; }
}
