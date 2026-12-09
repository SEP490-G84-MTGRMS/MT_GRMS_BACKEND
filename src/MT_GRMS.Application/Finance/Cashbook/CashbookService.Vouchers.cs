using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Cashbook;

/// <summary>
/// Phần 2 của CashbookService: Lập Phiếu thu, Phiếu chi thủ công (chi dịch vụ cố định, nộp thuế, chi khác) và Hủy phiếu bằng bút toán đảo.
/// </summary>
public partial class CashbookService
{
    /// <summary>Lập Phiếu thu thủ công vào Két sắt (Safe) hoặc Ngân hàng (Bank).</summary>
    public Task<CashbookEntryResponse> CreateReceiptAsync(CreateReceiptRequest request, CancellationToken ct = default) =>
        CreateManualVoucherAsync(CashbookEntryType.Receipt, request, ct);

    /// <summary>Lập Phiếu chi thủ công (chi phí dịch vụ, nộp thuế, rút vốn, chi khác) từ Két sắt (Safe) hoặc Ngân hàng (Bank).</summary>
    public Task<CashbookEntryResponse> CreatePaymentAsync(CreatePaymentRequest request, CancellationToken ct = default) =>
        CreateManualVoucherAsync(CashbookEntryType.Payment, request, ct);

    /// <summary>
    /// Luồng tuyến tính duy nhất cho cả Phiếu thu và Phiếu chi thủ công:
    /// (1) Kiểm tra quyền Chủ + hợp lệ đầu vào, (2) Khóa tài khoản trong transaction + chặn Két quầy Till,
    /// (3) Ghi sổ cái và kiểm tra số dư 1 lần duy nhất trong RecordCashMovementAsync, (4) Lưu DB và trả DTO.
    /// </summary>
    private async Task<CashbookEntryResponse> CreateManualVoucherAsync(
        CashbookEntryType entryType,
        CreateManualVoucherRequest request,
        CancellationToken ct)
    {
        RequireOwner();
        var isPayment = entryType == CashbookEntryType.Payment;

        if (request.Amount <= 0m)
            throw new BusinessException("INVALID_AMOUNT", isPayment ? "Số tiền chi phải lớn hơn 0." : "Số tiền thu phải lớn hơn 0.");
        if (string.IsNullOrWhiteSpace(request.CategoryCode))
            throw new BusinessException("CATEGORY_REQUIRED", "Phiếu thu/chi bắt buộc có mã danh mục nghiệp vụ.");
        if (request.CategoryCode.Trim().Length > 50)
            throw new BusinessException("CATEGORY_TOO_LONG", "Mã danh mục nghiệp vụ không được vượt quá 50 ký tự.");
        if (request.Category?.Trim().Length > 120)
            throw new BusinessException("CATEGORY_TOO_LONG", "Tên loại thu/chi không được vượt quá 120 ký tự.");
        if (request.CounterpartyName?.Trim().Length > 200)
            throw new BusinessException("COUNTERPARTY_TOO_LONG", "Tên đối tượng nộp/nhận không được vượt quá 200 ký tự.");
        if (request.EntryCode?.Trim().Length > 50)
            throw new BusinessException("ENTRY_CODE_TOO_LONG", "Mã phiếu không được vượt quá 50 ký tự.");
        if (request.ReferenceCode?.Trim().Length > 100)
            throw new BusinessException("REFERENCE_TOO_LONG", "Mã chứng từ không được vượt quá 100 ký tự.");

        var code = request.CategoryCode.Trim().ToUpperInvariant();
        var label = string.IsNullOrWhiteSpace(request.Category) ? code : request.Category.Trim();

        // Chặn gọi API bypass hướng Thu/Chi cho các danh mục đặc thù
        if (!isPayment && code == CashbookSourceTypes.TaxPayment)
            throw new BusinessException("INVALID_VOUCHER_DIRECTION", "Danh mục nộp thuế nhà nước chỉ được phép lập ở phiếu chi.");
        if (isPayment && code == "OFF_POS_SALE")
            throw new BusinessException("INVALID_VOUCHER_DIRECTION", "Danh mục thu bán hàng ngoài POS chỉ được phép lập ở phiếu thu.");

        // T3: Đồng bộ cứng quy tắc IsTaxApplicable giữa Backend và UI CashVoucherDialog (chống gọi API bypass)
        var effectiveTaxApplicable = request.IsTaxApplicable;
        if (isPayment && code == CashbookSourceTypes.TaxPayment && request.IsTaxApplicable)
            throw new BusinessException("INVALID_TAX_FLAG", "Khoản nộp thuế nhà nước không được đánh dấu là chi phí tính thuế.");
        if (code is "OWNER_DRAW" or "OWNER_DEPOSIT" or "INTERNAL_REIMBURSEMENT" or "BANK_INTEREST")
        {
            if (request.IsTaxApplicable)
                throw new BusinessException("INVALID_TAX_FLAG", "Khoản thu chi vốn, lãi ngân hàng hoặc thanh toán nội bộ không được đánh dấu tính thuế.");
            effectiveTaxApplicable = false;
        }
        if (!isPayment && code == "OFF_POS_SALE")
        {
            effectiveTaxApplicable = true;
        }

        // Chi nộp thuế hoặc Chi khác có tính thuế bắt buộc đính kèm mã/số chứng từ
        if (isPayment &&
            (code == CashbookSourceTypes.TaxPayment || (code == "OTHER_PAYMENT" && effectiveTaxApplicable)) &&
            string.IsNullOrWhiteSpace(request.ReferenceCode))
        {
            throw new BusinessException("EVIDENCE_REQUIRED", "Khoản chi này bắt buộc có số hoặc mã chứng từ tham chiếu.");
        }

        var counterpartyType = ParseCounterpartyType(request.CounterpartyType);
        var description = string.IsNullOrWhiteSpace(request.Description) ? label : request.Description.Trim();
        if (description.Length > 500)
            throw new BusinessException("DESCRIPTION_TOO_LONG", "Diễn giải không được vượt quá 500 ký tự.");

        var refPrefix = isPayment ? "PC" : "PT";
        var refCode = string.IsNullOrWhiteSpace(request.ReferenceCode)
            ? $"{refPrefix}-{DateTime.UtcNow:yyyyMMdd}-{Random.Shared.Next(100, 999)}"
            : request.ReferenceCode.Trim();
        // Driver PostgreSQL (Npgsql) bắt buộc cột timestamp with time zone phải nhận DateTime có Kind == DateTimeKind.Utc.
        // Với DateTimeKind.Unspecified, hiểu là giờ Việt Nam (+07:00) thay vì UTC hoặc local server TZ.
        var occurredAtUtc = request.OccurredAtUtc.HasValue
            ? NormalizeOccurredAtUtc(request.OccurredAtUtc.Value)
            : (DateTime?)null;

        // Chặn lập phiếu với thời gian tương lai (cho dung sai 5 phút lệch đồng hồ máy khách)
        if (occurredAtUtc.HasValue && occurredAtUtc.Value > DateTime.UtcNow.AddMinutes(5))
            throw new BusinessException("FUTURE_DATE_NOT_ALLOWED", "Thời gian giao dịch không được ở tương lai.");

        // T1: Khóa lập phiếu thủ công có tính thuế lùi ngày về kỳ đã đánh dấu Đã nộp (TaxPeriodFilings)
        if (effectiveTaxApplicable && _taxPeriodLockGuard != null)
        {
            await _taxPeriodLockGuard.ValidateTaxPeriodUnlockedAsync(
                occurredAtUtc ?? DateTime.UtcNow,
                isPayment ? "lập phiếu chi có tính thuế" : "lập phiếu thu có tính thuế",
                ct);
        }

        var movement = new CashMovementInput(
            EntryType: entryType,
            Amount: request.Amount,
            SourceType: CashbookSourceTypes.Manual,
            ReferenceCode: refCode,
            Description: description,
            Classification: new EntryClassification(code, label, effectiveTaxApplicable),
            CounterpartyType: counterpartyType,
            CounterpartyName: request.CounterpartyName,
            CustomEntryCode: string.IsNullOrWhiteSpace(request.EntryCode) ? null : request.EntryCode.Trim(),
            OccurredAtUtc: occurredAtUtc,
            InsufficientFundsErrorCode: isPayment ? "INSUFFICIENT_FUNDS" : null);

        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            // Khóa bi quan dòng tài khoản (FOR UPDATE) chống ghi đè số dư đồng thời
            var account = await _cashbookRepo.GetAccountWithLockAsync(request.AccountId, token)
                ?? throw new NotFoundException("Không tìm thấy tài khoản quỹ.");

            // Luật 2 két: Till chỉ dùng cho ca nhân viên, Chủ lập phiếu phải dùng Safe hoặc Bank
            if (account.AccountType == FinanceAccountType.Till)
            {
                throw new BusinessException(
                    "TILL_MANUAL_VOUCHER_DENIED",
                    "Két quầy chỉ dùng cho bán hàng và chi trong ca nhân viên. Vui lòng chọn Két sắt chi nhánh hoặc Tài khoản ngân hàng.");
            }

            if (!string.IsNullOrWhiteSpace(movement.CustomEntryCode))
            {
                var duplicateCode = movement.CustomEntryCode;
                var existingCode = await _cashbookRepo.FindAsync(e => e.EntryCode == duplicateCode, token);
                if (existingCode.Count > 0)
                {
                    throw new BusinessException(
                        "DUPLICATE_ENTRY_CODE",
                        "Mã phiếu này đã tồn tại trong sổ quỹ. Vui lòng nhập mã khác hoặc để trống để hệ thống tự sinh.");
                }
            }

            // Kiểm tra số dư (GBR-CSH-03) + cộng/trừ CurrentBalance + thêm dòng CashbookEntry thực hiện trọn gói tại đây
            var entry = await RecordCashMovementAsync(account, movement, token);
            await _unitOfWork.SaveChangesAsync(token);

            var creatorName = await ResolveCreatorDisplayNameAsync(entry, token);
            return CashbookMapper.ToEntryResponse(entry, account, creatorName);
        }, ct);
    }

    /// <summary>
    /// Hủy (gạch bỏ) phiếu thủ công theo nguyên tắc kế toán bất biến (append-only):
    /// không sửa/xóa dòng cũ mà ghi thêm bút toán bù trừ COMPENSATING ngược chiều trỏ ReversedEntryId về phiếu gốc.
    /// </summary>
    public async Task<CashbookEntryResponse> VoidTransactionAsync(Guid entryId, VoidEntryRequest request, CancellationToken ct = default)
    {
        RequireOwner();
        if (string.IsNullOrWhiteSpace(request.Reason))
            throw new BusinessException("REASON_REQUIRED", "Vui lòng nhập lý do đảo bút toán.");

        var trimmedReason = request.Reason.Trim();
        if (trimmedReason.Length > 500)
            throw new BusinessException("DESCRIPTION_TOO_LONG", "Lý do đảo bút toán không được vượt quá 500 ký tự.");

        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var origEntry = await _cashbookRepo.GetByIdAsync(entryId, token)
                ?? throw new NotFoundException("Không tìm thấy phiếu thu/chi này trong sổ quỹ.");

            if (CashbookSourceTypes.IsReversal(origEntry.SourceType))
                throw new BusinessException("CANNOT_VOID_REVERSAL", "Không thể đảo lại một bút toán đảo.");

            // Chặn gạch bỏ trực tiếp phiếu tự động từ POS/Chi phí/Lương để tránh lệch công nợ và kho
            if (!string.IsNullOrWhiteSpace(origEntry.SourceType) &&
                !string.Equals(origEntry.SourceType, CashbookSourceTypes.Manual, StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessException(
                    "CANNOT_VOID_SYSTEM_ENTRY",
                    "Không thể đảo trực tiếp bút toán phát sinh tự động tại Sổ quỹ để tránh lệch công nợ, kho, lương hoặc chi phí. Vui lòng xử lý tại chức năng phát sinh gốc.");
            }

            var lockedAccount = await _cashbookRepo.GetAccountWithLockAsync(origEntry.AccountId, token)
                ?? throw new NotFoundException("Không tìm thấy tài khoản quỹ của phiếu này.");

            // Q6-C & T1: Chỉ kiểm tra khóa kỳ thuế với phiếu có IsTaxApplicable == true (cả ngày gốc lẫn ngày đảo)
            if (origEntry.IsTaxApplicable && _taxPeriodLockGuard != null)
            {
                await _taxPeriodLockGuard.ValidateTaxPeriodUnlockedAsync(
                    origEntry.OccurredAtUtc,
                    "đảo bút toán sổ quỹ",
                    token);
                await _taxPeriodLockGuard.ValidateTaxPeriodUnlockedAsync(
                    DateTime.UtcNow,
                    "đảo bút toán sổ quỹ",
                    token);
            }

            // Chống gạch bỏ 2 lần trên cùng 1 phiếu gốc
            var existingReversal = await _cashbookRepo.FindAsync(
                e => (e.SourceType == CashbookSourceTypes.Compensating || e.SourceType == CashbookSourceTypes.Reversal || e.SourceType == CashbookSourceTypes.ExpenseReversal) &&
                     (e.SourceId == entryId || e.ReversedEntryId == entryId),
                token);
            if (existingReversal.Count > 0)
                throw new BusinessException("ALREADY_VOIDED", "Phiếu này đã được đảo sổ trước đó.");

            var reverseType = origEntry.EntryType == CashbookEntryType.Receipt
                ? CashbookEntryType.Payment
                : CashbookEntryType.Receipt;

            var voidDescription = $"[BÚT TOÁN GẠCH BỎ] Lý do: {trimmedReason}. Bù trừ cho phiếu gốc {origEntry.EntryCode}";
            if (voidDescription.Length > 500)
                throw new BusinessException("DESCRIPTION_TOO_LONG", "Diễn giải bút toán gạch bỏ không được vượt quá 500 ký tự. Vui lòng rút ngắn lý do.");

            // Kiểm tra số dư (nếu đảo phiếu Thu thành Chi) và ghi bút toán đảo ngay trong RecordCashMovementAsync (kế thừa BranchId gốc)
            var compEntry = await RecordCashMovementAsync(lockedAccount, new CashMovementInput(
                EntryType: reverseType,
                Amount: origEntry.Amount,
                SourceType: CashbookSourceTypes.Compensating,
                ReferenceCode: $"GB-{DateTime.UtcNow:yyyyMMdd}-{Random.Shared.Next(100, 999)}",
                Description: voidDescription,
                SourceId: origEntry.Id,
                BranchId: origEntry.BranchId,
                Classification: new EntryClassification(origEntry.CategoryCode, origEntry.CategoryName ?? origEntry.CategoryCode, origEntry.IsTaxApplicable),
                ShiftId: origEntry.ShiftId,
                CounterpartyType: origEntry.CounterpartyType,
                CounterpartyName: origEntry.CounterpartyName,
                InsufficientFundsErrorCode: "INSUFFICIENT_BALANCE"), token);

            await _unitOfWork.SaveChangesAsync(token);
            var creatorName = await ResolveCreatorDisplayNameAsync(compEntry, token);
            return CashbookMapper.ToEntryResponse(compEntry, lockedAccount, creatorName);
        }, ct);
    }

    private static DateTime NormalizeOccurredAtUtc(DateTime raw) => raw.Kind switch
    {
        DateTimeKind.Utc => raw,
        DateTimeKind.Local => raw.ToUniversalTime(),
        _ => new DateTimeOffset(raw, TimeSpan.FromHours(7)).UtcDateTime
    };
}
