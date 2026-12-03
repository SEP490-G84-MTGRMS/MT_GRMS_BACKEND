using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Domain.Entities.Catalog;

/// <summary>
/// Catalog kinh doanh tại chi nhánh: gán Product ↔ Branch + override giá bán / trạng thái.
/// Tồn kho theo lô nằm ở <see cref="Inventory.BranchStock"/>.
/// </summary>
public class BranchProduct : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid BranchId { get; set; }
    public Guid ProductId { get; set; }

    /// <summary>NULL = dùng giá Master Product.SellingPrice.</summary>
    public decimal? SellingPriceOverride { get; set; }

    /// <summary>Giá bán đ/kg khi đóng khay riêng của chi nhánh (NULL = dùng Master Product.ProcessedSellingPricePerKg).</summary>
    public decimal? ProcessedSellingPricePerKg { get; set; }

    [Required, MaxLength(30)]
    public string Status { get; set; } = "Active";

    [MaxLength(100)]
    public string? ShelfLocation { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    [ForeignKey(nameof(ProductId))]
    public Product? Product { get; set; }

    public ICollection<BranchProductUnitPrice> UnitPriceOverrides { get; set; } = new List<BranchProductUnitPrice>();
}
