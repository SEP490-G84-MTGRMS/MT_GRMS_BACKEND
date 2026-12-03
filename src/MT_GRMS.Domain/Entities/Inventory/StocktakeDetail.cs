using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;

namespace MT_GRMS.Domain.Entities.Inventory;

/// <summary>
/// Bảng StocktakeDetails (Chi tiết dòng sản phẩm / lô hàng được kiểm kê)
/// </summary>
[Table("StocktakeDetails")]
public class StocktakeDetail : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required]
    public Guid StocktakeId { get; set; }

    [Required]
    public Guid ProductId { get; set; }

    public Guid? BranchStockId { get; set; }

    [MaxLength(100)]
    public string? BatchCode { get; set; }

    public DateTime? ManufactureDate { get; set; }
    public DateTime? ExpiryDate { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal UnitCost { get; set; } = 0m;

    /// <summary>Tồn hệ thống snapshot tại thời điểm lập phiếu kiểm kê.</summary>
    [Column(TypeName = "decimal(18,3)")]
    public decimal SystemQty { get; set; } = 0m;

    /// <summary>5 nhóm phân loại số lượng thực tế kiểm đếm.</summary>
    [Column(TypeName = "decimal(18,3)")]
    public decimal GoodQty { get; set; } = 0m;

    [Column(TypeName = "decimal(18,3)")]
    public decimal DefectiveQty { get; set; } = 0m;

    [Column(TypeName = "decimal(18,3)")]
    public decimal DamagedQty { get; set; } = 0m;

    [Column(TypeName = "decimal(18,3)")]
    public decimal NearExpiryQty { get; set; } = 0m;

    [Column(TypeName = "decimal(18,3)")]
    public decimal ExpiredQty { get; set; } = 0m;

    /// <summary>Tổng thực tế = GoodQty + DefectiveQty + DamagedQty + NearExpiryQty + ExpiredQty.</summary>
    [Column(TypeName = "decimal(18,3)")]
    public decimal ActualQty { get; set; } = 0m;

    /// <summary>Chênh lệch = ActualQty - SystemQty (&lt;0: MISSING_LOST, &gt;0: SURPLUS_FOUND, 0: Khớp).</summary>
    [Column(TypeName = "decimal(18,3)")]
    public decimal VarianceQty { get; set; } = 0m;

    [MaxLength(50)]
    public string? DefectiveReasonCode { get; set; }

    [MaxLength(50)]
    public string? NearExpiryAction { get; set; }

    [MaxLength(50)]
    public string? DamagedAction { get; set; }

    [MaxLength(50)]
    public string? ExpiredAction { get; set; }

    [Column(TypeName = "decimal(18,3)")]
    public decimal ReturnedQty { get; set; } = 0m;

    public Guid? OriginalGrnId { get; set; }
    public Guid? OriginalGrnLineId { get; set; }

    [MaxLength(50)]
    public string? OriginalGrnCode { get; set; }

    public Guid? SupplierId { get; set; }

    [MaxLength(500)]
    public string? EvidenceUrl { get; set; }

    [MaxLength(1000)]
    public string? Note { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigation properties
    [ForeignKey(nameof(StocktakeId))]
    public virtual Stocktake? Stocktake { get; set; }

    [ForeignKey(nameof(ProductId))]
    public virtual Product? Product { get; set; }

    [ForeignKey(nameof(BranchStockId))]
    public virtual BranchStock? BranchStock { get; set; }
}
