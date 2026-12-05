using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Cashbook;

/// <summary>
/// Phần 2 của CashbookService: Lập Phiếu thu, Phiếu chi (bao gồm chi phí dịch vụ kiểu KiotViet), Nộp thuế và Đảo phiếu sai.
/// Quy tắc: Chủ cửa hàng chỉ được lập phiếu trực tiếp trên Két sắt (Safe) hoặc Ngân hàng (Bank);
/// tuyệt đối chặn lập phiếu thủ công vào Két quầy (Till).
/// </summary>
public partial class CashbookService
{
    /// <summary>
    /// Lập Phiếu thu thủ công từ Sổ quỹ (nạp vốn, thu ngoài POS, thu nhập khác).
    /// </summary>
    public async Task<CashbookEntryResponse> CreateReceiptAsync(CreateReceiptRequest request, CancellationToken ct = default)
    {
        RequireOwner();
        if (request.Amount <= 0m)
            throw new BusinessException("INVALID_AMOUNT", "Số tiền thu phải lớn hơn 0.");

        var classification = ResolveReceiptClassification(request);
        var description = BuildDescriptionWithTaxNote(request.Description, request.Category, request.TaxTreatmentReason);
        var refCode = NormalizeReference(request.ReferenceCode, "PT");
        var customEntryCode = NormalizeOptionalCode(request.EntryCode);
        var occurredAtUtc = NormalizeOccurredAtUtc(request.OccurredAtUtc);

        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var account = await _cashbookRepo.GetAccountWithLockAsync(request.AccountId, token)
                ?? throw new NotFoundException("Không tìm thấy tài khoản quỹ.");
            EnsureOwnerVoucherAccountAllowed(account);

            var entry = await RecordCashMovementAsync(
                account, CashbookEntryType.Receipt, request.Amount, "MANUAL", null,
                refCode, description, classification,
                operationId: null, shiftId: null,
                request.CounterpartyType, request.CounterpartyName,
                customEntryCode, occurredAtUtc, token);
            await _unitOfWork.SaveChangesAsync(token);
            var creatorName = await ResolveCreatorDisplayNameAsync(entry, token);
            return MapEntryResponse(entry, account, creatorName);
        }, ct);
    }

    /// <summary>Chủ nạp nhanh tiền vốn vào Két sắt chi nhánh.</summary>
    public async Task<CashbookEntryResponse> DepositOwnerCashAsync(OwnerSafeDepositRequest request, CancellationToken ct = default)
    {
        RequireOwner();
        if (request.BranchId == Guid.Empty || request.Amount <= 0m)
            throw new BusinessException("INVALID_SAFE_DEPOSIT", "Cần chọn chi nhánh và nhập số tiền lớn hơn 0.");

        var safe = await GetOrCreateSafeAsync(request.BranchId, ct);
        return await CreateReceiptAsync(new CreateReceiptRequest(
            safe.Id, request.Amount, "Chủ nạp thêm vốn", request.Note,
            null, "OWNER_DEPOSIT", CashbookTaxTreatment.NonTaxableReceipt), ct);
    }

    /// <summary>
    /// Lập Phiếu chi thủ công từ Sổ quỹ (chi phí dịch vụ điện/nước/mặt bằng kiểu KiotViet, rút vốn, chi khác).
    /// Dòng CashbookEntries được ghi trực tiếp lúc thực trả với cờ TaxTreatment chọn trên phiếu.
    /// </summary>
    public async Task<CashbookEntryResponse> CreatePaymentAsync(CreatePaymentRequest request, CancellationToken ct = default)
    {
        RequireOwner();
        if (request.Amount <= 0m)
            throw new BusinessException("INVALID_AMOUNT", "Số tiền chi phải lớn hơn 0.");

        var classification = ResolvePaymentClassification(request);
        var description = BuildDescriptionWithTaxNote(request.Description, request.Category, request.TaxTreatmentReason);
        var refCode = NormalizeReference(request.ReferenceCode, "PC");
        var customEntryCode = NormalizeOptionalCode(request.EntryCode);
        var occurredAtUtc = NormalizeOccurredAtUtc(request.OccurredAtUtc);

        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var account = await _cashbookRepo.GetAccountWithLockAsync(request.AccountId, token)
                ?? throw new NotFoundException("Không tìm thấy tài khoản quỹ.");
            EnsureOwnerVoucherAccountAllowed(account);

            // Quy tắc chống âm két sắt khi chi tiền mặt (GBR-CSH-03)
            if (account.AccountType == FinanceAccountType.Safe && request.Amount > account.CurrentBalance)
                throw new BusinessException("INSUFFICIENT_FUNDS", $"Số tiền chi ({request.Amount:N0} đ) vượt quá số dư két sắt hiện có ({account.CurrentBalance:N0} đ).");

            var entry = await RecordCashMovementAsync(
                account, CashbookEntryType.Payment, request.Amount, "MANUAL", null,
                refCode, description, classification,
                operationId: null, shiftId: null,
                request.CounterpartyType, request.CounterpartyName,
                customEntryCode, occurredAtUtc, token);
            await _unitOfWork.SaveChangesAsync(token);
            var creatorName = await ResolveCreatorDisplayNameAsync(entry, token);
            return MapEntryResponse(entry, account, creatorName);
        }, ct);
    }

    /// <summary>
    /// Ghi nhận chứng từ Nộp thuế hộ kinh doanh vào Sổ quỹ từ Két sắt (Safe) hoặc Ngân hàng (Bank).
    /// </summary>
    public async Task<TaxPaymentResponse> RecordTaxPaymentAsync(RecordTaxPaymentRequest request, CancellationToken ct = default)
    {
        RequireOwner();
        if (_expenseVoucherRepo == null || _taxRepository == null)
            throw new InvalidOperationException("Dịch vụ nộp thuế chưa được cấu hình đầy đủ.");
        if (request.Amount <= 0m)
            throw new BusinessException("INVALID_AMOUNT", "Số tiền nộp thuế phải lớn hơn 0.");
        if (string.IsNullOrWhiteSpace(request.BeneficiaryName) || string.IsNullOrWhiteSpace(request.PaymentReference))
            throw new BusinessException("TAX_PAYMENT_EVIDENCE_REQUIRED", "Nộp thuế phải có đơn vị thụ hưởng và mã/chứng từ tham chiếu thanh toán.");

        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var account = await _cashbookRepo.GetAccountWithLockAsync(request.SourceAccountId, token)
                ?? throw new NotFoundException("Không tìm thấy tài khoản nguồn nộp thuế.");
            if (!string.Equals(account.TenantId, _tenantContext.CurrentTenantId, StringComparison.Ordinal) ||
                !account.IsActive || account.IsDeleted || account.AccountType is not (FinanceAccountType.Bank or FinanceAccountType.Safe))
            {
                throw new BusinessException("TAX_PAYMENT_ACCOUNT_DENIED", "Nộp thuế chỉ được thực hiện từ tài khoản ngân hàng hoặc két sắt đang hoạt động.");
            }
            if (account.CurrentBalance < request.Amount)
                throw new BusinessException("INSUFFICIENT_FUNDS", "Tài khoản nguồn không đủ số dư để nộp thuế.");

            HouseholdTaxSnapshot? snapshot = null;
            if (request.HouseholdTaxSnapshotId.HasValue)
            {
                snapshot = await _taxRepository.GetSnapshotForUpdateAsync(request.HouseholdTaxSnapshotId.Value, token)
                    ?? throw new BusinessException("TAX_SNAPSHOT_NOT_FOUND", "Không tìm thấy snapshot thuế đã chốt để liên kết chứng từ nộp thuế.");
                if (snapshot.Status != TaxSnapshotStatus.Finalized)
                    throw new BusinessException("TAX_SNAPSHOT_NOT_FINALIZED", "Hãy chọn bản chốt thuế đang có hiệu lực để liên kết chứng từ nộp thuế.");
                if (snapshot.BranchId.HasValue && snapshot.BranchId != account.BranchId)
                    throw new BusinessException("TAX_PAYMENT_ACCOUNT_DENIED", "Tài khoản nguồn không cùng phạm vi chi nhánh với snapshot thuế được chọn.");
            }

            var paidAtUtc = DateTime.UtcNow;
            var voucher = new ExpenseVoucher
            {
                TenantId = _tenantContext.CurrentTenantId,
                VoucherCode = "TAX-" + paidAtUtc.ToString("yyyyMMddHHmmssfff"),
                BranchId = account.BranchId,
                BeneficiaryName = request.BeneficiaryName.Trim(),
                Category = "Nộp thuế",
                Amount = request.Amount,
                Status = ExpenseVoucherStatus.Paid,
                Nature = FinancialNature.TaxPayment,
                ReferenceCode = request.PaymentReference.Trim(),
                EvidenceAttachmentUrl = string.IsNullOrWhiteSpace(request.EvidenceAttachmentUrl) ? null : request.EvidenceAttachmentUrl.Trim(),
                PaymentSourceType = account.AccountType,
                PaymentSourceAccountId = account.Id,
                HouseholdTaxSnapshotId = snapshot?.Id,
                PaidAtUtc = paidAtUtc,
                ExpenseDate = paidAtUtc,
                Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
                IsTaxDeductible = false
            };
            await _expenseVoucherRepo.AddAsync(voucher, token);

            var entry = await RecordCashMovementAsync(
                account, CashbookEntryType.Payment, request.Amount,
                "TAX_PAYMENT", voucher.Id, voucher.ReferenceCode!,
                $"Nộp thuế: {voucher.BeneficiaryName}",
                new EntryClassification("TAX_PAYMENT", "Nộp thuế nhà nước", CashbookTaxTreatment.TaxPayment),
                operationId: null, shiftId: null,
                "TAX_AUTHORITY", voucher.BeneficiaryName,
                customEntryCode: null, occurredAtUtc: paidAtUtc, token);

            await QueueEntryNotificationAsync(entry, BusinessNotificationTypes.TaxPaymentRecorded, "Đã ghi nhận tiền nộp thuế", token);
            await _unitOfWork.SaveChangesAsync(token);

            var creatorName = await ResolveCreatorDisplayNameAsync(entry, token);
            return new TaxPaymentResponse(voucher.Id, voucher.HouseholdTaxSnapshotId, MapEntryResponse(entry, account, creatorName));
        }, ct);
    }

    /// <summary>
    /// Hủy (gạch bỏ) một phiếu thủ công bằng cách sinh bút toán đảo ngược COMPENSATING trỏ ReversedEntryId về phiếu gốc.
    /// Chặn tuyệt đối gạch bỏ các phiếu sinh tự động từ POS, Chi phí hay Lương.
    /// </summary>
    public async Task<CashbookEntryResponse> VoidTransactionAsync(Guid entryId, VoidEntryRequest request, CancellationToken ct = default)
    {
        RequireOwner();
        if (string.IsNullOrWhiteSpace(request.Reason))
            throw new BusinessException("REASON_REQUIRED", "Lý do gạch bỏ bút toán là bắt buộc.");

        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var origEntry = await _cashbookRepo.GetByIdAsync(entryId, token)
                ?? throw new NotFoundException($"Không tìm thấy bút toán sổ cái với Id: {entryId}");

            if (origEntry.SourceType is "COMPENSATING" or "REVERSAL" or "EXPENSE_REVERSAL")
                throw new BusinessException("CANNOT_VOID_REVERSAL", "Không thể gạch bỏ bút toán bù trừ/đảo ngược.");

            if (!string.IsNullOrWhiteSpace(origEntry.SourceType) &&
                !string.Equals(origEntry.SourceType, "MANUAL", StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessException(
                    "CANNOT_VOID_SYSTEM_ENTRY",
                    $"Không thể gạch bỏ trực tiếp bút toán hệ thống ({origEntry.SourceType}) tại Sổ quỹ để tránh lệch công nợ/kho/lương/chi phí. Vui lòng xử lý từ phân hệ gốc.");
            }

            var lockedAccount = await _cashbookRepo.GetAccountWithLockAsync(origEntry.AccountId, token)
                ?? throw new NotFoundException($"Không tìm thấy tài khoản quỹ với Id: {origEntry.AccountId}");

            var existingReversal = await _cashbookRepo.FindAsync(
                e => (e.SourceType == "COMPENSATING" || e.SourceType == "REVERSAL" || e.SourceType == "EXPENSE_REVERSAL") &&
                     (e.SourceId == entryId || e.ReversedEntryId == entryId),
                token);
            if (existingReversal.Count > 0)
                throw new BusinessException("ALREADY_VOIDED", "Bút toán này đã được gạch bỏ trước đó.");

            var reverseType = origEntry.EntryType == CashbookEntryType.Receipt
                ? CashbookEntryType.Payment
                : CashbookEntryType.Receipt;

            if (reverseType == CashbookEntryType.Payment && lockedAccount.CurrentBalance < origEntry.Amount)
                throw new BusinessException("INSUFFICIENT_BALANCE", $"Số dư tài khoản quỹ không đủ để gạch bỏ phiếu thu này (Hiện có: {lockedAccount.CurrentBalance:N0}đ).");

            var compDescription = $"[BÚT TOÁN GẠCH BỎ] Lý do: {request.Reason.Trim()}. Bù trừ cho phiếu gốc {origEntry.EntryCode}";
            var compRefCode = $"GB-{DateTime.UtcNow:yyyyMMdd}-{Random.Shared.Next(100, 999)}";
            var classification = new EntryClassification(
                origEntry.CategoryCode,
                origEntry.CategoryName ?? origEntry.CategoryCode,
                origEntry.TaxTreatment);

            var compEntry = await RecordCashMovementAsync(
                lockedAccount, reverseType, origEntry.Amount, "COMPENSATING", origEntry.Id,
                compRefCode, compDescription, classification,
                operationId: null, shiftId: origEntry.ShiftId,
                origEntry.CounterpartyType, origEntry.CounterpartyName,
                customEntryCode: null, occurredAtUtc: null, token);

            await _unitOfWork.SaveChangesAsync(token);
            var creatorName = await ResolveCreatorDisplayNameAsync(compEntry, token);
            return MapEntryResponse(compEntry, lockedAccount, creatorName);
        }, ct);
    }

    // =========================================================================
    // HÀM KIỂM TRA & PHÂN LOẠI NỘI BỘ CHO PHIẾU THU / PHIẾU CHI
    // =========================================================================

    private static void EnsureOwnerVoucherAccountAllowed(FinanceAccount account)
    {
        // Rule chốt 2 két: Till chỉ nhận thu/chi từ ca nhân viên; Chủ lập phiếu phải dùng Safe hoặc Bank
        if (account.AccountType == FinanceAccountType.Till)
        {
            throw new BusinessException(
                "TILL_MANUAL_VOUCHER_DENIED",
                "Két quầy (Till) chỉ dùng cho bán hàng và chi trong ca nhân viên. Chủ cửa hàng vui lòng chọn Két sắt chi nhánh (Safe) hoặc Tài khoản ngân hàng.");
        }
    }

    private static EntryClassification ResolveReceiptClassification(CreateReceiptRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.CategoryCode))
            throw new BusinessException("CATEGORY_REQUIRED", "Phiếu thu bắt buộc có mã danh mục nghiệp vụ.");

        var code = request.CategoryCode.Trim().ToUpperInvariant();
        var label = string.IsNullOrWhiteSpace(request.Category) ? code : request.Category.Trim();
        if (code.StartsWith("CUSTOM_", StringComparison.Ordinal))
        {
            var customTreatment = request.TaxTreatment is CashbookTaxTreatment.TaxableRevenue or CashbookTaxTreatment.NonTaxableReceipt
                ? request.TaxTreatment.Value
                : throw new BusinessException("TAX_TREATMENT_REQUIRED", "Loại thu tùy chỉnh bắt buộc xác định có tính thuế hay không.");
            return new EntryClassification(code, label, customTreatment);
        }

        return code switch
        {
            "OWNER_DEPOSIT" => RequireTreatment(code, label, CashbookTaxTreatment.NonTaxableReceipt, request.TaxTreatment),
            "OFF_POS_SALE" => RequireTreatment(code, label, CashbookTaxTreatment.TaxableRevenue, request.TaxTreatment),
            "INTERNAL_REIMBURSEMENT" => RequireTreatment(code, label, CashbookTaxTreatment.NonTaxableReceipt, request.TaxTreatment),
            "BANK_INTEREST" => RequireTreatment(code, label, CashbookTaxTreatment.TaxableRevenue, request.TaxTreatment),
            "OTHER_INCOME" => ResolveOtherIncome(request, label),
            _ => throw new BusinessException("INVALID_CATEGORY", $"Danh mục thu '{request.CategoryCode}' không hợp lệ.")
        };
    }

    private static EntryClassification ResolveOtherIncome(CreateReceiptRequest request, string label)
    {
        if (request.TaxTreatment is not (CashbookTaxTreatment.TaxableRevenue or CashbookTaxTreatment.NonTaxableReceipt))
            throw new BusinessException("TAX_TREATMENT_REQUIRED", "Thu nhập khác bắt buộc chọn tính vào doanh thu chịu thuế hoặc không tính thuế.");
        if (request.TaxTreatment == CashbookTaxTreatment.NonTaxableReceipt && string.IsNullOrWhiteSpace(request.TaxTreatmentReason))
            throw new BusinessException("TAX_REASON_REQUIRED", "Khoản thu không tính thuế bắt buộc có lý do.");

        return new EntryClassification("OTHER_INCOME", label, request.TaxTreatment.Value);
    }

    private static EntryClassification ResolvePaymentClassification(CreatePaymentRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.CategoryCode))
            throw new BusinessException("CATEGORY_REQUIRED", "Phiếu chi bắt buộc có mã danh mục nghiệp vụ.");

        var code = request.CategoryCode.Trim().ToUpperInvariant();
        var label = string.IsNullOrWhiteSpace(request.Category) ? code : request.Category.Trim();
        if (code.StartsWith("CUSTOM_", StringComparison.Ordinal) ||
            code is "UTILITY_ELECTRIC" or "UTILITY_WATER" or "RENT_EXPENSE" or "TELECOM_INTERNET" or "OUTSOURCED_SERVICE")
        {
            return ResolveServiceExpensePayment(request, code, label);
        }

        return code switch
        {
            "OWNER_DRAW" => RequireTreatment(code, label, CashbookTaxTreatment.NonDeductibleExpense, request.TaxTreatment),
            "ASSET_PURCHASE" => RequireTreatment(code, label, CashbookTaxTreatment.NonDeductibleExpense, request.TaxTreatment),
            "OTHER_PAYMENT" => ResolveOtherPayment(request, label),
            "TAX_PAYMENT" => throw new BusinessException("USE_TAX_PAYMENT_ENDPOINT", "Nộp thuế phải được ghi nhận qua nghiệp vụ nộp thuế chuyên dụng và có chứng từ tham chiếu."),
            _ => throw new BusinessException("INVALID_CATEGORY", $"Danh mục chi '{request.CategoryCode}' không hợp lệ.")
        };
    }

    private static EntryClassification ResolveServiceExpensePayment(CreatePaymentRequest request, string code, string label)
    {
        if (request.TaxTreatment is not (CashbookTaxTreatment.DeductibleExpense or CashbookTaxTreatment.NonDeductibleExpense))
            throw new BusinessException("TAX_TREATMENT_REQUIRED", "Phiếu chi dịch vụ bắt buộc xác định có tính vào chi phí được trừ khi tính thuế hay không.");
        if (request.ReferenceCode?.Trim().Length > 100)
            throw new BusinessException("REFERENCE_TOO_LONG", "Mã chứng từ không được vượt quá 100 ký tự.");

        return new EntryClassification(code, label, request.TaxTreatment.Value);
    }

    private static EntryClassification ResolveOtherPayment(CreatePaymentRequest request, string label)
    {
        if (request.TaxTreatment is not (CashbookTaxTreatment.DeductibleExpense or CashbookTaxTreatment.NonDeductibleExpense))
            throw new BusinessException("TAX_TREATMENT_REQUIRED", "Chi khác bắt buộc chọn chi phí được trừ hoặc không được trừ.");
        if (request.TaxTreatment == CashbookTaxTreatment.DeductibleExpense && string.IsNullOrWhiteSpace(request.ReferenceCode))
            throw new BusinessException("EVIDENCE_REQUIRED", "Chi phí được trừ bắt buộc có số hoặc mã chứng từ.");
        if (request.ReferenceCode?.Trim().Length > 100)
            throw new BusinessException("REFERENCE_TOO_LONG", "Mã chứng từ không được vượt quá 100 ký tự.");

        return new EntryClassification("OTHER_PAYMENT", label, request.TaxTreatment.Value);
    }

    private static EntryClassification RequireTreatment(
        string categoryCode,
        string categoryName,
        CashbookTaxTreatment expected,
        CashbookTaxTreatment? requested)
    {
        if (requested.HasValue && requested.Value != expected)
            throw new BusinessException("INVALID_TAX_TREATMENT", $"Cách xử lý thuế không phù hợp với danh mục {categoryCode}.");
        return new EntryClassification(categoryCode, categoryName, expected);
    }

    private static string BuildDescriptionWithTaxNote(string? rawDescription, string fallbackCategory, string? taxReason)
    {
        if (rawDescription?.Trim().Length > 400)
            throw new BusinessException("DESCRIPTION_TOO_LONG", "Diễn giải không được vượt quá 400 ký tự.");
        if (taxReason?.Trim().Length > 255)
            throw new BusinessException("TAX_REASON_TOO_LONG", "Lý do xử lý thuế không được vượt quá 255 ký tự.");

        var baseText = string.IsNullOrWhiteSpace(rawDescription) ? fallbackCategory.Trim() : rawDescription.Trim();
        if (string.IsNullOrWhiteSpace(taxReason)) return baseText;

        var combined = $"{baseText} (Lý do thuế: {taxReason.Trim()})";
        return combined.Length > 500 ? combined[..500] : combined;
    }

    private static string NormalizeReference(string? referenceCode, string prefix) =>
        string.IsNullOrWhiteSpace(referenceCode)
            ? $"{prefix}-{DateTime.UtcNow:yyyyMMdd}-{Random.Shared.Next(100, 999)}"
            : referenceCode.Trim();

    private static string? NormalizeOptionalCode(string? entryCode) =>
        string.IsNullOrWhiteSpace(entryCode) ? null : entryCode.Trim();

    private static DateTime? NormalizeOccurredAtUtc(DateTime? input) =>
        input.HasValue
            ? (input.Value.Kind == DateTimeKind.Utc ? input.Value : DateTime.SpecifyKind(input.Value, DateTimeKind.Utc))
            : null;

    private Task QueueEntryNotificationAsync(CashbookEntry entry, string type, string title, CancellationToken ct) =>
        _notificationOutbox?.EnqueueAsync(_tenantContext.CurrentTenantId, entry.Id, new BusinessNotification(
            type, title, $"Bút toán {entry.EntryCode}.",
            $"/store-owner/cashbook?accountId={entry.AccountId}&branchId={entry.BranchId?.ToString() ?? "ALL"}&search={Uri.EscapeDataString(entry.EntryCode)}"), ct) ?? Task.CompletedTask;
}
