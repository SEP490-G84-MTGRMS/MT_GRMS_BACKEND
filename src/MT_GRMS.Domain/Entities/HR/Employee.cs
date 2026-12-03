using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Identity;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.HR;

/// <summary>
/// Bảng Employees (Hồ sơ nhân viên gắn với Chi nhánh &amp; Tenant)
/// </summary>
public class Employee : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid BranchId { get; set; }

    [MaxLength(50)]
    public string? UserId { get; set; }

    [Required, MaxLength(50)]
    public string EmployeeCode { get; set; } = string.Empty;

    [Required, MaxLength(150)]
    public string FullName { get; set; } = string.Empty;

    [Required, MaxLength(30)]
    public string CitizenId { get; set; } = string.Empty;

    public DateTime? DateOfBirth { get; set; }

    [MaxLength(20)]
    public string? Gender { get; set; }

    [Required, MaxLength(30)]
    public string Phone { get; set; } = string.Empty;

    [MaxLength(150)]
    public string? Email { get; set; }

    [MaxLength(500)]
    public string? Address { get; set; }

    public DateTime? StartDate { get; set; }

    [MaxLength(1000)]
    public string? Note { get; set; }

    [MaxLength(500)]
    public string? AvatarUrl { get; set; }

    public string? FaceDescriptor { get; set; } // Chuỗi JSON lưu vector 128 số thực hoặc danh sách vector [[...], [...]] để train data nhiều ảnh
    public string? FaceImageUrls { get; set; }  // Chuỗi JSON danh sách URL các ảnh mẫu đã dùng để trích xuất đặc trưng (train)
    public DateTime? FaceRegisteredAt { get; set; }
    public SalaryType SalaryType { get; set; } = SalaryType.Monthly;
    public decimal BaseRate { get; set; } = 0.00m;
    public bool HasLaborContract { get; set; } = false;
    public decimal? InsuranceBaseSalary { get; set; }

    [MaxLength(20)]
    public string? OtWeekday { get; set; } = "150%";

    [MaxLength(20)]
    public string? OtSunday { get; set; } = "200%";

    [MaxLength(50)]
    public string? BankAccountNumber { get; set; }

    [MaxLength(100)]
    public string? BankName { get; set; }

    [MaxLength(150)]
    public string? BankAccountHolder { get; set; }

    public decimal DebtAmount { get; set; } = 0.00m;
    public EmployeeStatus Status { get; set; } = EmployeeStatus.Active;

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigations
    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    [ForeignKey(nameof(UserId))]
    public User? User { get; set; }

    public ICollection<EmployeeAllowance> Allowances { get; set; } = new List<EmployeeAllowance>();
    public ICollection<Payslip> Payslips { get; set; } = new List<Payslip>();
    public ICollection<EmployeeSchedule> Schedules { get; set; } = new List<EmployeeSchedule>();
}
