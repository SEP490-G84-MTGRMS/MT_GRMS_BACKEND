using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Cashbook;

/// <summary>
/// Phần 3 của CashbookService: Điều chuyển tiền nội bộ (Safe &lt;-&gt; Bank / Bank &lt;-&gt; Bank) và Chuyển giữa 2 két cùng chi nhánh (Safe &lt;-&gt; Till).
/// </summary>
public partial class CashbookService
{
    /// <summary>
    /// Chuyển tiền nội bộ giữa các tài khoản Chủ quản lý (Safe &lt;-&gt; Bank hoặc Bank &lt;-&gt; Bank).
    /// Chặn tài khoản Két quầy (Till) để buộc đi qua luồng TransferBetweenDrawersAsync có kiểm tra trạng thái ca.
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
            if (source.AccountType == FinanceAccountType.Till || destination.AccountType == FinanceAccountType.Till)
            {
                throw new BusinessException(
                    "DRAWER_TRANSFER_REQUIRED",
                    "Chuyển tiền liên quan đến két quầy phải thực hiện qua chức năng Chuyển giữa hai két (Setup / Bù két).");
            }

            // Hai vế Chi/Thu mang chung OperationId để GetSummaryAsync tự đối trừ khi xem tổng hợp toàn phạm vi
            var operationId = Uuid7.NewGuid();
            var refCode = $"CQ-{operationId:N}"[..15].ToUpperInvariant();
            var note = string.IsNullOrWhiteSpace(request.Note) ? "Chuyển tiền nội bộ" : request.Note.Trim();
            var classification = new EntryClassification(CashbookSourceTypes.InternalTransfer, "Chuyển/Rút nội bộ", false);

            var payment = await RecordCashMovementAsync(source, new CashMovementInput(
                EntryType: CashbookEntryType.Payment,
                Amount: request.Amount,
                SourceType: CashbookSourceTypes.InternalTransfer,
                ReferenceCode: refCode,
                Description: $"Chuyển sang {destination.AccountName} · {note}",
                Classification: classification,
                OperationId: operationId,
                CounterpartyType: CounterpartyType.INTERNAL,
                CounterpartyName: destination.AccountName), token);

            var receipt = await RecordCashMovementAsync(destination, new CashMovementInput(
                EntryType: CashbookEntryType.Receipt,
                Amount: request.Amount,
                SourceType: CashbookSourceTypes.InternalTransfer,
                ReferenceCode: refCode,
                Description: $"Nhận từ {source.AccountName} · {note}",
                SourceId: payment.Id,
                Classification: classification,
                OperationId: operationId,
                CounterpartyType: CounterpartyType.INTERNAL,
                CounterpartyName: source.AccountName), token);

            await _unitOfWork.SaveChangesAsync(token);
            var creatorName = await ResolveCreatorDisplayNameAsync(payment, token);
            return new TransferFundResponse(
                CashbookMapper.ToEntryResponse(payment, source, creatorName),
                CashbookMapper.ToEntryResponse(receipt, destination, creatorName));
        }, ct);
    }

    /// <summary>
    /// Kiểm tra ngữ cảnh thực tế từ DB (FinanceAccounts &amp; ShiftZReports) để quyết định chi nhánh đang ở chế độ SETUP, TILL_TOP_UP hay BLOCKED.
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
    /// Chuyển tiền nguyên tử giữa 2 két Safe &lt;-&gt; Till cùng chi nhánh trong một luồng tuyến tính:
    /// - SETUP: 2 chiều khi không còn ca mở/chờ bàn giao.
    /// - TILL_TOP_UP: 1 chiều Safe -&gt; Till khi có đúng 1 ca nhân viên đang mở; đồng thời cập nhật ExpectedCash &amp; ShiftCashMovement.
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

            // Kiểm tra quyền sở hữu cùng cửa hàng, cùng chi nhánh, đang hoạt động và đúng cặp Safe <-> Till
            var tenantId = _tenantContext.CurrentTenantId;
            if (!string.Equals(source.TenantId, tenantId, StringComparison.Ordinal) ||
                !string.Equals(destination.TenantId, tenantId, StringComparison.Ordinal))
                throw new BusinessException("INVALID_DRAWERS", "Hai két không thuộc cùng cửa hàng.");
            if (!source.IsActive || source.IsDeleted || !destination.IsActive || destination.IsDeleted)
                throw new BusinessException("ACCOUNT_INACTIVE", "Một trong hai két đã ngừng hoạt động.");
            if (source.BranchId != request.BranchId || destination.BranchId != request.BranchId)
                throw new BusinessException("INVALID_DRAWERS", "Hai két phải thuộc cùng chi nhánh đã chọn.");
            var validPair =
                (source.AccountType == FinanceAccountType.Safe && destination.AccountType == FinanceAccountType.Till) ||
                (source.AccountType == FinanceAccountType.Till && destination.AccountType == FinanceAccountType.Safe);
            if (!validPair)
                throw new BusinessException("INVALID_DRAWERS", "Chỉ được chuyển giữa một Két sắt (Safe) và một Két quầy (Till).");

            // Xác thực trạng thái ca trực tiếp trên DB (chống race condition từ UI)
            var branchShifts = await _cashbookRepo.GetBranchShiftsForDrawerCheckAsync(request.BranchId, token);
            ShiftZReport? activeShift = null;
            if (purpose == "SETUP")
            {
                if (request.ShiftId.HasValue || branchShifts.Count > 0)
                    throw new BusinessException("UNSETTLED_SHIFT", "Chỉ thiết lập két khi không có ca đang mở, không gắn ShiftId và toàn bộ ca cũ đã bàn giao.");
            }
            else
            {
                if (source.AccountType != FinanceAccountType.Safe || destination.AccountType != FinanceAccountType.Till)
                    throw new BusinessException("INVALID_DIRECTION", "Bù két trong ca chỉ được chuyển một chiều từ Két sắt (Safe) sang Két quầy (Till).");

                var openShifts = branchShifts.Where(s => s.Status == ShiftState.Open).ToList();
                if (branchShifts.Any(s => s.Status == ShiftState.Closing) || openShifts.Count != 1)
                    throw new BusinessException("OPEN_STAFF_SHIFT_REQUIRED", "Bù két cần đúng một ca nhân viên đang mở tại chi nhánh.");

                activeShift = openShifts[0];
                if (!request.ShiftId.HasValue || activeShift.Id != request.ShiftId.Value || activeShift.TillId != destination.Id)
                    throw new BusinessException("OPEN_STAFF_SHIFT_REQUIRED", "Ca làm việc không khớp với két quầy đang hoạt động.");
                if (!await _cashbookRepo.IsEmployeeShiftAsync(activeShift, tenantId, token))
                    throw new BusinessException("OPEN_STAFF_SHIFT_REQUIRED", "Bù két quầy chỉ áp dụng cho ca có nhân viên trực.");
            }

            // Ghi cặp bút toán kép cùng OperationId (kiểm tra số dư két xuất thực hiện 1 lần duy nhất trong RecordCashMovementAsync)
            var operationId = Uuid7.NewGuid();
            var refCode = $"CQ-{operationId:N}"[..15].ToUpperInvariant();
            var categoryName = purpose == "SETUP" ? "Phân bổ tiền khi thiết lập két" : "Bù tiền vào két quầy trong ca";
            var classification = new EntryClassification(purpose, categoryName, false);
            var noteSuffix = string.IsNullOrWhiteSpace(request.Note) ? string.Empty : $" · {request.Note.Trim()}";

            var payment = await RecordCashMovementAsync(source, new CashMovementInput(
                EntryType: CashbookEntryType.Payment,
                Amount: request.Amount,
                SourceType: CashbookSourceTypes.InternalTransfer,
                ReferenceCode: refCode,
                Description: $"Chuyển sang {destination.AccountName}{noteSuffix}",
                Classification: classification,
                OperationId: operationId,
                ShiftId: activeShift?.Id,
                CounterpartyType: CounterpartyType.INTERNAL,
                CounterpartyName: destination.AccountName,
                CustomEntryCode: $"PC-{refCode}"), token);

            var receipt = await RecordCashMovementAsync(destination, new CashMovementInput(
                EntryType: CashbookEntryType.Receipt,
                Amount: request.Amount,
                SourceType: CashbookSourceTypes.InternalTransfer,
                ReferenceCode: refCode,
                Description: $"Nhận từ {source.AccountName}{noteSuffix}",
                SourceId: payment.Id,
                Classification: classification,
                OperationId: operationId,
                ShiftId: activeShift?.Id,
                CounterpartyType: CounterpartyType.INTERNAL,
                CounterpartyName: source.AccountName,
                CustomEntryCode: $"PT-{refCode}"), token);

            var creatorName = await ResolveCreatorDisplayNameAsync(payment, token);

            // Nếu là TILL_TOP_UP (bù tiền lẻ vào ca đang mở), cộng luôn ExpectedCash của ca và lưu ShiftCashMovement
            if (activeShift != null)
            {
                activeShift.TotalCashIn += request.Amount;
                activeShift.ExpectedCash += request.Amount;
                var reason = $"Bù tiền lẻ vào két quầy từ két sắt{noteSuffix}";
                await _cashbookRepo.AddShiftCashMovementAsync(new ShiftCashMovement
                {
                    Id = Uuid7.NewGuid(),
                    TenantId = activeShift.TenantId,
                    ShiftId = activeShift.Id,
                    MovementType = CashMovementType.IN,
                    Category = CashMovementCategory.CASH_DEPOSIT,
                    Amount = request.Amount,
                    Reason = reason.Length > 500 ? reason[..500] : reason,
                    CreatedByName = creatorName ?? string.Empty,
                    OccurredAtUtc = DateTime.UtcNow,
                    Status = CashMovementStatus.Recorded,
                    IsConfirmedByOwner = true,
                    ConfirmedByOwnerAtUtc = DateTime.UtcNow,
                    PostedAtUtc = DateTime.UtcNow
                }, token);
            }

            await _unitOfWork.SaveChangesAsync(token);
            return new DrawerTransferResponse(
                operationId, purpose, request.BranchId, activeShift?.Id,
                CashbookMapper.ToEntryResponse(payment, source, creatorName),
                CashbookMapper.ToEntryResponse(receipt, destination, creatorName));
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
            ?? throw new NotFoundException($"Không tìm thấy tài khoản quỹ: {(sourceFirst ? fromId : toId)}");
        var second = await _cashbookRepo.GetAccountWithLockAsync(sourceFirst ? toId : fromId, ct)
            ?? throw new NotFoundException($"Không tìm thấy tài khoản quỹ: {(sourceFirst ? toId : fromId)}");
        return sourceFirst ? (first, second) : (second, first);
    }
}
