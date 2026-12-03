using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.HR;

/// <summary>
/// Bảng Payslips: Phiếu lương chi tiết của nhân viên theo kỳ tính lương (Hỗ trợ đa chi nhánh &amp; đa hình thức trả lương)
/// </summary>
public class Payslip : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid EmployeeId { get; set; }
    public Guid BranchId { get; set; }                                  // Chi nhánh tính lương

    [Required, MaxLength(50)]
    public string PayslipCode { get; set; } = string.Empty;             // Mã phiếu lương: PL-YYMM-XXXX

    [Required, MaxLength(20)]
    public string PeriodMonth { get; set; } = string.Empty;             // Kỳ lương: "2026-10"

    // ─── 1. Snapshot Cấu hình lương tại thời điểm chốt công ───
    public SalaryType SalaryType { get; set; } = SalaryType.Monthly;    // Monthly, Hourly, Shift
    public decimal BaseRate { get; set; } = 0.00m;                      // Lương tháng hoặc đơn giá giờ/ca
    public decimal InsuranceBaseSalary { get; set; } = 0.00m;           // Mức lương căn cứ đóng bảo hiểm tại thời điểm chốt công
    public decimal StandardDays { get; set; } = 26.00m;                 // Số ngày công chuẩn của tháng
    public decimal StandardDayHours { get; set; } = 8.00m;              // Giờ chuẩn 1 công (từ BranchAttendancePolicy)

    // ─── 2. Tổng hợp Dữ liệu Chấm công thực tế (từ EmployeeSchedule) ───
    public decimal WorkedDays { get; set; } = 0.00m;                    // Số ngày công làm thực tế (quy đổi)
    public decimal TotalWorkHours { get; set; } = 0.00m;                // Tổng giờ làm việc thực tế
    public int TotalShifts { get; set; } = 0;                           // Tổng số ca đã làm việc
    public decimal OtHours { get; set; } = 0.00m;                       // Tổng số giờ làm thêm (OT)
    public decimal PaidLeaveDays { get; set; } = 0.00m;                 // Số ngày nghỉ phép có lương
    public decimal UnpaidLeaveDays { get; set; } = 0.00m;               // Số ngày nghỉ không lương
    public int TotalLateMinutes { get; set; } = 0;                      // Tổng số phút đi muộn trong tháng
    public int TotalEarlyLeaveMinutes { get; set; } = 0;                // Tổng số phút về sớm trong tháng

    // ─── 3. Thu nhập (Earnings) ───
    public decimal BaseSalaryEarned { get; set; } = 0.00m;              // Lương chính theo công
    public decimal OvertimePay { get; set; } = 0.00m;                   // Tiền làm thêm giờ
    public decimal TotalAllowance { get; set; } = 0.00m;                // Tổng các khoản phụ cấp
    public string? AllowancesDetailJson { get; set; }                   // Snapshot chi tiết các khoản phụ cấp
    public decimal TotalEarnings { get; set; } = 0.00m;                 // Tổng thu nhập trước giảm trừ = BaseSalaryEarned + OvertimePay + TotalAllowance

    // ─── 4. Các khoản giảm trừ (Deductions) ───
    public decimal AdvanceDeduction { get; set; } = 0.00m;              // Khấu trừ tạm ứng lương trong kỳ
    public decimal RemainingDebt { get; set; } = 0.00m;                 // Số tiền tạm ứng còn nợ lại sau kỳ này
    public decimal SocialInsurance { get; set; } = 0.00m;               // Trừ bảo hiểm xã hội (nếu có)
    public decimal TotalDeductions { get; set; } = 0.00m;               // Tổng các khoản giảm trừ = AdvanceDeduction + SocialInsurance

    // ─── 5. Lương thực nhận & Trạng thái ───
    public decimal NetSalary { get; set; } = 0.00m;                     // Lương thực nhận = TotalEarnings - TotalDeductions
    public PayslipStatus Status { get; set; } = PayslipStatus.Unpaid;   // Unpaid, Paid, Cancelled

    // ─── 6. Thông tin thanh toán & Bút toán Sổ quỹ ───
    public DateTime? PaidAt { get; set; }

    [MaxLength(30)]
    public string? PaymentMethod { get; set; }                          // CASH, BANK_TRANSFER, VIETQR

    [MaxLength(150)]
    public string? PaidBy { get; set; }

    [MaxLength(50)]
    public string? BankAccountNumber { get; set; }                      // Snapshot tài khoản nhận

    [MaxLength(100)]
    public string? BankName { get; set; }

    [MaxLength(150)]
    public string? BankAccountHolder { get; set; }

    public Guid? CashbookEntryId { get; set; }                          // Bút toán Phiếu chi tương ứng

    [MaxLength(50)]
    public string? CashbookVoucherCode { get; set; }                    // Mã phiếu chi: PC-xxxxxx

    // ─── 7. Quy trình phê duyệt & Ghi chú ───
    [MaxLength(150)]
    public string? ApprovedBy { get; set; }

    public DateTime? ApprovedAt { get; set; }

    [MaxLength(1000)]
    public string? Note { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // ─── Navigations ───
    [ForeignKey(nameof(EmployeeId))]
    public Employee? Employee { get; set; }

    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    [ForeignKey(nameof(CashbookEntryId))]
    public CashbookEntry? CashbookEntry { get; set; }

    public ICollection<EmployeeSchedule> Schedules { get; set; } = new List<EmployeeSchedule>();
}
