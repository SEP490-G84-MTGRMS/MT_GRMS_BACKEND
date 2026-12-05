using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Domain.Entities.Inventory;

/// <summary>
/// Bảng Stocktakes (Phiếu kiểm kê hàng hóa tại chi nhánh)
/// </summary>
public class Stocktake : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string Code { get; set; } = string.Empty;

    public Guid BranchId { get; set; }

    [Required, MaxLength(30)]
    public string Scope { get; set; } = "LOT"; // ALL, CATEGORY, PRODUCT, LOT

    [Required, MaxLength(30)]
    public string ReasonType { get; set; } = "PERIODIC"; // PERIODIC, ANOMALY, OWNER_REQUEST

    [Required, MaxLength(30)]
    public string Status { get; set; } = "DRAFT"; // DRAFT, PENDING_APPROVAL, APPROVED, REJECTED, NEEDS_RECOUNT, CANCELLED

    [MaxLength(150)]
    public string? CreatedByName { get; set; }

    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }

    public Guid? ReviewedByUserId { get; set; }

    [MaxLength(150)]
    public string? ReviewedByName { get; set; }

    public DateTime? ReviewedAt { get; set; }

    [MaxLength(1000)]
    public string? ReviewNote { get; set; }

    [MaxLength(1000)]
    public string? Note { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigation properties
    [ForeignKey(nameof(BranchId))]
    public virtual Branch? Branch { get; set; }

    public virtual ICollection<StocktakeDetail> Lines { get; set; } = new List<StocktakeDetail>();
}
