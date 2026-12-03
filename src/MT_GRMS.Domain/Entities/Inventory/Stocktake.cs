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

    public virtual ICollection<StocktakeLine> Lines { get; set; } = new List<StocktakeLine>();
}

/// <summary>
/// Bảng StocktakeLines (Chi tiết dòng sản phẩm / lô hàng được kiểm kê)
/// </summary>
public class StocktakeLine : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid StocktakeId { get; set; }
    public Guid ProductId { get; set; }
    public Guid? BranchStockId { get; set; }

    [MaxLength(100)]
    public string? BatchCode { get; set; }

    public DateTime? ManufactureDate { get; set; }
    public DateTime? ExpiryDate { get; set; }
    public decimal UnitCost { get; set; } = 0m;

    /// <summary>
    /// Tồn hệ thống snapshot tại thời điểm lập phiếu kiểm kê
    /// </summary>
    public decimal SystemQty { get; set; } = 0m;

    /// <summary>
    /// 5 nhóm phân loại số lượng thực tế kiểm đếm
    /// </summary>
    public decimal GoodQty { get; set; } = 0m;
    public decimal DefectiveQty { get; set; } = 0m;
    public decimal DamagedQty { get; set; } = 0m;
    public decimal NearExpiryQty { get; set; } = 0m;
    public decimal ExpiredQty { get; set; } = 0m;

    /// <summary>
    /// Tổng thực tế = GoodQty + DefectiveQty + DamagedQty + NearExpiryQty + ExpiredQty
    /// </summary>
    public decimal ActualQty { get; set; } = 0m;

    /// <summary>
    /// Chênh lệch = ActualQty - SystemQty (&lt;0: MISSING_LOST, &gt;0: SURPLUS_FOUND, 0: Khớp)
    /// </summary>
    public decimal VarianceQty { get; set; } = 0m;

    /// <summary>
    /// Mã lý do cho phần hàng lỗi NCC: DEFECTIVE_SUPPLIER, RECALLED, WRONG_SPEC_DISCOVERED, NEAR_EXPIRY_RETURN
    /// </summary>
    [MaxLength(50)]
    public string? DefectiveReasonCode { get; set; }

    /// <summary>
    /// Hướng xử lý cho phần hàng cận hạn: NEAR_EXPIRY_MARKDOWN, NEAR_EXPIRY_RETURN
    /// </summary>
    [MaxLength(50)]
    public string? NearExpiryAction { get; set; }

    /// <summary>
    /// Hướng xử lý hàng hư hỏng: WRITE_OFF (xuất hủy trừ tồn) | RETURN_SUPPLIER (giữ tồn để tạo phiếu trả/đổi NCC)
    /// </summary>
    [MaxLength(50)]
    public string? DamagedAction { get; set; }

    /// <summary>
    /// Hướng xử lý hàng hết hạn: WRITE_OFF | RETURN_SUPPLIER
    /// </summary>
    [MaxLength(50)]
    public string? ExpiredAction { get; set; }

    /// <summary>
    /// Số lượng hàng lỗi/cận hạn đủ điều kiện trả NCC đã được chuyển sang tạo Phiếu trả hàng
    /// </summary>
    public decimal ReturnedQty { get; set; } = 0m;

    /// <summary>
    /// Thông tin truy vết GRN gốc &amp; NCC (nếu xác định được từ lô)
    /// </summary>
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
