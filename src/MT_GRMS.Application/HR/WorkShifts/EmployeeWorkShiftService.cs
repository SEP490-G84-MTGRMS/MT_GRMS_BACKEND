using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.HR.Employees;
using MT_GRMS.Application.HR.Schedules;
using MT_GRMS.Application.HR.Schedules.Dtos;
using MT_GRMS.Application.HR.WorkShifts.Dtos;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Application.PosShifts;
using MT_GRMS.Application.PosShifts.Dtos;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.HR.WorkShifts;

public class EmployeeWorkShiftService : IEmployeeWorkShiftService
{
    private const int ShiftEarlyOpenMinutes = 30;
    private const int ShiftEndGraceMinutes = 15;
    private const decimal DiscrepancyReasonThreshold = 1000m;
    private const decimal MaxCashAmount = 999_999_999_999m;
    private const string DefaultTillName = "Két quầy chính";

    private readonly IShiftRepository _shiftRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext _tenantContext;
    private readonly IEmployeeRepository _employeeRepository;
    private readonly IScheduleRepository _scheduleRepository;
    private readonly ICashbookService? _cashbookService;
    private readonly INotificationService? _notificationService;
    private readonly IScheduleApprovalRequestRepository? _approvalRequestRepository;
    private readonly Func<DateTime> _utcNowProvider;

    public EmployeeWorkShiftService(
        IShiftRepository shiftRepository,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext,
        IEmployeeRepository employeeRepository,
        IScheduleRepository scheduleRepository,
        ICashbookService? cashbookService = null,
        INotificationService? notificationService = null,
        Func<DateTime>? utcNowProvider = null,
        IScheduleApprovalRequestRepository? approvalRequestRepository = null)
    {
        _shiftRepository = shiftRepository;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
        _employeeRepository = employeeRepository;
        _scheduleRepository = scheduleRepository;
        _cashbookService = cashbookService;
        _notificationService = notificationService;
        _approvalRequestRepository = approvalRequestRepository;
        _utcNowProvider = utcNowProvider ?? (() => DateTime.UtcNow);
    }

    /// <summary>Kiểm tra điều kiện mở ca, bán hàng và chốt ca của nhân viên theo lịch chấm công và OT đã duyệt.</summary>
    public async Task<CashierShiftEligibilityDto> CheckEligibilityAsync(
        Guid branchId,
        Guid userId,
        string? role,
        CancellationToken cancellationToken = default)
    {
        if (IsExemptRole(role))
        {
            return new CashierShiftEligibilityDto(
                IsAllowed: true,
                IsExempt: true,
                Role: role,
                EmployeeName: null,
                Reason: null,
                ActiveSchedule: null,
                CanOpenShift: true,
                CanSell: true,
                CanCloseShift: true);
        }

        if (userId == Guid.Empty)
        {
            return Denied(role, "EMPLOYEE_NOT_FOUND", "Không xác định được tài khoản nhân viên đang đăng nhập.");
        }

        var rawUserId = userId == _tenantContext.CurrentUserId
            && !string.IsNullOrWhiteSpace(_tenantContext.CurrentRawUserId)
            ? _tenantContext.CurrentRawUserId
            : userId.ToString();

        var employee = await _employeeRepository.GetByUserIdAsync(rawUserId, cancellationToken);
        if (employee == null && !string.Equals(rawUserId, userId.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            employee = await _employeeRepository.GetByUserIdAsync(userId.ToString(), cancellationToken);
        }
        if (employee == null)
        {
            return Denied(role, "EMPLOYEE_NOT_FOUND", "Tài khoản chưa được liên kết với hồ sơ nhân viên HR.");
        }

        var nowVn = GetVietnamNow();
        var todayDate = nowVn.Date;
        var yesterdayDate = todayDate.AddDays(-1);

        var yesterdaySchedules = await _scheduleRepository.GetListAsync(
            new ScheduleQueryFilter(branchId, employee.Id, yesterdayDate, yesterdayDate),
            cancellationToken);
        var todaySchedules = await _scheduleRepository.GetListAsync(
            new ScheduleQueryFilter(branchId, employee.Id, todayDate, todayDate),
            cancellationToken);

        var schedules = yesterdaySchedules
            .Where(s => GetScheduleWindowVn(s).EffectiveEnd > todayDate)
            .Concat(todaySchedules)
            .ToList();

        if (schedules.Count == 0)
        {
            return Denied(
                role,
                "NO_SCHEDULE",
                "Bạn chưa được phân ca làm việc hôm nay tại chi nhánh này.",
                employee.FullName);
        }

        EmployeeSchedule? expiredCheckedIn = null;
        DateTime? expiredEffectiveEnd = null;
        EmployeeSchedule? pendingCheckIn = null;
        EmployeeSchedule? checkedOutSchedule = null;
        bool hasLeaveSchedule = false;

        foreach (var s in schedules)
        {
            if (s.Status == ScheduleStatus.Cancelled)
            {
                continue;
            }

            if (s.IsLeave)
            {
                hasLeaveSchedule = true;
                continue;
            }

            var window = GetScheduleWindowVn(s);

            if (s.CheckInTime.HasValue && !s.CheckOutTime.HasValue)
            {
                if (nowVn >= window.OpenWindowStart && nowVn <= window.EffectiveEnd)
                {
                    bool hasClosedToday = await HasClosedShiftTodayAsync(branchId, todayDate, userId, cancellationToken);
                    return new CashierShiftEligibilityDto(
                        IsAllowed: true,
                        IsExempt: false,
                        Role: role,
                        EmployeeName: employee.FullName,
                        Reason: null,
                        ActiveSchedule: ToShiftInfo(s),
                        HasClosedShiftToday: hasClosedToday,
                        CanOpenShift: true,
                        CanSell: true,
                        CanCloseShift: true,
                        ReasonCode: null,
                        EffectiveEndAtVn: window.EffectiveEnd,
                        ApprovedOvertimeMinutes: window.ApprovedOvertimeMinutes);
                }

                if (nowVn > window.EffectiveEnd && (expiredEffectiveEnd == null || window.EffectiveEnd > expiredEffectiveEnd))
                {
                    expiredCheckedIn = s;
                    expiredEffectiveEnd = window.EffectiveEnd;
                }
                continue;
            }

            if (!s.CheckInTime.HasValue && !s.CheckOutTime.HasValue && nowVn <= window.EffectiveEnd)
            {
                if (pendingCheckIn == null)
                {
                    pendingCheckIn = s;
                }
            }
            else if (s.CheckOutTime.HasValue)
            {
                if (checkedOutSchedule == null)
                {
                    checkedOutSchedule = s;
                }
            }
        }

        if (expiredCheckedIn != null)
        {
            bool hasPendingOtRequest = _approvalRequestRepository != null
                && await _approvalRequestRepository.HasPendingRequestOfTypeAsync(
                    expiredCheckedIn.Id,
                    ScheduleRequestType.Overtime,
                    cancellationToken);

            string expiredReasonCode = hasPendingOtRequest ? "SHIFT_EXPIRED_OT_PENDING" : "SHIFT_EXPIRED_NEED_OT";
            string expiredReason = hasPendingOtRequest
                ? $"Ca '{expiredCheckedIn.ShiftName}' đã hết giờ hiệu lực ({expiredEffectiveEnd:HH:mm}). Đơn tăng ca (OT) của bạn đang chờ Chủ cửa hàng phê duyệt — vui lòng đợi duyệt để bán tiếp hoặc chốt ca bàn giao két."
                : $"Ca '{expiredCheckedIn.ShiftName}' đã hết giờ hiệu lực ({expiredEffectiveEnd:HH:mm}). Vui lòng gửi đơn OT để bán tiếp hoặc chốt ca bàn giao két.";

            return new CashierShiftEligibilityDto(
                IsAllowed: false,
                IsExempt: false,
                Role: role,
                EmployeeName: employee.FullName,
                Reason: expiredReason,
                ActiveSchedule: ToShiftInfo(expiredCheckedIn),
                CanOpenShift: false,
                CanSell: false,
                CanCloseShift: true,
                ReasonCode: expiredReasonCode,
                EffectiveEndAtVn: expiredEffectiveEnd,
                ApprovedOvertimeMinutes: Math.Max(0, expiredCheckedIn.OvertimeMinutes));
        }

        if (pendingCheckIn != null)
        {
            return Denied(
                role,
                "NOT_CHECKED_IN",
                $"Bạn chưa được điểm danh vào ca '{pendingCheckIn.ShiftName}' ({pendingCheckIn.PlannedStartTime:hh\\:mm} - {pendingCheckIn.PlannedEndTime:hh\\:mm}).",
                employee.FullName,
                ToShiftInfo(pendingCheckIn));
        }

        if (checkedOutSchedule != null)
        {
            return Denied(
                role,
                "ALREADY_CHECKED_OUT",
                $"Ca làm việc '{checkedOutSchedule.ShiftName}' đã được chấm công ra ca.",
                employee.FullName,
                ToShiftInfo(checkedOutSchedule));
        }

        if (hasLeaveSchedule)
        {
            return Denied(role, "SHIFT_ON_LEAVE", "Lịch làm việc hôm nay đang ở trạng thái nghỉ phép.", employee.FullName);
        }

        return Denied(role, "NO_SCHEDULE", "Không có ca làm việc hợp lệ tại thời điểm hiện tại.", employee.FullName);
    }

    /// <summary>Lấy danh sách các két quầy của chi nhánh kèm trạng thái sử dụng và tiền đầu ca gợi ý.</summary>
    public async Task<IReadOnlyList<WorkShiftTillOptionDto>> GetBranchTillsForOpenAsync(
        Guid branchId,
        CancellationToken cancellationToken = default)
    {
        if (branchId == Guid.Empty)
            throw new BusinessException("INVALID_BRANCH", "Vui lòng chọn chi nhánh hợp lệ.");

        var tills = await _shiftRepository.GetBranchTillsAsync(branchId, cancellationToken)
            ?? Array.Empty<FinanceAccount>();
        var activeShifts = await _shiftRepository.GetActiveShiftsByBranchAsync(branchId, cancellationToken)
            ?? Array.Empty<ShiftZReport>();

        var result = new List<WorkShiftTillOptionDto>(tills.Count);
        foreach (var till in tills)
        {
            var occupiedShift = activeShifts.FirstOrDefault(s => s.TillId == till.Id);
            if (occupiedShift != null)
            {
                var firstParticipant = ReadParticipants(occupiedShift).FirstOrDefault();
                var cashierName = !string.IsNullOrWhiteSpace(firstParticipant?.FullName)
                    ? firstParticipant.FullName
                    : (!string.IsNullOrWhiteSpace(firstParticipant?.UserName)
                        ? firstParticipant.UserName
                        : "Thu ngân");

                result.Add(new WorkShiftTillOptionDto(
                    TillId: till.Id,
                    TillName: till.AccountName,
                    AccountCode: till.AccountNumber,
                    IsOccupied: true,
                    OccupiedByShiftCode: occupiedShift.ShiftCode,
                    OccupiedByCashierName: cashierName,
                    SuggestedOpeningFloat: null,
                    SystemDrawerBalance: till.CurrentBalance,
                    ExpectedOpeningFloat: till.CurrentBalance));
            }
            else
            {
                var prevShift = await _shiftRepository.GetLatestClosedShiftAsync(branchId, till.Id, cancellationToken);
                decimal expectedOpeningFloat = ResolveExpectedOpeningFloat(till, prevShift);
                bool hasPendingHandover = prevShift != null
                    && prevShift.CashbookPostingStatus != CashbookPostingStatus.Posted;
                decimal? suggestedOpeningFloat = expectedOpeningFloat > 0m
                    ? expectedOpeningFloat
                    : prevShift?.RetainedFloatAmount;
                result.Add(new WorkShiftTillOptionDto(
                    TillId: till.Id,
                    TillName: till.AccountName,
                    AccountCode: till.AccountNumber,
                    IsOccupied: false,
                    OccupiedByShiftCode: null,
                    OccupiedByCashierName: null,
                    SuggestedOpeningFloat: suggestedOpeningFloat,
                    SystemDrawerBalance: till.CurrentBalance,
                    ExpectedOpeningFloat: expectedOpeningFloat,
                    HasPendingHandover: hasPendingHandover));
            }
        }

        return result;
    }

    /// <summary>Lấy thông tin tổng hợp của ca làm việc đang mở của nhân viên tại chi nhánh (null nếu không có).</summary>
    public async Task<WorkShiftHandoverSummaryDto?> GetActiveWorkShiftAsync(
        Guid branchId,
        Guid? userId = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveUserId = userId.HasValue && userId.Value != Guid.Empty
            ? userId
            : (_tenantContext.CurrentUserId != Guid.Empty ? _tenantContext.CurrentUserId : (Guid?)null);

        var shift = await _shiftRepository.GetActiveShiftAsync(
            branchId,
            tillId: null,
            cashierUserId: effectiveUserId,
            cancellationToken: cancellationToken);
        if (shift == null) return null;

        await HydrateLiveMetricsAsync(shift, cancellationToken);
        return MapToSummaryDto(shift);
    }

    /// <summary>Lấy phiếu tổng hợp bàn giao ca theo mã định danh ca kèm kiểm tra quyền truy cập.</summary>
    public async Task<WorkShiftHandoverSummaryDto> GetHandoverSummaryAsync(
        Guid shiftId,
        Guid? userId = null,
        string? role = null,
        CancellationToken cancellationToken = default)
    {
        var shift = await _shiftRepository.GetByIdAsync(shiftId, cancellationToken)
            ?? throw new BusinessException("SHIFT_NOT_FOUND", "Không tìm thấy ca làm việc.");

        var effectiveRole = role ?? _tenantContext.CurrentRole;
        var effectiveUserId = userId.HasValue && userId.Value != Guid.Empty
            ? userId.Value
            : _tenantContext.CurrentUserId;

        if (!IsExemptRole(effectiveRole) && effectiveUserId != Guid.Empty && shift.CashierUserId != effectiveUserId)
        {
            throw new BusinessException(
                "SHIFT_ACCESS_DENIED",
                "Bạn không có quyền xem phiếu bàn giao ca của nhân viên khác.");
        }

        if (shift.Status is ShiftState.Open or ShiftState.Closing)
        {
            await HydrateLiveMetricsAsync(shift, cancellationToken);
        }

        return MapToSummaryDto(shift);
    }

    /// <summary>Mở ca làm việc mới cho nhân viên sau khi kiểm tra điều kiện chấm công, két quầy và chênh lệch đầu ca.</summary>
    public async Task<WorkShiftHandoverSummaryDto> OpenWorkShiftAsync(
        Guid userId,
        string? role,
        OpenEmployeeWorkShiftRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.BranchId == Guid.Empty)
            throw new BusinessException("INVALID_BRANCH", "Vui lòng chọn chi nhánh mở ca.");
        if (request.OpeningFloat < 0 || request.OpeningFloat > MaxCashAmount)
            throw new BusinessException("INVALID_OPENING_FLOAT", "Tiền mặt đầu ca phải từ 0 đến 999.999.999.999đ.");
        if (request.ShiftName?.Trim().Length > 150)
            throw new BusinessException("SHIFT_NAME_TOO_LONG", "Tên ca làm việc tối đa 150 ký tự.");
        if (request.Notes?.Length > 500)
            throw new BusinessException("NOTE_TOO_LONG", "Ghi chú mở ca tối đa 500 ký tự.");

        var eligibility = await CheckEligibilityAsync(request.BranchId, userId, role, cancellationToken);
        if (!(eligibility.CanOpenShift ?? eligibility.IsAllowed))
        {
            throw new BusinessException(
                eligibility.ReasonCode ?? "EMPLOYEE_NOT_SCHEDULED",
                eligibility.Reason ?? "Bạn không đủ điều kiện mở ca làm việc tại chi nhánh này.");
        }

        var existingOpenByUser = await _shiftRepository.GetActiveShiftAsync(
            request.BranchId,
            tillId: null,
            cashierUserId: userId,
            cancellationToken: cancellationToken);
        if (existingOpenByUser != null)
        {
            throw new BusinessException(
                "SHIFT_ALREADY_OPEN",
                $"Tài khoản của bạn đang có ca '{existingOpenByUser.ShiftName}' ({existingOpenByUser.ShiftCode}) chưa chốt tại chi nhánh này. Vui lòng chốt ca trước khi mở ca mới.");
        }

        ResolvedTillSelection resolvedTill = await ResolveTillAsync(request.BranchId, request.TillId, role, cancellationToken);
        Guid resolvedTillId = resolvedTill.TillId;
        string resolvedTillName = resolvedTill.TillName;

        var existingOpenOnTill = await _shiftRepository.GetActiveShiftAsync(
            request.BranchId,
            tillId: resolvedTillId,
            cashierUserId: null,
            cancellationToken: cancellationToken);
        if (existingOpenOnTill != null)
        {
            throw new BusinessException(
                "TILL_ALREADY_IN_USE",
                $"Két quầy '{resolvedTillName}' đang được sử dụng bởi ca '{existingOpenOnTill.ShiftCode}'. Vui lòng chọn két quầy khác.");
        }

        var prevShift = await _shiftRepository.GetLatestClosedShiftAsync(request.BranchId, resolvedTillId, cancellationToken);
        decimal expectedOpeningFloat = ResolveExpectedOpeningFloat(resolvedTill.TillAccount, prevShift);
        bool hasExpectedDrawerBalance = prevShift != null || expectedOpeningFloat > 0m;
        decimal openingDiscrepancy = hasExpectedDrawerBalance
            ? request.OpeningFloat - expectedOpeningFloat
            : 0m;
        bool hasOpeningDiscrepancy = hasExpectedDrawerBalance
            && Math.Abs(openingDiscrepancy) >= DiscrepancyReasonThreshold;

        string? trimmedOpeningNotes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        if (hasOpeningDiscrepancy && string.IsNullOrWhiteSpace(trimmedOpeningNotes))
        {
            string diffText = openingDiscrepancy > 0m
                ? $"+{openingDiscrepancy:N0}đ"
                : $"{openingDiscrepancy:N0}đ";
            throw new BusinessException(
                "OPENING_DISCREPANCY_REASON_REQUIRED",
                $"Tiền mặt đầu ca ({request.OpeningFloat:N0}đ) chênh lệch {diffText} so với số dư kỳ vọng của két '{resolvedTillName}' ({expectedOpeningFloat:N0}đ). Vui lòng nhập ghi chú giải trình.");
        }

        string? persistedOpeningNotes = trimmedOpeningNotes;
        if (hasOpeningDiscrepancy && !string.IsNullOrWhiteSpace(trimmedOpeningNotes))
        {
            string diffText = openingDiscrepancy > 0m
                ? $"+{openingDiscrepancy:N0}đ"
                : $"{openingDiscrepancy:N0}đ";
            persistedOpeningNotes = $"[Lệch đầu ca {diffText} | Kỳ vọng: {expectedOpeningFloat:N0}đ] {trimmedOpeningNotes}";
            if (persistedOpeningNotes.Length > 1000)
            {
                persistedOpeningNotes = persistedOpeningNotes[..1000];
            }
        }

        var shiftCode = await _shiftRepository.GenerateNextShiftCodeAsync(request.BranchId, cancellationToken);

        var nowUtc = _utcNowProvider();
        var nowVn = GetVietnamNow();
        var shiftName = ResolveShiftName(request.ShiftName, eligibility.ActiveSchedule?.ShiftName, nowUtc);
        var participantName = !string.IsNullOrWhiteSpace(eligibility.EmployeeName)
            ? eligibility.EmployeeName
            : "Thu ngân mở ca";

        var shift = new ShiftZReport
        {
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = request.BranchId,
            TillId = resolvedTillId,
            ShiftCode = shiftCode,
            ShiftName = shiftName,
            CashierUserId = userId,
            OpenedScheduleId = eligibility.ActiveSchedule?.ScheduleId,
            PrevShiftId = prevShift?.Id,
            OpenedAtUtc = nowVn,
            CreatedAt = nowVn,
            OpeningFloat = request.OpeningFloat,
            TotalCashIn = 0m,
            CashInCount = 0,
            TotalCashOut = 0m,
            CashOutCount = 0,
            TotalCashRefunds = 0m,
            ReturnOrdersCount = 0,
            TotalBankRevenue = 0m,
            TotalOrdersCount = 0,
            ExpectedCash = request.OpeningFloat,
            RetainedFloatAmount = 0m,
            DroppedToSafeAmount = 0m,
            HandoverStatus = HandoverStatus.PENDING,
            Status = ShiftState.Open,
            Notes = persistedOpeningNotes
        };

        shift.ParticipantsJson = JsonSerializer.Serialize(new[]
        {
            new ShiftParticipantDto(Guid.NewGuid(), shift.Id, userId, participantName, eligibility.EmployeeName, nowVn, nowVn)
        });

        await _shiftRepository.AddShiftAsync(shift, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (hasOpeningDiscrepancy && _notificationService != null)
        {
            try
            {
                string diffLabel = openingDiscrepancy > 0m
                    ? $"Thừa +{openingDiscrepancy:N0}đ"
                    : $"Thiếu {openingDiscrepancy:N0}đ";
                await _notificationService.NotifyTenantOwnersAsync(
                    _tenantContext.CurrentTenantId,
                    "SHIFT_OPENING_DISCREPANCY",
                    $"Lệch tiền đầu ca {shift.ShiftCode} ({diffLabel})",
                    $"Thu ngân {participantName} mở ca trên '{resolvedTillName}' với {request.OpeningFloat:N0}đ (kỳ vọng {expectedOpeningFloat:N0}đ, {diffLabel}). Lý do: {trimmedOpeningNotes}",
                    $"/store-owner/shifts?shiftId={shift.Id}",
                    cancellationToken);
            }
            catch
            {
                // Không làm gián đoạn luồng mở ca nếu gửi thông báo thất bại
            }
        }

        return MapToSummaryDto(shift, resolvedTillName);
    }

    /// <summary>Chốt ca làm việc trong giao dịch Serializable để khóa số liệu và phân bổ tiền cuối ca.</summary>
    public Task<WorkShiftHandoverSummaryDto> CloseWorkShiftAsync(
        Guid shiftId,
        Guid userId,
        string? role,
        CloseEmployeeWorkShiftRequest request,
        CancellationToken cancellationToken = default)
        => _unitOfWork.ExecuteInTransactionAsync(
            token => CloseWorkShiftCoreAsync(shiftId, userId, role, request, token),
            cancellationToken,
            IsolationLevel.Serializable);

    /// <summary>Thực thi logic cốt lõi chốt ca: kiểm tra tiền thực đếm, tính chênh lệch, phân bổ tiền và lưu kết quả.</summary>
    private async Task<WorkShiftHandoverSummaryDto> CloseWorkShiftCoreAsync(
        Guid shiftId,
        Guid userId,
        string? role,
        CloseEmployeeWorkShiftRequest request,
        CancellationToken cancellationToken)
    {
        if (request.ActualCashCounted < 0 || request.ActualCashCounted > MaxCashAmount)
            throw new BusinessException("INVALID_ACTUAL_CASH", "Tiền mặt cuối ca thực đếm phải từ 0 đến 999.999.999.999đ.");
        if (request.RetainedFloatAmount < 0 || request.DroppedToSafeAmount < 0 || request.RetainedFloatAmount > MaxCashAmount || request.DroppedToSafeAmount > MaxCashAmount)
            throw new BusinessException("INVALID_CASH_ALLOCATION", "Tiền để lại két và tiền nộp két sắt phải từ 0 đến 999.999.999.999đ.");
        if (request.Notes?.Length > 1000)
            throw new BusinessException("NOTE_TOO_LONG", "Ghi chú chốt ca tối đa 1000 ký tự.");

        decimal allocatedSum = request.RetainedFloatAmount + request.DroppedToSafeAmount;
        if (Math.Abs(allocatedSum - request.ActualCashCounted) > 0.01m)
        {
            throw new BusinessException(
                "INVALID_CASH_ALLOCATION",
                $"Tổng tiền để lại két ({request.RetainedFloatAmount:N0}đ) và tiền nộp két sắt ({request.DroppedToSafeAmount:N0}đ) không khớp với tiền thực đếm ({request.ActualCashCounted:N0}đ).");
        }

        var shift = await _shiftRepository.GetByIdAsync(shiftId, cancellationToken)
            ?? throw new BusinessException("SHIFT_NOT_FOUND", "Không tìm thấy ca làm việc.");

        if (shift.Status is not (ShiftState.Open or ShiftState.Closing))
            throw new BusinessException("SHIFT_ALREADY_CLOSED", "Ca làm việc này đã được chốt trước đó.");

        var closingEligibility = await CheckEligibilityAsync(shift.BranchId, userId, role, cancellationToken);
        EnsureCanCloseShift(shift, userId, role);

        if (shift.CashMovements.Any(m => !m.IsDeleted && m.Status == CashMovementStatus.PendingApproval))
        {
            throw new BusinessException(
                "PENDING_CASH_MOVEMENTS",
                "Ca làm việc còn phiếu chi đang chờ Chủ cửa hàng duyệt. Vui lòng duyệt hoặc hủy trước khi chốt ca.");
        }

        await HydrateLiveMetricsAsync(shift, cancellationToken);

        decimal discrepancy = request.ActualCashCounted - shift.ExpectedCash;
        string? trimmedNotes = request.Notes?.Trim();
        string? existingOpeningNotes = shift.Notes?.Trim();
        bool isUnchangedOpeningNote = !string.IsNullOrWhiteSpace(trimmedNotes)
            && !string.IsNullOrWhiteSpace(existingOpeningNotes)
            && string.Equals(trimmedNotes, existingOpeningNotes, StringComparison.OrdinalIgnoreCase);

        if (Math.Abs(discrepancy) >= DiscrepancyReasonThreshold
            && (string.IsNullOrWhiteSpace(trimmedNotes) || isUnchangedOpeningNote))
        {
            throw new BusinessException(
                "DISCREPANCY_REASON_REQUIRED",
                "Chênh lệch tiền từ 1.000đ trở lên bắt buộc nhập ghi chú giải trình cuối ca.");
        }

        var closedAtVn = GetVietnamNow();
        shift.ActualCashCounted = request.ActualCashCounted;
        shift.Discrepancy = discrepancy;
        shift.RetainedFloatAmount = request.RetainedFloatAmount;
        shift.DroppedToSafeAmount = request.DroppedToSafeAmount;
        if (request.DroppedToSafeAmount > 0m)
        {
            var safeId = await _shiftRepository.GetBranchSafeAccountIdAsync(shift.BranchId, cancellationToken);
            if (!safeId.HasValue && _cashbookService != null && IsExemptRole(role))
            {
                var safe = await _cashbookService.GetOrCreateSafeAsync(shift.BranchId, cancellationToken);
                if (safe != null && safe.Id != Guid.Empty)
                {
                    safeId = safe.Id;
                }
            }
            if (safeId.HasValue)
            {
                shift.DestinationFundId = safeId.Value;
            }
        }
        shift.ClosedAtUtc = closedAtVn;
        shift.ClosedByUserId = userId;
        shift.ClosedScheduleId = closingEligibility.ActiveSchedule?.ScheduleId ?? shift.OpenedScheduleId;
        shift.Status = ShiftState.Closed;
        shift.HandoverStatus = HandoverStatus.PENDING;
        shift.CashbookPostingStatus = CashbookPostingStatus.NotPosted;
        shift.UpdatedAt = closedAtVn;

        if (!string.IsNullOrWhiteSpace(trimmedNotes))
        {
            shift.Notes = AppendUniqueNote(shift.Notes, trimmedNotes);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (Math.Abs(discrepancy) >= DiscrepancyReasonThreshold && _notificationService != null)
        {
            try
            {
                var diffLabel = discrepancy > 0 ? $"Thừa +{discrepancy:N0}đ" : $"Thiếu {discrepancy:N0}đ";
                await _notificationService.NotifyTenantOwnersAsync(
                    _tenantContext.CurrentTenantId,
                    "SHIFT_DISCREPANCY",
                    $"Chênh lệch cuối ca {shift.ShiftCode} ({diffLabel})",
                    string.IsNullOrWhiteSpace(trimmedNotes)
                        ? $"Ca {shift.ShiftCode} chốt ca {diffLabel}."
                        : $"Ca {shift.ShiftCode} chốt ca {diffLabel}. Ghi chú: {trimmedNotes}",
                    $"/store-owner/shifts?branchId={shift.BranchId}",
                    cancellationToken);
            }
            catch
            {
                // Không làm gián đoạn luồng chốt ca nếu gửi thông báo thất bại
            }
        }

        return MapToSummaryDto(shift);
    }

    private sealed class ResolvedTillSelection
    {
        public Guid TillId { get; init; }
        public string TillName { get; init; } = string.Empty;
        public FinanceAccount? TillAccount { get; init; }
    }

    /// <summary>Xác định số tiền đầu ca kỳ vọng dựa trên ca chốt liền trước và số dư tài khoản két quầy.</summary>
    private static decimal ResolveExpectedOpeningFloat(FinanceAccount? till, ShiftZReport? prevShift)
    {
        if (prevShift != null)
        {
            if (prevShift.CashbookPostingStatus == CashbookPostingStatus.Posted && till != null)
            {
                return Math.Max(0m, till.CurrentBalance);
            }

            return Math.Max(0m, prevShift.RetainedFloatAmount);
        }

        if (till != null)
        {
            return Math.Max(0m, till.CurrentBalance);
        }

        return 0m;
    }

    /// <summary>Xác định két quầy hợp lệ để mở ca theo yêu cầu hoặc tự động chọn két trống duy nhất.</summary>
    private async Task<ResolvedTillSelection> ResolveTillAsync(
        Guid branchId,
        Guid? requestedTillId,
        string? role,
        CancellationToken cancellationToken)
    {
        var branchTills = await _shiftRepository.GetBranchTillsAsync(branchId, cancellationToken);
        if (branchTills != null && branchTills.Count > 0)
        {
            if (requestedTillId.HasValue && requestedTillId.Value != Guid.Empty)
            {
                var matched = branchTills.FirstOrDefault(t => t.Id == requestedTillId.Value);
                if (matched == null)
                {
                    throw new BusinessException(
                        "INVALID_TILL_ACCOUNT",
                        "Két quầy được chọn không hợp lệ hoặc không thuộc chi nhánh này.");
                }

                return new ResolvedTillSelection
                {
                    TillId = matched.Id,
                    TillName = matched.AccountName,
                    TillAccount = matched
                };
            }

            var activeShifts = await _shiftRepository.GetActiveShiftsByBranchAsync(branchId, cancellationToken)
                ?? Array.Empty<ShiftZReport>();
            var occupiedTillIds = activeShifts.Select(s => s.TillId).ToHashSet();
            var freeTills = branchTills.Where(t => !occupiedTillIds.Contains(t.Id)).ToList();

            if (freeTills.Count == 0)
            {
                throw new BusinessException(
                    "NO_AVAILABLE_TILL",
                    "Tất cả két quầy của chi nhánh đang có nhân viên sử dụng.");
            }

            if (freeTills.Count == 1)
            {
                return new ResolvedTillSelection
                {
                    TillId = freeTills[0].Id,
                    TillName = freeTills[0].AccountName,
                    TillAccount = freeTills[0]
                };
            }

            throw new BusinessException(
                "TILL_REQUIRED",
                "Chi nhánh có nhiều két quầy đang trống. Vui lòng chọn két quầy để mở ca.");
        }

        var branchTillId = await _shiftRepository.GetOrCreateBranchTillIdAsync(branchId, DefaultTillName, cancellationToken);
        if (branchTillId.HasValue && branchTillId.Value != Guid.Empty)
        {
            return new ResolvedTillSelection
            {
                TillId = branchTillId.Value,
                TillName = DefaultTillName,
                TillAccount = null
            };
        }

        if (_cashbookService != null && IsExemptRole(role))
        {
            var till = await _cashbookService.GetOrCreateTillAsync(branchId, DefaultTillName, cancellationToken);
            if (till != null && till.Id != Guid.Empty)
            {
                return new ResolvedTillSelection
                {
                    TillId = till.Id,
                    TillName = till.AccountName,
                    TillAccount = till
                };
            }
        }

        if (requestedTillId.HasValue && requestedTillId.Value != Guid.Empty)
        {
            return new ResolvedTillSelection
            {
                TillId = requestedTillId.Value,
                TillName = DefaultTillName,
                TillAccount = null
            };
        }

        throw new BusinessException("TILL_ACCOUNT_NOT_FOUND", "Không xác định được két tiền mặt của chi nhánh.");
    }

    /// <summary>Tính lại doanh số bán hàng, thu/chi tiền mặt, hoàn trả và tiền mặt kỳ vọng trực tiếp cho ca đang mở.</summary>
    private async Task HydrateLiveMetricsAsync(ShiftZReport shift, CancellationToken cancellationToken)
    {
        var salesMetrics = await _shiftRepository.GetShiftSalesMetricsAsync(shift.Id, cancellationToken);
        var recordedMovements = shift.CashMovements
            .Where(m => !m.IsDeleted && m.Status == CashMovementStatus.Recorded)
            .ToList();

        var cashInMovements = recordedMovements.Where(m => m.MovementType == CashMovementType.IN).ToList();
        var refundMovements = recordedMovements
            .Where(m => m.MovementType == CashMovementType.OUT && m.Category == CashMovementCategory.RETURN_REFUND)
            .ToList();
        var cashOutMovements = recordedMovements
            .Where(m => m.MovementType == CashMovementType.OUT && m.Category != CashMovementCategory.RETURN_REFUND)
            .ToList();

        shift.TotalCashSales = salesMetrics.CashSales;
        shift.TotalBankRevenue = salesMetrics.BankRevenue;
        shift.TotalOrdersCount = salesMetrics.OrdersCount;

        shift.CashInCount = cashInMovements.Count;
        shift.TotalCashIn = cashInMovements.Sum(m => m.Amount);
        shift.CashOutCount = cashOutMovements.Count;
        shift.TotalCashOut = cashOutMovements.Sum(m => m.Amount);
        shift.ReturnOrdersCount = refundMovements.Count;
        shift.TotalCashRefunds = refundMovements.Sum(m => m.Amount);

        shift.ExpectedCash = shift.OpeningFloat
            + shift.TotalCashSales
            + shift.TotalCashIn
            - shift.TotalCashOut
            - shift.TotalCashRefunds;
    }

    /// <summary>Kiểm tra người dùng hiện tại có quyền chốt ca (chính chủ mở ca hoặc vai trò miễn trừ).</summary>
    private static void EnsureCanCloseShift(
        ShiftZReport shift,
        Guid userId,
        string? role)
    {
        if (IsExemptRole(role)) return;
        if (shift.CashierUserId == userId) return;

        throw new BusinessException(
            "SHIFT_CLOSE_FORBIDDEN",
            "Bạn không có quyền chốt ca của nhân viên khác. Chỉ người mở ca hoặc Chủ cửa hàng mới được phép chốt ca này.");
    }

    /// <summary>Kiểm tra nhân viên đã có ca nào được chốt trong ngày hôm nay tại chi nhánh hay chưa.</summary>
    private async Task<bool> HasClosedShiftTodayAsync(
        Guid branchId,
        DateTime todayDateVn,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var dayStartVn = DateTime.SpecifyKind(todayDateVn.Date, DateTimeKind.Unspecified);
        var dayEndVn = dayStartVn.AddDays(1);
        var history = await _shiftRepository.GetHistoryAsync(branchId, dayStartVn, dayEndVn, cancellationToken);
        return history.Any(s =>
            s.Status is ShiftState.Closed or ShiftState.ForceClosed &&
            (s.CashierUserId == userId || s.ClosedByUserId == userId || ReadParticipants(s).Any(p => p.UserId == userId)));
    }

    /// <summary>Chuyển đổi thực thể ShiftZReport sang DTO tổng hợp bàn giao ca 4 khối.</summary>
    private WorkShiftHandoverSummaryDto MapToSummaryDto(ShiftZReport shift, string? tillNameOverride = null)
    {
        var pendingCount = shift.CashMovements.Count(m => !m.IsDeleted && m.Status == CashMovementStatus.PendingApproval);
        var participants = ReadParticipants(shift).OrderBy(p => p.JoinedAtUtc).ToList();
        var totalSales = shift.TotalCashSales + shift.TotalBankRevenue;
        var netCashInShift = shift.ExpectedCash - shift.OpeningFloat;

        return new WorkShiftHandoverSummaryDto(
            ShiftId: shift.Id,
            ShiftCode: shift.ShiftCode,
            ShiftName: shift.ShiftName,
            BranchId: shift.BranchId,
            BranchName: shift.Branch?.Name,
            TillId: shift.TillId,
            CashierUserId: shift.CashierUserId,
            OpenedScheduleId: shift.OpenedScheduleId,
            ClosedScheduleId: shift.ClosedScheduleId,
            Status: shift.Status,
            HandoverStatus: shift.HandoverStatus,
            OpenedAtUtc: VietnamTime.Normalize(shift.OpenedAtUtc),
            ClosedAtUtc: VietnamTime.Normalize(shift.ClosedAtUtc),
            OpeningFloat: shift.OpeningFloat,
            TotalOrdersCount: shift.TotalOrdersCount,
            TotalCashSales: shift.TotalCashSales,
            TotalBankRevenue: shift.TotalBankRevenue,
            TotalSales: totalSales,
            CashInCount: shift.CashInCount,
            TotalCashIn: shift.TotalCashIn,
            CashOutCount: shift.CashOutCount,
            TotalCashOut: shift.TotalCashOut,
            ReturnOrdersCount: shift.ReturnOrdersCount,
            TotalCashRefunds: shift.TotalCashRefunds,
            PendingApprovalCount: pendingCount,
            NetCashInShift: netCashInShift,
            ExpectedCash: shift.ExpectedCash,
            ActualCashCounted: shift.ActualCashCounted,
            Discrepancy: shift.Discrepancy,
            RetainedFloatAmount: shift.RetainedFloatAmount,
            DroppedToSafeAmount: shift.DroppedToSafeAmount,
            Notes: shift.Notes,
            Participants: participants,
            TillName: shift.TillAccount?.AccountName ?? tillNameOverride);
    }

    // Giờ Việt Nam (UTC+7) với Kind=Unspecified để lưu & trả trực tiếp không bị cộng/trừ múi giờ
    /// <summary>Lấy thời gian hiện tại theo múi giờ Việt Nam (UTC+7, Kind=Unspecified).</summary>
    private DateTime GetVietnamNow() => DateTime.SpecifyKind(_utcNowProvider().AddHours(7), DateTimeKind.Unspecified);

    /// <summary>Kiểm tra vai trò có thuộc nhóm miễn trừ ràng buộc chấm công (Chủ cửa hàng) hay không.</summary>
    private static bool IsExemptRole(string? role)
    {
        if (string.IsNullOrWhiteSpace(role))
        {
            return false;
        }

        string upper = role.Trim().ToUpperInvariant();
        return upper == "STORE_OWNER" || upper == "STOREOWNER";
    }

    /// <summary>Tạo DTO kết quả từ chối điều kiện mở ca/bán hàng kèm mã lý do và thông báo chi tiết.</summary>
    private static CashierShiftEligibilityDto Denied(
        string? role,
        string reasonCode,
        string reason,
        string? employeeName = null,
        CashierShiftInfo? schedule = null) =>
        new(
            IsAllowed: false,
            IsExempt: false,
            Role: role,
            EmployeeName: employeeName,
            Reason: reason,
            ActiveSchedule: schedule,
            CanOpenShift: false,
            CanSell: false,
            CanCloseShift: false,
            ReasonCode: reasonCode);

    /// <summary>Chuyển đổi thực thể EmployeeSchedule sang thông tin ca rút gọn CashierShiftInfo.</summary>
    private static CashierShiftInfo ToShiftInfo(EmployeeSchedule s) =>
        new(s.Id, s.ShiftCode, s.ShiftName, s.PlannedStartTime, s.PlannedEndTime);

    private readonly record struct ScheduleWindowVn(
        DateTime OpenWindowStart,
        DateTime EffectiveEnd,
        int ApprovedOvertimeMinutes);

    /// <summary>Tính cửa sổ thời gian hiệu lực của lịch làm việc theo giờ Việt Nam bao gồm mở sớm, OT và gia hạn.</summary>
    private static ScheduleWindowVn GetScheduleWindowVn(EmployeeSchedule s)
    {
        var workDate = DateTime.SpecifyKind(s.WorkDate.Date, DateTimeKind.Unspecified);
        var plannedStart = workDate.Add(s.PlannedStartTime);
        bool isAllDay = s.PlannedEndTime >= new TimeSpan(23, 59, 0);
        bool isOvernight = !isAllDay && (s.IsCheckInNextDay || (s.PlannedEndTime <= s.PlannedStartTime && s.PlannedStartTime > TimeSpan.Zero));

        DateTime plannedEnd;
        if (isAllDay)
        {
            plannedEnd = workDate.AddDays(1);
        }
        else if (isOvernight)
        {
            plannedEnd = workDate.AddDays(1).Add(s.PlannedEndTime);
        }
        else
        {
            plannedEnd = workDate.Add(s.PlannedEndTime);
        }

        int approvedOt = Math.Max(0, s.OvertimeMinutes);
        return new ScheduleWindowVn(
            OpenWindowStart: plannedStart.AddMinutes(-ShiftEarlyOpenMinutes),
            EffectiveEnd: plannedEnd.AddMinutes(approvedOt + ShiftEndGraceMinutes),
            ApprovedOvertimeMinutes: approvedOt);
    }

    /// <summary>Tạo tên ca mặc định theo lịch phân công hoặc buổi trong ngày nếu người dùng không nhập tên ca.</summary>
    private static string ResolveShiftName(string? requestedName, string? scheduleShiftName, DateTime nowUtc)
    {
        if (!string.IsNullOrWhiteSpace(requestedName)) return requestedName.Trim();
        var vnNow = nowUtc.AddHours(7);
        var baseName = !string.IsNullOrWhiteSpace(scheduleShiftName)
            ? scheduleShiftName.Trim()
            : vnNow.Hour < 12 ? "Ca Sáng" : vnNow.Hour < 18 ? "Ca Chiều" : "Ca Tối";
        return $"{baseName} - {vnNow:dd/MM/yyyy}";
    }

    /// <summary>Nối thêm ghi chú mới vào ghi chú hiện tại nếu chưa tồn tại và giới hạn tối đa 1000 ký tự.</summary>
    private static string AppendUniqueNote(string? current, string addition)
    {
        if (string.IsNullOrWhiteSpace(current)) return addition;
        if (current.Contains(addition, StringComparison.OrdinalIgnoreCase)) return current;
        var combined = $"{current} | {addition}";
        return combined.Length <= 1000 ? combined : combined[..1000];
    }

    /// <summary>Giải mã chuỗi JSON danh sách nhân sự tham gia ca làm việc thành danh sách DTO.</summary>
    private static List<ShiftParticipantDto> ReadParticipants(ShiftZReport shift)
    {
        if (string.IsNullOrWhiteSpace(shift.ParticipantsJson)) return new List<ShiftParticipantDto>();
        try
        {
            return JsonSerializer.Deserialize<List<ShiftParticipantDto>>(shift.ParticipantsJson) ?? new List<ShiftParticipantDto>();
        }
        catch
        {
            return new List<ShiftParticipantDto>();
        }
    }
}
