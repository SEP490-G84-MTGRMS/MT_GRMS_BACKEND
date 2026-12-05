using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.Catalog;

/// <summary>
/// Override giá bán theo từng ĐVT tại một BranchProduct.
/// Không có dòng = dùng giá Master ProductUnits.Price.
/// </summary>
public class BranchProductUnitPrice : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid BranchProductId { get; set; }
    public Guid ProductUnitId { get; set; }
    public decimal SellingPriceOverride { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    [ForeignKey(nameof(BranchProductId))]
    public BranchProduct? BranchProduct { get; set; }

    [ForeignKey(nameof(ProductUnitId))]
    public ProductUnit? ProductUnit { get; set; }
}
