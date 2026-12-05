using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.HR;

/// <summary>
/// Bảng EmployeeSchedules: Lịch phân ca &amp; Chấm công thực tế của nhân viên
/// </summary>
public class EmployeeSchedule : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();                         // Khóa chính định danh lịch phân ca (UUIDv7)

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;                    // Mã định danh Tenant (cửa hàng / doanh nghiệp)

    public Guid EmployeeId { get; set; }                                    // ID nhân viên được phân ca
    public Guid BranchId { get; set; }                                      // Chi nhánh làm việc thực tế của ca này
    public Guid? ShiftConfigId { get; set; }                                // ID ca mẫu áp dụng (nullable nếu tạo ca tùy chỉnh)
    public Guid? PayslipId { get; set; }                                    // ID phiếu lương gắn liền khi kỳ lương đã được chốt/thanh toán

    public DateTime WorkDate { get; set; }                                  // Ngày làm việc của ca (chỉ tính phần ngày)

    // ─── 1. Snapshot thông tin ca tại thời điểm xếp lịch (tránh bị ảnh hưởng nếu ShiftConfig bị sửa sau này) ───
    [Required, MaxLength(50)]
    public string ShiftCode { get; set; } = string.Empty;                   // Mã ca làm việc (VD: CA-SANG, CA-TOI)

    [Required, MaxLength(150)]
    public string ShiftName { get; set; } = string.Empty;                   // Tên ca làm việc (VD: Ca Sáng, Ca Tối)

    public TimeSpan PlannedStartTime { get; set; }                          // Giờ bắt đầu ca theo kế hoạch (VD: 08:00:00)
    public TimeSpan PlannedEndTime { get; set; }                            // Giờ kết thúc ca theo kế hoạch (VD: 12:00:00)
    public decimal DurationHours { get; set; } = 4.00m;                     // Tổng thời lượng kế hoạch của ca (đơn vị: giờ)
    public bool IsCheckInNextDay { get; set; } = false;                     // Cờ ca qua đêm (giờ kết thúc rơi sang ngày hôm sau)

    // ─── 2. Dữ liệu chấm công thực tế & Phương thức ghi nhận ───
    public DateTime? CheckInTime { get; set; }                              // Thời điểm vào ca thực tế (giờ Việt Nam UTC+7)
    public DateTime? CheckOutTime { get; set; }                             // Thời điểm ra ca thực tế (giờ Việt Nam UTC+7)

    [MaxLength(30)]
    public string? CheckInMethod { get; set; }                              // Phương thức ghi nhận vào ca (MANUAL, INCIDENT_PENDING, INCIDENT_EXPLAINED, MANUAL_PAID_LEAVE...)

    [MaxLength(500)]
    public string? CheckInFaceImageUrl { get; set; }                        // [Legacy] URL ảnh chụp khi vào ca (giữ tương thích DB)

    public decimal? FaceMatchScore { get; set; }                            // [Legacy] Điểm khớp khuôn mặt (giữ tương thích DB)

    [MaxLength(30)]
    public string? CheckOutMethod { get; set; }                             // Phương thức ghi nhận ra ca (MANUAL, INCIDENT_PENDING, INCIDENT_EXPLAINED)

    [MaxLength(500)]
    public string? CheckOutFaceImageUrl { get; set; }                       // [Legacy] URL ảnh chụp khi ra ca (giữ tương thích DB)

    // ─── 3. Thống kê giờ công, Đi muộn / Về sớm / Làm thêm giờ (OT) ───
    public int LateMinutes { get; set; } = 0;                               // Số phút đi muộn sau khi đã áp dụng ngưỡng dung sai chi nhánh
    public int EarlyLeaveMinutes { get; set; } = 0;                         // Số phút về sớm sau khi đã áp dụng ngưỡng dung sai chi nhánh
    public int OvertimeMinutes { get; set; } = 0;                           // Tổng số phút làm thêm giờ (OT) đã được phê duyệt cho ca này
    public decimal ActualWorkHours { get; set; } = 0.00m;                   // Số giờ làm thực tế kẹp trong khung ca (tránh cộng trùng OT vào lương chính)

    // ─── 4. Thưởng / Phạt vi phạm phát sinh theo từng ca làm việc ───
    public decimal BonusAmount { get; set; } = 0.00m;                       // Tổng tiền thưởng phát sinh trong ca này (VNĐ)
    public decimal PenaltyAmount { get; set; } = 0.00m;                     // Tổng tiền phạt vi phạm phát sinh trong ca này (VNĐ)
    public string? AdjustmentsJson { get; set; }                            // Chi tiết JSON mảng thưởng/phạt: [{ type, name, count, unitAmount, totalAmount }]

    // ─── 5. Trạng thái ca & Quy trình phê duyệt ───
    public ScheduleStatus Status { get; set; } = ScheduleStatus.Scheduled;  // Trạng thái ca: Scheduled, Published, InProgress, Completed, OnLeave, Cancelled
    public bool IsLeave { get; set; } = false;                              // Đánh dấu ca nghỉ phép (true: nhân viên nghỉ ca này)
    public bool IsPaidLeave { get; set; } = false;                          // Đánh dấu nghỉ phép có hưởng lương (true) hay không lương (false)

    [MaxLength(50)]
    public string? ApprovalType { get; set; }                               // Loại phê duyệt đã áp dụng (PAID_LEAVE, UNPAID_LEAVE, OVERTIME, SHIFT_SWAP, INCIDENT_RESOLVED)

    public ScheduleApprovalStatus ApprovalStatus { get; set; } = ScheduleApprovalStatus.None; // Trạng thái duyệt tổng quát của ca (None, Pending, Approved, Rejected)

    [MaxLength(500)]
    public string? ApprovalReason { get; set; }                             // Lý do / ghi chú phê duyệt hoặc hủy chấm công

    [MaxLength(150)]
    public string? ApprovedBy { get; set; }                                 // Người phê duyệt / người thực hiện chấm công tay

    public DateTime? ApprovedAt { get; set; }                               // Thời điểm phê duyệt / cập nhật chấm công gần nhất

    // ─── 6. Thông tin kiểm toán (Audit) & Xóa mềm ───
    public Guid? CreatedBy { get; set; }                                    // ID người tạo lịch phân ca
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;              // Thời điểm tạo bản ghi (UTC)
    public DateTime? UpdatedAt { get; set; }                                // Thời điểm cập nhật bản ghi gần nhất
    public bool IsDeleted { get; set; } = false;                            // Cờ xóa mềm (true: lịch đã bị xóa)

    // ─── Navigations ───
    [ForeignKey(nameof(EmployeeId))]
    public Employee? Employee { get; set; }                                 // Nhân viên được phân ca

    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }                                     // Chi nhánh thực hiện ca làm việc

    [ForeignKey(nameof(ShiftConfigId))]
    public ShiftConfig? ShiftConfig { get; set; }                           // Ca làm việc mẫu liên kết (nếu có)

    [ForeignKey(nameof(PayslipId))]
    public Payslip? Payslip { get; set; }                                   // Phiếu lương liên kết (nếu kỳ lương đã khóa)

    public ICollection<ScheduleApprovalRequest> ApprovalRequests { get; set; } = new List<ScheduleApprovalRequest>(); // Danh sách các phiếu yêu cầu (nghỉ, OT, sự cố, đổi ca) gắn với ca này
}
