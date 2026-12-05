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
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid EmployeeId { get; set; }
    public Guid BranchId { get; set; }                        // Chi nhánh làm việc thực tế của ca này
    public Guid? ShiftConfigId { get; set; }                  // Ca làm việc mẫu áp dụng
    public Guid? PayslipId { get; set; }                      // Phiếu lương gắn liền (nếu đã chốt công)

    public DateTime WorkDate { get; set; }                    // Ngày làm việc (chỉ tính ngày)

    // Snapshot thông tin ca tại thời điểm xếp lịch (tránh bị ảnh hưởng nếu ShiftConfig bị sửa đổi sau này)
    [Required, MaxLength(50)]
    public string ShiftCode { get; set; } = string.Empty;

    [Required, MaxLength(150)]
    public string ShiftName { get; set; } = string.Empty;

    public TimeSpan PlannedStartTime { get; set; }
    public TimeSpan PlannedEndTime { get; set; }
    public decimal DurationHours { get; set; } = 4.00m;
    public bool IsCheckInNextDay { get; set; } = false;       // Ca kết thúc vào ngày hôm sau

    // Dữ liệu chấm công thực tế
    public DateTime? CheckInTime { get; set; }
    public DateTime? CheckOutTime { get; set; }

    // Chấm công AI FaceID & Phương thức điểm danh
    [MaxLength(30)]
    public string? CheckInMethod { get; set; }                // "FACE_ID", "MANUAL"

    [MaxLength(500)]
    public string? CheckInFaceImageUrl { get; set; }

    public decimal? FaceMatchScore { get; set; }

    [MaxLength(30)]
    public string? CheckOutMethod { get; set; }

    [MaxLength(500)]
    public string? CheckOutFaceImageUrl { get; set; }

    // Thống kê giờ công & Dung sai đi muộn / về sớm / OT
    public int LateMinutes { get; set; } = 0;
    public int EarlyLeaveMinutes { get; set; } = 0;
    public int OvertimeMinutes { get; set; } = 0;
    public decimal ActualWorkHours { get; set; } = 0.00m;

    // Trạng thái ca & Quy trình duyệt của Quản lý / Chủ cửa hàng
    public ScheduleStatus Status { get; set; } = ScheduleStatus.Scheduled;
    public bool IsLeave { get; set; } = false;
    public bool IsPaidLeave { get; set; } = false;

    [MaxLength(50)]
    public string? ApprovalType { get; set; }

    public ScheduleApprovalStatus ApprovalStatus { get; set; } = ScheduleApprovalStatus.None;

    [MaxLength(500)]
    public string? ApprovalReason { get; set; }

    [MaxLength(150)]
    public string? ApprovedBy { get; set; }

    public DateTime? ApprovedAt { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigations
    [ForeignKey(nameof(EmployeeId))]
    public Employee? Employee { get; set; }

    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    [ForeignKey(nameof(ShiftConfigId))]
    public ShiftConfig? ShiftConfig { get; set; }

    [ForeignKey(nameof(PayslipId))]
    public Payslip? Payslip { get; set; }

    // Quan hệ 1 - N: Danh sách tất cả các yêu cầu phát sinh của ca này
    public ICollection<ScheduleApprovalRequest> ApprovalRequests { get; set; } = new List<ScheduleApprovalRequest>();
}
