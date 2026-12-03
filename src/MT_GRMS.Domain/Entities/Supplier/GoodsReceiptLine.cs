using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;

namespace MT_GRMS.Domain.Entities.Supplier;

/// <summary>
/// Bảng GoodsReceiptLines (Chi tiết dòng hàng nhập kho trực tiếp)
/// </summary>
public class GoodsReceiptLine : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid GoodsReceiptId { get; set; }
    public Guid ProductId { get; set; }
    public Guid? UnitId { get; set; }

    [Required, MaxLength(50)]
    public string UnitName { get; set; } = string.Empty;

    public decimal ConversionRate { get; set; } = 1.0000m;
    public decimal DeliveredQty { get; set; } = 0.000m;
    public decimal AcceptedQty { get; set; } = 0.000m;
    public decimal UnitPrice { get; set; } = 0.00m;
    public decimal LineAmount { get; set; } = 0.00m;

    [MaxLength(100)]
    public string? BatchCode { get; set; }

    public DateTime? ManufactureDate { get; set; }
    public DateTime? ExpiryDate { get; set; }
    public decimal DiscountAllocated { get; set; } = 0.00m;
    public decimal VatAllocated { get; set; } = 0.00m;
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
