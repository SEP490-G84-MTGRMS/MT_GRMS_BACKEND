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
    public Guid Id { get; set; } = Uuid7.NewGuid();                         // Khóa chính định danh nhân viên (UUIDv7)

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;                    // Mã định danh Tenant (cửa hàng / doanh nghiệp)

    public Guid BranchId { get; set; }                                      // Chi nhánh chính làm việc & tính lương của nhân viên

    [MaxLength(50)]
    public string? UserId { get; set; }                                     // Mã tài khoản đăng nhập (Identity User) liên kết, null nếu chưa cấp tài khoản

    // ─── 1. Thông tin cá nhân & Liên hệ ───
    [Required, MaxLength(50)]
    public string EmployeeCode { get; set; } = string.Empty;                // Mã nhân viên duy nhất trong Tenant (VD: NV0001)

    [Required, MaxLength(150)]
    public string FullName { get; set; } = string.Empty;                    // Họ và tên đầy đủ của nhân viên

    [Required, MaxLength(30)]
    public string CitizenId { get; set; } = string.Empty;                   // Số CMND / CCCD (duy nhất trong Tenant)

    public DateTime? DateOfBirth { get; set; }                              // Ngày sinh của nhân viên

    [MaxLength(20)]
    public string? Gender { get; set; }                                     // Giới tính (VD: "male", "female", "other")

    [Required, MaxLength(30)]
    public string Phone { get; set; } = string.Empty;                       // Số điện thoại liên hệ đã chuẩn hóa (duy nhất trong Tenant)

    [MaxLength(150)]
    public string? Email { get; set; }                                      // Địa chỉ email cá nhân / công việc

    [MaxLength(500)]
    public string? Address { get; set; }                                    // Địa chỉ cư trú hiện tại

    public DateTime? StartDate { get; set; }                                // Ngày bắt đầu vào làm việc chính thức

    [MaxLength(1000)]
    public string? Note { get; set; }                                       // Ghi chú thêm về hồ sơ nhân viên

    [MaxLength(500)]
    public string? AvatarUrl { get; set; }                                  // Đường dẫn ảnh đại diện nhân viên (Cloudinary)

    // ─── 2. Cấu hình Lương, Hợp đồng & Làm thêm giờ (OT) ───
    public SalaryType SalaryType { get; set; } = SalaryType.Monthly;        // Hình thức tính lương: Monthly (theo tháng), Hourly (theo giờ), Shift (theo ca)
    public decimal BaseRate { get; set; } = 0.00m;                          // Mức lương cơ bản theo tháng hoặc đơn giá theo giờ / theo ca (VNĐ)
    public bool HasLaborContract { get; set; } = false;                     // Có hợp đồng lao động chính thức hay không (căn cứ trừ BHXH/BHYT/BHTN 10.5%)
    public decimal? InsuranceBaseSalary { get; set; }                       // Mức lương căn cứ đóng bảo hiểm; nếu null thì lấy theo BaseRate

    [MaxLength(20)]
    public string? OtWeekday { get; set; } = "150%";                        // Hệ số lương làm thêm giờ ngày thường (VD: "150%", "1.5x")

    [MaxLength(20)]
    public string? OtSunday { get; set; } = "200%";                         // Hệ số lương làm thêm giờ ngày Chủ nhật (VD: "200%", "2.0x")

    // ─── 3. Thông tin Tài khoản Ngân hàng nhận lương (hỗ trợ VietQR) ───
    [MaxLength(50)]
    public string? BankAccountNumber { get; set; }                          // Số tài khoản ngân hàng nhận lương

    [MaxLength(100)]
    public string? BankName { get; set; }                                   // Tên ngân hàng nhận lương (VD: Vietcombank, MB Bank...)

    [MaxLength(150)]
    public string? BankAccountHolder { get; set; }                          // Tên chủ tài khoản ngân hàng (viết in hoa không dấu)

    // ─── 4. Công nợ tạm ứng & Trạng thái làm việc ───
    public decimal DebtAmount { get; set; } = 0.00m;                        // Tổng số tiền nhân viên đang tạm ứng / còn nợ cần khấu trừ vào kỳ lương
    public EmployeeStatus Status { get; set; } = EmployeeStatus.Active;     // Trạng thái làm việc: Active (đang làm), Inactive (ngừng làm việc)

    // ─── 5. Thông tin kiểm toán (Audit) & Xóa mềm ───
    public Guid? CreatedBy { get; set; }                                    // ID người dùng tạo hồ sơ nhân viên
    public DateTime CreatedAt { get; set; } = VietnamTime.Now;              // Thời điểm tạo hồ sơ (UTC+7)
    public DateTime? UpdatedAt { get; set; }                                // Thời điểm cập nhật hồ sơ gần nhất
    public bool IsDeleted { get; set; } = false;                            // Cờ xóa mềm (true: đã xóa khỏi danh sách đang dùng)

    public string? AllowancesJson { get; set; }                             // Chuỗi JSON danh sách phụ cấp cố định hàng tháng: [{ id, name, amount }]

    // ─── Navigations ───
    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }                                     // Chi nhánh trực thuộc của nhân viên

    [ForeignKey(nameof(UserId))]
    public User? User { get; set; }                                         // Tài khoản Identity liên kết (nếu có)

    public ICollection<Payslip> Payslips { get; set; } = new List<Payslip>();                       // Danh sách phiếu lương theo các kỳ của nhân viên
    public ICollection<EmployeeSchedule> Schedules { get; set; } = new List<EmployeeSchedule>();    // Danh sách lịch phân ca & chấm công của nhân viên
}
