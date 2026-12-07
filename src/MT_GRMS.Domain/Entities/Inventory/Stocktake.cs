using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Domain.Entities.Inventory;

/// <summary>
/// Bảng Stocktakes (Phiếu kiểm kê hàng hóa tại chi nhánh — tối giản 2 trạng thái DRAFT / COMPLETED, không qua bước duyệt).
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

    [Required, MaxLength(50)]
    public string Scope { get; set; } = "LOT"; // ALL, CATEGORY, PRODUCT, LOT

    [Required, MaxLength(50)]
    public string ReasonType { get; set; } = "PERIODIC"; // PERIODIC, ANOMALY, OWNER_REQUEST, CUSTOMER_RETURN

    [Required, MaxLength(50)]
    public string Status { get; set; } = "DRAFT"; // DRAFT, COMPLETED

    [MaxLength(150)]
    public string? CreatedByName { get; set; }

    public DateTime StartedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm hoàn thành và cân bằng tồn kho (null khi phiếu còn ở trạng thái DRAFT).</summary>
    public DateTime? CompletedAt { get; set; }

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
