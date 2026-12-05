using System.ComponentModel.DataAnnotations;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.Sales;

/// <summary>
/// Bảng LoyaltySettings (Cấu hình hệ thống tích điểm và tiêu điểm theo Tenant)
/// </summary>
public class LoyaltySetting : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public bool IsEnabled { get; set; } = true;
    public decimal EarningRateAmount { get; set; } = 10000.00m; // 10.000 VNĐ = EarningPoints
    public int EarningPoints { get; set; } = 1;
    public int RedemptionRatePoints { get; set; } = 1; // 1 điểm = RedemptionRateAmount VNĐ
    public decimal RedemptionRateAmount { get; set; } = 1000.00m;
    public int MinRedemptionPoints { get; set; } = 20; // Tối thiểu 20 điểm mới được tiêu
    public int PointsExpiryMonths { get; set; } = 12; // Thời hạn sử dụng điểm (tháng), 0 = vĩnh viễn
    public int MaxRedemptionPercent { get; set; } = 50; // Giới hạn tối đa % giá trị hóa đơn được đổi điểm (mặc định 50%)
    public bool AllowPointsWithPromotions { get; set; } = true;

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;
}
