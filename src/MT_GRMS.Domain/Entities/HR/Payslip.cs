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
    public Guid Id { get; set; } = Uuid7.NewGuid();                     // Khóa chính định danh phiếu lương (UUIDv7)

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;                // Mã định danh Tenant (cửa hàng / doanh nghiệp)

    public Guid EmployeeId { get; set; }                                // ID nhân viên nhận phiếu lương
    public Guid BranchId { get; set; }                                  // Chi nhánh tính và chi trả lương

    [Required, MaxLength(50)]
    public string PayslipCode { get; set; } = string.Empty;             // Mã phiếu lương duy nhất (VD: PL-2611-XXXX-0001)

    [Required, MaxLength(20)]
    public string PeriodMonth { get; set; } = string.Empty;             // Kỳ tính lương theo định dạng "yyyy-MM" (VD: "2026-11")

    // ─── 1. Snapshot Cấu hình lương tại thời điểm chốt công ───
    public SalaryType SalaryType { get; set; } = SalaryType.Monthly;    // Hình thức trả lương snapshot: Monthly, Hourly, Shift
    public decimal BaseRate { get; set; } = 0.00m;                      // Lương tháng hoặc đơn giá giờ / ca snapshot tại kỳ lương
    public decimal InsuranceBaseSalary { get; set; } = 0.00m;           // Mức lương căn cứ đóng bảo hiểm tại thời điểm chốt công
    public decimal StandardDays { get; set; } = 26.00m;                 // Số ngày công chuẩn của tháng
    public decimal StandardDayHours { get; set; } = 8.00m;              // Số giờ chuẩn của 1 ngày công (từ chính sách chấm công chi nhánh)

    // ─── 2. Tổng hợp Dữ liệu Chấm công thực tế (từ EmployeeSchedule) ───
    public decimal WorkedDays { get; set; } = 0.00m;                    // Số ngày công làm thực tế đã quy đổi
    public decimal TotalWorkHours { get; set; } = 0.00m;                // Tổng số giờ làm việc thực tế trong kỳ
    public int TotalShifts { get; set; } = 0;                           // Tổng số ca đã hoàn thành trong kỳ
    public decimal OtHours { get; set; } = 0.00m;                       // Tổng số giờ làm thêm (OT) hợp lệ trong kỳ
    public decimal PaidLeaveDays { get; set; } = 0.00m;                 // Tổng số ngày nghỉ phép có hưởng lương
    public decimal UnpaidLeaveDays { get; set; } = 0.00m;               // Tổng số ngày nghỉ phép không lương
    public int TotalLateMinutes { get; set; } = 0;                      // Tổng số phút đi muộn trong kỳ
    public int TotalEarlyLeaveMinutes { get; set; } = 0;                // Tổng số phút về sớm trong kỳ

    // ─── 3. Thu nhập (Earnings) ───
    public decimal BaseSalaryEarned { get; set; } = 0.00m;              // Lương chính tính theo ngày công / ca / giờ thực tế
    public decimal OvertimePay { get; set; } = 0.00m;                   // Tổng tiền làm thêm giờ (OT ngày thường + Chủ nhật)
    public decimal TotalAllowance { get; set; } = 0.00m;                // Tổng phụ cấp cố định từ EmployeeAllowances
    public decimal TotalBonus { get; set; } = 0.00m;                    // Tổng tiền thưởng cộng dồn từ các ca làm việc trong kỳ
    public string? AllowancesDetailJson { get; set; }                   // Snapshot JSON chi tiết các khoản phụ cấp, thưởng và phạt
    public decimal TotalEarnings { get; set; } = 0.00m;                 // Tổng thu nhập trước giảm trừ = BaseSalaryEarned + OvertimePay + TotalAllowance + TotalBonus

    // ─── 4. Các khoản giảm trừ (Deductions) ───
    public decimal TotalPenalty { get; set; } = 0.00m;                  // Tổng tiền phạt vi phạm cộng dồn từ các ca làm việc trong kỳ
    public decimal AdvanceDeduction { get; set; } = 0.00m;              // Số tiền khấu trừ tạm ứng / công nợ trong kỳ này
    public decimal RemainingDebt { get; set; } = 0.00m;                 // Số tiền tạm ứng còn nợ lại chuyển sang kỳ sau
    public decimal SocialInsurance { get; set; } = 0.00m;               // Tổng bảo hiểm bắt buộc khấu trừ (BHXH 8% + BHYT 1.5% + BHTN 1% = 10.5%)
    public decimal TotalDeductions { get; set; } = 0.00m;               // Tổng các khoản giảm trừ = SocialInsurance + TotalPenalty + AdvanceDeduction

    // ─── 5. Lương thực nhận & Trạng thái ───
    public decimal NetSalary { get; set; } = 0.00m;                     // Lương thực lĩnh = Max(0, TotalEarnings - TotalDeductions)
    public PayslipStatus Status { get; set; } = PayslipStatus.Unpaid;   // Trạng thái thanh toán: Unpaid (chưa trả), Partial (trả 1 phần), Paid (đã trả), Cancelled

    // ─── 6. Thông tin thanh toán & Bút toán Sổ quỹ ───
    public DateTime? PaidAt { get; set; }                               // Thời điểm thanh toán phiếu lương

    [MaxLength(30)]
    public string? PaymentMethod { get; set; }                          // Phương thức chi trả: CASH, BANK_TRANSFER, VIETQR

    [MaxLength(150)]
    public string? PaidBy { get; set; }                                 // Người thực hiện thanh toán phiếu lương

    [MaxLength(50)]
    public string? BankAccountNumber { get; set; }                      // Snapshot số tài khoản ngân hàng nhận lương

    [MaxLength(100)]
    public string? BankName { get; set; }                               // Snapshot tên ngân hàng nhận lương

    [MaxLength(150)]
    public string? BankAccountHolder { get; set; }                      // Snapshot tên chủ tài khoản nhận lương

    public Guid? CashbookEntryId { get; set; }                          // ID bút toán phiếu chi Sổ quỹ tương ứng khi thanh toán

    [MaxLength(50)]
    public string? CashbookVoucherCode { get; set; }                    // Mã chứng từ phiếu chi Sổ quỹ (VD: PC-xxxxxx)

    // ─── 7. Quy trình phê duyệt, Ghi chú & Kiểm toán (Audit) ───
    [MaxLength(150)]
    public string? ApprovedBy { get; set; }                             // Người phê duyệt bảng lương

    public DateTime? ApprovedAt { get; set; }                           // Thời điểm phê duyệt bảng lương

    [MaxLength(1000)]
    public string? Note { get; set; }                                   // Ghi chú đính kèm trên phiếu lương

    public Guid? CreatedBy { get; set; }                                // ID người khởi tạo phiếu lương
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;          // Thời điểm tạo phiếu lương (UTC)
    public DateTime? UpdatedAt { get; set; }                            // Thời điểm cập nhật phiếu lương gần nhất
    public bool IsDeleted { get; set; } = false;                        // Cờ xóa mềm (true: phiếu lương đã xóa)

    // ─── Navigations ───
    [ForeignKey(nameof(EmployeeId))]
    public Employee? Employee { get; set; }                             // Nhân viên sở hữu phiếu lương

    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }                                 // Chi nhánh chi trả phiếu lương

    [ForeignKey(nameof(CashbookEntryId))]
    public CashbookEntry? CashbookEntry { get; set; }                   // Bút toán Sổ quỹ liên kết khi đã chi trả

    public ICollection<EmployeeSchedule> Schedules { get; set; } = new List<EmployeeSchedule>(); // Danh sách ca làm việc đã khóa gắn với phiếu lương này
}
