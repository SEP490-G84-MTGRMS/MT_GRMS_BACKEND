using System.ComponentModel.DataAnnotations;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.SaaS;

/// <summary>
/// Bảng PlatformSettings (Cấu hình Nền tảng Toàn cục SaaS - Singleton Record ID = 1)
/// </summary>
public class PlatformSetting : IAuditableEntity, ISoftDeletable
{
    [Key]
    public int Id { get; set; }

    // 1. Chính sách thuê bao dùng thử & Ân hạn
    public int TrialDays { get; set; } = 3;
    public int GracePeriodDays { get; set; } = 7;
    public decimal BranchAddonPriceMonthly { get; set; } = 80000m;
    public decimal StorageAddonPricePerGbMonthly { get; set; } = 15000m;

    // 2. Tài khoản thụ hưởng Master VietQR
    [Required, MaxLength(50)]
    public string MasterBankCode { get; set; } = "MBBank";

    [Required, MaxLength(200)]
    public string MasterBankName { get; set; } = "MB Bank (Ngân hàng Quân Đội)";

    [Required, MaxLength(50)]
    public string MasterAccountNumber { get; set; } = "190065228888";

    [Required, MaxLength(200)]
    public string MasterAccountName { get; set; } = "CONG TY TNHH PHAN MEM MT-GRMS";

    // 3. Cấu hình liên hệ & CSKH
    [Required, MaxLength(50)]
    public string SupportHotline { get; set; } = "1900 6522";

    [Required, MaxLength(100)]
    public string SupportEmail { get; set; } = "support@thviet.vn";

    [Required, MaxLength(100)]
    public string SupportZalo { get; set; } = "0912345678";

    // 4. Bật/Tắt chế độ bảo trì toàn hệ thống
    public bool IsMaintenanceMode { get; set; } = false;

    [MaxLength(500)]
    public string? MaintenanceMessage { get; set; } = "Hệ thống đang bảo trì nâng cấp. Vui lòng quay lại sau ít phút.";

    public DateTime? MaintenanceExpectedEndTime { get; set; }

    // Audit
    [MaxLength(100)]
    public string? UpdatedBy { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;
}
