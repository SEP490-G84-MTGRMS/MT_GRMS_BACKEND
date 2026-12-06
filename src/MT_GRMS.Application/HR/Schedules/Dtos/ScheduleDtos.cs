using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.HR.Schedules.Dtos;

public enum ManualAttendanceType
{
    Working = 1,      // Đi làm
    PaidLeave = 2,    // Nghỉ phép có lương
    UnpaidLeave = 3   // Nghỉ phép không lương
}

public record ScheduleAdjustmentItemDto(
    ScheduleAdjustmentType Type,
    string Name,
    int Count,
    decimal UnitAmount,
    decimal TotalAmount = 0m
);

public record ManualAttendanceRequest(
    ManualAttendanceType AttendanceType,
    TimeSpan? CheckInTime = null,
    TimeSpan? CheckOutTime = null,
    string? Note = null,
    List<ScheduleAdjustmentItemDto>? Adjustments = null
);

public record ResetAttendanceRequest(
    string? Reason = null
);

public record ResetAttendanceResponse(
    ScheduleResponse Schedule,
    bool HasUnpaidPayslip,
    string Message
);

public record CreateScheduleItemRequest(
    Guid EmployeeId,
    Guid BranchId,
    DateTime WorkDate,
    Guid? ShiftConfigId = null,
    string? ShiftCode = null,
    string? ShiftName = null,
    TimeSpan? PlannedStartTime = null,
    TimeSpan? PlannedEndTime = null,
    decimal? DurationHours = null,
    bool? IsCheckInNextDay = null,
    bool IsOvertimeShift = false
);

public record UpdateScheduleRequest(
    Guid? EmployeeId = null,
    Guid? BranchId = null,
    DateTime? WorkDate = null,
    Guid? ShiftConfigId = null,
    string? ShiftCode = null,
    string? ShiftName = null,
    TimeSpan? PlannedStartTime = null,
    TimeSpan? PlannedEndTime = null,
    decimal? DurationHours = null,
    bool? IsCheckInNextDay = null,
    ScheduleStatus? Status = null
);

public record BatchCreateScheduleRequest(
    Guid BranchId,
    IReadOnlyList<CreateScheduleItemRequest> Schedules,
    bool? HasEndDate = null,
    DateTime? EndDate = null
);

public record CreateRecurringScheduleRequest(
    Guid EmployeeId,
    Guid BranchId,
    DateTime StartDate,
    bool HasEndDate = false,
    DateTime? EndDate = null,
    IReadOnlyList<string>? RepeatDays = null,
    IReadOnlyList<Guid>? AdditionalEmployeeIds = null,
    Guid? ShiftConfigId = null,
    string? ShiftCode = null,
    string? ShiftName = null,
    TimeSpan? PlannedStartTime = null,
    TimeSpan? PlannedEndTime = null,
    decimal? DurationHours = null,
    bool? IsCheckInNextDay = null,
    bool IsOvertimeShift = false
);

public record RecurringSeriesResponse(
    Guid EmployeeId,
    Guid BranchId,
    Guid? ShiftConfigId,
    string ShiftName,
    TimeSpan PlannedStartTime,
    TimeSpan PlannedEndTime,
    bool IsRepeating,
    IReadOnlyList<string> RepeatDays,
    DateTime? StartDate,
    DateTime? EndDate,
    IReadOnlyList<ScheduleResponse> Schedules
);

public record SyncRecurringScheduleRequest(
    Guid EmployeeId,
    Guid BranchId,
    DateTime StartDate,
    bool HasEndDate = false,
    DateTime? EndDate = null,
    IReadOnlyList<string>? RepeatDays = null,
    Guid? SourceScheduleId = null,
    Guid? OriginalShiftConfigId = null,
    string? OriginalShiftName = null,
    Guid? ShiftConfigId = null,
    string? ShiftCode = null,
    string? ShiftName = null,
    TimeSpan? PlannedStartTime = null,
    TimeSpan? PlannedEndTime = null,
    decimal? DurationHours = null,
    bool? IsCheckInNextDay = null,
    bool IsOvertimeShift = false
);

public record SyncRecurringScheduleResponse(
    int UpdatedCount,
    int CreatedCount,
    int DeletedCount,
    int SkippedCount,
    IReadOnlyList<ScheduleResponse> Schedules
);

public record PublishSchedulesRequest(
    Guid BranchId,
    DateTime FromDate,
    DateTime ToDate,
    IReadOnlyList<Guid>? EmployeeIds = null
);

public record PublishSchedulesResponse(
    int PublishedCount,
    string Message
);

public record ScheduleQueryFilter(
    Guid? BranchId = null,
    Guid? EmployeeId = null,
    DateTime? FromDate = null,
    DateTime? ToDate = null,
    ScheduleStatus? Status = null,
    string? Keyword = null,
    int Page = 1,
    int PageSize = 100
);

public record ScheduleResponse(
    Guid Id,
    Guid EmployeeId,
    string EmployeeCode,
    string EmployeeName,
    string? EmployeeAvatarUrl,
    Guid BranchId,
    string? BranchName,
    Guid? ShiftConfigId,
    DateTime WorkDate,
    string ShiftCode,
    string ShiftName,
    TimeSpan PlannedStartTime,
    TimeSpan PlannedEndTime,
    decimal DurationHours,
    bool IsCheckInNextDay,
    DateTime? CheckInTime,
    DateTime? CheckOutTime,
    string? CheckInMethod,
    string? CheckOutMethod,
    int LateMinutes,
    int EarlyLeaveMinutes,
    int OvertimeMinutes,
    decimal ActualWorkHours,
    ScheduleStatus Status,
    string? ApprovalType,
    ScheduleApprovalStatus ApprovalStatus,
    string? ApprovalReason,
    string? ApprovedBy,
    DateTime? ApprovedAt,
    DateTime CreatedAt,
    string? UserId = null,
    decimal? WorkUnits = null,
    decimal BonusAmount = 0m,
    decimal PenaltyAmount = 0m,
    string? AdjustmentsJson = null
);

public record SwapScheduleRequest(
    Guid SourceScheduleId,
    Guid TargetEmployeeId,
    Guid? TargetScheduleId = null
);

public record SwapScheduleResponse(
    ShiftSwapType SwapType,
    ScheduleResponse SourceSchedule,
    ScheduleResponse? TargetSchedule,
    string Message
);

