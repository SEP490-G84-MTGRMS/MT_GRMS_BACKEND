using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;

namespace MT_GRMS.Domain.Entities.Inventory;

/// <summary>
/// Bảng ProductionOrderDetails (Chi tiết nguyên liệu tiêu hao của phiếu sản xuất)
/// </summary>
[Table("ProductionOrderDetails")]
public class ProductionOrderDetail : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required]
    public Guid ProductionOrderId { get; set; }

    [Required]
    public Guid ComponentProductId { get; set; }

    [Required, MaxLength(50)]
    public string ProductCodeSnapshot { get; set; } = string.Empty;

    [Required, MaxLength(255)]
    public string ProductNameSnapshot { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string BaseUnitSnapshot { get; set; } = "Cái";

    [Column(TypeName = "decimal(18,3)")]
    public decimal PerUnitQty { get; set; }

    [Column(TypeName = "decimal(18,3)")]
    public decimal RequiredQty { get; set; }

    [Column(TypeName = "decimal(18,3)")]
    public decimal StockBefore { get; set; }

    [Column(TypeName = "decimal(18,3)")]
    public decimal StockAfter { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal UnitCostSnapshot { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    [ForeignKey(nameof(ProductionOrderId))]
    public ProductionOrder? ProductionOrder { get; set; }

    [ForeignKey(nameof(ComponentProductId))]
    public Product? ComponentProduct { get; set; }
}
