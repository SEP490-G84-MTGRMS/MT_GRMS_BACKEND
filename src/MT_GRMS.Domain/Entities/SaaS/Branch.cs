using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;

namespace MT_GRMS.Domain.Entities.SaaS;

/// <summary>
/// Bảng Branches (Chi nhánh / Cửa hàng siêu thị)
/// </summary>
public class Branch : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string BranchCode { get; set; } = string.Empty;

    [Required, MaxLength(200)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(500)]
    public string? Address { get; set; }

    [MaxLength(30)]
    public string? Phone { get; set; }

    [MaxLength(150)]
    public string? Email { get; set; }

    [MaxLength(150)]
    public string? ManagerName { get; set; }

    public bool IsHeadquarter { get; set; } = false;
    public bool IsActive { get; set; } = true;
    /// <summary>ID tài khoản ngân hàng (FinanceAccounts) đang được gắn làm mặc định nhận VietQR tại chi nhánh.</summary>
    public Guid? CurrentBankFinanceAccountId { get; set; }
    public TimeSpan BusinessDayStartTime { get; set; } = new(6, 0, 0);

    // Chính sách chấm công theo chi nhánh (gộp từ BranchAttendancePolicy)
    public decimal StandardDayHours { get; set; } = 8.00m;
    public bool IsConvertHoursToDays { get; set; } = true;
    public string? ConversionRulesJson { get; set; }
    public bool EnableLateThreshold { get; set; } = true;
    public int LateThresholdMinutes { get; set; } = 0;
    public bool EnableEarlyLeaveThreshold { get; set; } = true;
    public int EarlyLeaveThresholdMinutes { get; set; } = 0;
    public bool IsAttendancePolicyCustomized { get; set; } = false;

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Backward compatibility aliases
    [NotMapped]
    public string Code { get => BranchCode; set => BranchCode = value; }
    [NotMapped]
    public string Status { get => IsActive ? "Active" : "Inactive"; set => IsActive = value == "Active"; }
    [NotMapped]
    public int PendingOrdersCount { get; set; } = 0;
    [NotMapped]
    public DateTime? LastOrderDate { get; set; }

    // Navigation
    [ForeignKey(nameof(TenantId))]
    public Tenant? Tenant { get; set; }

    public ICollection<Product> Products { get; set; } = new List<Product>();
}
