using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.PosShifts.Dtos;

namespace MT_GRMS.Application.PosShifts;

public interface IShiftService
{
    /// <summary>
    /// Lấy thông tin ca làm việc đang mở của chi nhánh / quầy thu ngân / tài khoản thu ngân.
    /// </summary>
    Task<ShiftDetailResponse?> GetCurrentShiftAsync(Guid branchId, Guid? tillId = null, Guid? cashierUserId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lấy danh sách tất cả các ca đang mở (Open/Closing) tại chi nhánh (dành cho Chủ cửa hàng / Quản trị).
    /// </summary>
    Task<IReadOnlyList<ShiftDetailResponse>> GetActiveShiftsAsync(Guid branchId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<ShiftDetailResponse>>(Array.Empty<ShiftDetailResponse>());

    /// <summary>
    /// Lấy chi tiết ca làm việc theo ID.
    /// </summary>
    Task<ShiftDetailResponse?> GetShiftByIdAsync(Guid shiftId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Thêm phiếu thu/chi tiền lẻ trong ca (nạp tiền lẻ, chi vặt, rút nộp két...).
    /// </summary>
    Task<ShiftCashMovementDto> AddCashMovementAsync(Guid shiftId, CashMovementRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Canonical API command that binds a cash movement to the authenticated actor.
    /// </summary>
    Task<ShiftCashMovementDto> AddCashMovementAsync(Guid shiftId, CashMovementRequest request, Guid actorUserId, CancellationToken cancellationToken = default)
        => AddCashMovementAsync(shiftId, request, cancellationToken);

    /// <summary>
    /// Người nhận ca tiếp theo xác nhận bàn giao (CONFIRMED hoặc DISPUTED).
    /// </summary>
    Task<ShiftDetailResponse> ConfirmHandoverAsync(Guid shiftId, ConfirmHandoverRequest request, string receiverUserId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lấy lịch sử các ca làm việc của chi nhánh.
    /// </summary>
    Task<IReadOnlyList<ShiftDetailResponse>> GetShiftHistoryAsync(Guid branchId, DateTime? fromUtc = null, DateTime? toUtc = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Chủ cửa hàng phê duyệt phiếu chi vượt hạn mức.
    /// </summary>
    Task<ShiftCashMovementDto> ApproveCashMovementAsync(Guid movementId, string approverName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Chủ cửa hàng từ chối phiếu chi.
    /// </summary>
    Task<ShiftCashMovementDto> RejectCashMovementAsync(Guid movementId, string approverName, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Nhân viên tự hủy phiếu chi của chính mình khi còn chờ duyệt (PendingApproval).
    /// </summary>
    Task<ShiftCashMovementDto> CancelCashMovementAsync(Guid movementId, Guid currentUserId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Chủ cửa hàng xác nhận đã nhận tiền mặt từ phiếu rút két nộp chủ (CashDrop).
    /// </summary>
    Task<ShiftCashMovementDto> ConfirmCashDropAsync(Guid movementId, string ownerName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lấy danh sách các phiếu chờ duyệt chi và phiếu rút két chờ chủ xác nhận.
    /// </summary>
    Task<PendingMovementsSummaryResponse> GetPendingMovementsSummaryAsync(Guid? branchId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Đọc cấu hình hạn mức duyệt chi két của cửa hàng.
    /// </summary>
    Task<CashMovementSettingsDto> GetCashMovementSettingsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Cập nhật cấu hình hạn mức duyệt chi két của cửa hàng.
    /// </summary>
    Task<CashMovementSettingsDto> UpdateCashMovementSettingsAsync(UpdateCashMovementSettingsRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Chủ cửa hàng đóng ca cưỡng bức từ xa kèm số đếm và lý do bắt buộc.
    /// </summary>
    Task<ShiftDetailResponse> ForceCloseShiftAsync(Guid shiftId, Guid ownerUserId, ForceCloseShiftRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ghi nhận nhân viên tham gia ca bán hàng chung.
    /// </summary>
    Task RecordParticipantAsync(Guid shiftId, Guid userId, string? userName, string? fullName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Chuyển đổi mã chuỗi hoặc Guid chi nhánh sang GUID thật trong cơ sở dữ liệu.
    /// </summary>
    Task<Guid?> ResolveBranchIdAsync(string? branchIdOrCode, CancellationToken cancellationToken = default);

    /// <summary>
    /// Kiểm tra tính đủ điều kiện trực ca của nhân viên thu ngân để bán hàng POS (REQ-STRICT-SCHEDULE-VALIDATION).
    /// Miễn trừ kiểm tra cho vai trò STORE_OWNER / ADMIN / MANAGER.
    /// </summary>
    Task<CashierShiftEligibilityDto> CheckCashierShiftEligibilityAsync(Guid branchId, Guid userId, string? userRole, CancellationToken cancellationToken = default);
}

