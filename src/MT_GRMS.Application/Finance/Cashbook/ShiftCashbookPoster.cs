using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;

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

    /// <summary>
    /// Kết chuyển toàn bộ dòng tiền mặt của 1 ca đã chốt vào Sổ quỹ (Két quầy Till -> Két sắt Safe).
    /// Tách sẵn các khoản nạp két giữa ca đã ghi sổ trước (prePostedIn) để tránh cộng trùng số dư Till,
    /// và chỉ ghi nhận tăng Két sắt đúng bằng số tiền thực tế đã rút được từ Két quầy (amountToCreditSafe).
    /// </summary>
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
        // Chỉ trừ Két quầy các phiếu rút két giữa ca (CASH_DRAW) đã được Chủ xác nhận (đã cộng vế Safe)
        var cashDraws = recordedMovements
            .Where(m => m.MovementType == CashMovementType.OUT &&
                        m.Category == CashMovementCategory.CASH_DRAW &&
                        (m.IsConfirmedByOwner || m.PostedAtUtc.HasValue))
            .ToList();

        var actualCashCounted = shift.ActualCashCounted ?? (shift.RetainedFloatAmount + shift.DroppedToSafeAmount);
        var hasTillActivity = shift.OpeningFloat > 0m
            || shift.TotalCashSales > 0m
            || shift.DroppedToSafeAmount > 0m
            || shift.RetainedFloatAmount > 0m
            || actualCashCounted > 0m
            || recordedMovements.Count > 0
            || (shift.Discrepancy.HasValue && Math.Abs(shift.Discrepancy.Value) > 0.005m);

        var handoverOperationId = shift.DroppedToSafeAmount > 0m ? Uuid7.NewGuid() : (Guid?)null;
        var amountToCreditSafe = shift.DroppedToSafeAmount;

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
            till ??= await cashbookService.GetOrCreateTillAsync(shift.BranchId, DefaultTillName, cancellationToken);

            if (till != null && till.Id != Guid.Empty)
            {
                amountToCreditSafe = await PostTillEntriesAsync(
                    cashbookService,
                    till,
                    shift,
                    cashDeposits,
                    expenses,
                    returnRefunds,
                    cashDraws,
                    prePostedIn,
                    actualCashCounted,
                    handoverOperationId,
                    cancellationToken);
            }
        }

        // Chỉ cộng Két sắt đúng số tiền thực sự đã rút được từ Két quầy (tránh tạo tiền khống)
        if (amountToCreditSafe > 0m)
        {
            var safe = existingSafe ?? await cashbookService.GetOrCreateSafeAsync(shift.BranchId, cancellationToken);
            if (safe != null && safe.Id != Guid.Empty)
            {
                await PostReceiveAsync(
                    cashbookService,
                    safe.Id,
                    FinanceAccountType.Safe,
                    amountToCreditSafe,
                    CashbookSourceTypes.CashDrop,
                    shift.Id,
                    $"HANDOVER-{shift.Id:N}",
                    $"Nhận tiền bàn giao cuối ca '{shift.ShiftCode}'",
                    shift.BranchId,
                    shift.Id,
                    handoverOperationId,
                    cancellationToken);
            }
        }
    }

    /// <summary>
    /// Ghi tuần tự 8 nhóm bút toán trên Két quầy (Till) để số dư cuối luôn khớp RetainedFloatAmount và không bị âm két giữa chừng:
    /// 1) openingDelta = (OpeningFloat + prePostedIn) - runningBalance (thu bổ sung nếu dương, điều chỉnh giảm nếu âm)
    /// 2) Doanh thu tiền mặt trong ca (TotalCashSales) & 3) Các phiếu nạp tiền lẻ chưa ghi sổ (cashDeposits)
    /// 4) Chênh lệch thừa (tillDiff > 0) ghi trước để đủ số dư chi, với expectedBeforeHandover = runningBalance - (expenses + returnRefunds + cashDraws), tillDiff = actualCashCounted - expectedBeforeHandover
    /// 5) Chi vặt (expenses), Hoàn tiền đổi/trả (returnRefunds), Rút két nộp chủ (cashDraws), Thiếu két (tillDiff &lt; 0)
    /// 6) Bàn giao sang Két sắt: actualDropped = min(runningBalance, DroppedToSafeAmount).
    /// </summary>
    private static async Task<decimal> PostTillEntriesAsync(
        ICashbookService cashbookService,
        FinanceAccount till,
        ShiftZReport shift,
        IReadOnlyList<ShiftCashMovement> cashDeposits,
        IReadOnlyList<ShiftCashMovement> expenses,
        IReadOnlyList<ShiftCashMovement> returnRefunds,
        IReadOnlyList<ShiftCashMovement> cashDraws,
        decimal prePostedIn,
        decimal actualCashCounted,
        Guid? handoverOperationId,
        CancellationToken cancellationToken)
    {
        var runningBalance = till.CurrentBalance;

        // 1. Đồng bộ tiền đầu ca cộng phần nạp thêm vào két quầy đã ghi sổ trước (prePostedIn) với số dư Két quầy
        var openingDelta = (shift.OpeningFloat + prePostedIn) - runningBalance;
        if (openingDelta > 0.005m)
        {
            await PostReceiveAsync(
                cashbookService, till.Id, FinanceAccountType.Till, openingDelta,
                CashbookSourceTypes.ShiftOpeningFloat, shift.Id, $"OPEN-{shift.ShiftCode}",
                $"Tiền đầu ca '{shift.ShiftCode}' tại két quầy",
                shift.BranchId, shift.Id, null, cancellationToken);
            runningBalance += openingDelta;
        }
        else if (openingDelta < -0.005m)
        {
            var decrease = Math.Min(runningBalance, Math.Abs(openingDelta));
            if (decrease > 0.005m)
            {
                await PostDisburseAsync(
                    cashbookService, till.Id, FinanceAccountType.Till, decrease,
                    CashbookSourceTypes.Adjustment, shift.Id, $"OPEN-ADJ-{shift.ShiftCode}",
                    BuildAdjustmentDescription($"Điều chỉnh chênh lệch tiền đầu ca '{shift.ShiftCode}'", shift),
                    shift.BranchId, shift.Id, null, cancellationToken);
                runningBalance -= decrease;
            }
        }

        // 2. Doanh thu tiền mặt phát sinh trong ca
        if (shift.TotalCashSales > 0m)
        {
            await PostReceiveAsync(
                cashbookService, till.Id, FinanceAccountType.Till, shift.TotalCashSales,
                CashbookSourceTypes.PosSale, shift.Id, shift.ShiftCode,
                $"Doanh thu tiền mặt ca '{shift.ShiftCode}'",
                shift.BranchId, shift.Id, null, cancellationToken);
            runningBalance += shift.TotalCashSales;
        }

        // 3. Các phiếu thu / nạp thêm tiền lẻ vào két quầy trong ca
        foreach (var movement in cashDeposits)
        {
            await PostReceiveAsync(
                cashbookService, till.Id, FinanceAccountType.Till, movement.Amount,
                CashbookSourceTypes.ShiftCashIn, movement.Id, $"SHIFT-IN-{movement.Id:N}",
                $"Nạp tiền vào két ca '{shift.ShiftCode}': {movement.Reason}",
                shift.BranchId, shift.Id, null, cancellationToken);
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
            await PostReceiveAsync(
                cashbookService, till.Id, FinanceAccountType.Till, tillDiff,
                CashbookSourceTypes.Adjustment, shift.Id, $"ADJ-{shift.ShiftCode}",
                BuildAdjustmentDescription($"Chênh lệch thừa két cuối ca '{shift.ShiftCode}'", shift),
                shift.BranchId, shift.Id, null, cancellationToken);
            runningBalance += tillDiff;
        }

        // 4. Các phiếu chi lặt vặt từ két quầy trong ca
        foreach (var movement in expenses)
        {
            if (runningBalance < movement.Amount) break;
            await PostDisburseAsync(
                cashbookService, till.Id, FinanceAccountType.Till, movement.Amount,
                CashbookSourceTypes.ShiftExpense, movement.Id, $"SHIFT-EXP-{movement.Id:N}",
                $"Chi trong ca '{shift.ShiftCode}': {movement.Reason}",
                shift.BranchId, shift.Id, null, cancellationToken);
            runningBalance -= movement.Amount;
        }

        // 5. Các khoản hoàn tiền đổi/trả từ két quầy trong ca
        foreach (var movement in returnRefunds)
        {
            if (runningBalance < movement.Amount) break;
            await PostDisburseAsync(
                cashbookService, till.Id, FinanceAccountType.Till, movement.Amount,
                CashbookSourceTypes.ReturnRefund, movement.Id, $"SHIFT-REF-{movement.Id:N}",
                $"Hoàn tiền đổi/trả ca '{shift.ShiftCode}': {movement.Reason}",
                shift.BranchId, shift.Id, null, cancellationToken);
            runningBalance -= movement.Amount;
        }

        // 6. Đối ứng chiều ra trên Két quầy cho các phiếu rút két giữa ca nộp chủ đã xác nhận
        foreach (var movement in cashDraws)
        {
            if (runningBalance < movement.Amount) break;
            await PostDisburseAsync(
                cashbookService, till.Id, FinanceAccountType.Till, movement.Amount,
                CashbookSourceTypes.CashDrop, movement.Id, $"DROP-OUT-{movement.Id:N}",
                $"Rút két nộp chủ ca '{shift.ShiftCode}': {movement.Reason}",
                shift.BranchId, shift.Id, null, cancellationToken);
            runningBalance -= movement.Amount;
        }

        // 7. Chênh lệch thiếu két khi kiểm đếm cuối ca
        if (tillDiff < -0.005m)
        {
            var shortage = Math.Min(runningBalance, Math.Abs(tillDiff));
            if (shortage > 0.005m)
            {
                await PostDisburseAsync(
                    cashbookService, till.Id, FinanceAccountType.Till, shortage,
                    CashbookSourceTypes.Adjustment, shift.Id, $"ADJ-{shift.ShiftCode}",
                    BuildAdjustmentDescription($"Chênh lệch thiếu két cuối ca '{shift.ShiftCode}'", shift),
                    shift.BranchId, shift.Id, null, cancellationToken);
                runningBalance -= shortage;
            }
        }

        // 8. Chiều ra trên Két quầy cho tiền bàn giao cuối ca sang Két sắt (chỉ chi tối đa theo runningBalance khả dụng)
        var actualDropped = Math.Min(runningBalance, shift.DroppedToSafeAmount);
        if (actualDropped > 0m)
        {
            await PostDisburseAsync(
                cashbookService, till.Id, FinanceAccountType.Till, actualDropped,
                CashbookSourceTypes.CashDrop, shift.Id, $"HANDOVER-OUT-{shift.Id:N}",
                $"Bàn giao tiền cuối ca '{shift.ShiftCode}' sang Két sắt",
                shift.BranchId, shift.Id, handoverOperationId, cancellationToken);
        }

        return actualDropped > 0m ? actualDropped : 0m;
    }

    /// <summary>Ghi bút toán Thu (Receipt) vào Sổ quỹ, tự động gắn đầy đủ BranchId/ShiftId/OperationId khi dùng CashbookService chuẩn.</summary>
    private static Task PostReceiveAsync(
        ICashbookService cashbookService,
        Guid accountId,
        FinanceAccountType accountType,
        decimal amount,
        string sourceType,
        Guid? sourceId,
        string referenceCode,
        string description,
        Guid branchId,
        Guid shiftId,
        Guid? operationId,
        CancellationToken ct)
    {
        if (cashbookService is CashbookService)
        {
            return cashbookService.ReceiveCashAsync(new SystemCashReceiptRequest(
                AccountId: accountId,
                Amount: amount,
                SourceType: sourceType,
                SourceId: sourceId,
                ReferenceCode: referenceCode,
                Description: description,
                BranchId: branchId,
                ShiftId: shiftId,
                OperationId: operationId), ct);
        }

        return cashbookService.ReceiveCashAsync(accountId, accountType, amount, sourceType, sourceId, referenceCode, description, ct);
    }

    /// <summary>Ghi bút toán Chi (Payment) từ Sổ quỹ, tự động gắn đầy đủ BranchId/ShiftId/OperationId khi dùng CashbookService chuẩn.</summary>
    private static Task PostDisburseAsync(
        ICashbookService cashbookService,
        Guid accountId,
        FinanceAccountType accountType,
        decimal amount,
        string sourceType,
        Guid? sourceId,
        string referenceCode,
        string description,
        Guid branchId,
        Guid shiftId,
        Guid? operationId,
        CancellationToken ct)
    {
        if (cashbookService is CashbookService)
        {
            return cashbookService.DisburseCashAsync(new SystemCashDisbursementRequest(
                AccountId: accountId,
                Amount: amount,
                SourceType: sourceType,
                SourceId: sourceId,
                ReferenceCode: referenceCode,
                Description: description,
                BranchId: branchId,
                ShiftId: shiftId,
                OperationId: operationId), ct);
        }

        return cashbookService.DisburseCashAsync(accountId, accountType, amount, sourceType, sourceId, referenceCode, description, ct);
    }

    /// <summary>Gắn kèm lý do/ghi chú giải trình của ca vào mô tả phiếu điều chỉnh trên Sổ quỹ (ưu tiên giữ phần xác minh cuối của Chủ trong giới hạn 500 ký tự).</summary>
    private static string BuildAdjustmentDescription(string baseDescription, ShiftZReport shift)
    {
        var rawReason = !string.IsNullOrWhiteSpace(shift.Notes)
            ? shift.Notes.Trim()
            : shift.ForceCloseReason?.Trim();
        if (string.IsNullOrWhiteSpace(rawReason))
        {
            return baseDescription;
        }

        const int maxDescriptionLength = 480;
        const string separator = " — ";
        int maxReasonLength = Math.Max(120, maxDescriptionLength - baseDescription.Length - separator.Length);
        if (rawReason.Length <= maxReasonLength)
        {
            return $"{baseDescription}{separator}{rawReason}";
        }

        // Các ghi chú mới nhất (đặc biệt xác minh & lý do điều chỉnh của Chủ) được nối ở cuối chuỗi -> ưu tiên giữ từ cuối lên.
        const string segmentDelimiter = " | ";
        var segments = rawReason.Split(segmentDelimiter, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var kept = new List<string>();
        int currentLen = 3; // dự phòng tiền tố "..."
        for (int i = segments.Length - 1; i >= 0; i--)
        {
            int addedLen = segments[i].Length + (kept.Count > 0 ? segmentDelimiter.Length : 0);
            if (currentLen + addedLen > maxReasonLength)
            {
                break;
            }
            kept.Insert(0, segments[i]);
            currentLen += addedLen;
        }

        string compactReason = kept.Count > 0
            ? "..." + string.Join(segmentDelimiter, kept)
            : "..." + rawReason[^(maxReasonLength - 3)..];

        return $"{baseDescription}{separator}{compactReason}";
    }
}

