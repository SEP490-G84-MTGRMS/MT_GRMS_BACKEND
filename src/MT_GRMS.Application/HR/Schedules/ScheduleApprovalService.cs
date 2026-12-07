using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Application.HR.Employees;
using MT_GRMS.Application.HR.Payslips;
using MT_GRMS.Application.HR.Schedules.Dtos;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Application.PosShifts;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.HR.Schedules;

public class ScheduleApprovalService : IScheduleApprovalService
{
    private const string EvidenceFolder = "mtgrms/schedule-requests";
    private const decimal MaxDailyWorkAndOtHours = 12m;
    private static DateTime VnNow => VietnamTime.Now;

    private readonly IScheduleApprovalRequestRepository _approvalRepository;
    private readonly IScheduleRepository _scheduleRepository;
    private readonly IEmployeeRepository _employeeRepository;
    private readonly IPayslipRepository? _payslipRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext _tenantContext;
    private readonly ICloudinaryService? _cloudinaryService;
    private readonly INotificationService? _notificationService;
    private readonly IShiftRepository? _shiftRepository;

    public ScheduleApprovalService(
        IScheduleApprovalRequestRepository approvalRepository,
        IScheduleRepository scheduleRepository,
        IEmployeeRepository employeeRepository,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext,
        ICloudinaryService? cloudinaryService = null,
        IPayslipRepository? payslipRepository = null,
        INotificationService? notificationService = null,
        IShiftRepository? shiftRepository = null)
    {
        _approvalRepository = approvalRepository;
        _scheduleRepository = scheduleRepository;
        _employeeRepository = employeeRepository;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
        _cloudinaryService = cloudinaryService;
        _payslipRepository = payslipRepository;
        _notificationService = notificationService;
        _shiftRepository = shiftRepository;
    }

    // ─── 1. Tạo & truy vấn phiếu yêu cầu ─────────────────────────────────────

    public async Task<ScheduleApprovalRequestDto> CreateRequestAsync(
        Guid scheduleId,
        string currentUserId,
        CreateScheduleApprovalRequestDto dto,
        CancellationToken cancellationToken = default)
    {
        EmployeeSchedule? schedule = await _scheduleRepository.GetByIdAsync(scheduleId, cancellationToken);
        if (schedule == null)
        {
            throw new KeyNotFoundException("Không tìm thấy ca làm việc chỉ định.");
        }

        await EnsureScheduleNotLockedByPaidPayslipAsync(schedule, cancellationToken);

        Employee? currentEmployee = await ResolveEmployeeAsync(currentUserId, cancellationToken);
        if (currentEmployee != null && currentEmployee.Id != schedule.EmployeeId)
        {
            throw new UnauthorizedAccessException("Bạn chỉ được phép gửi yêu cầu cho ca làm việc của chính mình.");
        }

        IReadOnlyList<ScheduleApprovalRequest> existingRequests = await _approvalRepository.GetByScheduleIdAsync(scheduleId, cancellationToken);
        ValidateRequestCompatibility(schedule, existingRequests, dto.RequestType);

        if (dto.RequestType == ScheduleRequestType.CheckInIncident)
        {
            // Tự động ghi nhận giờ vào theo UTC+7 để nhân viên đủ điều kiện mở phiên POS ngay lập tức
            if (!schedule.CheckInTime.HasValue)
            {
                DateTime? requestedCheckInVn = VietnamTime.Normalize(dto.RequestedCheckInTime);
            schedule.CheckInTime = requestedCheckInVn ?? VnNow;
                schedule.CheckInMethod = "INCIDENT_PENDING";
                schedule.LateMinutes = CalculateLateMinutes(schedule, schedule.CheckInTime.Value);
            }

            if (schedule.Status == ScheduleStatus.Scheduled || schedule.Status == ScheduleStatus.Published)
            {
                schedule.Status = ScheduleStatus.InProgress;
            }

            _scheduleRepository.Update(schedule);
        }
        else if (dto.RequestType == ScheduleRequestType.CheckOutIncident)
        {
            await EnsureNoOpenPosShiftBeforeCheckOutAsync(schedule, currentEmployee, cancellationToken);

            DateTime? requestedCheckOutVn = VietnamTime.Normalize(dto.RequestedCheckOutTime);
            if (requestedCheckOutVn.HasValue && !schedule.CheckOutTime.HasValue)
            {
                schedule.CheckOutTime = requestedCheckOutVn.Value;
                schedule.CheckOutMethod = "INCIDENT_PENDING";
                _scheduleRepository.Update(schedule);
            }
        }
        else if (dto.RequestType == ScheduleRequestType.Overtime)
        {
            int requestedOtMinutes = dto.RequestedOvertimeMinutes ?? CalculateExtraMinutesOutsideShift(schedule);
            await ValidateDailyWorkAndOvertimeLimitAsync(schedule, requestedOtMinutes, null, cancellationToken);
        }

        List<string> imageUrls = await ResolveEvidenceImagesAsync(scheduleId, dto, cancellationToken);

        var request = new ScheduleApprovalRequest
        {
            ScheduleId = scheduleId,
            EmployeeId = schedule.EmployeeId,
            BranchId = schedule.BranchId,
            RequestType = dto.RequestType,
            Status = ScheduleApprovalStatus.Pending,
            Reason = dto.Reason.Trim(),
            EvidenceImageUrls = imageUrls,
            LeaveType = dto.LeaveType,
            IsPaidLeave = dto.IsPaidLeaveRequested,
            RequestedCheckInTime = VietnamTime.Normalize(dto.RequestedCheckInTime),
            RequestedCheckOutTime = VietnamTime.Normalize(dto.RequestedCheckOutTime),
            RequestedOvertimeMinutes = dto.RequestedOvertimeMinutes,
            TenantId = schedule.TenantId,
            CreatedAt = VnNow
        };

        await _approvalRepository.AddAsync(request, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        ScheduleApprovalRequest? created = await _approvalRepository.GetByIdWithDetailsAsync(request.Id, cancellationToken);
        string employeeName = currentEmployee?.FullName ?? created?.Employee?.FullName ?? "Nhân viên";
        await NotifyRequestSubmittedSafeAsync(schedule, dto.RequestType, employeeName, cancellationToken);

        return MapToDto(created ?? request);
    }

    public async Task<IReadOnlyList<ScheduleApprovalRequestDto>> GetRequestsByScheduleIdAsync(
        Guid scheduleId,
        string currentUserId,
        bool isOwnerOrAdmin,
        CancellationToken cancellationToken = default)
    {
        EmployeeSchedule? schedule = await _scheduleRepository.GetByIdAsync(scheduleId, cancellationToken);
        if (schedule == null)
        {
            throw new KeyNotFoundException("Không tìm thấy ca làm việc.");
        }

        if (!isOwnerOrAdmin)
        {
            Employee? currentEmployee = await ResolveEmployeeAsync(currentUserId, cancellationToken);
            if (currentEmployee != null && currentEmployee.Id != schedule.EmployeeId)
            {
                throw new UnauthorizedAccessException("Bạn không có quyền xem yêu cầu của ca làm việc này.");
            }
        }

        IReadOnlyList<ScheduleApprovalRequest> requests = await _approvalRepository.GetByScheduleIdAsync(scheduleId, cancellationToken);
        List<ScheduleApprovalRequestDto> dtos = requests.Select(MapToDto).ToList();
        return dtos;
    }

    public Task<PendingApprovalRequestsResponse> GetPendingRequestsAsync(
        Guid? branchId,
        ScheduleRequestType? requestType,
        CancellationToken cancellationToken = default)
    {
        return GetAllRequestsAsync(branchId, requestType, ScheduleApprovalStatus.Pending, cancellationToken);
    }

    public async Task<PendingApprovalRequestsResponse> GetAllRequestsAsync(
        Guid? branchId,
        ScheduleRequestType? requestType,
        ScheduleApprovalStatus? status,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ScheduleApprovalRequest> items = await _approvalRepository.GetRequestsAsync(branchId, requestType, status, cancellationToken);
        List<ScheduleApprovalRequestDto> dtos = items.Select(MapToDto).ToList();
        return new PendingApprovalRequestsResponse(dtos.Count, dtos);
    }

    public Task<bool> PeerConfirmShiftSwapAsync(
        Guid requestId,
        string currentUserId,
        PeerConfirmShiftSwapDto dto,
        CancellationToken cancellationToken = default)
    {
        throw new InvalidOperationException("Quy trình đổi ca hiện do Quản lý / Chủ cửa hàng phê duyệt trực tiếp.");
    }

    // ─── 2. Phê duyệt / từ chối phiếu yêu cầu ───────────────────────────────

    public async Task<bool> ReviewRequestAsync(
        Guid requestId,
        string reviewerUserId,
        ReviewScheduleApprovalRequestDto dto,
        CancellationToken cancellationToken = default)
    {
        ScheduleApprovalRequest? request = await _approvalRepository.GetByIdWithDetailsAsync(requestId, cancellationToken);
        if (request == null)
        {
            throw new KeyNotFoundException("Không tìm thấy yêu cầu phê duyệt.");
        }

        if (request.Status != ScheduleApprovalStatus.Pending)
        {
            throw new InvalidOperationException("Yêu cầu này đã được xử lý trước đó.");
        }

        EmployeeSchedule? schedule = request.Schedule
            ?? await _scheduleRepository.GetByIdAsync(request.ScheduleId, cancellationToken);
        if (schedule == null)
        {
            throw new KeyNotFoundException("Không tìm thấy ca làm việc liên kết.");
        }

        await EnsureScheduleNotLockedByPaidPayslipAsync(schedule, cancellationToken);

        request.ApprovedBy = reviewerUserId;
        request.ApprovedAt = VnNow;
        request.ReviewNote = dto.ReviewNote;

        if (!dto.IsApproved)
        {
            if (request.RequestType == ScheduleRequestType.CheckInIncident
                && string.Equals(schedule.CheckInMethod, "INCIDENT_PENDING", StringComparison.OrdinalIgnoreCase))
            {
                await EnsureNoOpenPosShiftBeforeCheckOutAsync(schedule, request.Employee, cancellationToken);
                schedule.CheckInTime = null;
                schedule.CheckInMethod = null;
                schedule.LateMinutes = 0;

                if (!schedule.CheckOutTime.HasValue)
                {
                    schedule.EarlyLeaveMinutes = 0;
                    schedule.ActualWorkHours = 0m;
                    if (schedule.Status == ScheduleStatus.InProgress)
                    {
                        schedule.Status = ScheduleStatus.Published;
                    }
                }

                schedule.ApprovalStatus = ScheduleApprovalStatus.Rejected;
                schedule.ApprovalReason = dto.ReviewNote;
                schedule.ApprovedBy = reviewerUserId;
                schedule.ApprovedAt = VnNow;
                _scheduleRepository.Update(schedule);
            }
            else if (request.RequestType == ScheduleRequestType.CheckOutIncident
                && string.Equals(schedule.CheckOutMethod, "INCIDENT_PENDING", StringComparison.OrdinalIgnoreCase))
            {
                schedule.CheckOutTime = null;
                schedule.CheckOutMethod = null;
                schedule.EarlyLeaveMinutes = 0;
                schedule.ActualWorkHours = 0m;

                if (schedule.Status == ScheduleStatus.Completed)
                {
                    schedule.Status = schedule.CheckInTime.HasValue
                        ? ScheduleStatus.InProgress
                        : ScheduleStatus.Published;
                }

                schedule.ApprovalStatus = ScheduleApprovalStatus.Rejected;
                schedule.ApprovalReason = dto.ReviewNote;
                schedule.ApprovedBy = reviewerUserId;
                schedule.ApprovedAt = VnNow;
                _scheduleRepository.Update(schedule);
            }

            request.Status = ScheduleApprovalStatus.Rejected;
            _approvalRepository.Update(request);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            await NotifyRequestReviewedSafeAsync(request, schedule, false, cancellationToken);
            return true;
        }

        request.Status = ScheduleApprovalStatus.Approved;

        switch (request.RequestType)
        {
            case ScheduleRequestType.LeaveRequest:
                schedule.Status = ScheduleStatus.OnLeave;
                schedule.IsLeave = true;
                schedule.IsPaidLeave = dto.IsPaidLeave ?? request.IsPaidLeave;
                request.IsPaidLeave = schedule.IsPaidLeave;
                schedule.ApprovalType = schedule.IsPaidLeave ? "PAID_LEAVE" : "UNPAID_LEAVE";
                break;

            case ScheduleRequestType.ShiftSwap:
                schedule.ApprovalType = "SHIFT_SWAP";
                break;

            case ScheduleRequestType.CheckInIncident:
                DateTime? checkIn = VietnamTime.Normalize(dto.ApprovedCheckInTime) ?? request.RequestedCheckInTime;
                if (checkIn.HasValue)
                {
                    schedule.CheckInTime = checkIn.Value;
                    schedule.CheckInMethod = "INCIDENT_EXPLAINED";
                    request.ApprovedCheckInTime = checkIn.Value;
                    schedule.LateMinutes = CalculateLateMinutes(schedule, checkIn.Value);
                }

                DateTime? checkOutFromIncident = VietnamTime.Normalize(dto.ApprovedCheckOutTime) ?? request.RequestedCheckOutTime;
                if (checkOutFromIncident.HasValue && !schedule.CheckOutTime.HasValue)
                {
                    await EnsureNoOpenPosShiftBeforeCheckOutAsync(schedule, request.Employee, cancellationToken);
                    schedule.CheckOutTime = checkOutFromIncident.Value;
                    schedule.CheckOutMethod = "INCIDENT_EXPLAINED";
                    request.ApprovedCheckOutTime = checkOutFromIncident.Value;
                }

                bool isOvertimeShiftOnCheckIn = string.Equals(schedule.ApprovalType, "OVERTIME_SHIFT", StringComparison.OrdinalIgnoreCase);
                if (!isOvertimeShiftOnCheckIn)
                {
                    schedule.ApprovalType = "INCIDENT_RESOLVED";
                }
                if (schedule.CheckInTime.HasValue && schedule.CheckOutTime.HasValue)
                {
                    schedule.EarlyLeaveMinutes = CalculateEarlyLeaveMinutes(schedule, schedule.CheckOutTime.Value);
                    decimal workedHours = CalculateClampedInShiftHours(schedule);
                    if (isOvertimeShiftOnCheckIn)
                    {
                        schedule.ActualWorkHours = 0m;
                        schedule.OvertimeMinutes = (int)Math.Round(workedHours * 60m, MidpointRounding.AwayFromZero);
                    }
                    else
                    {
                        schedule.ActualWorkHours = workedHours;
                    }
                    schedule.Status = ScheduleStatus.Completed;
                }
                break;

            case ScheduleRequestType.CheckOutIncident:
                await EnsureNoOpenPosShiftBeforeCheckOutAsync(schedule, request.Employee, cancellationToken);
                DateTime checkOut = VietnamTime.Normalize(dto.ApprovedCheckOutTime) ?? request.RequestedCheckOutTime ?? VnNow;
                schedule.CheckOutTime = checkOut;
                schedule.CheckOutMethod = "INCIDENT_EXPLAINED";
                request.ApprovedCheckOutTime = checkOut;

                if (!schedule.CheckInTime.HasValue)
                {
                    schedule.CheckInTime = DateTime.SpecifyKind(schedule.WorkDate.Date, DateTimeKind.Unspecified) + schedule.PlannedStartTime;
                    schedule.CheckInMethod = "MANUAL";
                }

                bool isOvertimeShiftOnCheckOut = string.Equals(schedule.ApprovalType, "OVERTIME_SHIFT", StringComparison.OrdinalIgnoreCase);
                schedule.EarlyLeaveMinutes = CalculateEarlyLeaveMinutes(schedule, checkOut);
                decimal checkOutWorkedHours = CalculateClampedInShiftHours(schedule);
                if (isOvertimeShiftOnCheckOut)
                {
                    schedule.ActualWorkHours = 0m;
                    schedule.OvertimeMinutes = (int)Math.Round(checkOutWorkedHours * 60m, MidpointRounding.AwayFromZero);
                }
                else
                {
                    schedule.ActualWorkHours = checkOutWorkedHours;
                    schedule.ApprovalType = "INCIDENT_RESOLVED";
                }
                schedule.Status = ScheduleStatus.Completed;
                break;

            case ScheduleRequestType.Overtime:
                int extraOutsideMinutes = CalculateExtraMinutesOutsideShift(schedule);
                int overtimeMinutes;
                if (dto.ApprovedOvertimeMinutes.HasValue)
                {
                    overtimeMinutes = dto.ApprovedOvertimeMinutes.Value;
                }
                else if (extraOutsideMinutes > 0)
                {
                    if (request.RequestedOvertimeMinutes.HasValue && request.RequestedOvertimeMinutes.Value > 0)
                    {
                        overtimeMinutes = Math.Min(request.RequestedOvertimeMinutes.Value, extraOutsideMinutes);
                    }
                    else
                    {
                        overtimeMinutes = extraOutsideMinutes;
                    }
                }
                else
                {
                    overtimeMinutes = request.RequestedOvertimeMinutes ?? 0;
                }

                await ValidateDailyWorkAndOvertimeLimitAsync(schedule, overtimeMinutes, request.Id, cancellationToken);
                request.ApprovedOvertimeMinutes = overtimeMinutes;
                schedule.OvertimeMinutes += overtimeMinutes;
                schedule.ApprovalType = "OVERTIME";
                break;
        }

        schedule.ApprovalStatus = ScheduleApprovalStatus.Approved;
        schedule.ApprovedBy = reviewerUserId;
        schedule.ApprovedAt = VnNow;

        _scheduleRepository.Update(schedule);
        _approvalRepository.Update(request);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        await NotifyRequestReviewedSafeAsync(request, schedule, true, cancellationToken);

        return true;
    }

    // ─── 3. Cập nhật & xóa phiếu yêu cầu đang chờ duyệt ─────────────────────

    public async Task<ScheduleApprovalRequestDto> UpdateRequestAsync(
        Guid requestId,
        string currentUserId,
        bool isOwnerOrAdmin,
        CreateScheduleApprovalRequestDto dto,
        CancellationToken cancellationToken = default)
    {
        ScheduleApprovalRequest request = await LoadModifiablePendingRequestAsync(
            requestId, currentUserId, isOwnerOrAdmin, "chỉnh sửa", cancellationToken);
        EmployeeSchedule? schedule = request.Schedule;

        if (dto.RequestType != request.RequestType)
        {
            throw new InvalidOperationException("Không thể thay đổi loại yêu cầu khi chỉnh sửa phiếu.");
        }

        if (schedule != null)
        {
            if (request.RequestType == ScheduleRequestType.CheckInIncident &&
                dto.RequestedCheckInTime.HasValue &&
                schedule.CheckInMethod == "INCIDENT_PENDING")
            {
                schedule.CheckInTime = VietnamTime.Normalize(dto.RequestedCheckInTime)!.Value;
                schedule.LateMinutes = CalculateLateMinutes(schedule, schedule.CheckInTime.Value);
                _scheduleRepository.Update(schedule);
            }
            else if (request.RequestType == ScheduleRequestType.CheckOutIncident &&
                     dto.RequestedCheckOutTime.HasValue &&
                     schedule.CheckOutMethod == "INCIDENT_PENDING")
            {
                schedule.CheckOutTime = VietnamTime.Normalize(dto.RequestedCheckOutTime)!.Value;
                _scheduleRepository.Update(schedule);
            }
            else if (request.RequestType == ScheduleRequestType.Overtime)
            {
                int requestedOtMinutes = dto.RequestedOvertimeMinutes ?? CalculateExtraMinutesOutsideShift(schedule);
                await ValidateDailyWorkAndOvertimeLimitAsync(schedule, requestedOtMinutes, request.Id, cancellationToken);
            }
        }

        request.Reason = dto.Reason.Trim();
        request.EvidenceImageUrls = await ResolveEvidenceImagesAsync(request.ScheduleId, dto, cancellationToken);
        request.LeaveType = request.RequestType == ScheduleRequestType.LeaveRequest ? dto.LeaveType : null;
        request.IsPaidLeave = request.RequestType == ScheduleRequestType.LeaveRequest && dto.IsPaidLeaveRequested;
        request.RequestedCheckInTime = request.RequestType == ScheduleRequestType.CheckInIncident ? VietnamTime.Normalize(dto.RequestedCheckInTime) : null;
        request.RequestedCheckOutTime = request.RequestType == ScheduleRequestType.CheckOutIncident ? VietnamTime.Normalize(dto.RequestedCheckOutTime) : null;
        request.RequestedOvertimeMinutes = request.RequestType == ScheduleRequestType.Overtime ? dto.RequestedOvertimeMinutes : null;

        _approvalRepository.Update(request);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        ScheduleApprovalRequest? updated = await _approvalRepository.GetByIdWithDetailsAsync(request.Id, cancellationToken);
        return MapToDto(updated ?? request);
    }

    public async Task<bool> DeleteRequestAsync(
        Guid requestId,
        string currentUserId,
        bool isOwnerOrAdmin,
        CancellationToken cancellationToken = default)
    {
        ScheduleApprovalRequest request = await LoadModifiablePendingRequestAsync(
            requestId, currentUserId, isOwnerOrAdmin, "xóa", cancellationToken);
        EmployeeSchedule? schedule = request.Schedule;

        if (schedule != null)
        {
            if (request.RequestType == ScheduleRequestType.CheckInIncident && schedule.CheckInMethod == "INCIDENT_PENDING")
            {
                schedule.CheckInTime = null;
                schedule.CheckInMethod = null;
                schedule.LateMinutes = 0;
                if (schedule.Status == ScheduleStatus.InProgress)
                {
                    schedule.Status = ScheduleStatus.Published;
                }
                _scheduleRepository.Update(schedule);
            }
            else if (request.RequestType == ScheduleRequestType.CheckOutIncident && schedule.CheckOutMethod == "INCIDENT_PENDING")
            {
                schedule.CheckOutTime = null;
                schedule.CheckOutMethod = null;
                _scheduleRepository.Update(schedule);
            }
        }

        _approvalRepository.Delete(request);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }

    // ─── 4. Kiểm tra điều kiện & tính toán giờ công ─────────────────────────

    private async Task<ScheduleApprovalRequest> LoadModifiablePendingRequestAsync(
        Guid requestId,
        string currentUserId,
        bool isOwnerOrAdmin,
        string actionLabel,
        CancellationToken cancellationToken)
    {
        ScheduleApprovalRequest? request = await _approvalRepository.GetByIdWithDetailsAsync(requestId, cancellationToken);
        if (request == null)
        {
            throw new KeyNotFoundException("Không tìm thấy phiếu yêu cầu.");
        }

        if (request.Status != ScheduleApprovalStatus.Pending)
        {
            throw new InvalidOperationException($"Chỉ có thể {actionLabel} phiếu yêu cầu đang ở trạng thái chờ duyệt.");
        }

        EmployeeSchedule? schedule = request.Schedule
            ?? await _scheduleRepository.GetByIdAsync(request.ScheduleId, cancellationToken);
        if (schedule != null)
        {
            request.Schedule = schedule;
            await EnsureScheduleNotLockedByPaidPayslipAsync(schedule, cancellationToken);
        }

        if (!isOwnerOrAdmin)
        {
            Employee? currentEmployee = await ResolveEmployeeAsync(currentUserId, cancellationToken);
            if (currentEmployee == null || currentEmployee.Id != request.EmployeeId)
            {
                throw new UnauthorizedAccessException($"Bạn chỉ được phép {actionLabel} phiếu yêu cầu của chính mình.");
            }
        }

        return request;
    }

    private static void ValidateRequestCompatibility(
        EmployeeSchedule schedule,
        IReadOnlyList<ScheduleApprovalRequest> existingRequests,
        ScheduleRequestType targetType)
    {
        List<ScheduleApprovalRequest> pendingRequests = existingRequests
            .Where(r => !r.IsDeleted && r.Status == ScheduleApprovalStatus.Pending)
            .ToList();
        List<ScheduleApprovalRequest> approvedRequests = existingRequests
            .Where(r => !r.IsDeleted && r.Status == ScheduleApprovalStatus.Approved)
            .ToList();

        if (pendingRequests.Any(r => r.RequestType == targetType))
        {
            throw new InvalidOperationException("Đã có yêu cầu cùng loại đang chờ phê duyệt cho ca làm này.");
        }

        if (schedule.Status == ScheduleStatus.Cancelled)
        {
            throw new InvalidOperationException("Không thể gửi yêu cầu cho ca làm việc đã hủy.");
        }

        bool hasActiveLeave = schedule.Status == ScheduleStatus.OnLeave
            || pendingRequests.Any(r => r.RequestType == ScheduleRequestType.LeaveRequest)
            || approvedRequests.Any(r => r.RequestType == ScheduleRequestType.LeaveRequest);

        if (hasActiveLeave)
        {
            throw new InvalidOperationException("Ca làm việc đã có đơn xin nghỉ hoặc đã nghỉ, không thể gửi thêm yêu cầu khác.");
        }

        if (pendingRequests.Any(r => r.RequestType == ScheduleRequestType.ShiftSwap) && targetType != ScheduleRequestType.ShiftSwap)
        {
            throw new InvalidOperationException("Ca làm việc đang có đơn đổi ca chờ duyệt, không thể gửi thêm yêu cầu khác.");
        }

        bool hasStartedOrEnded = schedule.Status == ScheduleStatus.Completed
            || schedule.Status == ScheduleStatus.InProgress
            || schedule.CheckInTime.HasValue;

        switch (targetType)
        {
            case ScheduleRequestType.LeaveRequest:
                if (hasStartedOrEnded)
                {
                    throw new InvalidOperationException("Không thể xin nghỉ cho ca đã chấm công, đang làm việc hoặc đã kết thúc.");
                }
                if (pendingRequests.Any(r => r.RequestType != ScheduleRequestType.LeaveRequest))
                {
                    throw new InvalidOperationException("Ca làm việc đang có đơn làm thêm giờ, đổi ca hoặc sự cố chờ duyệt, không thể xin nghỉ.");
                }
                break;

            case ScheduleRequestType.ShiftSwap:
                if (hasStartedOrEnded)
                {
                    throw new InvalidOperationException("Chỉ có thể xin đổi ca khi ca chưa bắt đầu và chưa chấm công.");
                }
                if (pendingRequests.Any(r => r.RequestType != ScheduleRequestType.ShiftSwap))
                {
                    throw new InvalidOperationException("Ca làm việc đang có đơn khác chờ duyệt, không thể xin đổi ca.");
                }
                break;

            case ScheduleRequestType.CheckInIncident:
                if (approvedRequests.Any(r => r.RequestType == ScheduleRequestType.CheckInIncident))
                {
                    throw new InvalidOperationException("Sự cố Check-in của ca làm việc này đã được duyệt.");
                }
                if (existingRequests.Any(r => r.Status == ScheduleApprovalStatus.Rejected && r.RequestType == ScheduleRequestType.CheckInIncident))
                {
                    throw new InvalidOperationException("Yêu cầu Vào ca của ca làm việc này đã bị từ chối. Vui lòng liên hệ Chủ cửa hàng nếu cần điều chỉnh.");
                }
                break;

            case ScheduleRequestType.CheckOutIncident:
                if (approvedRequests.Any(r => r.RequestType == ScheduleRequestType.CheckOutIncident))
                {
                    throw new InvalidOperationException("Sự cố Check-out của ca làm việc này đã được duyệt.");
                }
                if (existingRequests.Any(r => r.Status == ScheduleApprovalStatus.Rejected && r.RequestType == ScheduleRequestType.CheckOutIncident))
                {
                    throw new InvalidOperationException("Yêu cầu Ra ca của ca làm việc này đã bị từ chối. Vui lòng liên hệ Chủ cửa hàng nếu cần điều chỉnh.");
                }
                break;
        }
    }

    private async Task ValidateDailyWorkAndOvertimeLimitAsync(
        EmployeeSchedule targetSchedule,
        int additionalOvertimeMinutes,
        Guid? excludeRequestId,
        CancellationToken cancellationToken)
    {
        if (additionalOvertimeMinutes <= 0)
        {
            return;
        }

        IReadOnlyList<EmployeeSchedule> daySchedules = await _scheduleRepository.GetByEmployeeAndDateRangeAsync(
            targetSchedule.EmployeeId,
            targetSchedule.WorkDate.Date,
            targetSchedule.WorkDate.Date,
            cancellationToken);

        List<EmployeeSchedule> activeDaySchedules = daySchedules
            .Where(s => !s.IsLeave && s.Status != ScheduleStatus.OnLeave && s.Status != ScheduleStatus.Cancelled)
            .ToList();

        if (!activeDaySchedules.Any(s => s.Id == targetSchedule.Id))
        {
            activeDaySchedules.Add(targetSchedule);
        }

        decimal totalPlannedHours = activeDaySchedules.Sum(GetSchedulePlannedHours);
        int existingApprovedOtMinutes = activeDaySchedules.Sum(s => s.OvertimeMinutes);
        decimal totalHoursWithOt = totalPlannedHours + ((existingApprovedOtMinutes + additionalOvertimeMinutes) / 60m);

        if (totalHoursWithOt > MaxDailyWorkAndOtHours)
        {
            throw new InvalidOperationException(
                $"Tổng giờ làm việc và làm thêm giờ (OT) trong ngày {targetSchedule.WorkDate:dd/MM/yyyy} là {totalHoursWithOt:0.##}h, vượt quá giới hạn tối đa 12 giờ/ngày.");
        }
    }

    private async Task EnsureScheduleNotLockedByPaidPayslipAsync(
        EmployeeSchedule schedule,
        CancellationToken cancellationToken)
    {
        bool isLinkedPayslipPaidOrPartial = schedule.Payslip == null
            || schedule.Payslip.Status == PayslipStatus.Paid
            || schedule.Payslip.Status == PayslipStatus.Partial;

        if (schedule.PayslipId.HasValue && isLinkedPayslipPaidOrPartial)
        {
            throw new BusinessException(
                "PAYSLIP_LOCKED",
                "Ca làm việc đã bị khóa vì kỳ lương của nhân viên đã được thanh toán, không thể thực hiện thao tác.");
        }

        if (_payslipRepository == null)
        {
            return;
        }

        string periodMonth = schedule.WorkDate.ToString("yyyy-MM");
        Payslip? periodPayslip = await _payslipRepository.GetByEmployeeAndPeriodAsync(
            schedule.EmployeeId, periodMonth, cancellationToken);

        if (periodPayslip != null
            && (periodPayslip.Status == PayslipStatus.Paid || periodPayslip.Status == PayslipStatus.Partial))
        {
            throw new BusinessException(
                "PAYSLIP_LOCKED",
                $"Ca làm việc tháng {schedule.WorkDate:MM/yyyy} đã bị khóa vì phiếu lương của nhân viên đã được thanh toán, không thể gửi hoặc xử lý yêu cầu.");
        }
    }

    private async Task EnsureNoOpenPosShiftBeforeCheckOutAsync(
        EmployeeSchedule schedule,
        Employee? employee,
        CancellationToken cancellationToken)
    {
        if (_shiftRepository == null)
        {
            return;
        }

        ShiftZReport? activeShift = await _shiftRepository.GetActiveShiftAsync(schedule.BranchId, null, cancellationToken);
        if (activeShift == null)
        {
            return;
        }

        bool isShiftActive = activeShift.Status == ShiftState.Open || activeShift.Status == ShiftState.Closing;
        if (!isShiftActive)
        {
            return;
        }

        bool isSameSchedule = activeShift.OpenedScheduleId.HasValue
            && activeShift.OpenedScheduleId.Value == schedule.Id;

        bool isSameCashier = false;
        Employee? resolvedEmployee = employee ?? schedule.Employee;
        if (resolvedEmployee == null)
        {
            resolvedEmployee = await _employeeRepository.GetByIdAsync(schedule.EmployeeId, cancellationToken);
        }

        if (resolvedEmployee != null
            && !string.IsNullOrWhiteSpace(resolvedEmployee.UserId)
            && Guid.TryParse(resolvedEmployee.UserId, out Guid employeeUserGuid))
        {
            isSameCashier = activeShift.CashierUserId == employeeUserGuid;
        }

        if (isSameSchedule || isSameCashier)
        {
            throw new BusinessException(
                "POS_SHIFT_STILL_OPEN",
                $"Bạn đang có ca POS #{activeShift.ShiftCode} chưa chốt. Vui lòng hoàn tất chốt ca và bàn giao két tiền trước khi chấm công ra ca.");
        }
    }

    private static DateTime GetPlannedStartDateTime(EmployeeSchedule schedule)
    {
        return schedule.WorkDate.Date.Add(schedule.PlannedStartTime);
    }

    private static DateTime GetPlannedEndDateTime(EmployeeSchedule schedule)
    {
        DateTime workDate = schedule.WorkDate.Date;
        bool isNextDay = schedule.IsCheckInNextDay || schedule.PlannedEndTime < schedule.PlannedStartTime;
        if (isNextDay)
        {
            return workDate.AddDays(1).Add(schedule.PlannedEndTime);
        }

        return workDate.Add(schedule.PlannedEndTime);
    }

    private static int CalculateLateMinutes(EmployeeSchedule schedule, DateTime checkInTime)
    {
        DateTime shiftStart = schedule.WorkDate.Date + schedule.PlannedStartTime;
        if (checkInTime > shiftStart)
        {
            return (int)(checkInTime - shiftStart).TotalMinutes;
        }

        return 0;
    }

    private static int CalculateEarlyLeaveMinutes(EmployeeSchedule schedule, DateTime checkOutTime)
    {
        DateTime shiftEnd = GetPlannedEndDateTime(schedule);
        if (checkOutTime < shiftEnd)
        {
            return (int)(shiftEnd - checkOutTime).TotalMinutes;
        }

        return 0;
    }

    private static decimal CalculateClampedInShiftHours(EmployeeSchedule schedule)
    {
        if (!schedule.CheckInTime.HasValue || !schedule.CheckOutTime.HasValue)
        {
            return 0m;
        }

        if (schedule.PlannedStartTime == TimeSpan.Zero && schedule.PlannedEndTime == TimeSpan.Zero)
        {
            decimal rawHours = (decimal)(schedule.CheckOutTime.Value - schedule.CheckInTime.Value).TotalHours;
            return Math.Max(0m, Math.Round(rawHours, 2));
        }

        DateTime plannedStart = GetPlannedStartDateTime(schedule);
        DateTime plannedEnd = GetPlannedEndDateTime(schedule);
        DateTime effectiveStart = schedule.CheckInTime.Value < plannedStart
            ? plannedStart
            : schedule.CheckInTime.Value;
        DateTime effectiveEnd = schedule.CheckOutTime.Value > plannedEnd
            ? plannedEnd
            : schedule.CheckOutTime.Value;
        int inShiftMinutes = Math.Max(0, (int)(effectiveEnd - effectiveStart).TotalMinutes);
        return Math.Round((decimal)inShiftMinutes / 60m, 2);
    }

    private static int CalculateExtraMinutesOutsideShift(EmployeeSchedule schedule)
    {
        if (!schedule.CheckInTime.HasValue || !schedule.CheckOutTime.HasValue)
        {
            return 0;
        }

        if (schedule.PlannedStartTime == TimeSpan.Zero && schedule.PlannedEndTime == TimeSpan.Zero)
        {
            return 0;
        }

        DateTime plannedStart = GetPlannedStartDateTime(schedule);
        DateTime plannedEnd = GetPlannedEndDateTime(schedule);

        int earlyExtraMinutes = 0;
        if (schedule.CheckInTime.Value < plannedStart)
        {
            earlyExtraMinutes = Math.Max(0, (int)(plannedStart - schedule.CheckInTime.Value).TotalMinutes);
        }

        int lateExtraMinutes = 0;
        if (schedule.CheckOutTime.Value > plannedEnd)
        {
            lateExtraMinutes = Math.Max(0, (int)(schedule.CheckOutTime.Value - plannedEnd).TotalMinutes);
        }

        return earlyExtraMinutes + lateExtraMinutes;
    }

    private static decimal GetSchedulePlannedHours(EmployeeSchedule schedule)
    {
        if (schedule.PlannedStartTime != TimeSpan.Zero || schedule.PlannedEndTime != TimeSpan.Zero)
        {
            bool isNextDay = schedule.IsCheckInNextDay || schedule.PlannedEndTime < schedule.PlannedStartTime;
            TimeSpan duration = isNextDay
                ? (TimeSpan.FromHours(24) - schedule.PlannedStartTime) + schedule.PlannedEndTime
                : schedule.PlannedEndTime - schedule.PlannedStartTime;
            decimal plannedHours = Math.Round((decimal)duration.TotalHours, 2);
            if (plannedHours > 0m)
            {
                return plannedHours;
            }
        }

        return schedule.DurationHours > 0m ? schedule.DurationHours : 0m;
    }

    // ─── 5. Thông báo, ảnh minh chứng & ánh xạ DTO ──────────────────────────

    private Task<List<string>> ResolveEvidenceImagesAsync(
        Guid scheduleId,
        CreateScheduleApprovalRequestDto dto,
        CancellationToken cancellationToken)
    {
        var rawUrls = new List<string>();
        if (dto.EvidenceImageUrls != null)
        {
            foreach (string url in dto.EvidenceImageUrls)
            {
                if (!string.IsNullOrWhiteSpace(url))
                {
                    rawUrls.Add(url.Trim());
                }
            }
        }

        return CloudinaryDataUrlHelper.ResolveImageUrlsAsync(
            _cloudinaryService,
            rawUrls,
            EvidenceFolder,
            $"schedule-{scheduleId:N}",
            cancellationToken);
    }

    private async Task<Employee?> ResolveEmployeeAsync(string userId, CancellationToken cancellationToken)
    {
        Employee? employee = await _employeeRepository.GetByUserIdAsync(userId, cancellationToken);
        if (employee == null && Guid.TryParse(userId, out Guid empId))
        {
            employee = await _employeeRepository.GetByIdAsync(empId, cancellationToken);
        }

        return employee;
    }

    private static string GetRequestTypeLabel(ScheduleRequestType requestType)
    {
        switch (requestType)
        {
            case ScheduleRequestType.LeaveRequest:
                return "xin nghỉ";
            case ScheduleRequestType.ShiftSwap:
                return "đổi ca";
            case ScheduleRequestType.CheckInIncident:
                return "sự cố vào ca";
            case ScheduleRequestType.CheckOutIncident:
                return "sự cố ra ca";
            case ScheduleRequestType.Overtime:
                return "tăng ca (OT)";
            default:
                return "yêu cầu ca làm việc";
        }
    }

    private async Task NotifyRequestSubmittedSafeAsync(
        EmployeeSchedule schedule,
        ScheduleRequestType requestType,
        string employeeName,
        CancellationToken cancellationToken)
    {
        if (_notificationService == null)
        {
            return;
        }

        try
        {
            await _notificationService.NotifyTenantOwnersAsync(
                schedule.TenantId,
                "REQUEST_SUBMITTED",
                "Đơn yêu cầu ca làm việc mới",
                $"{employeeName} vừa gửi đơn {GetRequestTypeLabel(requestType)} ngày {schedule.WorkDate:dd/MM/yyyy}.",
                "/store-owner/employees/approval-requests",
                cancellationToken);
        }
        catch
        {
            // Không làm gián đoạn luồng gửi đơn
        }
    }

    private async Task NotifyRequestReviewedSafeAsync(
        ScheduleApprovalRequest request,
        EmployeeSchedule schedule,
        bool isApproved,
        CancellationToken cancellationToken)
    {
        if (_notificationService == null)
        {
            return;
        }

        try
        {
            Employee? emp = request.Employee ?? await _employeeRepository.GetByIdAsync(request.EmployeeId, cancellationToken);
            if (string.IsNullOrWhiteSpace(emp?.UserId))
            {
                return;
            }

            string typeLabel = GetRequestTypeLabel(request.RequestType);
            string title = isApproved ? "Đơn yêu cầu đã được duyệt" : "Đơn yêu cầu bị từ chối";
            string msg = isApproved
                ? $"Đơn {typeLabel} ngày {schedule.WorkDate:dd/MM/yyyy} của bạn đã được phê duyệt."
                : $"Đơn {typeLabel} ngày {schedule.WorkDate:dd/MM/yyyy} của bạn đã bị từ chối.";

            await _notificationService.CreateAndPushAsync(
                schedule.TenantId,
                new[] { emp.UserId },
                "REQUEST_REVIEWED",
                title,
                msg,
                "/employee/attendance",
                cancellationToken);
        }
        catch
        {
            // Không làm gián đoạn luồng duyệt đơn
        }
    }

    private static ScheduleApprovalRequestDto MapToDto(ScheduleApprovalRequest r)
    {
        return new ScheduleApprovalRequestDto(
            r.Id,
            r.ScheduleId,
            r.EmployeeId,
            r.Employee?.FullName ?? "Nhân viên",
            r.Employee?.EmployeeCode ?? string.Empty,
            r.BranchId,
            r.Schedule?.Branch?.Name,
            r.RequestType,
            r.Status,
            r.Reason,
            r.EvidenceImageUrls?.ToList() ?? new List<string>(),
            r.LeaveType,
            r.IsPaidLeave,
            r.RequestedCheckInTime,
            r.RequestedCheckOutTime,
            r.ApprovedCheckInTime,
            r.ApprovedCheckOutTime,
            r.RequestedOvertimeMinutes,
            r.ApprovedOvertimeMinutes,
            r.ReviewNote,
            r.ApprovedBy,
            r.ApprovedAt,
            r.CreatedAt,
            r.Schedule?.WorkDate ?? DateTime.MinValue,
            r.Schedule?.ShiftName ?? string.Empty,
            r.Schedule?.PlannedStartTime ?? TimeSpan.Zero,
            r.Schedule?.PlannedEndTime ?? TimeSpan.Zero
        );
    }
}
