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
    private readonly ICloudinaryService? _cloudinaryService;
    private readonly INotificationService? _notificationService;
    private readonly IShiftRepository? _shiftRepository;

    public ScheduleApprovalService(
        IScheduleApprovalRequestRepository approvalRepository,
        IScheduleRepository scheduleRepository,
        IEmployeeRepository employeeRepository,
        IUnitOfWork unitOfWork,
        ICloudinaryService? cloudinaryService = null,
        IPayslipRepository? payslipRepository = null,
        INotificationService? notificationService = null,
        IShiftRepository? shiftRepository = null)
    {
        _approvalRepository = approvalRepository;
        _scheduleRepository = scheduleRepository;
        _employeeRepository = employeeRepository;
        _unitOfWork = unitOfWork;
        _cloudinaryService = cloudinaryService;
        _payslipRepository = payslipRepository;
        _notificationService = notificationService;
        _shiftRepository = shiftRepository;
    }

    // ─── 1. Tạo & truy vấn phiếu yêu cầu ─────────────────────────────────────

    /// <summary>Tạo mới phiếu yêu cầu sự cố vào/ra ca hoặc tăng ca cho ca làm việc của nhân viên.</summary>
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
            await ValidateCreateCheckInIncidentAsync(schedule, currentEmployee, cancellationToken);

            // Tự động ghi nhận giờ vào theo UTC+7 để nhân viên đủ điều kiện mở phiên POS ngay lập tức (Phương án A)
            if (!schedule.CheckInTime.HasValue)
            {
                DateTime? requestedCheckInVn = VietnamTime.Normalize(dto.RequestedCheckInTime);
                schedule.CheckInTime = requestedCheckInVn ?? VnNow;
                schedule.CheckInMethod = "INCIDENT_PENDING";
                schedule.LateMinutes = CalculateLateMinutes(schedule, schedule.CheckInTime.Value);
            }

            if (schedule.Status == ScheduleStatus.Draft
                || schedule.Status == ScheduleStatus.Published)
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
            await ValidateOvertimeRequestAsync(schedule, requestedOtMinutes, null, cancellationToken);
        }

        List<string> imageUrls = await ResolveEvidenceImagesAsync(scheduleId, dto, cancellationToken);

        var request = new ScheduleApprovalRequest
        {
            ScheduleId = scheduleId,
            EmployeeId = schedule.EmployeeId,
            BranchId = schedule.BranchId,
            RequestType = dto.RequestType,
            Status = ScheduleApprovalStatus.Pending,
            Reason = (dto.Reason ?? string.Empty).Trim(),
            EvidenceImageUrls = imageUrls,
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

    /// <summary>Lấy danh sách phiếu yêu cầu thuộc một ca làm việc sau khi kiểm tra quyền truy cập.</summary>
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

    /// <summary>Lấy danh sách các phiếu yêu cầu đang ở trạng thái chờ phê duyệt theo chi nhánh và loại yêu cầu.</summary>
    public Task<PendingApprovalRequestsResponse> GetPendingRequestsAsync(
        Guid? branchId,
        ScheduleRequestType? requestType,
        CancellationToken cancellationToken = default)
    {
        return GetAllRequestsAsync(branchId, requestType, ScheduleApprovalStatus.Pending, null, cancellationToken);
    }

    /// <summary>Lấy danh sách phiếu yêu cầu theo chi nhánh, loại yêu cầu, trạng thái và ngày làm việc.</summary>
    public async Task<PendingApprovalRequestsResponse> GetAllRequestsAsync(
        Guid? branchId,
        ScheduleRequestType? requestType,
        ScheduleApprovalStatus? status,
        DateTime? workDate = null,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ScheduleApprovalRequest> items = await _approvalRepository.GetRequestsAsync(branchId, requestType, status, workDate, cancellationToken);
        List<ScheduleApprovalRequestDto> dtos = items.Select(MapToDto).ToList();
        return new PendingApprovalRequestsResponse(dtos.Count, dtos);
    }

    // ─── 2. Phê duyệt / từ chối phiếu yêu cầu ───────────────────────────────

    /// <summary>Phê duyệt hoặc từ chối phiếu yêu cầu, đồng thời cập nhật dữ liệu chấm công/OT trên ca làm việc.</summary>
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

                // X4: Chặn từ chối đơn vào ca nếu lịch này đã phát sinh ca bán hàng POS (kể cả đã chốt ca)
                if (_shiftRepository != null)
                {
                    IReadOnlyList<ShiftZReport>? linkedShifts = await _shiftRepository.GetShiftsByScheduleIdAsync(schedule.Id, cancellationToken);
                    ShiftZReport? existingShift = linkedShifts != null ? linkedShifts.FirstOrDefault() : null;
                    if (existingShift != null)
                    {
                        throw new BusinessException(
                            "CHECKIN_REQUEST_LOCKED_BY_SHIFT_HISTORY",
                            $"Không thể từ chối phiếu vào ca vì ca làm việc này đã phát sinh ca bán hàng POS #{existingShift.ShiftCode}.");
                    }
                }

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
                bool hasCompletedAttendance = schedule.CheckInTime.HasValue && schedule.CheckOutTime.HasValue;
                if (hasCompletedAttendance && extraOutsideMinutes <= 0)
                {
                    throw new BusinessException(
                        "NO_OVERTIME_OUTSIDE_SHIFT",
                        "Nhân viên không có thời gian làm thêm sau giờ kết thúc ca (0 phút) nên không thể duyệt OT. Vui lòng từ chối đơn.");
                }

                int overtimeMinutes;
                if (dto.ApprovedOvertimeMinutes.HasValue)
                {
                    overtimeMinutes = dto.ApprovedOvertimeMinutes.Value;
                }
                else if (request.RequestedOvertimeMinutes.HasValue)
                {
                    overtimeMinutes = request.RequestedOvertimeMinutes.Value;
                }
                else
                {
                    overtimeMinutes = extraOutsideMinutes;
                }

                if (overtimeMinutes < 0)
                {
                    overtimeMinutes = 0;
                }

                if (hasCompletedAttendance && overtimeMinutes > extraOutsideMinutes)
                {
                    overtimeMinutes = extraOutsideMinutes;
                }

                await ValidateOvertimeRequestAsync(schedule, overtimeMinutes, request.Id, cancellationToken);
                request.ApprovedOvertimeMinutes = overtimeMinutes;
                schedule.OvertimeMinutes += overtimeMinutes;
                if (string.IsNullOrWhiteSpace(schedule.ApprovalType))
                {
                    schedule.ApprovalType = "OVERTIME";
                }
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

    /// <summary>Chỉnh sửa nội dung phiếu yêu cầu đang chờ duyệt và đồng bộ lại thời gian vào/ra ca tạm nếu có.</summary>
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

        Employee? currentEmployeeForUpdate = isOwnerOrAdmin
            ? request.Employee
            : await ResolveEmployeeAsync(currentUserId, cancellationToken);

        await ValidateModifyOrCancelPendingCheckInAsync(
            request,
            schedule,
            currentEmployeeForUpdate,
            "chỉnh sửa",
            cancellationToken);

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
                await ValidateOvertimeRequestAsync(schedule, requestedOtMinutes, request.Id, cancellationToken);
            }
        }

        request.Reason = (dto.Reason ?? string.Empty).Trim();
        request.EvidenceImageUrls = await ResolveEvidenceImagesAsync(request.ScheduleId, dto, cancellationToken);
        request.RequestedCheckInTime = request.RequestType == ScheduleRequestType.CheckInIncident ? VietnamTime.Normalize(dto.RequestedCheckInTime) : null;
        request.RequestedCheckOutTime = request.RequestType == ScheduleRequestType.CheckOutIncident ? VietnamTime.Normalize(dto.RequestedCheckOutTime) : null;
        request.RequestedOvertimeMinutes = request.RequestType == ScheduleRequestType.Overtime ? dto.RequestedOvertimeMinutes : null;

        _approvalRepository.Update(request);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        ScheduleApprovalRequest? updated = await _approvalRepository.GetByIdWithDetailsAsync(request.Id, cancellationToken);
        return MapToDto(updated ?? request);
    }

    /// <summary>Hủy phiếu yêu cầu đang chờ duyệt, hoàn tác trạng thái chấm công tạm và lưu vết hủy.</summary>
    public async Task<bool> DeleteRequestAsync(
        Guid requestId,
        string currentUserId,
        bool isOwnerOrAdmin,
        CancellationToken cancellationToken = default)
    {
        ScheduleApprovalRequest request = await LoadModifiablePendingRequestAsync(
            requestId, currentUserId, isOwnerOrAdmin, "hủy", cancellationToken);
        EmployeeSchedule? schedule = request.Schedule;
        Employee? currentEmployee = isOwnerOrAdmin
            ? request.Employee
            : await ResolveEmployeeAsync(currentUserId, cancellationToken);

        await ValidateModifyOrCancelPendingCheckInAsync(
            request,
            schedule,
            currentEmployee,
            "hủy",
            cancellationToken);

        if (schedule != null)
        {
            if (request.RequestType == ScheduleRequestType.CheckInIncident
                && string.Equals(schedule.CheckInMethod, "INCIDENT_PENDING", StringComparison.OrdinalIgnoreCase))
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
            else if (request.RequestType == ScheduleRequestType.CheckOutIncident
                && string.Equals(schedule.CheckOutMethod, "INCIDENT_PENDING", StringComparison.OrdinalIgnoreCase))
            {
                schedule.CheckOutTime = null;
                schedule.CheckOutMethod = null;
                _scheduleRepository.Update(schedule);
            }
        }

        // Bảo toàn lịch sử audit bằng trạng thái Cancelled thay vì xóa cứng bản ghi
        request.Status = ScheduleApprovalStatus.Cancelled;
        request.ApprovedBy = currentUserId;
        request.ApprovedAt = VnNow;
        request.ReviewNote = isOwnerOrAdmin
            ? "Quản lý hủy phiếu yêu cầu khi đang chờ duyệt."
            : "Nhân viên tự hủy phiếu yêu cầu khi chưa được duyệt.";

        _approvalRepository.Update(request);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }

    // ─── 4. Kiểm tra điều kiện & tính toán giờ công ─────────────────────────

    /// <summary>Tải phiếu yêu cầu đang chờ duyệt kèm kiểm tra khóa kỳ lương và quyền chỉnh sửa/hủy.</summary>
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

    /// <summary>Kiểm tra tính hợp lệ của loại yêu cầu mới dựa trên trạng thái ca và các phiếu đã tồn tại.</summary>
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

        if (schedule.IsLeave)
        {
            throw new InvalidOperationException("Ca làm việc đang ở trạng thái nghỉ, không thể gửi yêu cầu.");
        }

        switch (targetType)
        {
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

    /// <summary>Kiểm tra tổng giờ làm kế hoạch và giờ OT (đã duyệt, đang chờ và mới gửi) không vượt 12 giờ/ngày.</summary>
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
            .Where(s => !s.IsLeave && s.Status != ScheduleStatus.Cancelled)
            .ToList();

        if (!activeDaySchedules.Any(s => s.Id == targetSchedule.Id))
        {
            activeDaySchedules.Add(targetSchedule);
        }

        decimal totalPlannedHours = 0m;
        int existingApprovedOtMinutes = 0;
        foreach (EmployeeSchedule s in activeDaySchedules)
        {
            bool isOvertimeShift = string.Equals(s.ApprovalType, "OVERTIME_SHIFT", StringComparison.OrdinalIgnoreCase);
            if (isOvertimeShift && s.OvertimeMinutes > 0)
            {
                // Ca OVERTIME_SHIFT đã quy đổi toàn bộ giờ vào OvertimeMinutes nên không cộng trùng vào totalPlannedHours
                existingApprovedOtMinutes += s.OvertimeMinutes;
            }
            else
            {
                totalPlannedHours += GetSchedulePlannedHours(s);
                existingApprovedOtMinutes += s.OvertimeMinutes;
            }
        }

        int existingPendingOtMinutes = 0;
        IReadOnlyList<ScheduleApprovalRequest> pendingOtRequests =
            await _approvalRepository.GetPendingOvertimeRequestsForEmployeeDateAsync(
                targetSchedule.EmployeeId,
                targetSchedule.WorkDate.Date,
                cancellationToken);

        if (pendingOtRequests != null)
        {
            foreach (ScheduleApprovalRequest pendingOt in pendingOtRequests)
            {
                if (excludeRequestId.HasValue && pendingOt.Id == excludeRequestId.Value)
                {
                    continue;
                }

                int pendingMinutes = pendingOt.RequestedOvertimeMinutes
                    ?? (pendingOt.Schedule != null ? CalculateExtraMinutesOutsideShift(pendingOt.Schedule) : 0);
                if (pendingMinutes > 0)
                {
                    existingPendingOtMinutes += pendingMinutes;
                }
            }
        }

        decimal totalHoursWithOt = totalPlannedHours + ((existingApprovedOtMinutes + existingPendingOtMinutes + additionalOvertimeMinutes) / 60m);

        if (totalHoursWithOt > MaxDailyWorkAndOtHours)
        {
            throw new InvalidOperationException(
                $"Tổng giờ làm việc và làm thêm giờ (OT) trong ngày {targetSchedule.WorkDate:dd/MM/yyyy} là {totalHoursWithOt:0.##}h, vượt quá giới hạn tối đa 12 giờ/ngày.");
        }
    }

    /// <summary>Kiểm tra nhân viên chưa có ca POS đang mở hoặc lịch sử ca POS trước khi tạo yêu cầu vào ca.</summary>
    private async Task ValidateCreateCheckInIncidentAsync(
        EmployeeSchedule schedule,
        Employee? currentEmployee,
        CancellationToken cancellationToken)
    {
        if (_shiftRepository == null)
        {
            return;
        }

        Guid? employeeUserGuid = ResolveEmployeeUserGuid(schedule, currentEmployee);
        if (employeeUserGuid.HasValue)
        {
            ShiftZReport? activeShift = await _shiftRepository.GetActiveShiftAsync(
                schedule.BranchId,
                tillId: null,
                cashierUserId: employeeUserGuid.Value,
                cancellationToken: cancellationToken);

            if (activeShift != null)
            {
                throw new BusinessException(
                    "POS_SHIFT_ALREADY_OPEN",
                    $"Bạn đang có ca bán hàng '{activeShift.ShiftCode}' chưa chốt tại chi nhánh này. Vui lòng chốt ca POS trước khi gửi yêu cầu vào ca mới.");
            }
        }

        IReadOnlyList<ShiftZReport> linkedShifts = await _shiftRepository.GetShiftsByScheduleIdAsync(
            schedule.Id,
            cancellationToken);

        if (linkedShifts != null && linkedShifts.Count > 0)
        {
            ShiftZReport latestShift = linkedShifts[0];
            throw new BusinessException(
                "SCHEDULE_ALREADY_HAS_POS_SHIFT",
                $"Ca làm việc này đã phát sinh phiên bán hàng POS '{latestShift.ShiftCode}'. Không thể tạo lại phiếu yêu cầu vào ca; vui lòng liên hệ Chủ cửa hàng nếu cần điều chỉnh.");
        }
    }

    /// <summary>Chặn chỉnh sửa hoặc hủy phiếu yêu cầu vào ca nếu lịch đã phát sinh hoặc đang mở ca bán hàng POS.</summary>
    private async Task ValidateModifyOrCancelPendingCheckInAsync(
        ScheduleApprovalRequest request,
        EmployeeSchedule? schedule,
        Employee? currentEmployee,
        string actionVerb,
        CancellationToken cancellationToken)
    {
        if (request.RequestType != ScheduleRequestType.CheckInIncident || schedule == null || _shiftRepository == null)
        {
            return;
        }

        Guid? employeeUserGuid = ResolveEmployeeUserGuid(schedule, currentEmployee ?? request.Employee);
        if (employeeUserGuid.HasValue)
        {
            ShiftZReport? activeShift = await _shiftRepository.GetActiveShiftAsync(
                schedule.BranchId,
                tillId: null,
                cashierUserId: employeeUserGuid.Value,
                cancellationToken: cancellationToken);

            if (activeShift != null && activeShift.OpenedScheduleId == schedule.Id)
            {
                throw new BusinessException(
                    "CHECKIN_REQUEST_LOCKED_BY_OPEN_SHIFT",
                    $"Không thể {actionVerb} phiếu yêu cầu vào ca vì bạn đang mở ca bán hàng '{activeShift.ShiftCode}' từ phiếu này. Vui lòng liên hệ Chủ cửa hàng để xử lý.");
            }
        }

        IReadOnlyList<ShiftZReport> linkedShifts = await _shiftRepository.GetShiftsByScheduleIdAsync(
            schedule.Id,
            cancellationToken);

        if (linkedShifts != null && linkedShifts.Count > 0)
        {
            ShiftZReport latestShift = linkedShifts[0];
            throw new BusinessException(
                "CHECKIN_REQUEST_LOCKED_BY_SHIFT_HISTORY",
                $"Không thể {actionVerb} phiếu yêu cầu vào ca vì ca làm việc này đã phát sinh phiên bán hàng POS '{latestShift.ShiftCode}'. Phiếu phải được giữ lại để Chủ cửa hàng đối soát và phê duyệt.");
        }
    }

    /// <summary>Kiểm tra điều kiện gửi hoặc duyệt đơn OT (không phải OVERTIME_SHIFT, đã check-in, số phút hợp lệ và không vượt trần).</summary>
    private async Task ValidateOvertimeRequestAsync(
        EmployeeSchedule schedule,
        int requestedOrApprovedMinutes,
        Guid? excludeRequestId,
        CancellationToken cancellationToken)
    {
        if (string.Equals(schedule.ApprovalType, "OVERTIME_SHIFT", StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException(
                "OVERTIME_NOT_ALLOWED_ON_OVERTIME_SHIFT",
                "Ca làm việc này đã được phân công là ca tăng ca (OVERTIME_SHIFT). Không thể gửi thêm đơn tăng ca trùng lặp.");
        }

        if (!schedule.CheckInTime.HasValue)
        {
            throw new BusinessException(
                "OVERTIME_REQUIRES_CHECKIN",
                "Bạn chưa ghi nhận giờ vào ca nên chưa thể gửi yêu cầu tăng ca (OT).");
        }

        if (requestedOrApprovedMinutes <= 0)
        {
            throw new BusinessException(
                "INVALID_OVERTIME_MINUTES",
                "Số phút tăng ca (OT) phải lớn hơn 0 phút.");
        }

        await ValidateNoOverlapWithNextScheduleAsync(schedule, requestedOrApprovedMinutes, cancellationToken);
        await ValidateDailyWorkAndOvertimeLimitAsync(schedule, requestedOrApprovedMinutes, excludeRequestId, cancellationToken);
    }

    /// <summary>Kiểm tra thời gian tăng ca dự kiến không chồng lấn với giờ bắt đầu của ca làm việc kế tiếp.</summary>
    private async Task ValidateNoOverlapWithNextScheduleAsync(
        EmployeeSchedule targetSchedule,
        int additionalOvertimeMinutes,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<EmployeeSchedule> candidateSchedules = await _scheduleRepository.GetByEmployeeAndDateRangeAsync(
            targetSchedule.EmployeeId,
            targetSchedule.WorkDate.Date,
            targetSchedule.WorkDate.Date.AddDays(1),
            cancellationToken);

        if (candidateSchedules == null || candidateSchedules.Count == 0)
        {
            return;
        }

        DateTime workDate = DateTime.SpecifyKind(targetSchedule.WorkDate.Date, DateTimeKind.Unspecified);
        DateTime targetPlannedEnd;
        if (targetSchedule.PlannedEndTime <= targetSchedule.PlannedStartTime)
        {
            targetPlannedEnd = workDate.AddDays(1).Add(targetSchedule.PlannedEndTime);
        }
        else
        {
            targetPlannedEnd = workDate.Add(targetSchedule.PlannedEndTime);
        }
        DateTime projectedOtEnd = targetPlannedEnd.AddMinutes(Math.Max(0, targetSchedule.OvertimeMinutes) + additionalOvertimeMinutes);

        foreach (EmployeeSchedule other in candidateSchedules)
        {
            if (other.Id == targetSchedule.Id
                || other.IsLeave
                || other.Status == ScheduleStatus.Cancelled)
            {
                continue;
            }

            DateTime otherDate = DateTime.SpecifyKind(other.WorkDate.Date, DateTimeKind.Unspecified);
            DateTime otherStart = otherDate.Add(other.PlannedStartTime);
            if (otherStart >= targetPlannedEnd && otherStart < projectedOtEnd)
            {
                throw new BusinessException(
                    "OVERTIME_OVERLAPS_NEXT_SCHEDULE",
                    $"Thời gian tăng ca (đến {projectedOtEnd:HH:mm}) bị chồng lấn với ca '{other.ShiftName}' (bắt đầu lúc {otherStart:HH:mm}). Vui lòng giảm số phút OT.");
            }
        }
    }

    /// <summary>Trích xuất UserId dạng Guid từ thông tin nhân viên hoặc lịch làm việc.</summary>
    private static Guid? ResolveEmployeeUserGuid(EmployeeSchedule schedule, Employee? employee)
    {
        string? rawUserId = employee?.UserId ?? schedule.Employee?.UserId;
        if (!string.IsNullOrWhiteSpace(rawUserId) && Guid.TryParse(rawUserId, out Guid parsedUserId))
        {
            return parsedUserId;
        }

        return null;
    }

    /// <summary>Chặn thao tác trên phiếu yêu cầu nếu ca làm việc thuộc kỳ lương đã được thanh toán.</summary>
    private async Task EnsureScheduleNotLockedByPaidPayslipAsync(
        EmployeeSchedule schedule,
        CancellationToken cancellationToken)
    {
        bool isLinkedPayslipPaid = schedule.Payslip == null
            || schedule.Payslip.Status == PayslipStatus.Paid;

        if (schedule.PayslipId.HasValue && isLinkedPayslipPaid)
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
            && periodPayslip.Status == PayslipStatus.Paid)
        {
            throw new BusinessException(
                "PAYSLIP_LOCKED",
                $"Ca làm việc tháng {schedule.WorkDate:MM/yyyy} đã bị khóa vì phiếu lương của nhân viên đã được thanh toán, không thể gửi hoặc xử lý yêu cầu.");
        }
    }

    /// <summary>Đảm bảo không còn ca POS đang mở gắn với lịch hoặc thu ngân trước khi thao tác check-out/từ chối vào ca.</summary>
    private async Task EnsureNoOpenPosShiftBeforeCheckOutAsync(
        EmployeeSchedule schedule,
        Employee? employee,
        CancellationToken cancellationToken)
    {
        if (_shiftRepository == null)
        {
            return;
        }

        IReadOnlyList<ShiftZReport>? scheduleShifts = await _shiftRepository.GetShiftsByScheduleIdAsync(schedule.Id, cancellationToken);
        if (scheduleShifts != null)
        {
            ShiftZReport? openShiftForSchedule = scheduleShifts.FirstOrDefault(s =>
                s.Status == ShiftState.Open || s.Status == ShiftState.Closing);
            if (openShiftForSchedule != null)
            {
                throw new BusinessException(
                    "POS_SHIFT_STILL_OPEN",
                    $"Bạn đang có ca POS #{openShiftForSchedule.ShiftCode} chưa chốt. Vui lòng hoàn tất chốt ca và bàn giao két tiền trước khi chấm công ra ca.");
            }
        }

        Employee? resolvedEmployee = employee ?? schedule.Employee;
        if (resolvedEmployee == null)
        {
            resolvedEmployee = await _employeeRepository.GetByIdAsync(schedule.EmployeeId, cancellationToken);
        }

        Guid? employeeUserGuid = null;
        if (resolvedEmployee != null
            && !string.IsNullOrWhiteSpace(resolvedEmployee.UserId)
            && Guid.TryParse(resolvedEmployee.UserId, out Guid parsedUserGuid))
        {
            employeeUserGuid = parsedUserGuid;
        }

        ShiftZReport? activeShift = await _shiftRepository.GetActiveShiftAsync(
            schedule.BranchId,
            tillId: null,
            cashierUserId: employeeUserGuid,
            cancellationToken: cancellationToken);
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
        bool isSameCashier = employeeUserGuid.HasValue && activeShift.CashierUserId == employeeUserGuid.Value;

        if (isSameSchedule || isSameCashier)
        {
            throw new BusinessException(
                "POS_SHIFT_STILL_OPEN",
                $"Bạn đang có ca POS #{activeShift.ShiftCode} chưa chốt. Vui lòng hoàn tất chốt ca và bàn giao két tiền trước khi chấm công ra ca.");
        }
    }

    /// <summary>Lấy mốc thời gian bắt đầu ca kế hoạch theo ngày làm việc.</summary>
    private static DateTime GetPlannedStartDateTime(EmployeeSchedule schedule)
    {
        return schedule.WorkDate.Date.Add(schedule.PlannedStartTime);
    }

    /// <summary>Lấy mốc thời gian kết thúc ca kế hoạch, có xử lý trường hợp ca qua đêm.</summary>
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

    /// <summary>Tính số phút đi muộn so với giờ bắt đầu ca kế hoạch.</summary>
    private static int CalculateLateMinutes(EmployeeSchedule schedule, DateTime checkInTime)
    {
        DateTime shiftStart = schedule.WorkDate.Date + schedule.PlannedStartTime;
        if (checkInTime > shiftStart)
        {
            return (int)(checkInTime - shiftStart).TotalMinutes;
        }

        return 0;
    }

    /// <summary>Tính số phút về sớm so với giờ kết thúc ca kế hoạch.</summary>
    private static int CalculateEarlyLeaveMinutes(EmployeeSchedule schedule, DateTime checkOutTime)
    {
        DateTime shiftEnd = GetPlannedEndDateTime(schedule);
        if (checkOutTime < shiftEnd)
        {
            return (int)(shiftEnd - checkOutTime).TotalMinutes;
        }

        return 0;
    }

    /// <summary>Tính số giờ làm thực tế được giới hạn trong khung giờ ca kế hoạch.</summary>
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

    /// <summary>
    /// Tính số phút làm thêm thực tế SAU giờ kết thúc ca kế hoạch (OT kéo dài sau ca đang trực).
    /// OT trước ca / nguyên buổi được phân công riêng bằng ca OVERTIME_SHIFT do Chủ cửa hàng tạo.
    /// </summary>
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

        DateTime plannedEnd = GetPlannedEndDateTime(schedule);
        if (schedule.CheckOutTime.Value > plannedEnd)
        {
            return Math.Max(0, (int)(schedule.CheckOutTime.Value - plannedEnd).TotalMinutes);
        }

        return 0;
    }

    /// <summary>Tính số giờ kế hoạch của một ca làm việc từ giờ bắt đầu/kết thúc hoặc DurationHours.</summary>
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

    /// <summary>Chuẩn hóa danh sách ảnh minh chứng và tải ảnh DataURL lên Cloudinary nếu cần.</summary>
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

    /// <summary>Tìm hồ sơ nhân viên theo UserId hoặc EmployeeId dạng Guid.</summary>
    private async Task<Employee?> ResolveEmployeeAsync(string userId, CancellationToken cancellationToken)
    {
        Employee? employee = await _employeeRepository.GetByUserIdAsync(userId, cancellationToken);
        if (employee == null && Guid.TryParse(userId, out Guid empId))
        {
            employee = await _employeeRepository.GetByIdAsync(empId, cancellationToken);
        }

        return employee;
    }

    /// <summary>Trả về tên hiển thị tiếng Việt tương ứng với loại yêu cầu ca làm việc.</summary>
    private static string GetRequestTypeLabel(ScheduleRequestType requestType)
    {
        switch (requestType)
        {
            case ScheduleRequestType.CheckInIncident:
                return "yêu cầu vào ca";
            case ScheduleRequestType.CheckOutIncident:
                return "yêu cầu ra ca";
            case ScheduleRequestType.Overtime:
                return "tăng ca (OT)";
            default:
                return "yêu cầu ca làm việc";
        }
    }

    /// <summary>Gửi thông báo cho Chủ cửa hàng khi có nhân viên gửi đơn yêu cầu mới (bỏ qua nếu lỗi gửi).</summary>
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

    /// <summary>Gửi thông báo kết quả duyệt hoặc từ chối đơn yêu cầu tới nhân viên (bỏ qua nếu lỗi gửi).</summary>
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

    /// <summary>Chuyển đổi thực thể ScheduleApprovalRequest sang DTO trả về cho API.</summary>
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
