using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Domain.Entities.Inventory;

/// <summary>
/// Phiếu chế biến / chia khay từ tồn nguyên quả (BranchStock).
/// </summary>
public class RepackOrder : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string Code { get; set; } = string.Empty;

    public Guid BranchId { get; set; }
    public Guid ProductId { get; set; }
    public Guid BranchStockId { get; set; }

    /// <summary>PORTIONING | PROCESSING</summary>
    [Required, MaxLength(30)]
    public string RepackType { get; set; } = "PORTIONING";

    public decimal InputWeight { get; set; } = 0.000m;
    public decimal WasteWeight { get; set; } = 0.000m;

    [MaxLength(100)]
    public string? WasteReason { get; set; }

    [MaxLength(500)]
    public string? WasteNote { get; set; }

    public decimal UnitCostSnapshot { get; set; } = 0.00m;
    public decimal WasteCostAmount { get; set; } = 0.00m;
    public decimal DefaultUnitPricePerKg { get; set; } = 0.00m;

    /// <summary>DRAFT | COMPLETED | CANCELLED</summary>
    [Required, MaxLength(30)]
    public string Status { get; set; } = "COMPLETED";

    public DateTime? CompletedAt { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    [ForeignKey(nameof(ProductId))]
    public Product? Product { get; set; }

    [ForeignKey(nameof(BranchStockId))]
    public BranchStock? BranchStock { get; set; }

    public ICollection<Package> Packages { get; set; } = new List<Package>();
}
