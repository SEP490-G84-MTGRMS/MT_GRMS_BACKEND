using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Cashbook;

/// <summary>
/// Phần 3 của CashbookService: Điều chuyển tiền nội bộ hợp nhất giữa các tài khoản quỹ cùng chi nhánh
/// (Két sắt, Két quầy, Tài khoản ngân hàng) qua một API duy nhất.
/// </summary>
public partial class CashbookService
{
    /// <summary>
    /// Chuyển tiền nội bộ giữa hai tài khoản quỹ thuộc cùng chi nhánh (hoặc với tài khoản ngân hàng dùng chung).
    /// Quy tắc tự động khi giao dịch có liên quan đến Két quầy:
    /// - Không có ca mở: cho phép chuyển tự do 2 chiều (Két sắt &lt;-&gt; Két quầy, Ngân hàng &lt;-&gt; Két quầy).
    /// - Đang chốt ca hoặc còn ca cũ chưa xác nhận bàn giao: chặn để tránh lệch số đối soát.
    /// - Đang có ca mở (bất kể của chủ hay nhân viên): chỉ cho phép chiều nạp thêm vào Két quầy và tự động
    ///   gắn ShiftId, cộng ExpectedCash &amp; ghi ShiftCashMovement; chiều rút từ Két quầy thực hiện ở Quản lý ca POS.
    /// </summary>
    public async Task<TransferFundResponse> TransferFundsAsync(TransferFundRequest request, CancellationToken ct = default)
    {
        RequireOwner();
        if (request.Amount <= 0m)
            throw new BusinessException("INVALID_AMOUNT", "Số tiền chuyển quỹ phải lớn hơn 0.");
        if (request.FromAccountId == request.ToAccountId)
            throw new BusinessException("INVALID_ACCOUNTS", "Quỹ nguồn và quỹ đích không được trùng nhau.");

        var note = string.IsNullOrWhiteSpace(request.Note) ? "Chuyển quỹ nội bộ" : request.Note.Trim();
        if (note.Length > 500)
            throw new BusinessException("DESCRIPTION_TOO_LONG", "Ghi chú chuyển quỹ không được vượt quá 500 ký tự.");

        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var (source, destination) = await LockAccountPairAsync(request.FromAccountId, request.ToAccountId, token);
            ValidateTransferAccounts(source, destination);

            var paymentDescription = $"Chuyển sang {destination.AccountName} · {note}";
            var receiptDescription = $"Nhận từ {source.AccountName} · {note}";
            if (paymentDescription.Length > 500 || receiptDescription.Length > 500)
                throw new BusinessException("DESCRIPTION_TOO_LONG", "Diễn giải chuyển quỹ không được vượt quá 500 ký tự. Vui lòng rút ngắn ghi chú.");

            // Nếu một trong hai quỹ là Két quầy, kiểm tra trạng thái ca và lấy ca đang mở (nếu có) để đồng bộ
            var activeShift = await ResolveActiveTillShiftAsync(source, destination, token);

            // Hai vế Chi/Thu mang chung OperationId để báo cáo tổng hợp tự đối trừ chuyển nội bộ
            var operationId = Uuid7.NewGuid();
            var refCode = $"CQ-{operationId:N}"[..15].ToUpperInvariant();
            var categoryName = activeShift != null ? "Bù tiền vào két quầy trong ca" : "Chuyển quỹ nội bộ";
            var classification = new EntryClassification(CashbookSourceTypes.InternalTransfer, categoryName, false);
            var transferBranchId = source.BranchId ?? destination.BranchId;

            var payment = await RecordCashMovementAsync(source, new CashMovementInput(
                EntryType: CashbookEntryType.Payment,
                Amount: request.Amount,
                SourceType: CashbookSourceTypes.InternalTransfer,
                ReferenceCode: refCode,
                Description: paymentDescription,
                Classification: classification,
                OperationId: operationId,
                ShiftId: activeShift?.Id,
                CounterpartyType: CounterpartyType.INTERNAL,
                CounterpartyName: destination.AccountName,
                CustomEntryCode: $"PC-{refCode}",
                InsufficientFundsErrorCode: "INSUFFICIENT_FUNDS",
                BranchId: transferBranchId), token);

            var receipt = await RecordCashMovementAsync(destination, new CashMovementInput(
                EntryType: CashbookEntryType.Receipt,
                Amount: request.Amount,
                SourceType: CashbookSourceTypes.InternalTransfer,
                ReferenceCode: refCode,
                Description: receiptDescription,
                SourceId: payment.Id,
                Classification: classification,
                OperationId: operationId,
                ShiftId: activeShift?.Id,
                CounterpartyType: CounterpartyType.INTERNAL,
                CounterpartyName: source.AccountName,
                CustomEntryCode: $"PT-{refCode}",
                BranchId: transferBranchId), token);

            var creatorName = await ResolveCreatorDisplayNameAsync(payment, token);

            if (activeShift != null)
            {
                await SyncOpenShiftDepositAsync(activeShift, source, request.Amount, note, creatorName, token);
            }

            await _unitOfWork.SaveChangesAsync(token);
            return new TransferFundResponse(
                CashbookMapper.ToEntryResponse(payment, source, creatorName),
                CashbookMapper.ToEntryResponse(receipt, destination, creatorName));
        }, ct);
    }

    /// <summary>
    /// Kiểm tra hai tài khoản chuyển quỹ thuộc cùng cửa hàng, cùng chi nhánh (trừ ngân hàng dùng chung),
    /// đang hoạt động và không phải cặp hai két quầy trực tiếp.
    /// </summary>
    private void ValidateTransferAccounts(FinanceAccount source, FinanceAccount destination)
    {
        var tenantId = _tenantContext.CurrentTenantId;
        if ((!string.IsNullOrWhiteSpace(source.TenantId) && !string.Equals(source.TenantId, tenantId, StringComparison.Ordinal)) ||
            (!string.IsNullOrWhiteSpace(destination.TenantId) && !string.Equals(destination.TenantId, tenantId, StringComparison.Ordinal)))
        {
            throw new BusinessException("INVALID_ACCOUNTS", "Hai tài khoản quỹ không thuộc cùng cửa hàng.");
        }

        if (!source.IsActive || source.IsDeleted || !destination.IsActive || destination.IsDeleted)
        {
            throw new BusinessException("ACCOUNT_INACTIVE", "Một trong hai tài khoản quỹ đã ngừng hoạt động.");
        }

        if (source.AccountType == FinanceAccountType.Till && destination.AccountType == FinanceAccountType.Till)
        {
            throw new BusinessException(
                "INVALID_TRANSFER_PAIR",
                "Không thể chuyển trực tiếp giữa hai két quầy. Hãy chuyển qua két sắt hoặc tài khoản ngân hàng.");
        }

        // Q3-B: Chỉ cho phép chuyển tiền giữa các quỹ trong cùng 1 chi nhánh (ngoại trừ tài khoản ngân hàng dùng chung BranchId == null)
        if (source.BranchId.HasValue && destination.BranchId.HasValue && source.BranchId.Value != destination.BranchId.Value)
        {
            throw new BusinessException(
                "CROSS_BRANCH_TRANSFER_BLOCKED",
                "Chỉ được chuyển tiền giữa các quỹ thuộc cùng một chi nhánh.");
        }
    }

    /// <summary>
    /// Kiểm tra trạng thái ca của Két quầy tham gia chuyển quỹ (nếu có):
    /// - Chặn nếu đang chốt ca (Closing) hoặc còn ca trước chưa xác nhận bàn giao.
    /// - Q2-B: Nếu đang có ca mở, chỉ cho phép nạp thêm vào két quầy (trả về ca để tự động đồng bộ);
    ///   chặn chiều rút từ két quầy (rút tiền giữa ca thực hiện tại Rút két nộp chủ bên Quản lý ca POS).
    /// </summary>
    private async Task<ShiftZReport?> ResolveActiveTillShiftAsync(
        FinanceAccount source,
        FinanceAccount destination,
        CancellationToken ct)
    {
        var till = source.AccountType == FinanceAccountType.Till
            ? source
            : destination.AccountType == FinanceAccountType.Till
                ? destination
                : null;

        if (till == null || !till.BranchId.HasValue)
        {
            return null;
        }

        var branchShifts = await _cashbookRepo.GetBranchShiftsForDrawerCheckAsync(till.BranchId.Value, ct);
        var tillShifts = branchShifts.Where(s => s.TillId == till.Id).ToList();

        if (tillShifts.Any(s => s.Status == ShiftState.Closing))
        {
            throw new BusinessException(
                "SHIFT_CLOSING_BLOCKED",
                "Két quầy đang trong quá trình chốt ca. Vui lòng hoàn tất chốt ca trước khi chuyển tiền.");
        }

        if (tillShifts.Any(s => s.Status is ShiftState.Closed or ShiftState.ForceClosed && s.HandoverStatus != HandoverStatus.CONFIRMED))
        {
            throw new BusinessException(
                "UNCONFIRMED_SHIFT_BLOCKED",
                "Két quầy còn ca trước chưa xác nhận bàn giao. Vui lòng xác nhận bàn giao ca trước khi chuyển tiền.");
        }

        var openShifts = tillShifts.Where(s => s.Status == ShiftState.Open).ToList();
        if (openShifts.Count > 1)
        {
            throw new BusinessException(
                "MULTIPLE_OPEN_SHIFTS",
                "Két quầy đang có nhiều ca mở cùng lúc, không thể tự động đồng bộ số liệu ca.");
        }

        var activeShift = openShifts.FirstOrDefault();
        if (activeShift != null && source.Id == till.Id)
        {
            throw new BusinessException(
                "TILL_WITHDRAW_IN_SHIFT_BLOCKED",
                "Két quầy đang có ca bán hàng mở. Để rút bớt tiền khỏi két quầy giữa ca, vui lòng thực hiện Rút két nộp chủ tại mục Quản lý ca.");
        }

        return activeShift;
    }

    /// <summary>
    /// Đồng bộ khoản nạp thêm tiền vào két quầy (TotalCashIn, ExpectedCash và ShiftCashMovement đã đánh dấu PostedAtUtc)
    /// cho ca đang mở để cuối ca đối soát không bị lệch số liệu.
    /// </summary>
    private async Task SyncOpenShiftDepositAsync(
        ShiftZReport activeShift,
        FinanceAccount source,
        decimal amount,
        string note,
        string? creatorName,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        activeShift.TotalCashIn += amount;
        activeShift.CashInCount += 1;
        activeShift.ExpectedCash += amount;

        var rawReason = $"Bù tiền vào két quầy từ {source.AccountName} · {note}";
        await _cashbookRepo.AddShiftCashMovementAsync(new ShiftCashMovement
        {
            Id = Uuid7.NewGuid(),
            TenantId = activeShift.TenantId,
            ShiftId = activeShift.Id,
            MovementType = CashMovementType.IN,
            Category = CashMovementCategory.CASH_DEPOSIT,
            Amount = amount,
            Reason = rawReason.Length > 500 ? rawReason[..500] : rawReason,
            CreatedByName = creatorName ?? string.Empty,
            OccurredAtUtc = now,
            Status = CashMovementStatus.Recorded,
            IsConfirmedByOwner = true,
            ConfirmedByOwnerAtUtc = now,
            PostedAtUtc = now
        }, ct);
    }

    /// <summary>
    /// Khóa 2 tài khoản quỹ theo thứ tự Guid tăng dần để loại bỏ deadlock khi có 2 giao dịch chuyển ngược chiều đồng thời.
    /// </summary>
    private async Task<(FinanceAccount Source, FinanceAccount Destination)> LockAccountPairAsync(
        Guid fromId,
        Guid toId,
        CancellationToken ct)
    {
        var sourceFirst = fromId.CompareTo(toId) < 0;
        var first = await _cashbookRepo.GetAccountWithLockAsync(sourceFirst ? fromId : toId, ct)
            ?? throw new NotFoundException("Không tìm thấy tài khoản quỹ nguồn hoặc đích.");
        var second = await _cashbookRepo.GetAccountWithLockAsync(sourceFirst ? toId : fromId, ct)
            ?? throw new NotFoundException("Không tìm thấy tài khoản quỹ nguồn hoặc đích.");
        return sourceFirst ? (first, second) : (second, first);
    }
}
