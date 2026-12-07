using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;

namespace MT_GRMS.Domain.Entities.Sales;

/// <summary>
/// Bảng PromotionConditions (Hiện thực hóa quan hệ eligible_for M:N giữa Promotion và Product)
/// </summary>
public class PromotionCondition : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid PromotionId { get; set; }
    public Guid ProductId { get; set; }

    [Required, MaxLength(30)]
    public string ProductRole { get; set; } = "BUY"; // BUY, GIFT, DISCOUNT

    public decimal MinQty { get; set; } = 1.00m;
    public decimal? DiscountValue { get; set; }

    [MaxLength(500)]
    public string? Note { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigations
    [ForeignKey(nameof(PromotionId))]
    public Promotion? Promotion { get; set; }

    [ForeignKey(nameof(ProductId))]
    public Product? Product { get; set; }
}
