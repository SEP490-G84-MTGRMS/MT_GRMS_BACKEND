using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Cashbook;

/// <summary>
/// Phần 3 của CashbookService: Điều chuyển tiền nội bộ &amp; Chuyển tiền giữa 2 két cùng chi nhánh (SAFE &lt;-&gt; TILL).
/// - SETUP: Cho phép 2 chiều SAFE &lt;-&gt; TILL khi chi nhánh không có ca mở, không có ca đang chốt và không còn ca chờ bàn giao.
/// - TILL_TOP_UP: Chỉ cho phép 1 chiều SAFE -&gt; TILL để bù tiền lẻ khi có đúng 1 ca nhân viên đang mở; gắn ShiftId.
/// - Chuyển tiền qua endpoint chung /transfers sẽ bị chặn nếu có liên quan tới két quầy Till.
/// </summary>
public partial class CashbookService
{
    /// <summary>
    /// Chuyển tiền nội bộ giữa các tài khoản do Chủ quản lý (Safe &lt;-&gt; Bank hoặc Bank &lt;-&gt; Bank).
    /// Mọi giao dịch liên quan đến Két quầy (Till) bắt buộc phải dùng TransferBetweenDrawersAsync.
    /// </summary>
    public async Task<TransferFundResponse> TransferFundsAsync(TransferFundRequest request, CancellationToken ct = default)
    {
        RequireOwner();
        if (request.Amount <= 0m)
            throw new BusinessException("INVALID_AMOUNT", "Số tiền chuyển quỹ phải lớn hơn 0.");
        if (request.FromAccountId == request.ToAccountId)
            throw new BusinessException("INVALID_ACCOUNTS", "Tài khoản nguồn và tài khoản đích không được trùng nhau.");

        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var (source, destination) = await LockAccountPairAsync(request.FromAccountId, request.ToAccountId, token);

            // Chặn đi vòng luật 2 két khi chuyển từ/đến Két quầy
            if (source.AccountType == FinanceAccountType.Till || destination.AccountType == FinanceAccountType.Till)
            {
                throw new BusinessException(
                    "DRAWER_TRANSFER_REQUIRED",
                    "Chuyển tiền liên quan đến két quầy phải thực hiện qua chức năng Chuyển giữa hai két (Setup / Bù két).");
            }

            var operationId = Uuid7.NewGuid();
            var refCode = $"CQ-{operationId:N}"[..15].ToUpperInvariant();
            var note = string.IsNullOrWhiteSpace(request.Note) ? "Chuyển tiền nội bộ" : request.Note.Trim();
            var classification = new EntryClassification("INTERNAL_TRANSFER", "Chuyển/Rút nội bộ", CashbookTaxTreatment.InternalTransfer);

            var payment = await RecordCashMovementAsync(
                source, CashbookEntryType.Payment, request.Amount, "INTERNAL_TRANSFER", null,
                refCode, $"Chuyển sang {destination.AccountName} · {note}", classification,
                operationId, shiftId: null, "INTERNAL", destination.AccountName, null, null, token);

            var receipt = await RecordCashMovementAsync(
                destination, CashbookEntryType.Receipt, request.Amount, "INTERNAL_TRANSFER", payment.Id,
                refCode, $"Nhận từ {source.AccountName} · {note}", classification,
                operationId, shiftId: null, "INTERNAL", source.AccountName, null, null, token);

            await _unitOfWork.SaveChangesAsync(token);
            var creatorName = await ResolveCreatorDisplayNameAsync(payment, token);
            return new TransferFundResponse(
                MapEntryResponse(payment, source, creatorName),
                MapEntryResponse(receipt, destination, creatorName));
        }, ct);
    }

    /// <summary>
    /// Lấy ngữ cảnh thực tế từ DB (ShiftZReports &amp; FinanceAccounts) để FE biết chi nhánh đang ở chế độ SETUP, TILL_TOP_UP hay BLOCKED.
    /// </summary>
    public async Task<DrawerTransferContextResponse> GetDrawerTransferContextAsync(Guid branchId, CancellationToken ct = default)
    {
        RequireOwner();
        if (branchId == Guid.Empty)
            throw new BusinessException("BRANCH_REQUIRED", "Vui lòng chọn một chi nhánh cụ thể để chuyển giữa hai két.");

        var accounts = await GetAccountsAsync(branchId, ct);
        var safes = accounts.Where(a => a.AccountType == "CASH" && a.IsSafeDeposit && a.BranchId == branchId).ToList();
        var tills = accounts.Where(a => a.AccountType == "CASH" && !a.IsSafeDeposit && a.BranchId == branchId).ToList();
        var safe = safes.Count == 1 ? safes[0] : null;
        var till = tills.Count == 1 ? tills[0] : null;

        if (safe == null || till == null)
        {
            return new DrawerTransferContextResponse(
                branchId, "BLOCKED", "Chi nhánh cần đúng một két sắt và một két quầy đang hoạt động.",
                CanTransfer: false, AllowReverseDirection: false, safe, till, null, null, false);
        }

        var branchShifts = await _cashbookRepo.GetBranchShiftsForDrawerCheckAsync(branchId, ct);
        var closingShift = branchShifts.FirstOrDefault(s => s.Status == ShiftState.Closing);
        if (closingShift != null)
        {
            return new DrawerTransferContextResponse(
                branchId, "BLOCKED", "Ca đang chốt. Hãy hoàn tất bàn giao trước khi chuyển két.",
                false, false, safe, till, closingShift.Id, closingShift.ShiftCode, false);
        }

        var unconfirmedShift = branchShifts.FirstOrDefault(s =>
            s.Status is ShiftState.Closed or ShiftState.ForceClosed && s.HandoverStatus != HandoverStatus.CONFIRMED);
        if (unconfirmedShift != null)
        {
            return new DrawerTransferContextResponse(
                branchId, "BLOCKED", "Chi nhánh còn ca chưa xác nhận bàn giao. Hãy đối soát ca trước khi thiết lập két.",
                false, false, safe, till, null, null, false);
        }

        var openShifts = branchShifts.Where(s => s.Status == ShiftState.Open).ToList();
        if (openShifts.Count > 1)
        {
            return new DrawerTransferContextResponse(
                branchId, "BLOCKED", "Chi nhánh có nhiều hơn một ca đang mở, không thể xác định ca nhận tiền.",
                false, false, safe, till, null, null, false);
        }

        if (openShifts.Count == 1)
        {
            var openShift = openShifts[0];
            var isEmployeeShift = await _cashbookRepo.IsEmployeeShiftAsync(openShift, _tenantContext.CurrentTenantId, ct);
            if (!isEmployeeShift || openShift.TillId != till.Id)
            {
                return new DrawerTransferContextResponse(
                    branchId, "BLOCKED", "Bù két quầy yêu cầu ca nhân viên đang mở đúng két tại chi nhánh.",
                    false, false, safe, till, openShift.Id, openShift.ShiftCode, isEmployeeShift);
            }

            return new DrawerTransferContextResponse(
                branchId, "TILL_TOP_UP", $"Bù két quầy trong ca {openShift.ShiftCode}",
                CanTransfer: true, AllowReverseDirection: false,
                safe, till, openShift.Id, openShift.ShiftCode, true);
        }

        return new DrawerTransferContextResponse(
            branchId, "SETUP", "Thiết lập két trước khi mở ca",
            CanTransfer: true, AllowReverseDirection: true,
            safe, till, null, null, false);
    }

    /// <summary>
    /// Chuyển tiền nguyên tử giữa 2 két Safe &lt;-&gt; Till cùng chi nhánh, kiểm tra trạng thái ca trực tiếp trên DB.
    /// </summary>
    public async Task<DrawerTransferResponse> TransferBetweenDrawersAsync(DrawerTransferRequest request, CancellationToken ct = default)
    {
        RequireOwner();
        var purpose = (request.Purpose ?? string.Empty).Trim().ToUpperInvariant();
        if (purpose is not ("SETUP" or "TILL_TOP_UP"))
            throw new BusinessException("INVALID_PURPOSE", "Mục đích chuyển hai két chỉ nhận SETUP hoặc TILL_TOP_UP.");
        if (request.BranchId == Guid.Empty)
            throw new BusinessException("BRANCH_REQUIRED", "Chi nhánh chuyển két là bắt buộc.");
        if (request.Amount <= 0m)
            throw new BusinessException("INVALID_AMOUNT", "Số tiền chuyển két phải lớn hơn 0.");
        if (request.FromAccountId == request.ToAccountId)
            throw new BusinessException("INVALID_ACCOUNTS", "Két xuất và két nhận không được trùng nhau.");

        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var (source, destination) = await LockAccountPairAsync(request.FromAccountId, request.ToAccountId, token);
            ValidateDrawerPairOwnership(request.BranchId, source, destination);

            var branchShifts = await _cashbookRepo.GetBranchShiftsForDrawerCheckAsync(request.BranchId, token);
            ShiftZReport? activeShift = purpose == "SETUP"
                ? ValidateSetupTransfer(request, branchShifts)
                : await ValidateTillTopUpTransferAsync(request, source, destination, branchShifts, token);

            if (source.CurrentBalance < request.Amount)
                throw new InsufficientStockException($"Số dư két xuất '{source.AccountName}' ({source.CurrentBalance:N0}đ) không đủ để chuyển.");

            var operationId = Uuid7.NewGuid();
            var refCode = $"CQ-{operationId:N}"[..15].ToUpperInvariant();
            var categoryName = purpose == "SETUP" ? "Phân bổ tiền khi thiết lập két" : "Bù tiền vào két quầy trong ca";
            var classification = new EntryClassification(purpose, categoryName, CashbookTaxTreatment.InternalTransfer);
            var noteSuffix = string.IsNullOrWhiteSpace(request.Note) ? string.Empty : $" · {request.Note.Trim()}";

            var payment = await RecordCashMovementAsync(
                source, CashbookEntryType.Payment, request.Amount, "INTERNAL_TRANSFER", null,
                refCode, $"Chuyển sang {destination.AccountName}{noteSuffix}", classification,
                operationId, activeShift?.Id, "INTERNAL", destination.AccountName, $"PC-{refCode}", null, token);

            var receipt = await RecordCashMovementAsync(
                destination, CashbookEntryType.Receipt, request.Amount, "INTERNAL_TRANSFER", payment.Id,
                refCode, $"Nhận từ {source.AccountName}{noteSuffix}", classification,
                operationId, activeShift?.Id, "INTERNAL", source.AccountName, $"PT-{refCode}", null, token);

            if (activeShift != null)
            {
                await RecordTopUpOnOpenShiftAsync(activeShift, request.Amount, request.Note, token);
            }

            await _unitOfWork.SaveChangesAsync(token);
            var creatorName = await ResolveCreatorDisplayNameAsync(payment, token);
            return new DrawerTransferResponse(
                operationId, purpose, request.BranchId, activeShift?.Id,
                MapEntryResponse(payment, source, creatorName),
                MapEntryResponse(receipt, destination, creatorName));
        }, ct);
    }

    private async Task<(FinanceAccount Source, FinanceAccount Destination)> LockAccountPairAsync(
        Guid fromId,
        Guid toId,
        CancellationToken ct)
    {
        // Khóa theo thứ tự Guid để loại bỏ hoàn toàn deadlock khi 2 request chuyển ngược chiều nhau đồng thời
        var sourceFirst = fromId.CompareTo(toId) < 0;
        var first = await _cashbookRepo.GetAccountWithLockAsync(sourceFirst ? fromId : toId, ct)
            ?? throw new NotFoundException($"Không tìm thấy tài khoản quỹ: {(sourceFirst ? fromId : toId)}");
        var second = await _cashbookRepo.GetAccountWithLockAsync(sourceFirst ? toId : fromId, ct)
            ?? throw new NotFoundException($"Không tìm thấy tài khoản quỹ: {(sourceFirst ? toId : fromId)}");
        return sourceFirst ? (first, second) : (second, first);
    }

    private void ValidateDrawerPairOwnership(Guid branchId, FinanceAccount source, FinanceAccount destination)
    {
        var tenantId = _tenantContext.CurrentTenantId;
        if (!string.Equals(source.TenantId, tenantId, StringComparison.Ordinal) ||
            !string.Equals(destination.TenantId, tenantId, StringComparison.Ordinal))
        {
            throw new BusinessException("INVALID_DRAWERS", "Hai két không thuộc cùng cửa hàng.");
        }

        if (!source.IsActive || source.IsDeleted || !destination.IsActive || destination.IsDeleted)
            throw new BusinessException("ACCOUNT_INACTIVE", "Một trong hai két đã ngừng hoạt động.");

        if (source.BranchId != branchId || destination.BranchId != branchId)
            throw new BusinessException("INVALID_DRAWERS", "Hai két phải thuộc cùng chi nhánh đã chọn.");

        var validPair =
            (source.AccountType == FinanceAccountType.Safe && destination.AccountType == FinanceAccountType.Till) ||
            (source.AccountType == FinanceAccountType.Till && destination.AccountType == FinanceAccountType.Safe);
        if (!validPair)
            throw new BusinessException("INVALID_DRAWERS", "Chỉ được chuyển giữa một Két sắt (Safe) và một Két quầy (Till).");
    }

    private static ShiftZReport? ValidateSetupTransfer(DrawerTransferRequest request, IReadOnlyList<ShiftZReport> branchShifts)
    {
        if (request.ShiftId.HasValue)
            throw new BusinessException("UNSETTLED_SHIFT", "Thiết lập két trước ca không được gắn ShiftId.");
        if (branchShifts.Count > 0)
            throw new BusinessException("UNSETTLED_SHIFT", "Chỉ thiết lập két khi không có ca đang mở và toàn bộ ca cũ đã xác nhận bàn giao.");
        return null;
    }

    private async Task<ShiftZReport> ValidateTillTopUpTransferAsync(
        DrawerTransferRequest request,
        FinanceAccount source,
        FinanceAccount destination,
        IReadOnlyList<ShiftZReport> branchShifts,
        CancellationToken ct)
    {
        if (source.AccountType != FinanceAccountType.Safe || destination.AccountType != FinanceAccountType.Till)
            throw new BusinessException("INVALID_DIRECTION", "Bù két trong ca chỉ được chuyển một chiều từ Két sắt (Safe) sang Két quầy (Till).");

        var openShifts = branchShifts.Where(s => s.Status == ShiftState.Open).ToList();
        if (branchShifts.Any(s => s.Status == ShiftState.Closing) || openShifts.Count != 1)
            throw new BusinessException("OPEN_STAFF_SHIFT_REQUIRED", "Bù két cần đúng một ca nhân viên đang mở tại chi nhánh.");

        var activeShift = openShifts[0];
        if (!request.ShiftId.HasValue || activeShift.Id != request.ShiftId.Value || activeShift.TillId != destination.Id)
            throw new BusinessException("OPEN_STAFF_SHIFT_REQUIRED", "Ca làm việc không khớp với két quầy đang hoạt động.");

        if (!await _cashbookRepo.IsEmployeeShiftAsync(activeShift, _tenantContext.CurrentTenantId, ct))
            throw new BusinessException("OPEN_STAFF_SHIFT_REQUIRED", "Bù két quầy chỉ áp dụng cho ca có nhân viên trực.");

        return activeShift;
    }

    private async Task RecordTopUpOnOpenShiftAsync(
        ShiftZReport shift,
        decimal amount,
        string? note,
        CancellationToken ct)
    {
        shift.TotalCashIn += amount;
        shift.ExpectedCash += amount;

        var reason = string.IsNullOrWhiteSpace(note)
            ? "Bù tiền lẻ vào két quầy từ két sắt"
            : $"Bù tiền lẻ vào két quầy từ két sắt · {note.Trim()}";

        var movement = new ShiftCashMovement
        {
            Id = Uuid7.NewGuid(),
            TenantId = shift.TenantId,
            ShiftId = shift.Id,
            MovementType = CashMovementType.IN,
            Category = CashMovementCategory.CASH_DEPOSIT,
            Amount = amount,
            Reason = reason.Length > 500 ? reason[..500] : reason,
            CreatedByName = "Chủ cửa hàng",
            OccurredAtUtc = DateTime.UtcNow,
            Status = CashMovementStatus.Recorded,
            IsConfirmedByOwner = true,
            ConfirmedByOwnerAtUtc = DateTime.UtcNow,
            PostedAtUtc = DateTime.UtcNow
        };

        await _cashbookRepo.AddShiftCashMovementAsync(movement, ct);
    }
}
