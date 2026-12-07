using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;

namespace MT_GRMS.Domain.Entities.Inventory;

/// <summary>
/// Bảng StocktakeDetails (Chi tiết từng dòng sản phẩm / lô hàng được kiểm kê — chỉ lưu tồn hệ thống, tồn thực tế và chênh lệch).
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

    /// <summary>Khóa ngoại trỏ tới dòng tồn kho theo lô BranchStocks được kiểm kê.</summary>
    public Guid? BranchStockId { get; set; }

    /// <summary>Snapshot mã lô hàng tại thời điểm lập phiếu kiểm kê.</summary>
    [MaxLength(100)]
    public string? BatchCode { get; set; }

    /// <summary>Snapshot hạn sử dụng của lô hàng (null nếu sản phẩm không quản lý theo lô).</summary>
    public DateTime? ExpiryDate { get; set; }

    /// <summary>Snapshot giá vốn đơn vị tại thời điểm kiểm kê (Product.CostPrice).</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal UnitCost { get; set; } = 0m;

    /// <summary>Tồn hệ thống snapshot tại thời điểm lập/đếm phiếu kiểm kê.</summary>
    [Column(TypeName = "decimal(18,3)")]
    public decimal SystemQty { get; set; } = 0m;

    /// <summary>Số lượng thực tế kiểm đếm.</summary>
    [Column(TypeName = "decimal(18,3)")]
    public decimal ActualQty { get; set; } = 0m;

    /// <summary>Chênh lệch = ActualQty - SystemQty (&lt;0: Thiếu, &gt;0: Thừa, 0: Khớp).</summary>
    [Column(TypeName = "decimal(18,3)")]
    public decimal VarianceQty { get; set; } = 0m;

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
