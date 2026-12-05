using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.Catalog;

/// <summary>
/// Định mức nguyên liệu (BOM) cho sản phẩm tự sản xuất (ProductType = MANUFACTURED).
/// </summary>
public class ProductComponent : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid ParentProductId { get; set; }
    public Guid ComponentProductId { get; set; }
    public decimal Quantity { get; set; } = 1m;
    public int SortOrder { get; set; } = 0;

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    [ForeignKey(nameof(ParentProductId))]
    public Product? ParentProduct { get; set; }

    [ForeignKey(nameof(ComponentProductId))]
    public Product? ComponentProduct { get; set; }
}
