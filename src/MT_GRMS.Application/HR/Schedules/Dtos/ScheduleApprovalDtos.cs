using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.HR.Schedules.Dtos;

public class CreateScheduleApprovalRequestDto
{
    public ScheduleRequestType RequestType { get; set; }
    public string Reason { get; set; } = string.Empty;
    public List<string>? EvidenceImageUrls { get; set; }
    public DateTime? RequestedCheckInTime { get; set; }
    public DateTime? RequestedCheckOutTime { get; set; }
    public int? RequestedOvertimeMinutes { get; set; }
    public Guid? ScheduleId { get; set; }

    public CreateScheduleApprovalRequestDto() { }

    public CreateScheduleApprovalRequestDto(
        ScheduleRequestType RequestType,
        string Reason,
        List<string>? EvidenceImageUrls = null,
        DateTime? RequestedCheckInTime = null,
        DateTime? RequestedCheckOutTime = null,
        int? RequestedOvertimeMinutes = null,
        Guid? ScheduleId = null)
    {
        this.RequestType = RequestType;
        this.Reason = Reason;
        this.EvidenceImageUrls = EvidenceImageUrls;
        this.RequestedCheckInTime = RequestedCheckInTime;
        this.RequestedCheckOutTime = RequestedCheckOutTime;
        this.RequestedOvertimeMinutes = RequestedOvertimeMinutes;
        this.ScheduleId = ScheduleId;
    }
}

public class ReviewScheduleApprovalRequestDto
{
    public bool IsApproved { get; set; }
    public string? ReviewNote { get; set; }
    public DateTime? ApprovedCheckInTime { get; set; }
    public DateTime? ApprovedCheckOutTime { get; set; }
    public int? ApprovedOvertimeMinutes { get; set; }

    public ReviewScheduleApprovalRequestDto() { }

    public ReviewScheduleApprovalRequestDto(
        bool IsApproved,
        string? ReviewNote = null,
        DateTime? ApprovedCheckInTime = null,
        DateTime? ApprovedCheckOutTime = null,
        int? ApprovedOvertimeMinutes = null)
    {
        this.IsApproved = IsApproved;
        this.ReviewNote = ReviewNote;
        this.ApprovedCheckInTime = ApprovedCheckInTime;
        this.ApprovedCheckOutTime = ApprovedCheckOutTime;
        this.ApprovedOvertimeMinutes = ApprovedOvertimeMinutes;
    }
}

public record ScheduleApprovalRequestDto(
    Guid Id,
    Guid ScheduleId,
    Guid EmployeeId,
    string EmployeeName,
    string EmployeeCode,
    Guid BranchId,
    string? BranchName,
    ScheduleRequestType RequestType,
    ScheduleApprovalStatus Status,
    string Reason,
    IReadOnlyList<string> EvidenceImageUrls,
    DateTime? RequestedCheckInTime,
    DateTime? RequestedCheckOutTime,
    DateTime? ApprovedCheckInTime,
    DateTime? ApprovedCheckOutTime,
    int? RequestedOvertimeMinutes,
    int? ApprovedOvertimeMinutes,
    string? ReviewNote,
    string? ApprovedBy,
    DateTime? ApprovedAt,
    DateTime CreatedAt,
    // Thông tin ca làm việc
    DateTime WorkDate,
    string ShiftName,
    TimeSpan PlannedStartTime,
    TimeSpan PlannedEndTime
);

public record PendingApprovalRequestsResponse(
    int Total,
    IReadOnlyList<ScheduleApprovalRequestDto> Items
);
