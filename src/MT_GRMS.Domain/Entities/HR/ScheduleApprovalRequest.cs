using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.HR;

/// <summary>
/// Bảng ScheduleApprovalRequests: Lưu từng phiếu yêu cầu OT, Sự cố chấm công, Đổi ca, hoặc Xin nghỉ
/// </summary>
public class ScheduleApprovalRequest : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();                         // Khóa chính định danh phiếu yêu cầu (UUIDv7)

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;                    // Mã định danh Tenant (cửa hàng / doanh nghiệp)

    public Guid ScheduleId { get; set; }                                    // ID ca làm việc gốc mà nhân viên gửi yêu cầu
    public Guid EmployeeId { get; set; }                                    // ID nhân viên tạo phiếu yêu cầu
    public Guid BranchId { get; set; }                                      // ID chi nhánh diễn ra ca làm việc

    // ─── Loại yêu cầu & Trạng thái duyệt ───
    public ScheduleRequestType RequestType { get; set; }                    // Loại đơn: LeaveRequest, ShiftSwap, CheckInIncident, CheckOutIncident, Overtime
    public ScheduleApprovalStatus Status { get; set; } = ScheduleApprovalStatus.Pending; // Trạng thái xử lý: Pending (chờ duyệt), Approved (đã duyệt), Rejected (từ chối)

    // ─── Dữ liệu giải trình chung ───
    [Required, MaxLength(1000)]
    public string Reason { get; set; } = string.Empty;                      // Lý do chi tiết nhân viên gửi yêu cầu

    public List<string> EvidenceImageUrls { get; set; } = new();            // Danh sách URL các ảnh minh chứng đính kèm (Cloudinary)

    // ─── 1. Dành cho đơn Xin nghỉ (LeaveRequest) ───
    public LeaveType? LeaveType { get; set; }                               // Loại nghỉ phép: AnnualLeave, SickLeave, UnpaidLeave...
    public bool IsPaidLeave { get; set; } = false;                          // Yêu cầu / kết quả duyệt nghỉ có hưởng lương (true) hay không lương (false)

    // ─── 2. Dành cho đơn Sự cố chấm công vào/ra ca (CheckInIncident / CheckOutIncident) ───
    public DateTime? RequestedCheckInTime { get; set; }                     // Giờ vào ca thực tế nhân viên đề xuất ghi nhận
    public DateTime? RequestedCheckOutTime { get; set; }                    // Giờ ra ca thực tế nhân viên đề xuất ghi nhận
    public DateTime? ApprovedCheckInTime { get; set; }                      // Giờ vào ca cuối cùng được Quản lý duyệt
    public DateTime? ApprovedCheckOutTime { get; set; }                     // Giờ ra ca cuối cùng được Quản lý duyệt

    // ─── 3. Dành cho đơn Làm thêm giờ (Overtime) ───
    public int? RequestedOvertimeMinutes { get; set; }                      // Số phút làm thêm nhân viên xin đăng ký (VD: 60)
    public int? ApprovedOvertimeMinutes { get; set; }                       // Số phút làm thêm thực tế được Quản lý duyệt

    // ─── Thông tin phê duyệt (Chủ cửa hàng / Quản lý) ───
    [MaxLength(1000)]
    public string? ReviewNote { get; set; }                                 // Ghi chú phản hồi hoặc lý do từ chối của Quản lý

    [MaxLength(150)]
    public string? ApprovedBy { get; set; }                                 // Định danh người duyệt (UserId / Username)

    public DateTime? ApprovedAt { get; set; }                               // Thời điểm duyệt hoặc từ chối đơn

    // ─── Thông tin kiểm toán (Audit) & Xóa mềm ───
    public Guid? CreatedBy { get; set; }                                    // ID người tạo bản ghi
    public DateTime CreatedAt { get; set; } = VietnamTime.Now;              // Thời điểm gửi phiếu yêu cầu (UTC+7)
    public DateTime? UpdatedAt { get; set; }                                // Thời điểm cập nhật phiếu gần nhất
    public bool IsDeleted { get; set; } = false;                            // Cờ xóa mềm (true: phiếu đã hủy/xóa)

    // ─── Navigations ───
    [ForeignKey(nameof(ScheduleId))]
    public EmployeeSchedule? Schedule { get; set; }                         // Ca làm việc liên kết với phiếu yêu cầu

    [ForeignKey(nameof(EmployeeId))]
    public Employee? Employee { get; set; }                                 // Nhân viên gửi phiếu yêu cầu
}
