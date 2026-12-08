using System.ComponentModel.DataAnnotations;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Identity;

namespace MT_GRMS.Domain.Entities.SaaS;

/// <summary>
/// Bảng Tenants (Chủ chuỗi / Doanh nghiệp thuê SaaS toàn hệ thống)
/// </summary>
public class Tenant : IAuditableEntity, ISoftDeletable
{
    [Key, MaxLength(50)]
    public string Id { get; set; } = Uuid7.NewString();

    [Required, MaxLength(200)]
    public string Name { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string Subdomain { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string Code { get; set; } = string.Empty;

    [MaxLength(50)]
    public string? TaxCode { get; set; }

    [MaxLength(200)]
    public string? TaxAuthorityName { get; set; }

    [MaxLength(150)]
    public string? TaxSignerName { get; set; }

    [MaxLength(10)]
    public string? DefaultInvoiceSymbol { get; set; }

    public DateOnly? TaxApprovedDate { get; set; }

    [MaxLength(30)]
    public string? Hotline { get; set; }

    [MaxLength(500)]
    public string? Address { get; set; }

    [MaxLength(100)]
    public string? City { get; set; }

    [Required, MaxLength(30)]
    public string Status { get; set; } = "ACTIVE";

    [Required, MaxLength(30)]
    public string SubscriptionStatus { get; set; } = "NO_PLAN";

    public decimal WalletBalance { get; set; } = 0;

    [MaxLength(50)]
    public string? CurrentPlan { get; set; }

    public int ExtraBranches { get; set; } = 0;
    public int ExtraStorageGb { get; set; } = 0;
    public DateTime? StorageAddonExpiresAt { get; set; }
    public long StorageUsedBytes { get; set; } = 0;
    public bool HasStaffManagementAddon { get; set; } = false;
    public DateTime? SubscriptionExpiresAt { get; set; }
    public DateTime? TrialStartedAt { get; set; }
    public DateTime? TrialExpiresAt { get; set; }
    public DateTime? FirstPaidAt { get; set; }
    public DateTime? GracePeriodExpiresAt { get; set; }

    [MaxLength(50)]
    public string? LockType { get; set; }

    [MaxLength(500)]
    public string? LockReason { get; set; }

    public DateTime? LockedAt { get; set; }

    [MaxLength(100)]
    public string? LockedBy { get; set; }

    /// <summary>API Token SePay của cửa hàng đã được mã hóa trước khi lưu DB.</summary>
    public string SepayApiKeyEncrypted { get; set; } = string.Empty;

    /// <summary>Khóa bí mật dùng để xác thực header Authorization từ Webhook SePay.</summary>
    public string SepayWebhookSecret { get; set; } = string.Empty;

    /// <summary>Bật/tắt chế độ xác nhận chuyển khoản tự động qua SePay của cửa hàng.</summary>
    public bool IsSepayEnabled { get; set; }

    /// <summary>Ngưỡng tiền chi két quầy cần Chủ cửa hàng duyệt (VNĐ).</summary>
    public decimal CashOutApprovalThreshold { get; set; } = 200000m;

    /// <summary>Hạn mức tổng tiền chi ra khỏi két trong một ca làm việc (VNĐ).</summary>
    public decimal CashOutShiftTotalLimit { get; set; }

    // ── Cấu hình tích điểm & tiêu điểm thành viên (gộp từ bảng LoyaltySettings) ──
    /// <summary>Bật/tắt chương trình tích điểm thành viên toàn gian hàng.</summary>
    public bool LoyaltyIsEnabled { get; set; } = true;

    /// <summary>Mức chi tiêu (VND) để tích được số điểm tương ứng (VD: 10.000đ).</summary>
    [Range(0, double.MaxValue)]
    public decimal LoyaltyEarningRateAmount { get; set; } = 10000.00m;

    /// <summary>Số điểm nhận được cho mỗi mức chi tiêu (VD: 1 điểm).</summary>
    [Range(0, int.MaxValue)]
    public int LoyaltyEarningPoints { get; set; } = 1;

    /// <summary>Số điểm tiêu chuẩn khi quy đổi thành tiền (VD: 1 điểm).</summary>
    [Range(1, int.MaxValue)]
    public int LoyaltyRedemptionRatePoints { get; set; } = 1;

    /// <summary>Giá trị quy đổi thành tiền (VND) của mức điểm tiêu (VD: 1.000đ).</summary>
    [Range(0, double.MaxValue)]
    public decimal LoyaltyRedemptionRateAmount { get; set; } = 1000.00m;

    /// <summary>Số điểm tối thiểu khách cần có để bắt đầu đổi điểm.</summary>
    [Range(0, int.MaxValue)]
    public int LoyaltyMinRedemptionPoints { get; set; } = 20;

    /// <summary>Thời hạn hiệu lực điểm thưởng (tháng, 0 = không hết hạn).</summary>
    [Range(0, int.MaxValue)]
    public int LoyaltyPointsExpiryMonths { get; set; } = 12;

    /// <summary>Tỷ lệ % tối đa giá trị đơn hàng được phép thanh toán bằng điểm (1–100%).</summary>
    [Range(1, 100)]
    public int LoyaltyMaxRedemptionPercent { get; set; } = 50;

    /// <summary>Cho phép tiêu điểm đồng thời với chương trình khuyến mãi / voucher hay không.</summary>
    public bool LoyaltyAllowPointsWithPromotions { get; set; } = true;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    public static bool RequiresStaffManagementAddon(string? planCode, bool hasAddon) =>
        string.Equals(planCode, "STANDARD", StringComparison.OrdinalIgnoreCase) && !hasAddon;

    public bool CanPurchaseStaffManagementAddon(DateTime now) =>
        RequiresStaffManagementAddon(CurrentPlan, HasStaffManagementAddon) &&
        SubscriptionStatus == "ACTIVE" && SubscriptionExpiresAt > now;

    // Navigations
    public SubscriptionPlan? SubscriptionPlan { get; set; }
    public ICollection<TenantUser> TenantUsers { get; set; } = new List<TenantUser>();
    public ICollection<Branch> Branches { get; set; } = new List<Branch>();
    public ICollection<WalletTransaction> WalletTransactions { get; set; } = new List<WalletTransaction>();
}
