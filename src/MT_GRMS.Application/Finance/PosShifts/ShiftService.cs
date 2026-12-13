using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.HR.Schedules;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Application.PosShifts.Dtos;
using MT_GRMS.Domain.Common;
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
    private readonly IScheduleApprovalRequestRepository? _approvalRequestRepository;

    public ShiftService(
        IShiftRepository shiftRepository,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext,
        ICashbookService? cashbookService = null,
        INotificationService? notificationService = null,
        NotificationOutbox? notificationOutbox = null,
        IScheduleApprovalRequestRepository? approvalRequestRepository = null)
    {
        _shiftRepository = shiftRepository;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
        _cashbookService = cashbookService;
        _notificationService = notificationService;
        _notificationOutbox = notificationOutbox;
        _approvalRequestRepository = approvalRequestRepository;
    }

    /// <summary>Lấy thông tin ca đang mở hiện tại của chi nhánh (kèm doanh số thời gian thực).</summary>
    public async Task<ShiftDetailResponse?> GetCurrentShiftAsync(
        Guid branchId,
        Guid? tillId = null,
        Guid? cashierUserId = null,
        CancellationToken cancellationToken = default)
    {
        var shift = await _shiftRepository.GetActiveShiftAsync(branchId, tillId, cashierUserId, cancellationToken);
        if (shift == null) return null;

        var (cashSales, bankRevenue, ordersCount) = await _shiftRepository.GetShiftSalesMetricsAsync(shift.Id, cancellationToken);
        shift.TotalCashSales = cashSales;
        shift.TotalBankRevenue = bankRevenue;
        shift.TotalOrdersCount = ordersCount;
        shift.ExpectedCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut - shift.TotalCashRefunds;

        return MapToDetailResponse(shift);
    }

    /// <summary>Lấy danh sách các ca đang mở tại chi nhánh kèm doanh số bán hàng và tiền mặt kỳ vọng hiện tại.</summary>
    public async Task<IReadOnlyList<ShiftDetailResponse>> GetActiveShiftsAsync(
        Guid branchId,
        CancellationToken cancellationToken = default)
    {
        var shifts = await _shiftRepository.GetActiveShiftsByBranchAsync(branchId, cancellationToken);
        var results = new List<ShiftDetailResponse>(shifts.Count);
        foreach (var shift in shifts)
        {
            var (cashSales, bankRevenue, ordersCount) = await _shiftRepository.GetShiftSalesMetricsAsync(shift.Id, cancellationToken);
            shift.TotalCashSales = cashSales;
            shift.TotalBankRevenue = bankRevenue;
            shift.TotalOrdersCount = ordersCount;
            shift.ExpectedCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut - shift.TotalCashRefunds;
            results.Add(MapToDetailResponse(shift));
        }

        return results;
    }

    /// <summary>Lấy thông tin chi tiết một ca làm việc theo ID (tính lại doanh số thực nếu ca đang mở).</summary>
    public async Task<ShiftDetailResponse?> GetShiftByIdAsync(
        Guid shiftId,
        CancellationToken cancellationToken = default)
    {
        var shift = await _shiftRepository.GetByIdAsync(shiftId, cancellationToken);
        if (shift == null) return null;

        if (!IsOwnerOrAdmin()
            && !string.IsNullOrWhiteSpace(_tenantContext.CurrentRole)
            && _tenantContext.CurrentUserId != Guid.Empty
            && shift.CashierUserId != Guid.Empty
            && shift.CashierUserId != _tenantContext.CurrentUserId)
        {
            throw new BusinessException(
                "SHIFT_ACCESS_DENIED",
                "Bạn không có quyền xem ca làm việc của nhân viên khác.");
        }

        if (shift.Status == ShiftState.Open)
        {
            var (cashSales, bankRevenue, ordersCount) = await _shiftRepository.GetShiftSalesMetricsAsync(shift.Id, cancellationToken);
            shift.TotalCashSales = cashSales;
            shift.TotalBankRevenue = bankRevenue;
            shift.TotalOrdersCount = ordersCount;
            shift.ExpectedCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut - shift.TotalCashRefunds;
        }

        return MapToDetailResponse(shift);
    }

    /// <summary>Ghi nhận phiếu thu/chi két trong ca (dùng ngữ cảnh người dùng hiện tại).</summary>
    public async Task<ShiftCashMovementDto> AddCashMovementAsync(
        Guid shiftId,
        CashMovementRequest request,
        CancellationToken cancellationToken = default)
    {
        return await AddCashMovementCoreAsync(shiftId, request, null, cancellationToken);
    }

    /// <summary>Ghi nhận phiếu thu/chi két trong ca theo ID người thao tác cụ thể.</summary>
    public async Task<ShiftCashMovementDto> AddCashMovementAsync(
        Guid shiftId,
        CashMovementRequest request,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        return await AddCashMovementCoreAsync(shiftId, request, actorUserId, cancellationToken);
    }

    /// <summary>Xử lý lõi lập phiếu thu/chi két: kiểm tra tồn tiền mặt, hạn mức duyệt chi và trần chi trong ca.</summary>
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
        decimal currentDrawerCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut - shift.TotalCashRefunds;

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
            shift.CashInCount += 1;
        }
        else // OUT
        {
            if (request.Category == CashMovementCategory.CASH_DRAW)
            {
                // Rút két nộp chủ: trừ tiền ngay, nhưng cần chủ xác nhận đã nhận
                initialStatus = CashMovementStatus.Recorded;
                shift.TotalCashOut += request.Amount;
                shift.CashOutCount += 1;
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
                    shift.CashOutCount += 1;
                }
            }
        }

        Guid? resolvedActorId = null;
        if (actorUserId.HasValue && actorUserId.Value != Guid.Empty)
        {
            resolvedActorId = actorUserId.Value;
        }
        else if (_tenantContext.CurrentUserId != Guid.Empty)
        {
            resolvedActorId = _tenantContext.CurrentUserId;
        }

        var movement = new ShiftCashMovement
        {
            TenantId = _tenantContext.CurrentTenantId,
            ShiftId = shiftId,
            MovementType = movementType,
            Category = request.Category,
            Amount = request.Amount,
            Reason = request.Reason.Trim(),
            CreatedBy = resolvedActorId,
            CreatedByName = request.CreatedByName,
            OccurredAtUtc = DateTime.UtcNow,
            Status = initialStatus,
            IsConfirmedByOwner = false
        };

        // Cập nhật lại ExpectedCash tạm tính
        shift.ExpectedCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut - shift.TotalCashRefunds;

        await _shiftRepository.AddCashMovementAsync(movement, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (initialStatus == CashMovementStatus.PendingApproval && _notificationService != null)
        {
            try
            {
                await _notificationService.NotifyTenantOwnersAsync(
                    _tenantContext.CurrentTenantId,
                    "CASH_APPROVAL_REQUEST",
                    $"Duyệt chi két {request.Amount:N0}đ",
                    $"{request.CreatedByName ?? "Thu ngân"} xin chi {request.Amount:N0}đ ({shift.ShiftCode}) - {request.Reason}",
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

    /// <summary>Chủ cửa hàng / quản trị xác nhận bàn giao ca và hạch toán tiền nộp két sắt vào sổ quỹ.</summary>
    public Task<ShiftDetailResponse> ConfirmHandoverAsync(
        Guid shiftId, ConfirmHandoverRequest request, string receiverUserId, CancellationToken cancellationToken = default)
        => _unitOfWork.ExecuteInTransactionAsync(
            token => ConfirmHandoverCoreAsync(shiftId, request, receiverUserId, token),
            cancellationToken, System.Data.IsolationLevel.Serializable);

    /// <summary>Xử lý lõi duyệt bàn giao ca trong transaction Serializable: kiểm tra thứ tự ca trước, chốt số thực đếm và ghi sổ quỹ.</summary>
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

        ValidateHandoverRequest(shift, request);

        if (request.Status == HandoverStatus.CONFIRMED)
        {
            // Bắt buộc duyệt bàn giao ca liền trước trên cùng két quầy trước khi duyệt ca sau để giữ đúng thứ tự số dư Sổ quỹ.
            if (shift.PrevShiftId.HasValue && shift.PrevShiftId.Value != Guid.Empty)
            {
                var prevShift = shift.PrevShift ?? await _shiftRepository.GetByIdAsync(shift.PrevShiftId.Value, cancellationToken);
                bool sameTill = prevShift != null
                    && (prevShift.TillId == Guid.Empty || shift.TillId == Guid.Empty || prevShift.TillId == shift.TillId);
                if (sameTill
                    && !prevShift!.IsDeleted
                    && prevShift.HandoverStatus != HandoverStatus.CONFIRMED
                    && prevShift.CashbookPostingStatus != CashbookPostingStatus.Posted)
                {
                    throw new BusinessException(
                        "PREVIOUS_SHIFT_NOT_POSTED",
                        $"Vui lòng duyệt bàn giao ca trước '{prevShift.ShiftCode}' trên cùng két quầy trước khi xác nhận ca '{shift.ShiftCode}' để đảm bảo đúng số dư két.");
                }
            }

            ApplyOwnerVerifiedCashAmounts(shift, request, receiverUserId);

            if (shift.DroppedToSafeAmount > 0m && !shift.DestinationFundId.HasValue)
            {
                shift.DestinationFundId = await _shiftRepository.GetBranchSafeAccountIdAsync(shift.BranchId, cancellationToken);
            }

            if (shift.CashbookPostingStatus != CashbookPostingStatus.Posted && _cashbookService != null)
            {
                await ShiftCashbookPoster.PostShiftToCashbookAsync(
                    _cashbookService,
                    shift,
                    existingSafe: null,
                    cancellationToken);
                shift.CashbookPostingStatus = CashbookPostingStatus.Posted;
            }
        }
        else if (request.Status == HandoverStatus.DISPUTED && !string.IsNullOrWhiteSpace(request.DisputeReason))
        {
            AppendUniqueNote(shift, $"[KHIẾU NẠI BÀN GIAO]: {request.DisputeReason.Trim()}");
        }

        shift.HandoverStatus = request.Status;
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToDetailResponse(shift);
    }

    /// <summary>Kiểm tra đầy đủ điều kiện phê duyệt bàn giao ca (tạm giữ đối soát, xác nhận lệch đầu ca và số tiền Chủ chốt lại).</summary>
    private static void ValidateHandoverRequest(ShiftZReport shift, ConfirmHandoverRequest request)
    {
        if (request.Status is not (HandoverStatus.CONFIRMED or HandoverStatus.DISPUTED))
            throw new BusinessException("INVALID_HANDOVER_STATUS", "Chỉ chấp nhận CONFIRMED hoặc DISPUTED.");

        if (request.DisputeReason?.Length > 500)
            throw new BusinessException("DISPUTE_REASON_TOO_LONG", "Lý do đối soát tối đa 500 ký tự.");

        if (request.Status == HandoverStatus.DISPUTED)
        {
            if (string.IsNullOrWhiteSpace(request.DisputeReason))
                throw new BusinessException("DISPUTE_REASON_REQUIRED", "Bắt buộc nhập lý do khi tạm giữ đối soát bàn giao.");
            return;
        }

        decimal openingDiscrepancy = CalculateOpeningDiscrepancy(shift);
        if (Math.Abs(openingDiscrepancy) >= DiscrepancyReasonThreshold && !request.AcknowledgeOpeningDiscrepancy)
        {
            throw new BusinessException(
                "OPENING_DISCREPANCY_ACK_REQUIRED",
                "Ca này có chênh lệch tiền đầu ca so với số dư tồn két trước đó. Vui lòng kiểm tra và xác nhận đã đối chiếu lệch đầu ca trước khi duyệt.");
        }

        if (!HasVerifiedCashOverride(request))
        {
            return;
        }

        if (!request.VerifiedActualCashCounted.HasValue
            || !request.VerifiedRetainedFloatAmount.HasValue
            || !request.VerifiedDroppedToSafeAmount.HasValue)
        {
            throw new BusinessException(
                "VERIFIED_CASH_INCOMPLETE",
                "Khi điều chỉnh số tiền bàn giao, bắt buộc nhập đủ Tiền thực nhận, Để lại két ca sau và Nộp két sắt.");
        }

        decimal verifiedActual = request.VerifiedActualCashCounted.Value;
        decimal verifiedRetained = request.VerifiedRetainedFloatAmount.Value;
        decimal verifiedDropped = request.VerifiedDroppedToSafeAmount.Value;
        if (verifiedActual < 0m || verifiedRetained < 0m || verifiedDropped < 0m)
        {
            throw new BusinessException("VERIFIED_CASH_NEGATIVE", "Số tiền xác minh bàn giao không được nhỏ hơn 0.");
        }

        if (Math.Abs((verifiedRetained + verifiedDropped) - verifiedActual) > 0.01m)
        {
            throw new BusinessException(
                "VERIFIED_CASH_MISMATCH",
                "Tiền để lại két cộng tiền nộp két sắt phải bằng tiền thực nhận sau đối soát.");
        }

        if (string.IsNullOrWhiteSpace(request.ResolutionNote))
        {
            throw new BusinessException(
                "RESOLUTION_NOTE_REQUIRED",
                "Bắt buộc nhập lý do khi điều chỉnh lại số tiền thực nhận.");
        }

        if (request.ResolutionNote.Length > 500)
        {
            throw new BusinessException("RESOLUTION_NOTE_TOO_LONG", "Lý do điều chỉnh số tiền tối đa 500 ký tự.");
        }
    }

    /// <summary>Cập nhật lại số tiền thực nhận do Chủ cửa hàng xác minh sau đối soát và lưu vết audit vào Notes.</summary>
    private static void ApplyOwnerVerifiedCashAmounts(
        ShiftZReport shift,
        ConfirmHandoverRequest request,
        string receiverUserId)
    {
        if (!HasVerifiedCashOverride(request))
        {
            return;
        }

        decimal oldActual = shift.ActualCashCounted ?? 0m;
        decimal oldRetained = shift.RetainedFloatAmount;
        decimal oldDropped = shift.DroppedToSafeAmount;

        decimal newActual = request.VerifiedActualCashCounted!.Value;
        decimal newRetained = request.VerifiedRetainedFloatAmount!.Value;
        decimal newDropped = request.VerifiedDroppedToSafeAmount!.Value;

        shift.ActualCashCounted = newActual;
        shift.Discrepancy = newActual - shift.ExpectedCash;
        shift.RetainedFloatAmount = newRetained;
        shift.DroppedToSafeAmount = newDropped;
        shift.UpdatedAt = VietnamTime.Now;

        string trimmedReceiver = receiverUserId?.Trim() ?? string.Empty;
        string actorLabel = string.IsNullOrWhiteSpace(trimmedReceiver) || Guid.TryParse(trimmedReceiver, out _)
            ? "Chủ cửa hàng"
            : trimmedReceiver;
        string auditEntry =
            $"[CHỦ XÁC MINH LẠI SỐ TIỀN ({actorLabel})]: " +
            $"Thực đếm {oldActual:N0}đ → {newActual:N0}đ, " +
            $"Để lại két {oldRetained:N0}đ → {newRetained:N0}đ, " +
            $"Nộp két sắt {oldDropped:N0}đ → {newDropped:N0}đ. " +
            $"Lý do: {request.ResolutionNote!.Trim()}";

        AppendUniqueNote(shift, auditEntry);
    }

    private static bool HasVerifiedCashOverride(ConfirmHandoverRequest request) =>
        request.VerifiedActualCashCounted.HasValue
        || request.VerifiedRetainedFloatAmount.HasValue
        || request.VerifiedDroppedToSafeAmount.HasValue;

    /// <summary>Tính chênh lệch tiền đầu ca so với tiền để lại két của ca liền trước: OpeningDiscrepancy = OpeningFloat - PrevShift.RetainedFloatAmount.</summary>
    private static decimal CalculateOpeningDiscrepancy(ShiftZReport shift)
    {
        decimal expectedOpening = shift.PrevShift?.RetainedFloatAmount ?? shift.OpeningFloat;
        return shift.OpeningFloat - expectedOpening;
    }

    /// <summary>Tra cứu danh sách lịch sử ca làm việc của một chi nhánh theo khoảng thời gian.</summary>
    public async Task<IReadOnlyList<ShiftDetailResponse>> GetShiftHistoryAsync(
        Guid branchId,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedFrom = VietnamTime.Normalize(fromUtc);
        var normalizedTo = VietnamTime.Normalize(toUtc);
        // Cách ly lịch sử ca theo nhân viên: STAFF chỉ xem được ca của chính mình; STORE_OWNER/ADMIN xem toàn chi nhánh
        bool restrictToCaller = !IsOwnerOrAdmin()
            && !string.IsNullOrWhiteSpace(_tenantContext.CurrentRole)
            && _tenantContext.CurrentUserId != Guid.Empty;
        var list = restrictToCaller
            ? await _shiftRepository.GetHistoryByCashierAsync(branchId, _tenantContext.CurrentUserId, normalizedFrom, normalizedTo, cancellationToken)
            : await _shiftRepository.GetHistoryAsync(branchId, normalizedFrom, normalizedTo, cancellationToken);
        foreach (var shift in list)
        {
            if (shift.Status == ShiftState.Open || shift.Status == ShiftState.Closing)
            {
                var (cashSales, bankRevenue, ordersCount) = await _shiftRepository.GetShiftSalesMetricsAsync(shift.Id, cancellationToken);
                shift.TotalCashSales = cashSales;
                shift.TotalBankRevenue = bankRevenue;
                shift.TotalOrdersCount = ordersCount;
                shift.ExpectedCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut - shift.TotalCashRefunds;
            }
        }
        return list.Select(MapToDetailResponse).ToList();
    }

    /// <summary>Chủ cửa hàng phê duyệt phiếu chi vượt hạn mức đang chờ duyệt và trừ vào tiền dự kiến két.</summary>
    public async Task<ShiftCashMovementDto> ApproveCashMovementAsync(
        Guid movementId,
        string approverName,
        CancellationToken cancellationToken = default)
        => await _unitOfWork.ExecuteInTransactionAsync(
            token => ApproveCashMovementCoreAsync(movementId, approverName, token),
            cancellationToken, System.Data.IsolationLevel.Serializable);

    /// <summary>Lõi transaction duyệt phiếu chi vượt hạn mức: đổi trạng thái Recorded, cộng TotalCashOut và trừ ExpectedCash của ca.</summary>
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
        var availableCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut - shift.TotalCashRefunds;
        if (movement.Amount > availableCash)
            throw new BusinessException("EXCEED_DRAWER_CASH",
                $"Két quầy còn {Math.Max(0, availableCash):N0} đ, không đủ để duyệt phiếu chi {movement.Amount:N0} đ.");

        movement.Status = CashMovementStatus.Recorded;
        movement.ApprovedBy = approverName;
        movement.ApprovedAtUtc = DateTime.UtcNow;

        shift.TotalCashOut += movement.Amount;
        shift.CashOutCount += 1;
        shift.ExpectedCash = availableCash - movement.Amount;

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return MapToMovementDto(movement);
    }

    /// <summary>Chủ cửa hàng từ chối phiếu chi vượt hạn mức kèm lý do bắt buộc.</summary>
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

    /// <summary>Nhân viên lập phiếu hoặc chủ cửa hàng hủy phiếu chi đang ở trạng thái chờ duyệt.</summary>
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
            if (movement.CreatedBy.HasValue && movement.CreatedBy.Value != Guid.Empty && currentUserId != Guid.Empty && movement.CreatedBy.Value != currentUserId)
            {
                throw new UnauthorizedAccessException("Chỉ người lập phiếu hoặc chủ cửa hàng mới được hủy phiếu chi này.");
            }
        }

        movement.Status = CashMovementStatus.Cancelled;
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return MapToMovementDto(movement);
    }

    /// <summary>Chủ cửa hàng xác nhận đã nhận tiền mặt rút két trong ca và ghi nhận vào két sắt chi nhánh.</summary>
    public async Task<ShiftCashMovementDto> ConfirmCashDropAsync(
        Guid movementId,
        string ownerName,
        CancellationToken cancellationToken = default)
        => await _unitOfWork.ExecuteInTransactionAsync(
            token => ConfirmCashDropCoreAsync(movementId, ownerName, token),
            cancellationToken, System.Data.IsolationLevel.Serializable);

    /// <summary>Lõi transaction xác nhận Chủ đã nhận tiền rút két giữa ca (CASH_DRAW) và ghi bút toán Thu vào Két sắt chi nhánh.</summary>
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

    /// <summary>Lấy danh sách tổng hợp phiếu chi chờ duyệt và phiếu rút két chưa xác nhận (toàn Tenant hoặc lọc theo branchId).</summary>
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

    /// <summary>Lấy cấu hình hạn mức chi mỗi phiếu và trần tổng chi trong ca của cửa hàng.</summary>
    public async Task<CashMovementSettingsDto> GetCashMovementSettingsAsync(CancellationToken cancellationToken = default)
    {
        var config = await _shiftRepository.GetPaymentConfigAsync(_tenantContext.CurrentTenantId, cancellationToken);
        return new CashMovementSettingsDto(
            config?.CashOutApprovalThreshold ?? 200000m,
            config?.CashOutShiftTotalLimit ?? 0m
        );
    }

    /// <summary>Cập nhật hạn mức tự duyệt mỗi phiếu chi và trần tổng chi trong ca (chỉ Chủ cửa hàng/Admin).</summary>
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

    /// <summary>Chủ cửa hàng đóng ca cưỡng bức từ xa (khi nhân viên đã nghỉ mà chưa chốt ca) trong transaction Serializable.</summary>
    public Task<ShiftDetailResponse> ForceCloseShiftAsync(
        Guid shiftId, Guid ownerUserId, ForceCloseShiftRequest request, CancellationToken cancellationToken = default)
        => _unitOfWork.ExecuteInTransactionAsync(
            token => ForceCloseShiftCoreAsync(shiftId, ownerUserId, request, token),
            cancellationToken, System.Data.IsolationLevel.Serializable);

    /// <summary>Lõi transaction đóng ca cưỡng bức: tính ExpectedCash cuối ca, ghi Discrepancy = ActualCashCounted - ExpectedCash, xác nhận bàn giao ngay và kết chuyển Sổ quỹ.</summary>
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
        shift.ExpectedCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut - shift.TotalCashRefunds;

        shift.ActualCashCounted = request.ActualCashCounted;
        shift.Discrepancy = shift.ActualCashCounted - shift.ExpectedCash;
        shift.RetainedFloatAmount = request.RetainedFloatAmount;
        shift.DroppedToSafeAmount = request.DroppedToSafeAmount;
        var closedAtVn = VietnamTime.Now;
        shift.ClosedAtUtc = closedAtVn;
        shift.UpdatedAt = closedAtVn;
        shift.ClosedByUserId = ownerUserId;
        shift.ForceCloseReason = request.Reason.Trim();
        shift.Status = ShiftState.ForceClosed;
        shift.HandoverStatus = HandoverStatus.CONFIRMED;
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

        SyncShiftParticipantsOnClose(shift, ownerUserId, "Chủ cửa hàng");
        await QueueShiftDiscrepancyAsync(shift, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return MapToDetailResponse(shift);
    }

    /// <summary>Đẩy thông báo cảnh báo chênh lệch két cuối ca vào hàng đợi Outbox khi |Discrepancy| >= ngưỡng quy định.</summary>
    private Task QueueShiftDiscrepancyAsync(ShiftZReport shift, CancellationToken ct)
    {
        if (_notificationOutbox == null || shift.Discrepancy is not decimal discrepancy || Math.Abs(discrepancy) < DiscrepancyReasonThreshold)
            return Task.CompletedTask;

        return _notificationOutbox.EnqueueShiftDiscrepancyAsync(shift, discrepancy, ct);
    }

    /// <summary>Ghi nhận bổ sung nhân viên tham gia bán hàng vào danh sách ParticipantsJson của ca đang mở.</summary>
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
            participants[index] = previous with
            {
                UserName = string.IsNullOrWhiteSpace(userName) ? previous.UserName : userName,
                FullName = string.IsNullOrWhiteSpace(fullName) ? previous.FullName : fullName,
                LastActiveAtUtc = now
            };
        }
        shift.ParticipantsJson = JsonSerializer.Serialize(participants);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Quy đổi mã chi nhánh (BranchCode) hoặc chuỗi GUID sang BranchId hợp lệ.</summary>
    public Task<Guid?> ResolveBranchIdAsync(string? branchIdOrCode, CancellationToken cancellationToken = default)
    {
        return _shiftRepository.ResolveBranchIdAsync(branchIdOrCode, cancellationToken);
    }

    /// <summary>Kiểm tra quyền thao tác trên ca đang mở (Chủ/Admin hoặc đúng thu ngân sở hữu ca thuộc cùng Tenant).</summary>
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

        if (shift.CashierUserId == actorUserId &&
            (_tenantContext.CurrentBranchId == null || _tenantContext.CurrentBranchId == shift.BranchId))
        {
            return;
        }

        throw new BusinessException(
            "SHIFT_ACTOR_DENIED",
            "Ca làm việc này không thuộc tài khoản của bạn. Chỉ người mở ca hoặc Chủ cửa hàng mới được phép thao tác.");
    }

    /// <summary>Kiểm tra ngữ cảnh hiện tại có phải vai trò Chủ cửa hàng hoặc Admin hay không.</summary>
    private bool IsOwnerOrAdmin() =>
        _tenantContext.CurrentRole.Equals("STORE_OWNER", StringComparison.OrdinalIgnoreCase) ||
        _tenantContext.CurrentRole.Equals("StoreOwner", StringComparison.OrdinalIgnoreCase) ||
        _tenantContext.CurrentRole.Equals("ADMIN", StringComparison.OrdinalIgnoreCase) ||
        _tenantContext.CurrentRole.Equals("Admin", StringComparison.OrdinalIgnoreCase);

    /// <summary>Yêu cầu quyền Chủ cửa hàng/Admin, ném UnauthorizedAccessException nếu không đủ quyền.</summary>
    private void EnsureOwnerOrAdmin()
    {
        if (!IsOwnerOrAdmin())
        {
            throw new UnauthorizedAccessException("Chỉ Chủ hộ kinh doanh hoặc Quản trị viên mới được duyệt, xác nhận hoặc cấu hình dòng tiền ca.");
        }
    }

    /// <summary>Nối thêm một đoạn ghi chú mới vào shift.Notes (phân tách bằng " | ", bỏ qua nếu đã tồn tại).</summary>
    private static void AppendUniqueNote(ShiftZReport shift, string? rawNote)
    {
        if (string.IsNullOrWhiteSpace(rawNote)) return;
        var trimmed = rawNote.Trim();
        if (string.IsNullOrWhiteSpace(shift.Notes))
        {
            shift.Notes = trimmed.Length <= 1000 ? trimmed : trimmed.Substring(0, 1000);
            return;
        }
        var segments = shift.Notes.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Any(s => string.Equals(s, trimmed, StringComparison.OrdinalIgnoreCase)) ||
            shift.Notes.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        var combined = $"{shift.Notes} | {trimmed}";
        shift.Notes = combined.Length <= 1000 ? combined : combined.Substring(0, 1000);
    }

    /// <summary>Chuẩn hóa mốc thời gian sang DateTimeKind.Utc trước khi lưu hoặc trả DTO.</summary>
    private static DateTime ToUtcKind(DateTime dt) => dt.Kind switch
    {
        DateTimeKind.Utc => dt,
        DateTimeKind.Local => dt.ToUniversalTime(),
        _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc)
    };

    /// <summary>Chuẩn hóa mốc thời gian nullable sang DateTimeKind.Utc.</summary>
    private static DateTime? ToUtcKind(DateTime? dt) =>
        dt.HasValue ? ToUtcKind(dt.Value) : null;

    /// <summary>Ánh xạ entity ShiftCashMovement sang DTO ShiftCashMovementDto.</summary>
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

    /// <summary>Ánh xạ entity ShiftZReport sang ShiftDetailResponse kèm danh sách phiếu thu/chi và chênh lệch đầu ca.</summary>
    private static ShiftDetailResponse MapToDetailResponse(ShiftZReport shift)
    {
        var movements = shift.CashMovements
            .OrderBy(m => m.OccurredAtUtc)
            .Select(MapToMovementDto)
            .ToList();

        var participants = ReadParticipants(shift).OrderBy(p => p.JoinedAtUtc).ToList();
        decimal openingFloatExpected = shift.PrevShift?.RetainedFloatAmount ?? shift.OpeningFloat;
        decimal openingDiscrepancy = CalculateOpeningDiscrepancy(shift);

        return new ShiftDetailResponse(
            shift.Id,
            shift.TenantId,
            shift.BranchId,
            shift.Branch?.Name,
            shift.TillId,
            shift.ShiftCode,
            shift.ShiftName,
            shift.CashierUserId,
            shift.PrevShiftId,
            VietnamTime.Normalize(shift.OpenedAtUtc),
            VietnamTime.Normalize(shift.ClosedAtUtc),
            openingFloatExpected,
            shift.OpeningFloat,
            openingDiscrepancy,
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
            shift.ClosedByUserId,
            shift.ForceCloseReason,
            participants,
            shift.OpenedScheduleId,
            shift.ClosedScheduleId,
            shift.TotalCashSales,
            shift.TotalCashRefunds,
            shift.ReturnOrdersCount,
            shift.TillAccount?.AccountName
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
                        EffectiveEndAtVn: ToUtcFromVietnam(window.EffectiveEnd),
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
            bool hasPendingOtRequest = false;
            if (_approvalRequestRepository != null)
            {
                hasPendingOtRequest = await _approvalRequestRepository.HasPendingRequestOfTypeAsync(
                    expiredCheckedIn.Id,
                    ScheduleRequestType.Overtime,
                    cancellationToken);
            }

            string expiredReasonCode;
            string expiredReason;
            if (hasPendingOtRequest)
            {
                expiredReasonCode = "SHIFT_EXPIRED_OT_PENDING";
                expiredReason = $"Ca '{expiredCheckedIn.ShiftName}' đã hết giờ hiệu lực ({expiredWindow.EffectiveEnd:HH:mm}). Đơn tăng ca (OT) của bạn đang chờ Chủ cửa hàng phê duyệt — vui lòng đợi duyệt để bán tiếp hoặc chốt ca bàn giao két.";
            }
            else
            {
                expiredReasonCode = "SHIFT_EXPIRED_NEED_OT";
                expiredReason = "Ca làm việc đã kết thúc (ngoài khung lịch làm việc hợp lệ). Vui lòng đóng ca bàn giao hoặc chờ duyệt OT để tiếp tục bán.";
            }

            return new CashierShiftEligibilityDto(
                IsAllowed: false,
                IsExempt: false,
                Role: roleUpper,
                EmployeeName: employee.FullName,
                Reason: expiredReason,
                ActiveSchedule: ToCashierShiftInfo(expiredCheckedIn),
                IsFullTime: employee.SalaryType == SalaryType.Monthly,
                SalaryType: employee.SalaryType.ToString(),
                CanOpenShift: false,
                CanSell: false,
                CanCloseShift: true,
                ReasonCode: expiredReasonCode,
                EffectiveEndAtVn: ToUtcFromVietnam(expiredWindow.EffectiveEnd),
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
                EffectiveEndAtVn: ToUtcFromVietnam(pendingWindow.EffectiveEnd),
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
        var todayStartVn = DateTime.SpecifyKind(todayDateVn.Date, DateTimeKind.Unspecified);
        var todayEndVn = todayStartVn.AddDays(1);
        var todayShifts = await _shiftRepository.GetHistoryAsync(branchId, todayStartVn, todayEndVn, cancellationToken);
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
        var openWindowStart = plannedStart.AddMinutes(-ShiftEarlyOpenMinutes);
        var effectiveEnd = plannedEnd.AddMinutes(approvedOt + ShiftEndGraceMinutes);
        return new ScheduleWindowVn(openWindowStart, effectiveEnd, approvedOt);
    }

    /// <summary>Quy đổi mốc giờ Việt Nam (UTC+7, Unspecified) sang UTC tường minh khi serialize DTO ra API.</summary>
    private static DateTime ToUtcFromVietnam(DateTime vnLocal) =>
        DateTime.SpecifyKind(vnLocal.AddHours(-7), DateTimeKind.Utc);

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
    /// Đồng bộ người chốt ca vào ParticipantsJson (chỉ giữ người mở ca + người chốt ca, không gộp nhân viên khác trong chi nhánh).
    /// </summary>
    private static void SyncShiftParticipantsOnClose(
        ShiftZReport shift,
        Guid closingUserId,
        string? closingUserName)
    {
        var participants = ReadParticipants(shift).ToList();
        var closedAtVn = shift.ClosedAtUtc.HasValue ? VietnamTime.Normalize(shift.ClosedAtUtc.Value) : VietnamTime.Now;

        if (closingUserId != Guid.Empty)
        {
            UpsertParticipant(participants, shift.Id, closingUserId, closingUserName, closingUserName, closedAtVn, closedAtVn);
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

    /// <summary>Giải mã danh sách nhân viên tham gia ca từ cột JSON ParticipantsJson.</summary>
    private static IReadOnlyList<ShiftParticipantDto> ReadParticipants(ShiftZReport shift)
    {
        if (string.IsNullOrWhiteSpace(shift.ParticipantsJson)) return Array.Empty<ShiftParticipantDto>();
        return JsonSerializer.Deserialize<List<ShiftParticipantDto>>(shift.ParticipantsJson)
            ?? new List<ShiftParticipantDto>();
    }
}
