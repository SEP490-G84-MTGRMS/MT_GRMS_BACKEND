using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Cashbook;

/// <summary>
/// Đồng bộ toàn bộ dòng tiền mặt của một ca làm việc vào Sổ quỹ qua Két quầy (Till) và Két sắt (Safe)
/// khi Chủ cửa hàng xác nhận bàn giao ca (hoặc khi chủ buộc đóng ca).
/// Đảm bảo số dư Két quầy sau kết chuyển khớp đúng tiền để lại ca sau (RetainedFloatAmount)
/// và mọi khoản chuyển quỹ giữa Két quầy <-> Két sắt cân bằng nội bộ.
/// </summary>
internal static class ShiftCashbookPoster
{
    private const string DefaultTillName = "Két quầy chính";

    public static async Task PostShiftToCashbookAsync(
        ICashbookService cashbookService,
        ShiftZReport shift,
        FinanceAccount? existingSafe = null,
        CancellationToken cancellationToken = default)
    {
        var recordedMovements = (shift.CashMovements ?? Enumerable.Empty<ShiftCashMovement>())
            .Where(m => !m.IsDeleted && m.Status == CashMovementStatus.Recorded && m.Amount > 0m)
            .OrderBy(m => m.OccurredAtUtc)
            .ThenBy(m => m.Id)
            .ToList();

        // Các khoản nạp tiền vào két quầy giữa ca từ Sổ quỹ đã cộng trực tiếp vào Till (PostedAtUtc != null),
        // còn các phiếu CASH_DRAW từ Quản lý ca POS mới cộng vế Safe nên vẫn cần ShiftCashbookPoster ghi vế trừ Till bên dưới.
        var prePostedIn = recordedMovements
            .Where(m => m.MovementType == CashMovementType.IN && m.PostedAtUtc.HasValue)
            .Sum(m => m.Amount);

        var cashDeposits = recordedMovements
            .Where(m => m.MovementType == CashMovementType.IN && !m.PostedAtUtc.HasValue)
            .ToList();
        var expenses = recordedMovements
            .Where(m => m.MovementType == CashMovementType.OUT && m.Category == CashMovementCategory.EXPENSE)
            .ToList();
        var returnRefunds = recordedMovements
            .Where(m => m.MovementType == CashMovementType.OUT && m.Category == CashMovementCategory.RETURN_REFUND)
            .ToList();
        var cashDraws = recordedMovements
            .Where(m => m.MovementType == CashMovementType.OUT && m.Category == CashMovementCategory.CASH_DRAW)
            .ToList();

        var actualCashCounted = shift.ActualCashCounted ?? (shift.RetainedFloatAmount + shift.DroppedToSafeAmount);
        var hasTillActivity = shift.OpeningFloat > 0m
            || shift.TotalCashSales > 0m
            || shift.DroppedToSafeAmount > 0m
            || shift.RetainedFloatAmount > 0m
            || actualCashCounted > 0m
            || recordedMovements.Count > 0
            || (shift.Discrepancy.HasValue && Math.Abs(shift.Discrepancy.Value) > 0.005m);

        bool tillHandoverDisbursed = false;
        if (hasTillActivity)
        {
            FinanceAccount? till = null;
            if (shift.TillId != Guid.Empty)
            {
                till = await cashbookService.GetTillByIdAsync(shift.TillId, shift.BranchId, cancellationToken);
            }
            if (till == null && shift.TillAccount != null && shift.TillAccount.Id != Guid.Empty && shift.TillAccount.Id == shift.TillId)
            {
                till = shift.TillAccount;
            }
            if (till == null)
            {
                till = await cashbookService.GetOrCreateTillAsync(shift.BranchId, DefaultTillName, cancellationToken);
            }

            if (till != null && till.Id != Guid.Empty)
            {
                tillHandoverDisbursed = await PostTillEntriesAsync(
                    cashbookService,
                    till,
                    shift,
                    cashDeposits,
                    expenses,
                    returnRefunds,
                    cashDraws,
                    prePostedIn,
                    actualCashCounted,
                    cancellationToken);
            }
            else if (shift.DroppedToSafeAmount > 0m)
            {
                throw new BusinessException(
                    "TILL_ACCOUNT_NOT_FOUND",
                    $"Không tìm thấy két quầy để hạch toán chiều ra bàn giao cho ca '{shift.ShiftCode}'.");
            }
        }

        if (shift.DroppedToSafeAmount > 0m)
        {
            if (!tillHandoverDisbursed)
            {
                throw new BusinessException(
                    "INSUFFICIENT_TILL_BALANCE_FOR_HANDOVER",
                    $"Số dư két quầy không đủ để hạch toán khoản bàn giao {shift.DroppedToSafeAmount:N0}đ sang Két sắt cho ca '{shift.ShiftCode}'.");
            }

            var safe = existingSafe ?? await cashbookService.GetOrCreateSafeAsync(shift.BranchId, cancellationToken);
            if (safe != null && safe.Id != Guid.Empty)
            {
                await cashbookService.ReceiveCashAsync(
                    safe.Id,
                    FinanceAccountType.Safe,
                    shift.DroppedToSafeAmount,
                    CashbookSourceTypes.CashDrop,
                    shift.Id,
                    $"HANDOVER-{shift.Id:N}",
                    $"Nhận tiền bàn giao cuối ca '{shift.ShiftCode}'",
                    cancellationToken);
            }
        }
    }

    private static async Task<bool> PostTillEntriesAsync(
        ICashbookService cashbookService,
        FinanceAccount till,
        ShiftZReport shift,
        IReadOnlyList<ShiftCashMovement> cashDeposits,
        IReadOnlyList<ShiftCashMovement> expenses,
        IReadOnlyList<ShiftCashMovement> returnRefunds,
        IReadOnlyList<ShiftCashMovement> cashDraws,
        decimal prePostedIn,
        decimal actualCashCounted,
        CancellationToken cancellationToken)
    {
        var runningBalance = till.CurrentBalance;

        // 1. Đồng bộ tiền đầu ca cộng phần nạp thêm vào két quầy đã ghi sổ trước (prePostedIn) với số dư Két quầy
        var openingDelta = (shift.OpeningFloat + prePostedIn) - runningBalance;
        if (openingDelta > 0.005m)
        {
            await cashbookService.ReceiveCashAsync(
                till.Id,
                FinanceAccountType.Till,
                openingDelta,
                CashbookSourceTypes.ShiftOpeningFloat,
                shift.Id,
                $"OPEN-{shift.ShiftCode}",
                $"Tiền đầu ca '{shift.ShiftCode}' tại két quầy",
                cancellationToken);
            runningBalance += openingDelta;
        }
        else if (openingDelta < -0.005m)
        {
            var decrease = Math.Min(runningBalance, Math.Abs(openingDelta));
            if (decrease > 0.005m)
            {
                await cashbookService.DisburseCashAsync(
                    till.Id,
                    FinanceAccountType.Till,
                    decrease,
                    CashbookSourceTypes.Adjustment,
                    shift.Id,
                    $"OPEN-ADJ-{shift.ShiftCode}",
                    $"Điều chỉnh chênh lệch tiền đầu ca '{shift.ShiftCode}'",
                    cancellationToken);
                runningBalance -= decrease;
            }
        }

        // 2. Doanh thu tiền mặt phát sinh trong ca
        if (shift.TotalCashSales > 0m)
        {
            await cashbookService.ReceiveCashAsync(
                till.Id,
                FinanceAccountType.Till,
                shift.TotalCashSales,
                CashbookSourceTypes.PosSale,
                shift.Id,
                shift.ShiftCode,
                $"Doanh thu tiền mặt ca '{shift.ShiftCode}'",
                cancellationToken);
            runningBalance += shift.TotalCashSales;
        }

        // 3. Các phiếu thu / nạp thêm tiền lẻ vào két quầy trong ca
        foreach (var movement in cashDeposits)
        {
            await cashbookService.ReceiveCashAsync(
                till.Id,
                FinanceAccountType.Till,
                movement.Amount,
                CashbookSourceTypes.ShiftCashIn,
                movement.Id,
                $"SHIFT-IN-{movement.Id:N}",
                $"Nạp tiền vào két ca '{shift.ShiftCode}': {movement.Reason}",
                cancellationToken);
            runningBalance += movement.Amount;
        }

        // Tính chênh lệch giữa tiền thực đếm và số dư lý thuyết trước khi bàn giao sang Két sắt.
        // Ghi khoản thừa (+) trước khi chi/chuyển để đảm bảo Két quầy luôn đủ số dư chi ra.
        var totalShiftOutflows = expenses.Sum(m => m.Amount)
            + returnRefunds.Sum(m => m.Amount)
            + cashDraws.Sum(m => m.Amount);
        var expectedBeforeHandover = runningBalance - totalShiftOutflows;
        var tillDiff = actualCashCounted - expectedBeforeHandover;

        if (tillDiff > 0.005m)
        {
            await cashbookService.ReceiveCashAsync(
                till.Id,
                FinanceAccountType.Till,
                tillDiff,
                CashbookSourceTypes.Adjustment,
                shift.Id,
                $"ADJ-{shift.ShiftCode}",
                $"Chênh lệch thừa két cuối ca '{shift.ShiftCode}'",
                cancellationToken);
            runningBalance += tillDiff;
        }

        // 4. Các phiếu chi lặt vặt từ két quầy trong ca
        foreach (var movement in expenses)
        {
            if (runningBalance + 0.01m < movement.Amount)
            {
                throw new BusinessException(
                    "INSUFFICIENT_TILL_BALANCE_FOR_POSTING",
                    $"Số dư két quầy không đủ ({runningBalance:N0}đ) để hạch toán phiếu chi {movement.Amount:N0}đ của ca '{shift.ShiftCode}'.");
            }
            await cashbookService.DisburseCashAsync(
                till.Id,
                FinanceAccountType.Till,
                movement.Amount,
                CashbookSourceTypes.ShiftExpense,
                movement.Id,
                $"SHIFT-EXP-{movement.Id:N}",
                $"Chi trong ca '{shift.ShiftCode}': {movement.Reason}",
                cancellationToken);
            runningBalance -= movement.Amount;
        }

        // 5. Các khoản hoàn tiền đổi/trả từ két quầy trong ca
        foreach (var movement in returnRefunds)
        {
            if (runningBalance + 0.01m < movement.Amount)
            {
                throw new BusinessException(
                    "INSUFFICIENT_TILL_BALANCE_FOR_POSTING",
                    $"Số dư két quầy không đủ ({runningBalance:N0}đ) để hạch toán phiếu hoàn tiền {movement.Amount:N0}đ của ca '{shift.ShiftCode}'.");
            }
            await cashbookService.DisburseCashAsync(
                till.Id,
                FinanceAccountType.Till,
                movement.Amount,
                CashbookSourceTypes.ReturnRefund,
                movement.Id,
                $"SHIFT-REF-{movement.Id:N}",
                $"Hoàn tiền đổi/trả ca '{shift.ShiftCode}': {movement.Reason}",
                cancellationToken);
            runningBalance -= movement.Amount;
        }

        // 6. Đối ứng chiều ra trên Két quầy cho các phiếu rút két giữa ca nộp chủ
        foreach (var movement in cashDraws)
        {
            if (runningBalance + 0.01m < movement.Amount)
            {
                throw new BusinessException(
                    "INSUFFICIENT_TILL_BALANCE_FOR_POSTING",
                    $"Số dư két quầy không đủ ({runningBalance:N0}đ) để hạch toán phiếu rút két {movement.Amount:N0}đ của ca '{shift.ShiftCode}'.");
            }
            await cashbookService.DisburseCashAsync(
                till.Id,
                FinanceAccountType.Till,
                movement.Amount,
                CashbookSourceTypes.CashDrop,
                movement.Id,
                $"DROP-OUT-{movement.Id:N}",
                $"Rút két nộp chủ ca '{shift.ShiftCode}': {movement.Reason}",
                cancellationToken);
            runningBalance -= movement.Amount;
        }

        // 7. Chênh lệch thiếu két khi kiểm đếm cuối ca
        if (tillDiff < -0.005m)
        {
            var shortage = Math.Min(runningBalance, Math.Abs(tillDiff));
            if (shortage > 0.005m)
            {
                await cashbookService.DisburseCashAsync(
                    till.Id,
                    FinanceAccountType.Till,
                    shortage,
                    CashbookSourceTypes.Adjustment,
                    shift.Id,
                    $"ADJ-{shift.ShiftCode}",
                    $"Chênh lệch thiếu két cuối ca '{shift.ShiftCode}'",
                    cancellationToken);
                runningBalance -= shortage;
            }
        }

        // 8. Chiều ra trên Két quầy cho tiền bàn giao cuối ca sang Két sắt
        if (shift.DroppedToSafeAmount > 0m)
        {
            if (runningBalance + 0.01m < shift.DroppedToSafeAmount)
            {
                throw new BusinessException(
                    "INSUFFICIENT_TILL_BALANCE_FOR_HANDOVER",
                    $"Số dư két quầy ({runningBalance:N0}đ) không đủ để hạch toán khoản bàn giao {shift.DroppedToSafeAmount:N0}đ sang Két sắt cho ca '{shift.ShiftCode}'.");
            }

            await cashbookService.DisburseCashAsync(
                till.Id,
                FinanceAccountType.Till,
                shift.DroppedToSafeAmount,
                CashbookSourceTypes.CashDrop,
                shift.Id,
                $"HANDOVER-OUT-{shift.Id:N}",
                $"Bàn giao tiền cuối ca '{shift.ShiftCode}' sang Két sắt",
                cancellationToken);
            return true;
        }

        return false;
    }
}

