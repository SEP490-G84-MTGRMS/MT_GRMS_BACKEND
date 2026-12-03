using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Domain.Entities.Catalog;

/// <summary>
/// Bảng ProductPriceHistories: Lưu vết nhật ký thay đổi giá bán sản phẩm (FE-03.2)
/// Phân biệt phạm vi Master (toàn chuỗi, BranchId = null) và Branch (giá riêng chi nhánh, BranchId != null).
/// </summary>
public class ProductPriceHistory : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid ProductId { get; set; }
    public Guid? BranchId { get; set; }
    public Guid? ProductUnitId { get; set; }

    /// <summary>
    /// MASTER: Giá bán chuẩn toàn hệ thống; BRANCH: Giá bán riêng theo chi nhánh
    /// </summary>
    [Required, MaxLength(20)]
    public string PriceScope { get; set; } = "MASTER"; // MASTER, BRANCH

    [Required, MaxLength(30)]
    public string PriceType { get; set; } = "SELLING_PRICE"; // SELLING_PRICE, COST_PRICE

    public decimal OldPrice { get; set; }
    public decimal NewPrice { get; set; }
    public decimal? CostPriceSnapshot { get; set; }

    /// <summary>
    /// Đánh dấu nếu giá bán mới thấp hơn giá vốn (FE-03.1 Below-Cost Warning)
    /// </summary>
    public bool IsBelowCost { get; set; } = false;

    [MaxLength(150)]
    public string? ManagerApprovedBy { get; set; }

    [MaxLength(500)]
    public string? ManagerApprovalReason { get; set; }

    [Required, MaxLength(100)]
    public string ChangedByUserId { get; set; } = string.Empty;

    [Required, MaxLength(150)]
    public string ChangedByUserName { get; set; } = string.Empty;

    [Required, MaxLength(500)]
    public string Reason { get; set; } = "Điều chỉnh giá bán";

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigations
    [ForeignKey(nameof(ProductId))]
    public Product? Product { get; set; }

    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    [ForeignKey(nameof(ProductUnitId))]
    public ProductUnit? ProductUnit { get; set; }
}
