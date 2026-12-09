using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.HR.WorkShifts.Dtos;
using MT_GRMS.Application.PosShifts.Dtos;

namespace MT_GRMS.Application.HR.WorkShifts;

/// <summary>
/// Service chuyên biệt xử lý mở ca, chốt ca làm việc của nhân viên,
/// kiểm tra liên kết lịch chấm công HR + OT và tổng hợp phiếu bàn giao ca 4 khối.
/// </summary>
public interface IEmployeeWorkShiftService
{
    /// <summary>
    /// Kiểm tra nhân viên có đủ điều kiện mở ca / bán hàng / đóng ca tại chi nhánh theo lịch HR & OT đã duyệt.
    /// </summary>
    Task<CashierShiftEligibilityDto> CheckEligibilityAsync(
        Guid branchId,
        Guid userId,
        string? role,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lấy danh sách các két quầy (Till) của chi nhánh kèm trạng thái đang trống/đang sử dụng và tiền đầu ca gợi ý.
    /// </summary>
    Task<IReadOnlyList<WorkShiftTillOptionDto>> GetBranchTillsForOpenAsync(
        Guid branchId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lấy phiếu tổng hợp của ca đang mở thuộc tài khoản nhân viên tại chi nhánh (null nếu chưa mở ca).
    /// </summary>
    Task<WorkShiftHandoverSummaryDto?> GetActiveWorkShiftAsync(
        Guid branchId,
        Guid? userId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lấy phiếu bàn giao ca 4 khối theo mã định danh ca.
    /// </summary>
    Task<WorkShiftHandoverSummaryDto> GetHandoverSummaryAsync(
        Guid shiftId,
        Guid? userId = null,
        string? role = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Mở ca làm việc mới cho nhân viên (kiểm tra Check-in HR, gắn két quầy FinanceAccounts & ca liền trước).
    /// </summary>
    Task<WorkShiftHandoverSummaryDto> OpenWorkShiftAsync(
        Guid userId,
        string? role,
        OpenEmployeeWorkShiftRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Chốt ca làm việc, khóa số liệu 4 khối và phân bổ tiền để lại két / nộp két sắt.
    /// </summary>
    Task<WorkShiftHandoverSummaryDto> CloseWorkShiftAsync(
        Guid shiftId,
        Guid userId,
        string? role,
        CloseEmployeeWorkShiftRequest request,
        CancellationToken cancellationToken = default);
}
