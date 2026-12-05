using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Domain.Entities.Inventory;

/// <summary>
/// Bảng BranchStocks (Tồn kho chi nhánh theo Lô - FEFO)
/// </summary>
public class BranchStock : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid BranchId { get; set; }
    public Guid ProductId { get; set; }
    public Guid? SupplierId { get; set; }

    [MaxLength(100)]
    public string? BatchCode { get; set; }

    public DateTime? ManufactureDate { get; set; }
    public DateTime? ExpiryDate { get; set; }
    public decimal QuantityOnHand { get; set; } = 0.000m;
    public decimal QuantityReserved { get; set; } = 0.000m;
    public decimal QuantityQuarantined { get; set; } = 0.000m;
    public decimal LandedCostPerUnit { get; set; } = 0.00m;
    public decimal? RetailPrice { get; set; }
    public decimal FefoDiscountPercent { get; set; } = 0.00m;
    public bool IsFefoDiscountActive { get; set; } = false;
    public DateTime? FefoDiscountStartAtUtc { get; set; }
    public DateTime? FefoDiscountEndAtUtc { get; set; }

    [Required, MaxLength(30)]
    public string Status { get; set; } = "Active";

    [MaxLength(100)]
    public string? ShelfLocation { get; set; }

    [MaxLength(100)]
    public string? ZoneArea { get; set; }

    public int RowVersion { get; set; } = 1;

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigations
    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    [ForeignKey(nameof(ProductId))]
    public Product? Product { get; set; }

    [ForeignKey(nameof(SupplierId))]
    public Supplier.Supplier? Supplier { get; set; }
}
