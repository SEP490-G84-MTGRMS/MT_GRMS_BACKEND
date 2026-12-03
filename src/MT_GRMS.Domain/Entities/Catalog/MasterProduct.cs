using System.ComponentModel.DataAnnotations;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.Catalog;

/// <summary>
/// Thực thể Sản phẩm mẫu toàn cầu (Global FMCG Master Product)
/// Dữ liệu toàn cục của nền tảng (Platform-scoped), không gắn TenantId.
/// </summary>
public class MasterProduct : IAuditableEntity, ISoftDeletable
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string Barcode { get; set; } = string.Empty;

    [Required, MaxLength(255)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(150)]
    public string Brand { get; set; } = string.Empty;

    [MaxLength(150)]
    public string CategoryName { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string BaseUnit { get; set; } = "Cái";

    public decimal? SuggestedRetailPrice { get; set; }
    public decimal VatRate { get; set; } = 8.00m;

    [Required, MaxLength(50)]
    public string TaxCategory { get; set; } = "STANDARD_1PCT";

    [MaxLength(500)]
    public string? ImageUrl { get; set; }

    [MaxLength(1000)]
    public string? Description { get; set; }

    public int UsageCount { get; set; } = 0;
    public bool IsActive { get; set; } = true;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigation
    public ICollection<MasterProductUnit> Units { get; set; } = new List<MasterProductUnit>();
}
