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

    public string SepayApiKeyEncrypted { get; set; } = string.Empty;
    public string SepayWebhookSecret { get; set; } = string.Empty;
    public bool IsSepayEnabled { get; set; }
    public decimal CashOutApprovalThreshold { get; set; } = 200000m;
    public decimal CashOutShiftTotalLimit { get; set; }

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
