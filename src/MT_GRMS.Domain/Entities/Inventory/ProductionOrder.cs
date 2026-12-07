using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Domain.Entities.Inventory;

/// <summary>
/// Phiếu sản xuất / chế biến tại chi nhánh (trừ nguyên liệu FEFO, cộng tồn thành phẩm).
/// </summary>
public class ProductionOrder : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string Code { get; set; } = string.Empty;

    public Guid ProductId { get; set; }
    public Guid BranchId { get; set; }
    public decimal Quantity { get; set; }
    public decimal ProductStockBefore { get; set; }
    public decimal ProductStockAfter { get; set; }
    public decimal TotalCost { get; set; }

    [MaxLength(1000)]
    public string? Note { get; set; }

    [Required, MaxLength(30)]
    public string Status { get; set; } = "Completed";

    [Required, MaxLength(150)]
    public string CreatedByName { get; set; } = "Chủ cửa hàng";

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    [ForeignKey(nameof(ProductId))]
    public Product? Product { get; set; }

    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    public ICollection<ProductionOrderDetail> Components { get; set; } = new List<ProductionOrderDetail>();
}
