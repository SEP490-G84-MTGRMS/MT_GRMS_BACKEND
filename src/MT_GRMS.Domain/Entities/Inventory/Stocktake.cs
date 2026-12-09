using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Inventory;

/// <summary>
/// Bảng Stocktakes (Phiếu kiểm kê hàng hóa tại chi nhánh — 2 trạng thái DRAFT / COMPLETED; riêng phiếu CUSTOMER_RETURN ở DRAFT chờ Chủ cửa hàng xác nhận).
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
    public string Scope { get; set; } = "LOT"; // ALL, LOT

    /// <summary>
    /// Phân loại mục đích / lý do kiểm kê (lưu DB dạng chuỗi qua StocktakeReasonTypeExtensions):
    /// - Periodic ("PERIODIC"): Kiểm kê định kỳ (mặc định; lệch âm -> Hao hụt kiểm kho).
    /// - Anomaly ("ANOMALY"): Kiểm kê đột xuất / đổ vỡ, thất thoát (lệch âm -> Hao hụt kiểm kho).
    /// - OwnerRequest ("OWNER_REQUEST"): Kiểm kê theo yêu cầu Chủ cửa hàng (lệch âm -> Hao hụt kiểm kho).
    /// - InternalUse ("INTERNAL_USE"): Xuất dùng nội bộ (lệch âm -> Chi phí vận hành "Xuất dùng nội bộ").
    /// - OffPosSale ("OFF_POS_SALE"): Cân bằng tồn kho hàng bán ngoài POS (lệch âm -> Giá vốn hàng bán COGS).
    /// - CustomerReturn ("CUSTOMER_RETURN"): Hàng lỗi đổi/trả phát sinh tự động từ POS (không cộng lại tồn bán).
    /// </summary>
    public StocktakeReasonType ReasonType { get; set; } = StocktakeReasonType.Periodic;

    /// <summary>Trạng thái phiếu kiểm kê (lưu DB dạng chuỗi "DRAFT" / "COMPLETED").</summary>
    public StocktakeStatus Status { get; set; } = StocktakeStatus.Draft;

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
