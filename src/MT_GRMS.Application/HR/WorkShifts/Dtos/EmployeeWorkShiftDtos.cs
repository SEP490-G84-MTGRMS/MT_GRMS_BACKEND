using System;
using System.Collections.Generic;
using MT_GRMS.Application.PosShifts.Dtos;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.HR.WorkShifts.Dtos;

/// <summary>
/// Thông tin két quầy (Till) để nhân viên chọn khi mở ca làm việc.
/// </summary>
public record WorkShiftTillOptionDto(
    Guid TillId,
    string TillName,
    string? AccountCode,
    bool IsOccupied,
    string? OccupiedByShiftCode,
    string? OccupiedByCashierName,
    decimal? SuggestedOpeningFloat,
    decimal SystemDrawerBalance = 0m,
    decimal ExpectedOpeningFloat = 0m,
    bool HasPendingHandover = false
);

/// <summary>
/// Yêu cầu mở ca làm việc mới của nhân viên (gắn lịch chấm công HR & két quầy FinanceAccounts).
/// </summary>
public record OpenEmployeeWorkShiftRequest(
    Guid BranchId,
    decimal OpeningFloat,
    Guid? TillId = null,
    string? ShiftName = null,
    string? Notes = null
);

/// <summary>
/// Yêu cầu chốt ca làm việc và phân bổ tiền cuối ca (Để lại két + Nộp két sắt = Thực đếm).
/// </summary>
public record CloseEmployeeWorkShiftRequest(
    decimal ActualCashCounted,
    decimal RetainedFloatAmount,
    decimal DroppedToSafeAmount,
    string? Notes = null
);

/// <summary>
/// Phiếu tổng hợp bàn giao ca 4 khối (Bán hàng, Phiếu thu, Phiếu chi, Trả hàng)
/// và đối chiếu tiền mặt đầu/trong/cuối ca theo thiết kế shift-handover.
/// </summary>
public record WorkShiftHandoverSummaryDto(
    Guid ShiftId,
    string ShiftCode,
    string ShiftName,
    Guid BranchId,
    string? BranchName,
    Guid TillId,
    Guid CashierUserId,
    Guid? OpenedScheduleId,
    Guid? ClosedScheduleId,
    ShiftState Status,
    HandoverStatus HandoverStatus,
    DateTime OpenedAtUtc,
    DateTime? ClosedAtUtc,
    decimal OpeningFloat,
    // Khối 1: Bán hàng
    int TotalOrdersCount,
    decimal TotalCashSales,
    decimal TotalBankRevenue,
    decimal TotalSales,
    // Khối 2: Phiếu thu
    int CashInCount,
    decimal TotalCashIn,
    // Khối 3: Phiếu chi (loại trừ hoàn trả hàng)
    int CashOutCount,
    decimal TotalCashOut,
    // Khối 4: Trả hàng
    int ReturnOrdersCount,
    decimal TotalCashRefunds,
    // Đối chiếu cuối ca & phân bổ
    int PendingApprovalCount,
    decimal NetCashInShift,
    decimal ExpectedCash,
    decimal? ActualCashCounted,
    decimal? Discrepancy,
    decimal RetainedFloatAmount,
    decimal DroppedToSafeAmount,
    string? Notes,
    IReadOnlyList<ShiftParticipantDto> Participants,
    string? TillName = null
);
