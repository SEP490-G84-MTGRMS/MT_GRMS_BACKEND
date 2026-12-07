using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Application.PosShifts.Dtos;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.PosShifts;

public class ShiftService : IShiftService
{
    private const decimal DiscrepancyReasonThreshold = 1_000m;
    /// <summary>Cho phép nhân viên đã Check-in mở ca POS sớm tối đa 30 phút trước giờ bắt đầu ca.</summary>
    private const int ShiftEarlyOpenMinutes = 30;
    /// <summary>Thời gian gia hạn thêm 15 phút sau giờ kết ca (+ OT) để thu ngân kịp hoàn tất đơn và đóng ca.</summary>
    private const int ShiftEndGraceMinutes = 15;

    private readonly IShiftRepository _shiftRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext _tenantContext;
    private readonly ICashbookService? _cashbookService;
    private readonly INotificationService? _notificationService;
    private readonly NotificationOutbox? _notificationOutbox;

    public ShiftService(
        IShiftRepository shiftRepository,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext,
        ICashbookService? cashbookService = null,
        INotificationService? notificationService = null,
        NotificationOutbox? notificationOutbox = null)
    {
        _shiftRepository = shiftRepository;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
        _cashbookService = cashbookService;
        _notificationService = notificationService;
        _notificationOutbox = notificationOutbox;
    }

    public async Task<ShiftDetailResponse> OpenShiftAsync(
        OpenShiftRequest request,
        Guid cashierUserId,
        CancellationToken cancellationToken = default)
    {
        if (request.OpeningFloat < 0)
        {
            throw new BusinessException("INVALID_OPENING_FLOAT", "Số tiền mặt ban đầu không được âm.");
        }

        // 0. Kiểm tra điều kiện trực ca của thu ngân nếu là vai trò EMPLOYEE (theo lịch HR + OT đã duyệt)
        var eligibility = await CheckCashierShiftEligibilityAsync(request.BranchId, cashierUserId, _tenantContext.CurrentRole, cancellationToken);
        bool canOpen = eligibility.CanOpenShift ?? eligibility.IsAllowed;
        if (!canOpen)
        {
            throw new BusinessException(
                eligibility.ReasonCode ?? "EMPLOYEE_NOT_SCHEDULED",
                eligibility.Reason ?? "Bạn không có lịch làm việc trong ca hiện tại của chi nhánh.");
        }

        // Một chi nhánh chỉ có một ca/két quầy hoạt động tại một thời điểm.
        var activeShift = await _shiftRepository.GetActiveShiftAsync(request.BranchId, cancellationToken: cancellationToken);
        if (activeShift != null)
        {
            throw new BusinessException(
                "SHIFT_ALREADY_OPEN",
                $"Chi nhánh đang có ca làm việc '{activeShift.ShiftName}' ({activeShift.ShiftCode}) đang mở. Vui lòng chốt ca trước khi mở ca mới.");
        }

        // 2. Tìm ca đã đóng liền trước đó trên cùng quầy/chi nhánh để lấy số tiền bàn giao dự kiến
        var prevShift = await _shiftRepository.GetLatestClosedShiftAsync(request.BranchId, request.TillId, cancellationToken);
        decimal openingFloatExpected = prevShift?.RetainedFloatAmount ?? request.OpeningFloat;
        decimal openingDiscrepancy = request.OpeningFloat - openingFloatExpected;

        var openedAtUtc = DateTime.UtcNow;

        // 3. Sinh mã ca tự động
        var shiftCode = await _shiftRepository.GenerateNextShiftCodeAsync(request.BranchId, cancellationToken);

        var shift = new ShiftZReport
        {
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = request.BranchId,
            TillId = request.TillId,
            ShiftCode = shiftCode,
            ShiftName = string.IsNullOrWhiteSpace(request.ShiftName) ? $"Ca {DateTime.UtcNow:dd/MM/yyyy HH:mm}" : request.ShiftName.Trim(),
            CashierUserId = cashierUserId,
            OpenedScheduleId = eligibility.ActiveSchedule?.ScheduleId,
            PrevShiftId = prevShift?.Id,
            OpenedAtUtc = openedAtUtc,
            OpeningFloatExpected = openingFloatExpected,
            OpeningFloat = request.OpeningFloat,
            OpeningDiscrepancy = openingDiscrepancy,
            TotalCashIn = 0.00m,
            TotalCashOut = 0.00m,
            TotalBankRevenue = 0.00m,
            TotalOrdersCount = 0,
            ExpectedCash = request.OpeningFloat,
            RetainedFloatAmount = 0.00m,
            DroppedToSafeAmount = 0.00m,
            HandoverStatus = HandoverStatus.PENDING,
            Status = ShiftState.Open,
            Notes = request.Notes
        };

        await _shiftRepository.AddShiftAsync(shift, cancellationToken);

        // Ghi nhận nhân viên mở ca vào danh sách người tham gia ca
        var openedAt = DateTime.UtcNow;
        shift.ParticipantsJson = JsonSerializer.Serialize(new[] { new ShiftParticipantDto(
            Guid.NewGuid(), shift.Id, cashierUserId,
            !string.IsNullOrWhiteSpace(eligibility.EmployeeName) ? eligibility.EmployeeName : "Thu ngân mở ca",
            eligibility.EmployeeName, openedAt, openedAt) });

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToDetailResponse(shift);
    }

    public async Task<ShiftDetailResponse?> GetCurrentShiftAsync(
        Guid branchId,
        Guid? tillId = null,
        CancellationToken cancellationToken = default)
    {
        var shift = await _shiftRepository.GetActiveShiftAsync(branchId, tillId, cancellationToken);
        if (shift == null) return null;

        var (cashSales, bankRevenue, ordersCount) = await _shiftRepository.GetShiftSalesMetricsAsync(shift.Id, cancellationToken);
        shift.TotalCashSales = cashSales;
        shift.TotalBankRevenue = bankRevenue;
        shift.TotalOrdersCount = ordersCount;
        shift.ExpectedCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut;

        return MapToDetailResponse(shift);
    }

    public async Task<ShiftDetailResponse?> GetShiftByIdAsync(
        Guid shiftId,
        CancellationToken cancellationToken = default)
    {
        var shift = await _shiftRepository.GetByIdAsync(shiftId, cancellationToken);
        if (shift == null) return null;

        if (shift.Status == ShiftState.Open)
        {
            var (cashSales, bankRevenue, ordersCount) = await _shiftRepository.GetShiftSalesMetricsAsync(shift.Id, cancellationToken);
            shift.TotalCashSales = cashSales;
            shift.TotalBankRevenue = bankRevenue;
            shift.TotalOrdersCount = ordersCount;
            shift.ExpectedCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut;
        }

        return MapToDetailResponse(shift);
    }

    public async Task<ShiftCashMovementDto> AddCashMovementAsync(
        Guid shiftId,
        CashMovementRequest request,
        CancellationToken cancellationToken = default)
    {
        return await AddCashMovementCoreAsync(shiftId, request, null, cancellationToken);
    }

    public async Task<ShiftCashMovementDto> AddCashMovementAsync(
        Guid shiftId,
        CashMovementRequest request,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        return await AddCashMovementCoreAsync(shiftId, request, actorUserId, cancellationToken);
    }

    private async Task<ShiftCashMovementDto> AddCashMovementCoreAsync(
        Guid shiftId,
        CashMovementRequest request,
        Guid? actorUserId,
        CancellationToken cancellationToken)
    {
        var movementType = request.Category switch
        {
            CashMovementCategory.EXPENSE => CashMovementType.OUT,
            CashMovementCategory.CASH_DRAW => CashMovementType.OUT,
            CashMovementCategory.CASH_DEPOSIT => CashMovementType.IN,
            _ => throw new BusinessException(
                "INVALID_MANUAL_CASH_CATEGORY",
                "Loại nghiệp vụ này không được tạo thủ công tại màn hình thu/chi trong ca.")
        };

        if (request.Amount <= 0)
        {
            throw new BusinessException("INVALID_AMOUNT", "Số tiền thu chi két phải lớn hơn 0.");
        }

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            throw new BusinessException("REQUIRED_REASON", "Lý do thu chi két không được để trống.");
        }
        if (request.Reason.Length > 500)
            throw new BusinessException("REASON_TOO_LONG", "Lý do tối đa 500 ký tự.");

        var shift = await _shiftRepository.GetByIdAsync(shiftId, cancellationToken);
        if (shift == null)
        {
            throw new BusinessException("SHIFT_NOT_FOUND", "Không tìm thấy ca làm việc.");
        }

        if (actorUserId.HasValue)
        {
            EnsureActorCanOperateShift(shift, actorUserId.Value);
        }

        if (shift.Status != ShiftState.Open)
        {
            throw new BusinessException("SHIFT_NOT_OPEN", "Chỉ có thể ghi nhận phiếu thu/chi khi ca đang mở.");
        }

        // Truy vấn doanh số bán hàng tiền mặt hiện tại để tính tiền mặt thực có trong két
        var (cashSales, _, _) = await _shiftRepository.GetShiftSalesMetricsAsync(shiftId, cancellationToken);
        decimal currentDrawerCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut;

        if (movementType == CashMovementType.OUT && request.Amount > currentDrawerCash)
        {
            throw new BusinessException(
                "EXCEED_DRAWER_CASH",
                $"Số tiền chi ({request.Amount:N0} đ) vượt quá số tiền mặt hiện có trong két quầy ({Math.Max(0, currentDrawerCash):N0} đ).");
        }

        // 1. Kiểm tra cấu hình hạn mức chi của tenant
        var paymentConfig = await _shiftRepository.GetPaymentConfigAsync(_tenantContext.CurrentTenantId, cancellationToken);
        decimal threshold = paymentConfig?.CashOutApprovalThreshold ?? 200000m;
        decimal shiftTotalLimit = paymentConfig?.CashOutShiftTotalLimit ?? 0m;

        CashMovementStatus initialStatus = CashMovementStatus.Recorded;

        if (movementType == CashMovementType.IN)
        {
            initialStatus = CashMovementStatus.Recorded;
            shift.TotalCashIn += request.Amount;
        }
        else // OUT
        {
            if (request.Category == CashMovementCategory.CASH_DRAW)
            {
                // Rút két nộp chủ: trừ tiền ngay, nhưng cần chủ xác nhận đã nhận
                initialStatus = CashMovementStatus.Recorded;
                shift.TotalCashOut += request.Amount;
            }
            else // EXPENSE
            {
                var existingShiftExpenseOut = shift.CashMovements
                    .Where(m => !m.IsDeleted &&
                                m.MovementType == CashMovementType.OUT &&
                                m.Category == CashMovementCategory.EXPENSE &&
                                m.Status == CashMovementStatus.Recorded)
                    .Sum(m => m.Amount);
                var exceedsShiftTotalLimit = shiftTotalLimit > 0m && (existingShiftExpenseOut + request.Amount) > shiftTotalLimit;

                if (request.Amount > threshold || exceedsShiftTotalLimit)
                {
                    // Vượt hạn mức đơn lẻ hoặc trần tổng chi trong ca: Cần chủ duyệt, chưa trừ vào két (chưa ảnh hưởng G)
                    initialStatus = CashMovementStatus.PendingApproval;
                }
                else
                {
                    initialStatus = CashMovementStatus.Recorded;
                    shift.TotalCashOut += request.Amount;
                }
            }
        }

        var movement = new ShiftCashMovement
        {
            TenantId = _tenantContext.CurrentTenantId,
            ShiftId = shiftId,
            MovementType = movementType,
            Category = request.Category,
            Amount = request.Amount,
            Reason = request.Reason.Trim(),
            CreatedByName = request.CreatedByName,
            OccurredAtUtc = DateTime.UtcNow,
            Status = initialStatus,
            IsConfirmedByOwner = false
        };

        // Cập nhật lại ExpectedCash tạm tính
        shift.ExpectedCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut;

        await _shiftRepository.AddCashMovementAsync(movement, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (initialStatus == CashMovementStatus.PendingApproval && _notificationService != null)
        {
            try
            {
                await _notificationService.NotifyTenantOwnersAsync(
                    _tenantContext.CurrentTenantId,
                    "CASH_APPROVAL_REQUEST",
                    $"🟠 Yêu cầu duyệt chi két POS ({request.Amount:N0}đ)",
                    $"Thu ngân {request.CreatedByName ?? "POS"} yêu cầu chi {request.Amount:N0} đ từ ca {shift.ShiftName} ({shift.ShiftCode}). Lý do: {request.Reason}. Vượt hạn mức, cần duyệt.",
                    $"/store-owner/cash-control?tab=pending",
                    cancellationToken);
            }
            catch
            {
                // Không gián đoạn luồng thêm phiếu chi
            }
        }

        return MapToMovementDto(movement);
    }

    public async Task<ShiftDetailResponse> CloseShiftAsync(
        Guid shiftId,
        CloseShiftRequest request,
        CancellationToken cancellationToken = default)
    {
        return await CloseShiftCoreAsync(shiftId, request, null, cancellationToken);
    }

    public async Task<ShiftDetailResponse> CloseShiftAsync(
        Guid shiftId,
        CloseShiftRequest request,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        return await CloseShiftCoreAsync(shiftId, request, actorUserId, cancellationToken);
    }

    private async Task<ShiftDetailResponse> CloseShiftCoreAsync(
        Guid shiftId,
        CloseShiftRequest request,
        Guid? actorUserId,
        CancellationToken cancellationToken)
    {
        if (request.ActualCashCounted < 0)
        {
            throw new BusinessException("INVALID_ACTUAL_CASH", "Tiền kiểm đếm thực tế không được âm.");
        }

        // Bắt buộc Invariant: RetainedFloat + DroppedToSafe == ActualCashCounted
        decimal allocatedSum = request.RetainedFloatAmount + request.DroppedToSafeAmount;
        if (Math.Abs(allocatedSum - request.ActualCashCounted) > 0.01m)
        {
            throw new BusinessException(
                "INVALID_CASH_ALLOCATION",
                $"Tổng tiền để lại két ({request.RetainedFloatAmount:N0}đ) và tiền nộp két an toàn ({request.DroppedToSafeAmount:N0}đ) " +
                $"không khớp với tiền mặt thực đếm ({request.ActualCashCounted:N0}đ). Chênh lệch: {Math.Abs(allocatedSum - request.ActualCashCounted):N0}đ.");
        }

        var shift = await _shiftRepository.GetByIdAsync(shiftId, cancellationToken);
        if (shift == null)
        {
            throw new BusinessException("SHIFT_NOT_FOUND", "Không tìm thấy ca làm việc.");
        }

        if (actorUserId.HasValue)
        {
            await EnsureActorCanCloseShiftAsync(shift, actorUserId.Value, "SHIFT_ACTOR_DENIED", requireBranchMatch: true, cancellationToken);
        }

        if (shift.Status != ShiftState.Open && shift.Status != ShiftState.Closing)
        {
            throw new BusinessException("SHIFT_ALREADY_CLOSED", "Ca làm việc này đã được chốt trước đó.");
        }

        // Bắt buộc: Chặn chốt ca nếu còn phiếu chi PendingApproval
        var hasPending = shift.CashMovements.Any(m => m.Status == CashMovementStatus.PendingApproval);
        if (hasPending)
        {
            throw new BusinessException(
                "PENDING_CASH_MOVEMENTS",
                "Ca làm việc vẫn còn phiếu chi đang chờ Chủ cửa hàng phê duyệt. Vui lòng phê duyệt hoặc hủy các phiếu này trước khi chốt ca.");
        }

        // Truy vấn số liệu bán hàng gắn với ShiftId từ Orders
        var (cashSales, bankRevenue, ordersCount) = await _shiftRepository.GetShiftSalesMetricsAsync(shiftId, cancellationToken);

        // Công thức tính tiền lý thuyết G: OpeningFloat + CashSales + TotalCashIn - TotalCashOut
        decimal expectedCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut;
        decimal discrepancy = request.ActualCashCounted - expectedCash;

        if (Math.Abs(discrepancy) >= DiscrepancyReasonThreshold && string.IsNullOrWhiteSpace(request.DiscrepancyReason))
        {
            throw new BusinessException(
                "DISCREPANCY_REASON_REQUIRED",
                "Vui lòng nhập lý do chênh lệch tiền trong két (từ 1.000đ trở lên).");
        }

        Guid closingUserId = actorUserId ?? _tenantContext.CurrentUserId;
        shift.ClosedAtUtc = DateTime.UtcNow;
        shift.ClosedByUserId = closingUserId;

        CashierShiftEligibilityDto closingEligibility = await CheckCashierShiftEligibilityAsync(
            shift.BranchId, closingUserId, _tenantContext.CurrentRole, cancellationToken);
        shift.ClosedScheduleId = closingEligibility.ActiveSchedule?.ScheduleId ?? shift.OpenedScheduleId;

        shift.ActualCashCounted = request.ActualCashCounted;
        shift.ExpectedCash = expectedCash;
        shift.Discrepancy = discrepancy;
        shift.RetainedFloatAmount = request.RetainedFloatAmount;
        shift.DroppedToSafeAmount = request.DroppedToSafeAmount;
        shift.TotalBankRevenue = bankRevenue;
        shift.TotalCashSales = cashSales;
        shift.TotalOrdersCount = ordersCount;
        shift.ReceiverUserId = request.ReceiverUserId;
        if (!string.IsNullOrWhiteSpace(request.DiscrepancyReason))
        {
            shift.DiscrepancyReason = request.DiscrepancyReason.Trim();
        }
        shift.Status = ShiftState.Closed;
        shift.HandoverStatus = HandoverStatus.PENDING;
        shift.SnapshotLocked = true;
        shift.CashbookPostingStatus = CashbookPostingStatus.NotPosted;

        if (!string.IsNullOrWhiteSpace(request.EarlyOrLateReason))
        {
            var reasonTag = $"[GIẢI TRÌNH GIỜ CHỐT CA: {request.EarlyOrLateReason.Trim()}]";
            AppendUniqueNote(shift, reasonTag);
        }

        AppendUniqueNote(shift, request.Notes);

        await SyncShiftParticipantsOnCloseAsync(shift, closingUserId, closingEligibility.EmployeeName, cancellationToken);
        await QueueShiftDiscrepancyAsync(shift, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return MapToDetailResponse(shift);
    }

    public Task<ShiftDetailResponse> ConfirmHandoverAsync(
        Guid shiftId, ConfirmHandoverRequest request, string receiverUserId, CancellationToken cancellationToken = default)
        => _unitOfWork.ExecuteInTransactionAsync(
            token => ConfirmHandoverCoreAsync(shiftId, request, receiverUserId, token),
            cancellationToken, System.Data.IsolationLevel.Serializable);

    private async Task<ShiftDetailResponse> ConfirmHandoverCoreAsync(
        Guid shiftId, ConfirmHandoverRequest request, string receiverUserId, CancellationToken cancellationToken)
    {
        if (!string.Equals(_tenantContext.CurrentRole, "STORE_OWNER", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(_tenantContext.CurrentRole, "ADMIN", StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Chỉ Chủ cửa hàng hoặc Admin được xác nhận bàn giao ca.");

        var shift = await _shiftRepository.GetByIdAsync(shiftId, cancellationToken);
        if (shift == null)
        {
            throw new BusinessException("SHIFT_NOT_FOUND", "Không tìm thấy ca làm việc.");
        }

        if (shift.Status != ShiftState.Closed)
        {
            throw new BusinessException(
                "SHIFT_NOT_CLOSED",
                $"Ca làm việc '{shift.ShiftName}' ({shift.ShiftCode}) vẫn đang mở. Vui lòng chốt ca hoặc buộc đóng ca trước khi duyệt bàn giao.");
        }

        if (shift.HandoverStatus == HandoverStatus.CONFIRMED)
            throw new BusinessException("HANDOVER_ALREADY_CONFIRMED", "Ca đã được xác nhận bàn giao trước đó.");
        if (request.Status is not (HandoverStatus.CONFIRMED or HandoverStatus.DISPUTED))
            throw new BusinessException("INVALID_HANDOVER_STATUS", "Chỉ chấp nhận CONFIRMED hoặc DISPUTED.");
        if (request.Status == HandoverStatus.DISPUTED && string.IsNullOrWhiteSpace(request.DisputeReason))
            throw new BusinessException("DISPUTE_REASON_REQUIRED", "Bắt buộc nhập lý do khi tranh chấp bàn giao.");
        if (request.DisputeReason?.Length > 500)
            throw new BusinessException("DISPUTE_REASON_TOO_LONG", "Lý do tranh chấp tối đa 500 ký tự.");

        shift.HandoverStatus = request.Status;
        shift.ReceiverUserId = receiverUserId;

        if (request.Status == HandoverStatus.CONFIRMED
            && shift.CashbookPostingStatus != CashbookPostingStatus.Posted
            && _cashbookService != null)
        {
            await ShiftCashbookPoster.PostShiftToCashbookAsync(
                _cashbookService,
                shift,
                existingSafe: null,
                cancellationToken);
            shift.CashbookPostingStatus = CashbookPostingStatus.Posted;
        }

        if (request.Status == HandoverStatus.DISPUTED && !string.IsNullOrWhiteSpace(request.DisputeReason))
        {
            AppendUniqueNote(shift, $"[KHIẾU NẠI BÀN GIAO]: {request.DisputeReason.Trim()}");
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToDetailResponse(shift);
    }

    public async Task<ZReportResponse> GetZReportAsync(
        Guid shiftId,
        CancellationToken cancellationToken = default)
    {
        var shift = await _shiftRepository.GetByIdAsync(shiftId, cancellationToken);
        if (shift == null)
        {
            throw new BusinessException("SHIFT_NOT_FOUND", "Không tìm thấy ca làm việc.");
        }

        var (cashSales, bankRevenue, ordersCount) = await _shiftRepository.GetShiftSalesMetricsAsync(shiftId, cancellationToken);

        var movements = shift.CashMovements
            .OrderBy(m => m.OccurredAtUtc)
            .Select(MapToMovementDto)
            .ToList();

        return new ZReportResponse(
            shift.Id,
            shift.ShiftCode,
            shift.ShiftName,
            shift.BranchId,
            shift.Branch?.Name,
            shift.TillId,
            shift.OpenedAtUtc,
            shift.ClosedAtUtc,
            shift.OpeningFloat,
            cashSales,
            shift.TotalCashIn,
            shift.TotalCashOut,
            bankRevenue,
            ordersCount,
            shift.ExpectedCash,
            shift.ActualCashCounted,
            shift.Discrepancy,
            shift.RetainedFloatAmount,
            shift.DroppedToSafeAmount,
            shift.HandoverStatus,
            shift.ReceiverUserId,
            shift.Notes,
            movements,
            movements.Where(m => m.Category == CashMovementCategory.RETURN_REFUND && m.Status == CashMovementStatus.Recorded).Sum(m => m.Amount),
            cashSales - movements.Where(m => m.Category == CashMovementCategory.RETURN_REFUND && m.Status == CashMovementStatus.Recorded).Sum(m => m.Amount)
        );
    }

    public async Task<IReadOnlyList<ShiftDetailResponse>> GetShiftHistoryAsync(
        Guid branchId,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        CancellationToken cancellationToken = default)
    {
        var list = await _shiftRepository.GetHistoryAsync(branchId, fromUtc, toUtc, cancellationToken);
        foreach (var shift in list)
        {
            if (shift.Status == ShiftState.Open || shift.Status == ShiftState.Closing)
            {
                var (cashSales, bankRevenue, ordersCount) = await _shiftRepository.GetShiftSalesMetricsAsync(shift.Id, cancellationToken);
                shift.TotalCashSales = cashSales;
                shift.TotalBankRevenue = bankRevenue;
                shift.TotalOrdersCount = ordersCount;
                shift.ExpectedCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut;
            }
        }
        return list.Select(MapToDetailResponse).ToList();
    }

    public async Task<ShiftCashMovementDto> ApproveCashMovementAsync(
        Guid movementId,
        string approverName,
        CancellationToken cancellationToken = default)
        => await _unitOfWork.ExecuteInTransactionAsync(
            token => ApproveCashMovementCoreAsync(movementId, approverName, token),
            cancellationToken, System.Data.IsolationLevel.Serializable);

    private async Task<ShiftCashMovementDto> ApproveCashMovementCoreAsync(
        Guid movementId, string approverName, CancellationToken cancellationToken)
    {
        EnsureOwnerOrAdmin();
        var movement = await _shiftRepository.GetCashMovementByIdAsync(movementId, cancellationToken);
        if (movement == null)
        {
            throw new BusinessException("MOVEMENT_NOT_FOUND", "Không tìm thấy phiếu thu/chi két.");
        }

        if (movement.Status != CashMovementStatus.PendingApproval)
        {
            throw new BusinessException("INVALID_STATUS", "Chỉ có thể phê duyệt các phiếu đang ở trạng thái chờ duyệt.");
        }

        var shift = movement.Shift ?? await _shiftRepository.GetByIdAsync(movement.ShiftId, cancellationToken);
        if (shift is null || shift.Status != ShiftState.Open)
        {
            throw new BusinessException("SHIFT_NOT_OPEN", "Không thể phê duyệt phiếu chi của ca đã chốt hoặc đang khóa chốt ca.");
        }

        var (cashSales, _, _) = await _shiftRepository.GetShiftSalesMetricsAsync(movement.ShiftId, cancellationToken);
        var availableCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut;
        if (movement.Amount > availableCash)
            throw new BusinessException("EXCEED_DRAWER_CASH",
                $"Két quầy còn {Math.Max(0, availableCash):N0} đ, không đủ để duyệt phiếu chi {movement.Amount:N0} đ.");

        movement.Status = CashMovementStatus.Recorded;
        movement.ApprovedBy = approverName;
        movement.ApprovedAtUtc = DateTime.UtcNow;

        shift.TotalCashOut += movement.Amount;
        shift.ExpectedCash = availableCash - movement.Amount;

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return MapToMovementDto(movement);
    }

    public async Task<ShiftCashMovementDto> RejectCashMovementAsync(
        Guid movementId,
        string approverName,
        string reason,
        CancellationToken cancellationToken = default)
    {
        EnsureOwnerOrAdmin();
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new BusinessException("REQUIRED_REASON", "Vui lòng nhập lý do từ chối phiếu chi.");
        }

        var movement = await _shiftRepository.GetCashMovementByIdAsync(movementId, cancellationToken);
        if (movement == null)
        {
            throw new BusinessException("MOVEMENT_NOT_FOUND", "Không tìm thấy phiếu thu/chi két.");
        }

        if (movement.Status != CashMovementStatus.PendingApproval)
        {
            throw new BusinessException("INVALID_STATUS", "Chỉ có thể từ chối các phiếu đang ở trạng thái chờ duyệt.");
        }

        if (movement.Shift != null && movement.Shift.Status != ShiftState.Open)
        {
            throw new BusinessException("SHIFT_NOT_OPEN", "Không thể từ chối phiếu chi của ca đã chốt.");
        }

        movement.Status = CashMovementStatus.Rejected;
        movement.ApprovedBy = approverName;
        movement.RejectionReason = reason.Trim();
        movement.ApprovedAtUtc = DateTime.UtcNow;

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return MapToMovementDto(movement);
    }

    public async Task<ShiftCashMovementDto> CancelCashMovementAsync(
        Guid movementId,
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var movement = await _shiftRepository.GetCashMovementByIdAsync(movementId, cancellationToken);
        if (movement == null)
        {
            throw new BusinessException("MOVEMENT_NOT_FOUND", "Không tìm thấy phiếu thu/chi két.");
        }

        if (movement.Status != CashMovementStatus.PendingApproval)
        {
            throw new BusinessException("INVALID_STATUS", "Chỉ có thể hủy phiếu đang ở trạng thái chờ duyệt.");
        }

        var role = _tenantContext.CurrentRole;
        var isOwner = string.Equals(role, MT_GRMS.Domain.Constants.SystemRoles.StoreOwner, StringComparison.OrdinalIgnoreCase)
            || string.Equals(role, "StoreOwner", StringComparison.OrdinalIgnoreCase)
            || string.Equals(role, "ADMIN", StringComparison.OrdinalIgnoreCase)
            || string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase);
        if (!isOwner)
        {
            if (movement.Shift != null && _tenantContext.CurrentBranchId.HasValue && movement.Shift.BranchId != _tenantContext.CurrentBranchId.Value)
            {
                throw new UnauthorizedAccessException("Không có quyền hủy phiếu chi của chi nhánh khác.");
            }
            if (movement.CreatedBy != Guid.Empty && currentUserId != Guid.Empty && movement.CreatedBy != currentUserId)
            {
                throw new UnauthorizedAccessException("Chỉ người lập phiếu hoặc chủ cửa hàng mới được hủy phiếu chi này.");
            }
        }

        movement.Status = CashMovementStatus.Cancelled;
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return MapToMovementDto(movement);
    }

    public async Task<ShiftCashMovementDto> ConfirmCashDropAsync(
        Guid movementId,
        string ownerName,
        CancellationToken cancellationToken = default)
        => await _unitOfWork.ExecuteInTransactionAsync(
            token => ConfirmCashDropCoreAsync(movementId, ownerName, token),
            cancellationToken, System.Data.IsolationLevel.Serializable);

    private async Task<ShiftCashMovementDto> ConfirmCashDropCoreAsync(
        Guid movementId, string ownerName, CancellationToken cancellationToken)
    {
        EnsureOwnerOrAdmin();
        var movement = await _shiftRepository.GetCashMovementByIdAsync(movementId, cancellationToken);
        if (movement == null)
        {
            throw new BusinessException("MOVEMENT_NOT_FOUND", "Không tìm thấy phiếu thu/chi két.");
        }

        if (movement.Category != CashMovementCategory.CASH_DRAW)
        {
            throw new BusinessException("INVALID_CATEGORY", "Chỉ phiếu rút két nộp chủ mới cần xác nhận nhận tiền.");
        }

        if (movement.PostedAtUtc.HasValue)
            return MapToMovementDto(movement);

        var shift = movement.Shift ?? await _shiftRepository.GetByIdAsync(movement.ShiftId, cancellationToken);
        if (shift is null || movement.Status != CashMovementStatus.Recorded)
            throw new BusinessException("INVALID_STATUS", "Phiếu rút két chưa được ghi nhận trong ca.");
        var cashbook = _cashbookService
            ?? throw new BusinessException("CASHBOOK_UNAVAILABLE", "Không thể ghi tiền nộp vào két sắt.");
        var safe = await cashbook.GetOrCreateSafeAsync(shift.BranchId, cancellationToken);
        await cashbook.ReceiveCashAsync(safe.Id, FinanceAccountType.Safe, movement.Amount, "CASH_DROP",
            movement.Id, $"DROP-{movement.Id:N}", "Nhận tiền rút từ két quầy", cancellationToken);
        movement.PostedAtUtc = DateTime.UtcNow;
        movement.IsConfirmedByOwner = true;
        movement.ConfirmedByOwnerAtUtc = DateTime.UtcNow;
        movement.ApprovedBy = ownerName;

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return MapToMovementDto(movement);
    }

    public async Task<PendingMovementsSummaryResponse> GetPendingMovementsSummaryAsync(
        Guid? branchId,
        CancellationToken cancellationToken = default)
    {
        EnsureOwnerOrAdmin();
        var list = await _shiftRepository.GetPendingMovementsAsync(branchId, cancellationToken);
        var dtos = list.Select(MapToMovementDto).ToList();
        int pendingApprovals = dtos.Count(m => m.Status == CashMovementStatus.PendingApproval);
        int unconfirmedDrops = dtos.Count(m => m.Category == CashMovementCategory.CASH_DRAW && !m.IsConfirmedByOwner);

        return new PendingMovementsSummaryResponse(pendingApprovals, unconfirmedDrops, dtos);
    }

    public async Task<CashMovementSettingsDto> GetCashMovementSettingsAsync(CancellationToken cancellationToken = default)
    {
        var config = await _shiftRepository.GetPaymentConfigAsync(_tenantContext.CurrentTenantId, cancellationToken);
        return new CashMovementSettingsDto(
            config?.CashOutApprovalThreshold ?? 200000m,
            config?.CashOutShiftTotalLimit ?? 0m
        );
    }

    public async Task<CashMovementSettingsDto> UpdateCashMovementSettingsAsync(
        UpdateCashMovementSettingsRequest request,
        CancellationToken cancellationToken = default)
    {
        EnsureOwnerOrAdmin();
        if (request.CashOutApprovalThreshold < 0)
        {
            throw new BusinessException("INVALID_THRESHOLD", "Hạn mức duyệt chi không được âm.");
        }

        if (request.CashOutShiftTotalLimit < 0)
        {
            throw new BusinessException("INVALID_SHIFT_LIMIT", "Trần tổng chi trong ca không được âm.");
        }

        var config = await _shiftRepository.GetPaymentConfigAsync(_tenantContext.CurrentTenantId, cancellationToken)
            ?? throw new BusinessException("TENANT_NOT_FOUND", "Không tìm thấy cửa hàng để lưu hạn mức chi.");

        config.CashOutApprovalThreshold = request.CashOutApprovalThreshold;
        config.CashOutShiftTotalLimit = request.CashOutShiftTotalLimit;
        config.UpdatedAt = DateTime.UtcNow;

        await _shiftRepository.SavePaymentConfigAsync(config, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return new CashMovementSettingsDto(config.CashOutApprovalThreshold, config.CashOutShiftTotalLimit);
    }

    public async Task<ShiftDetailResponse> StartClosingShiftAsync(
        Guid shiftId,
        Guid userId,
        StartClosingShiftRequest request,
        CancellationToken cancellationToken = default)
    {
        var shift = await _shiftRepository.GetByIdAsync(shiftId, cancellationToken);
        if (shift == null)
        {
            throw new BusinessException("SHIFT_NOT_FOUND", "Không tìm thấy ca làm việc.");
        }

        if (shift.Status != ShiftState.Open)
        {
            throw new BusinessException("INVALID_SHIFT_STATE", "Chỉ có thể bắt đầu chốt ca khi ca đang mở (Open).");
        }

        await EnsureClosingParticipantAsync(shift, userId, cancellationToken);

        var (cashSales, bankRevenue, ordersCount) = await _shiftRepository.GetShiftSalesMetricsAsync(shiftId, cancellationToken);
        shift.TotalCashSales = cashSales;
        shift.TotalBankRevenue = bankRevenue;
        shift.TotalOrdersCount = ordersCount;
        shift.ExpectedCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut;

        shift.Status = ShiftState.Closing;
        shift.ClosingStartedByUserId = userId;
        shift.ClosingStartedAtUtc = DateTime.UtcNow;

        AppendUniqueNote(shift, request.Notes);

        await QueueShiftDiscrepancyAsync(shift, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return MapToDetailResponse(shift);
    }

    public async Task<ShiftDetailResponse> CancelClosingShiftAsync(
        Guid shiftId,
        Guid userId,
        CancelClosingShiftRequest request,
        CancellationToken cancellationToken = default)
    {
        var shift = await _shiftRepository.GetByIdAsync(shiftId, cancellationToken);
        if (shift == null)
        {
            throw new BusinessException("SHIFT_NOT_FOUND", "Không tìm thấy ca làm việc.");
        }

        if (shift.Status != ShiftState.Closing)
        {
            throw new BusinessException("INVALID_SHIFT_STATE", "Chỉ có thể hủy chốt ca khi ca đang ở trạng thái kiểm đếm (Closing).");
        }

        await EnsureClosingParticipantAsync(shift, userId, cancellationToken);

        shift.Status = ShiftState.Open;
        shift.ClosingStartedByUserId = null;
        shift.ClosingStartedAtUtc = null;
        shift.ActualCashCounted = null;
        shift.Discrepancy = null;


        if (!string.IsNullOrWhiteSpace(request.Reason))
        {
            var cancelNote = $"[Hủy chốt ca lúc {DateTime.UtcNow:HH:mm dd/MM}: {request.Reason}]";
            shift.Notes = string.IsNullOrWhiteSpace(shift.Notes) ? cancelNote : $"{shift.Notes} | {cancelNote}";
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return MapToDetailResponse(shift);
    }

    public async Task<ShiftDetailResponse> UpdateCountedCashAsync(
        Guid shiftId,
        Guid userId,
        UpdateCountedCashRequest request,
        CancellationToken cancellationToken = default)
    {
        var shift = await _shiftRepository.GetByIdAsync(shiftId, cancellationToken);
        if (shift == null)
        {
            throw new BusinessException("SHIFT_NOT_FOUND", "Không tìm thấy ca làm việc.");
        }

        if (shift.Status != ShiftState.Closing)
        {
            throw new BusinessException("INVALID_SHIFT_STATE", "Chỉ có thể cập nhật số tiền đếm khi ca đang ở trạng thái kiểm đếm (Closing).");
        }

        await EnsureClosingParticipantAsync(shift, userId, cancellationToken);

        if (request.CountedCash < 0)
        {
            throw new BusinessException("INVALID_ACTUAL_CASH", "Tiền kiểm đếm thực tế không được âm.");
        }

        var (cashSales, bankRevenue, ordersCount) = await _shiftRepository.GetShiftSalesMetricsAsync(shiftId, cancellationToken);
        shift.TotalCashSales = cashSales;
        shift.TotalBankRevenue = bankRevenue;
        shift.TotalOrdersCount = ordersCount;
        shift.ExpectedCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut;

        shift.ActualCashCounted = request.CountedCash;
        shift.Discrepancy = shift.ActualCashCounted - shift.ExpectedCash;

        AppendUniqueNote(shift, request.Notes);

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return MapToDetailResponse(shift);
    }

    public async Task<ShiftDetailResponse> ConfirmCloseShiftAsync(
        Guid shiftId,
        Guid userId,
        string userName,
        ConfirmCloseShiftRequest request,
        CancellationToken cancellationToken = default)
    {
        var shift = await _shiftRepository.GetByIdAsync(shiftId, cancellationToken);
        if (shift == null)
        {
            throw new BusinessException("SHIFT_NOT_FOUND", "Không tìm thấy ca làm việc.");
        }

        if (shift.Status != ShiftState.Closing)
        {
            throw new BusinessException("INVALID_SHIFT_STATE", "Ca làm việc này đã được chốt trước đó.");
        }

        await EnsureClosingParticipantAsync(shift, userId, cancellationToken);

        if (request.ActualCashCounted < 0)
        {
            throw new BusinessException("INVALID_ACTUAL_CASH", "Tiền kiểm đếm thực tế không được âm.");
        }

        if (request.RetainedFloatAmount < 0 || request.DroppedToSafeAmount < 0)
            throw new BusinessException("INVALID_CASH_ALLOCATION", "Tiền để lại két và tiền nộp két không được âm.");
        if (request.ReceiverUserId?.Length > 100)
            throw new BusinessException("RECEIVER_TOO_LONG", "Người nhận ca tối đa 100 ký tự.");
        if (request.Notes?.Length > 500 || request.EarlyOrLateReason?.Length > 500 || request.DiscrepancyReason?.Length > 500)
            throw new BusinessException("NOTE_TOO_LONG", "Ghi chú và lý do tối đa 500 ký tự.");

        decimal allocatedSum = request.RetainedFloatAmount + request.DroppedToSafeAmount;
        if (Math.Abs(allocatedSum - request.ActualCashCounted) > 0.01m)
        {
            throw new BusinessException(
                "INVALID_CASH_ALLOCATION",
                $"Tổng tiền để lại két ({request.RetainedFloatAmount:N0}đ) và tiền nộp két an toàn ({request.DroppedToSafeAmount:N0}đ) " +
                $"không khớp với tiền mặt thực đếm ({request.ActualCashCounted:N0}đ). Chênh lệch: {Math.Abs(allocatedSum - request.ActualCashCounted):N0}đ.");
        }

        var hasPending = shift.CashMovements.Any(m => m.Status == CashMovementStatus.PendingApproval);
        if (hasPending)
        {
            throw new BusinessException(
                "PENDING_CASH_MOVEMENTS",
                "Không thể chốt ca do còn phiếu chi tiền đang chờ Chủ cửa hàng phê duyệt. Vui lòng duyệt hoặc từ chối phiếu chi trước khi đóng ca.");
        }

        var (cashSales, bankRevenue, ordersCount) = await _shiftRepository.GetShiftSalesMetricsAsync(shiftId, cancellationToken);
        shift.TotalBankRevenue = bankRevenue;
        shift.TotalCashSales = cashSales;
        shift.TotalOrdersCount = ordersCount;
        shift.ExpectedCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut;

        shift.ActualCashCounted = request.ActualCashCounted;
        shift.Discrepancy = shift.ActualCashCounted - shift.ExpectedCash;
        if (Math.Abs(shift.Discrepancy.Value) >= DiscrepancyReasonThreshold && string.IsNullOrWhiteSpace(request.DiscrepancyReason))
            throw new BusinessException("DISCREPANCY_REASON_REQUIRED", "Vui lòng nhập lý do chênh lệch tiền trong két (từ 1.000đ trở lên).");
        shift.DiscrepancyReason = request.DiscrepancyReason?.Trim();

        shift.RetainedFloatAmount = request.RetainedFloatAmount;
        shift.DroppedToSafeAmount = request.DroppedToSafeAmount;
        shift.ReceiverUserId = request.ReceiverUserId;
        shift.ClosedAtUtc = DateTime.UtcNow;
        shift.ClosedByUserId = userId;
        var closingEligibility = await CheckCashierShiftEligibilityAsync(
            shift.BranchId, userId, _tenantContext.CurrentRole, cancellationToken);
        shift.ClosedScheduleId = closingEligibility.ActiveSchedule?.ScheduleId ?? shift.OpenedScheduleId;
        shift.Status = ShiftState.Closed;
        shift.HandoverStatus = HandoverStatus.PENDING;
        shift.SnapshotLocked = true;
        shift.CashbookPostingStatus = CashbookPostingStatus.NotPosted;

        if (!string.IsNullOrWhiteSpace(request.EarlyOrLateReason))
        {
            var reasonTag = $"[GIẢI TRÌNH GIỜ CHỐT CA: {request.EarlyOrLateReason.Trim()}]";
            AppendUniqueNote(shift, reasonTag);
        }

        AppendUniqueNote(shift, request.Notes);

        string? closerName;
        if (!string.IsNullOrWhiteSpace(userName))
        {
            closerName = userName;
        }
        else
        {
            closerName = closingEligibility.EmployeeName;
        }
        await SyncShiftParticipantsOnCloseAsync(shift, userId, closerName, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return MapToDetailResponse(shift);
    }

    public Task<ShiftDetailResponse> ForceCloseShiftAsync(
        Guid shiftId, Guid ownerUserId, ForceCloseShiftRequest request, CancellationToken cancellationToken = default)
        => _unitOfWork.ExecuteInTransactionAsync(
            token => ForceCloseShiftCoreAsync(shiftId, ownerUserId, request, token),
            cancellationToken, System.Data.IsolationLevel.Serializable);

    private async Task<ShiftDetailResponse> ForceCloseShiftCoreAsync(
        Guid shiftId, Guid ownerUserId, ForceCloseShiftRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            throw new BusinessException("REASON_REQUIRED", "Lý do đóng ca cưỡng bức là bắt buộc.");
        }
        if (request.Reason.Length > 500 || request.Notes?.Length > 500)
            throw new BusinessException("NOTE_TOO_LONG", "Lý do và ghi chú tối đa 500 ký tự.");
        if (request.RetainedFloatAmount < 0 || request.DroppedToSafeAmount < 0)
            throw new BusinessException("INVALID_CASH_ALLOCATION", "Tiền để lại két và tiền nộp két không được âm.");

        if (request.ActualCashCounted < 0)
        {
            throw new BusinessException("INVALID_ACTUAL_CASH", "Tiền kiểm đếm thực tế không được âm.");
        }

        decimal allocatedSum = request.RetainedFloatAmount + request.DroppedToSafeAmount;
        if (Math.Abs(allocatedSum - request.ActualCashCounted) > 0.01m)
        {
            throw new BusinessException(
                "INVALID_CASH_ALLOCATION",
                $"Tổng tiền để lại két ({request.RetainedFloatAmount:N0}đ) và tiền nộp két an toàn ({request.DroppedToSafeAmount:N0}đ) " +
                $"không khớp với tiền mặt thực đếm ({request.ActualCashCounted:N0}đ). Chênh lệch: {Math.Abs(allocatedSum - request.ActualCashCounted):N0}đ.");
        }

        var shift = await _shiftRepository.GetByIdAsync(shiftId, cancellationToken);
        if (shift == null)
        {
            throw new BusinessException("SHIFT_NOT_FOUND", "Không tìm thấy ca làm việc.");
        }

        if (shift.Status is ShiftState.Closed or ShiftState.ForceClosed)
        {
            throw new BusinessException("SHIFT_ALREADY_CLOSED", "Ca làm việc này đã được chốt trước đó.");
        }
        if (shift.CashierUserId == ownerUserId)
            throw new BusinessException("CANNOT_FORCE_CLOSE_OWN_SHIFT", "Chủ cửa hàng phải tự chốt ca của mình theo luồng đóng ca thông thường.");
        if (shift.CashMovements.Any(m => m.Status == CashMovementStatus.PendingApproval))
            throw new BusinessException("PENDING_CASH_MOVEMENTS", "Không thể buộc đóng khi còn phiếu thu/chi chờ duyệt.");

        var (cashSales, bankRevenue, ordersCount) = await _shiftRepository.GetShiftSalesMetricsAsync(shiftId, cancellationToken);
        shift.TotalBankRevenue = bankRevenue;
        shift.TotalCashSales = cashSales;
        shift.TotalOrdersCount = ordersCount;
        shift.ExpectedCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut;

        shift.ActualCashCounted = request.ActualCashCounted;
        shift.Discrepancy = shift.ActualCashCounted - shift.ExpectedCash;
        shift.RetainedFloatAmount = request.RetainedFloatAmount;
        shift.DroppedToSafeAmount = request.DroppedToSafeAmount;
        shift.ClosedAtUtc = DateTime.UtcNow;
        shift.ClosedByUserId = ownerUserId;
        shift.ForceCloseReason = request.Reason.Trim();
        shift.Status = ShiftState.ForceClosed;
        shift.HandoverStatus = HandoverStatus.CONFIRMED;
        shift.SnapshotLocked = true;
        if (_cashbookService != null)
        {
            await ShiftCashbookPoster.PostShiftToCashbookAsync(
                _cashbookService,
                shift,
                existingSafe: null,
                cancellationToken);
            shift.CashbookPostingStatus = CashbookPostingStatus.Posted;
        }
        else
        {
            shift.CashbookPostingStatus = CashbookPostingStatus.NotPosted;
        }

        await SyncShiftParticipantsOnCloseAsync(shift, ownerUserId, "Chủ cửa hàng", cancellationToken);
        await QueueShiftDiscrepancyAsync(shift, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return MapToDetailResponse(shift);
    }

    private Task QueueShiftDiscrepancyAsync(ShiftZReport shift, CancellationToken ct)
    {
        if (_notificationOutbox == null || shift.Discrepancy is not decimal discrepancy || Math.Abs(discrepancy) < DiscrepancyReasonThreshold)
            return Task.CompletedTask;

        return _notificationOutbox.EnqueueShiftDiscrepancyAsync(shift, discrepancy, ct);
    }

    public async Task RecordParticipantAsync(
        Guid shiftId,
        Guid userId,
        string? userName,
        string? fullName,
        CancellationToken cancellationToken = default)
    {
        var shift = await _shiftRepository.GetByIdAsync(shiftId, cancellationToken)
            ?? throw new BusinessException("SHIFT_NOT_FOUND", "Không tìm thấy ca làm việc.");
        if (shift.Status != ShiftState.Open)
            throw new BusinessException("INVALID_SHIFT_STATE", "Chỉ ghi nhận tham gia khi ca đang mở.");
        var participants = ReadParticipants(shift).ToList();
        var index = participants.FindIndex(p => p.UserId == userId);
        var now = DateTime.UtcNow;
        if (index < 0)
            participants.Add(new ShiftParticipantDto(Guid.NewGuid(), shiftId, userId, userName, fullName, now, now));
        else
        {
            var previous = participants[index];
            participants[index] = previous with {
                UserName = string.IsNullOrWhiteSpace(userName) ? previous.UserName : userName,
                FullName = string.IsNullOrWhiteSpace(fullName) ? previous.FullName : fullName,
                LastActiveAtUtc = now
            };
        }
        shift.ParticipantsJson = JsonSerializer.Serialize(participants);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    public Task<Guid?> ResolveBranchIdAsync(string? branchIdOrCode, CancellationToken cancellationToken = default)
    {
        return _shiftRepository.ResolveBranchIdAsync(branchIdOrCode, cancellationToken);
    }

    private void EnsureActorCanOperateShift(ShiftZReport shift, Guid actorUserId)
    {
        if (actorUserId == Guid.Empty ||
            string.IsNullOrWhiteSpace(_tenantContext.CurrentTenantId) ||
            !string.Equals(shift.TenantId, _tenantContext.CurrentTenantId, StringComparison.Ordinal))
        {
            throw new BusinessException("SHIFT_ACTOR_DENIED", "Không xác thực được quyền thao tác ca làm việc.");
        }

        if (IsOwnerOrAdmin())
        {
            return;
        }

        if ((_tenantContext.CurrentRole.Equals("STAFF", StringComparison.OrdinalIgnoreCase) ||
             _tenantContext.CurrentRole.Equals("EMPLOYEE", StringComparison.OrdinalIgnoreCase)) &&
            _tenantContext.CurrentBranchId == shift.BranchId &&
            (shift.CashierUserId == actorUserId || ReadParticipants(shift).Any(p => p.UserId == actorUserId)))
        {
            return;
        }

        throw new BusinessException("SHIFT_ACTOR_DENIED", "Chỉ nhân viên đã tham gia ca tại chi nhánh được phân công mới được thao tác chốt ca.");
    }

    private bool IsOwnerOrAdmin() =>
        _tenantContext.CurrentRole.Equals("STORE_OWNER", StringComparison.OrdinalIgnoreCase) ||
        _tenantContext.CurrentRole.Equals("StoreOwner", StringComparison.OrdinalIgnoreCase) ||
        _tenantContext.CurrentRole.Equals("ADMIN", StringComparison.OrdinalIgnoreCase) ||
        _tenantContext.CurrentRole.Equals("Admin", StringComparison.OrdinalIgnoreCase);

    private void EnsureOwnerOrAdmin()
    {
        if (!IsOwnerOrAdmin())
        {
            throw new UnauthorizedAccessException("Chỉ Chủ hộ kinh doanh hoặc Quản trị viên mới được duyệt, xác nhận hoặc cấu hình dòng tiền ca.");
        }
    }

    private static void AppendUniqueNote(ShiftZReport shift, string? rawNote)
    {
        if (string.IsNullOrWhiteSpace(rawNote)) return;
        var trimmed = rawNote.Trim();
        if (string.IsNullOrWhiteSpace(shift.Notes))
        {
            shift.Notes = trimmed;
            return;
        }
        var segments = shift.Notes.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Any(s => string.Equals(s, trimmed, StringComparison.OrdinalIgnoreCase)) ||
            shift.Notes.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        shift.Notes = $"{shift.Notes} | {trimmed}";
    }

    private static DateTime ToUtcKind(DateTime dt) =>
        dt.Kind == DateTimeKind.Utc ? dt : dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : DateTime.SpecifyKind(dt, DateTimeKind.Utc);

    private static DateTime? ToUtcKind(DateTime? dt) =>
        dt.HasValue ? ToUtcKind(dt.Value) : null;

    private static ShiftCashMovementDto MapToMovementDto(ShiftCashMovement movement)
    {
        return new ShiftCashMovementDto(
            movement.Id,
            movement.ShiftId,
            movement.MovementType,
            movement.Category,
            movement.Amount,
            movement.Reason,
            movement.CreatedByName,
            ToUtcKind(movement.OccurredAtUtc),
            movement.Status,
            movement.ApprovedBy,
            ToUtcKind(movement.ApprovedAtUtc),
            movement.RejectionReason,
            movement.IsConfirmedByOwner,
            ToUtcKind(movement.ConfirmedByOwnerAtUtc)
        );
    }

    private static ShiftDetailResponse MapToDetailResponse(ShiftZReport shift)
    {
        var movements = shift.CashMovements
            .OrderBy(m => m.OccurredAtUtc)
            .Select(MapToMovementDto)
            .ToList();

        var participants = ReadParticipants(shift).OrderBy(p => p.JoinedAtUtc).ToList();
        var confirmations = Array.Empty<ShiftCloseConfirmationDto>();

        return new ShiftDetailResponse(
            shift.Id,
            shift.TenantId,
            shift.BranchId,
            shift.Branch?.Name,
            shift.TillId,
            shift.ShiftCode,
            shift.ShiftName,
            shift.CashierUserId,
            shift.ReceiverUserId,
            shift.PrevShiftId,
            ToUtcKind(shift.OpenedAtUtc),
            ToUtcKind(shift.ClosedAtUtc),
            shift.OpeningFloatExpected,
            shift.OpeningFloat,
            shift.OpeningDiscrepancy,
            shift.TotalCashIn,
            shift.TotalCashOut,
            shift.TotalBankRevenue,
            shift.TotalOrdersCount,
            shift.ExpectedCash,
            shift.ActualCashCounted,
            shift.Discrepancy,
            shift.RetainedFloatAmount,
            shift.DroppedToSafeAmount,
            shift.HandoverStatus,
            shift.Status,
            shift.Notes,
            movements,
            shift.ClosingStartedByUserId,
            ToUtcKind(shift.ClosingStartedAtUtc),
            shift.ClosedByUserId,
            shift.ForceCloseReason,
            participants,
            confirmations,
            shift.DiscrepancyReason,
            shift.OpenedScheduleId,
            shift.ClosedScheduleId,
            shift.TotalCashSales
        );
    }

    /// <summary>
    /// Kiểm tra nhân viên có đủ điều kiện mở ca, bán hàng và đóng ca POS tại chi nhánh hay không.
    /// Thứ tự ưu tiên:
    /// 1. Chủ cửa hàng / Quản lý / Admin -> miễn kiểm tra lịch.
    /// 2. Đã Check-in, chưa Check-out, đang trong khung giờ ca (+ OT duyệt + 15p grace) -> cho mở ca, bán, đóng ca.
    /// 3. Đã Check-in nhưng quá giờ ca -> khóa mở ca & bán hàng (SHIFT_EXPIRED_NEED_OT), vẫn cho đóng ca để bàn giao.
    /// 4. Có lịch nhưng chưa Check-in (NOT_CHECKED_IN) -> đã Check-out (ALREADY_CHECKED_OUT) -> nghỉ phép (SHIFT_ON_LEAVE) -> không có lịch (NO_SCHEDULE).
    /// </summary>
    public async Task<CashierShiftEligibilityDto> CheckCashierShiftEligibilityAsync(
        Guid branchId,
        Guid userId,
        string? userRole,
        CancellationToken cancellationToken = default)
    {
        var roleUpper = (userRole ?? _tenantContext.CurrentRole ?? string.Empty).ToUpperInvariant();

        // 1. Miễn trừ cho Chủ cửa hàng / Quản lý / Admin
        if (roleUpper.Contains("OWNER") || roleUpper.Contains("ADMIN") || roleUpper.Contains("MANAGER"))
        {
            return new CashierShiftEligibilityDto(
                IsAllowed: true,
                IsExempt: true,
                Role: roleUpper,
                EmployeeName: "Quản lý / Chủ cửa hàng",
                Reason: null,
                ActiveSchedule: null,
                CanOpenShift: true,
                CanSell: true,
                CanCloseShift: true,
                ReasonCode: null
            );
        }

        // 2. Tra cứu hồ sơ nhân viên qua UserId (ưu tiên CurrentRawUserId cho tài khoản string ID như usr_employee_*)
        var rawCurrentUserId = (userId == Guid.Empty || userId == _tenantContext.CurrentUserId)
            ? _tenantContext.CurrentRawUserId
            : null;
        var employee = !string.IsNullOrWhiteSpace(rawCurrentUserId)
            ? await _shiftRepository.GetEmployeeByUserIdAsync(rawCurrentUserId, cancellationToken)
            : null;
        if (employee == null && userId != Guid.Empty && !string.Equals(rawCurrentUserId, userId.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            employee = await _shiftRepository.GetEmployeeByUserIdAsync(userId.ToString(), cancellationToken);
        }
        if (employee == null)
        {
            return new CashierShiftEligibilityDto(
                IsAllowed: false,
                IsExempt: false,
                Role: roleUpper,
                EmployeeName: null,
                Reason: "Không tìm thấy hồ sơ nhân viên tương ứng với tài khoản đăng nhập.",
                ActiveSchedule: null,
                CanOpenShift: false,
                CanSell: false,
                CanCloseShift: false,
                ReasonCode: "EMPLOYEE_NOT_FOUND"
            );
        }

        // 3. Lấy lịch hôm nay và lịch hôm qua có khả năng vắt qua 00:00 (ca qua đêm hoặc OT qua đêm) theo UTC+7
        var nowVn = DateTime.UtcNow.AddHours(7);
        var todayDate = nowVn.Date;
        var todaySchedules = await _shiftRepository.GetCashierSchedulesAsync(employee.Id, branchId, todayDate, cancellationToken)
            ?? Array.Empty<Domain.Entities.HR.EmployeeSchedule>();
        var yesterdaySchedules = await _shiftRepository.GetCashierSchedulesAsync(employee.Id, branchId, todayDate.AddDays(-1), cancellationToken)
            ?? Array.Empty<Domain.Entities.HR.EmployeeSchedule>();

        var carryoverFromYesterday = yesterdaySchedules
            .Where(s => GetScheduleWindowVn(s).EffectiveEnd > todayDate)
            .ToList();

        var schedules = carryoverFromYesterday.Concat(todaySchedules).ToList();
        if (schedules.Count == 0)
        {
            return new CashierShiftEligibilityDto(
                IsAllowed: false,
                IsExempt: false,
                Role: roleUpper,
                EmployeeName: employee.FullName,
                Reason: "Bạn không có lịch làm việc trong ca hiện tại của chi nhánh.",
                ActiveSchedule: null,
                CanOpenShift: false,
                CanSell: false,
                CanCloseShift: false,
                ReasonCode: "NO_SCHEDULE"
            );
        }

        // 4. Ưu tiên tìm ca hợp lệ đã Check-in, chưa Check-out, đang trong khung [openWindowStart, effectiveEnd]
        Domain.Entities.HR.EmployeeSchedule? expiredCheckedIn = null;
        DateTime? expiredEffectiveEnd = null;
        Domain.Entities.HR.EmployeeSchedule? pendingCheckIn = null;
        Domain.Entities.HR.EmployeeSchedule? checkedOutSchedule = null;
        bool hasLeaveSchedule = false;

        foreach (var s in schedules)
        {
            if (s.Status == ScheduleStatus.Cancelled) continue;
            if (s.IsLeave || s.Status == ScheduleStatus.OnLeave)
            {
                hasLeaveSchedule = true;
                continue;
            }

            var window = GetScheduleWindowVn(s);

            if (s.CheckInTime.HasValue && !s.CheckOutTime.HasValue)
            {
                if (nowVn >= window.OpenWindowStart && nowVn <= window.EffectiveEnd)
                {
                    bool hasClosedToday = await HasClosedShiftTodayAsync(branchId, todayDate, employee, userId, cancellationToken);
                    return new CashierShiftEligibilityDto(
                        IsAllowed: true,
                        IsExempt: false,
                        Role: roleUpper,
                        EmployeeName: employee.FullName,
                        Reason: null,
                        ActiveSchedule: ToCashierShiftInfo(s),
                        IsFullTime: employee.SalaryType == SalaryType.Monthly,
                        HasClosedShiftToday: hasClosedToday,
                        SalaryType: employee.SalaryType.ToString(),
                        CanOpenShift: true,
                        CanSell: true,
                        CanCloseShift: true,
                        ReasonCode: null,
                        EffectiveEndAtVn: window.EffectiveEnd,
                        ApprovedOvertimeMinutes: window.ApprovedOvertimeMinutes
                    );
                }

                // Đã điểm danh vào ca, chưa Check-out nhưng đã quá giờ kết ca + OT + 15p grace:
                // Khóa mở ca mới & khóa bán hàng, nhưng VẪN CHO ĐÓNG CA bàn giao.
                if (nowVn > window.EffectiveEnd && (expiredEffectiveEnd == null || window.EffectiveEnd > expiredEffectiveEnd))
                {
                    expiredCheckedIn = s;
                    expiredEffectiveEnd = window.EffectiveEnd;
                }
            }
            else if (!s.CheckInTime.HasValue && !s.CheckOutTime.HasValue && nowVn <= window.EffectiveEnd)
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
            var expiredWindow = GetScheduleWindowVn(expiredCheckedIn);
            return new CashierShiftEligibilityDto(
                IsAllowed: false,
                IsExempt: false,
                Role: roleUpper,
                EmployeeName: employee.FullName,
                Reason: "Ca làm việc đã kết thúc (ngoài khung lịch làm việc hợp lệ). Vui lòng đóng ca bàn giao hoặc chờ duyệt OT để tiếp tục bán.",
                ActiveSchedule: ToCashierShiftInfo(expiredCheckedIn),
                IsFullTime: employee.SalaryType == SalaryType.Monthly,
                SalaryType: employee.SalaryType.ToString(),
                CanOpenShift: false,
                CanSell: false,
                CanCloseShift: true,
                ReasonCode: "SHIFT_EXPIRED_NEED_OT",
                EffectiveEndAtVn: expiredWindow.EffectiveEnd,
                ApprovedOvertimeMinutes: expiredWindow.ApprovedOvertimeMinutes
            );
        }

        if (pendingCheckIn != null)
        {
            var pendingWindow = GetScheduleWindowVn(pendingCheckIn);
            return new CashierShiftEligibilityDto(
                IsAllowed: false,
                IsExempt: false,
                Role: roleUpper,
                EmployeeName: employee.FullName,
                Reason: "Vui lòng chấm công vào ca trước khi mở ca bán hàng.",
                ActiveSchedule: ToCashierShiftInfo(pendingCheckIn),
                IsFullTime: employee.SalaryType == SalaryType.Monthly,
                SalaryType: employee.SalaryType.ToString(),
                CanOpenShift: false,
                CanSell: false,
                CanCloseShift: false,
                ReasonCode: "NOT_CHECKED_IN",
                EffectiveEndAtVn: pendingWindow.EffectiveEnd,
                ApprovedOvertimeMinutes: pendingWindow.ApprovedOvertimeMinutes
            );
        }

        if (checkedOutSchedule != null)
        {
            return new CashierShiftEligibilityDto(
                IsAllowed: false,
                IsExempt: false,
                Role: roleUpper,
                EmployeeName: employee.FullName,
                Reason: "Bạn đã chấm công ra ca cho lịch làm việc hôm nay.",
                ActiveSchedule: ToCashierShiftInfo(checkedOutSchedule),
                CanOpenShift: false,
                CanSell: false,
                CanCloseShift: false,
                ReasonCode: "ALREADY_CHECKED_OUT"
            );
        }

        if (hasLeaveSchedule)
        {
            return new CashierShiftEligibilityDto(
                IsAllowed: false,
                IsExempt: false,
                Role: roleUpper,
                EmployeeName: employee.FullName,
                Reason: "Lịch làm việc hôm nay đang ở trạng thái nghỉ phép.",
                ActiveSchedule: null,
                CanOpenShift: false,
                CanSell: false,
                CanCloseShift: false,
                ReasonCode: "SHIFT_ON_LEAVE"
            );
        }

        return new CashierShiftEligibilityDto(
            IsAllowed: false,
            IsExempt: false,
            Role: roleUpper,
            EmployeeName: employee.FullName,
            Reason: "Hiện không nằm trong khung giờ lịch làm việc hợp lệ của bạn tại chi nhánh này.",
            ActiveSchedule: null,
            CanOpenShift: false,
            CanSell: false,
            CanCloseShift: false,
            ReasonCode: "NO_SCHEDULE"
        );
    }

    /// <summary>
    /// Kiểm tra trong ngày VN hôm nay nhân viên này đã từng mở hoặc đóng ca nào tại chi nhánh hay chưa (giữ tương thích ngược cho field HasClosedShiftToday).
    /// </summary>
    private async Task<bool> HasClosedShiftTodayAsync(
        Guid branchId,
        DateTime todayDateVn,
        Domain.Entities.HR.Employee employee,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var todayStartUtc = todayDateVn.AddHours(-7);
        var todayEndUtc = todayStartUtc.AddDays(1);
        var todayShifts = await _shiftRepository.GetHistoryAsync(branchId, todayStartUtc, todayEndUtc, cancellationToken);
        if (todayShifts == null || todayShifts.Count == 0) return false;

        var empUserGuid = ResolveUserGuid(employee.UserId, userId);
        return todayShifts.Any(sh =>
            sh.Status == ShiftState.Closed &&
            (sh.ClosedByUserId == empUserGuid ||
             (userId != Guid.Empty && sh.ClosedByUserId == userId) ||
             sh.CashierUserId == empUserGuid ||
             (userId != Guid.Empty && sh.CashierUserId == userId)));
    }

    /// <summary>
    /// Khung giờ làm việc quy đổi sang DateTime tuyệt đối theo giờ Việt Nam (UTC+7), hỗ trợ cả ca xuyên đêm và OT.
    /// </summary>
    private readonly record struct ScheduleWindowVn(
        DateTime PlannedStart,
        DateTime PlannedEnd,
        DateTime OpenWindowStart,
        DateTime EffectiveEnd,
        int ApprovedOvertimeMinutes);

    /// <summary>
    /// Tính toán khung giờ hợp lệ của một lịch HR:
    /// - Mở ca sớm tối đa 30 phút (OpenWindowStart).
    /// - Kết thúc hiệu lực = giờ kết ca dự kiến + OT đã duyệt + 15 phút gia hạn (EffectiveEnd).
    /// </summary>
    private static ScheduleWindowVn GetScheduleWindowVn(Domain.Entities.HR.EmployeeSchedule s)
    {
        var workDate = s.WorkDate.Date;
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
        var openWindowStart = plannedStart.AddMinutes(-ShiftEarlyOpenMinutes);
        var effectiveEnd = plannedEnd.AddMinutes(approvedOt + ShiftEndGraceMinutes);
        return new ScheduleWindowVn(plannedStart, plannedEnd, openWindowStart, effectiveEnd, approvedOt);
    }

    /// <summary>Chuyển entity lịch làm việc HR sang DTO rút gọn trả cho POS.</summary>
    private static CashierShiftInfo ToCashierShiftInfo(Domain.Entities.HR.EmployeeSchedule s) =>
        new(s.Id, s.ShiftCode, s.ShiftName, s.PlannedStartTime, s.PlannedEndTime);

    /// <summary>
    /// Chuyển UserId dạng chuỗi (UUID hoặc string ID như usr_employee_*) thành Guid nhất quán với TenantContext.
    /// </summary>
    private static Guid ResolveUserGuid(string? rawUserId, Guid fallback = default)
    {
        if (string.IsNullOrWhiteSpace(rawUserId))
        {
            return fallback;
        }

        if (Guid.TryParse(rawUserId, out var parsed))
        {
            return parsed;
        }

        return TenantContext.ResolveDeterministicGuid(rawUserId);
    }

    /// <summary>
    /// Kiểm tra quyền chốt/đóng ca theo mô hình trách nhiệm chung của ca:
    /// - Chủ cửa hàng / Admin / Manager: luôn được đóng ca.
    /// - Người mở ca hoặc người đã tham gia ca: được đóng ca.
    /// - Bất kỳ nhân viên nào cùng chi nhánh đã Check-in vào ca trực (CanCloseShift == true): được đại diện đóng ca.
    /// </summary>
    private async Task EnsureActorCanCloseShiftAsync(
        ShiftZReport shift,
        Guid actorUserId,
        string errorCode,
        bool requireBranchMatch,
        CancellationToken cancellationToken)
    {
        // 1. Kiểm tra ngữ cảnh đăng nhập và chặn thao tác chéo Tenant
        bool hasTenantMismatch = !string.IsNullOrWhiteSpace(shift.TenantId)
            && !string.Equals(shift.TenantId, _tenantContext.CurrentTenantId, StringComparison.Ordinal);
        bool missingRequiredShiftTenant = requireBranchMatch && string.IsNullOrWhiteSpace(shift.TenantId);

        if (actorUserId == Guid.Empty ||
            string.IsNullOrWhiteSpace(_tenantContext.CurrentTenantId) ||
            hasTenantMismatch ||
            missingRequiredShiftTenant)
        {
            throw new BusinessException(errorCode, "Không xác thực được quyền thao tác ca làm việc.");
        }

        // 2. Chủ cửa hàng / Quản lý luôn có quyền đóng ca
        if (IsOwnerOrAdmin())
        {
            return;
        }

        bool isEmployeeRole =
            _tenantContext.CurrentRole.Equals("STAFF", StringComparison.OrdinalIgnoreCase) ||
            _tenantContext.CurrentRole.Equals("EMPLOYEE", StringComparison.OrdinalIgnoreCase);

        bool branchMatches = !_tenantContext.CurrentBranchId.HasValue
            || _tenantContext.CurrentBranchId.Value == Guid.Empty
            || _tenantContext.CurrentBranchId.Value == shift.BranchId;

        if (requireBranchMatch && (!isEmployeeRole || !branchMatches))
        {
            throw new BusinessException(errorCode, "Chỉ nhân viên trực ca tại chi nhánh (đã chấm công vào ca) hoặc Chủ cửa hàng mới được đóng ca này.");
        }

        // 3. Người mở ca hoặc đã được ghi nhận tham gia ca thì cho phép đóng luôn
        if (shift.CashierUserId == actorUserId || ReadParticipants(shift).Any(p => p.UserId == actorUserId))
        {
            return;
        }

        // 4. Trách nhiệm chung theo ca: nhân viên cùng chi nhánh đã Check-in trực ca vẫn được đại diện đóng ca
        if (isEmployeeRole && branchMatches)
        {
            var eligibility = await CheckCashierShiftEligibilityAsync(
                shift.BranchId, actorUserId, _tenantContext.CurrentRole, cancellationToken);
            bool canClose = eligibility.CanCloseShift ?? eligibility.IsAllowed;
            if (canClose)
            {
                return;
            }
        }

        throw new BusinessException(errorCode, "Chỉ nhân viên trực ca tại chi nhánh (đã chấm công vào ca) hoặc Chủ cửa hàng mới được đóng ca này.");
    }

    /// <summary>Kiểm tra quyền thực hiện các bước chốt ca (StartClosing / UpdateCountedCash / ConfirmClose).</summary>
    private Task EnsureClosingParticipantAsync(
        ShiftZReport shift,
        Guid userId,
        CancellationToken cancellationToken)
        => EnsureActorCanCloseShiftAsync(shift, userId, "SHIFT_CLOSE_FORBIDDEN", requireBranchMatch: false, cancellationToken);

    /// <summary>
    /// Đồng bộ đầy đủ danh sách người tham gia ca khi chốt ca:
    /// gồm người mở ca, người bán trong ca (kể cả Chủ nếu Chủ vào bán), người chốt ca,
    /// và toàn bộ nhân viên cùng chi nhánh đã Check-in có khung giờ trực giao với ca POS này.
    /// </summary>
    private async Task SyncShiftParticipantsOnCloseAsync(
        ShiftZReport shift,
        Guid closingUserId,
        string? closingUserName,
        CancellationToken cancellationToken)
    {
        var participants = ReadParticipants(shift).ToList();
        var closedAtUtc = shift.ClosedAtUtc ?? DateTime.UtcNow;

        if (closingUserId != Guid.Empty)
        {
            UpsertParticipant(participants, shift.Id, closingUserId, closingUserName, closingUserName, closedAtUtc, closedAtUtc);
        }

        var shiftStartVn = ToUtcKind(shift.OpenedAtUtc).AddHours(7);
        var shiftEndVn = ToUtcKind(closedAtUtc).AddHours(7);

        // Quét lịch HR theo các ngày VN bao trùm khoảng thời gian ca POS (tính thêm ngày hôm trước cho ca xuyên đêm)
        var scanDates = new HashSet<DateTime> { shiftStartVn.Date.AddDays(-1) };
        for (var day = shiftStartVn.Date; day <= shiftEndVn.Date; day = day.AddDays(1))
        {
            scanDates.Add(day);
        }

        foreach (var workDate in scanDates)
        {
            var branchSchedules = await _shiftRepository.GetBranchCashierSchedulesAsync(shift.BranchId, workDate, cancellationToken);
            if (branchSchedules == null || branchSchedules.Count == 0) continue;

            foreach (var s in branchSchedules)
            {
                if (!s.CheckInTime.HasValue || s.IsLeave || s.Status == ScheduleStatus.Cancelled || s.Status == ScheduleStatus.OnLeave)
                    continue;
                if (s.Employee == null)
                    continue;

                var empStartVn = s.CheckInTime.Value;
                var empEndVn = s.CheckOutTime ?? GetScheduleWindowVn(s).EffectiveEnd;

                if (empStartVn <= shiftEndVn && empEndVn >= shiftStartVn)
                {
                    var empUserGuid = ResolveUserGuid(s.Employee.UserId);
                    if (empUserGuid == Guid.Empty) continue;

                    var empJoinedUtc = empStartVn.AddHours(-7);
                    DateTime effectiveLastVn;
                    if (empEndVn < shiftEndVn)
                    {
                        effectiveLastVn = empEndVn;
                    }
                    else
                    {
                        effectiveLastVn = shiftEndVn;
                    }
                    var empLastUtc = effectiveLastVn.AddHours(-7);
                    UpsertParticipant(participants, shift.Id, empUserGuid, s.Employee.FullName, s.Employee.FullName, empJoinedUtc, empLastUtc);
                }
            }
        }

        shift.ParticipantsJson = JsonSerializer.Serialize(participants);
    }

    /// <summary>
    /// Thêm mới hoặc gộp thông tin một người tham gia vào danh sách ParticipantsJson (tránh trùng theo UserId).
    /// </summary>
    private static void UpsertParticipant(
        List<ShiftParticipantDto> participants,
        Guid shiftId,
        Guid userId,
        string? userName,
        string? fullName,
        DateTime joinedAtUtc,
        DateTime lastActiveAtUtc)
    {
        var index = participants.FindIndex(p => p.UserId == userId);
        if (index < 0)
        {
            participants.Add(new ShiftParticipantDto(Guid.NewGuid(), shiftId, userId, userName, fullName, joinedAtUtc, lastActiveAtUtc));
            return;
        }

        var prev = participants[index];
        string? mergedUserName = prev.UserName;
        if (string.IsNullOrWhiteSpace(mergedUserName))
        {
            mergedUserName = userName;
        }

        string? mergedFullName = prev.FullName;
        if (string.IsNullOrWhiteSpace(mergedFullName))
        {
            mergedFullName = fullName;
        }

        DateTime mergedLastActive = prev.LastActiveAtUtc;
        if (lastActiveAtUtc > mergedLastActive)
        {
            mergedLastActive = lastActiveAtUtc;
        }

        participants[index] = prev with
        {
            UserName = mergedUserName,
            FullName = mergedFullName,
            LastActiveAtUtc = mergedLastActive
        };
    }

    private static IReadOnlyList<ShiftParticipantDto> ReadParticipants(ShiftZReport shift)
    {
        if (string.IsNullOrWhiteSpace(shift.ParticipantsJson)) return Array.Empty<ShiftParticipantDto>();
        return JsonSerializer.Deserialize<List<ShiftParticipantDto>>(shift.ParticipantsJson)
            ?? new List<ShiftParticipantDto>();
    }
}
