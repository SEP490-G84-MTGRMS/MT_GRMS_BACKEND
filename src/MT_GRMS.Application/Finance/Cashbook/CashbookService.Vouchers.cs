using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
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
    private Task<CashbookEntryResponse> CreateManualVoucherAsync(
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
        if (request.ReferenceCode?.Trim().Length > 100)
            throw new BusinessException("REFERENCE_TOO_LONG", "Mã chứng từ không được vượt quá 100 ký tự.");

        var code = request.CategoryCode.Trim().ToUpperInvariant();
        var label = string.IsNullOrWhiteSpace(request.Category) ? code : request.Category.Trim();

        // Nộp thuế HKD vào NSNN không phải chi phí được trừ khi tính thuế
        if (isPayment && code == CashbookSourceTypes.TaxPayment && request.IsTaxApplicable)
            throw new BusinessException("INVALID_TAX_FLAG", "Khoản nộp thuế nhà nước không được đánh dấu là chi phí tính thuế.");

        // Chi nộp thuế hoặc Chi khác có tính thuế bắt buộc đính kèm mã/số chứng từ
        if (isPayment &&
            (code == CashbookSourceTypes.TaxPayment || (code == "OTHER_PAYMENT" && request.IsTaxApplicable)) &&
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
        // Driver PostgreSQL (Npgsql) bắt buộc cột timestamp with time zone phải nhận DateTime có Kind == DateTimeKind.Utc
        var occurredAtUtc = request.OccurredAtUtc.HasValue
            ? (request.OccurredAtUtc.Value.Kind == DateTimeKind.Utc
                ? request.OccurredAtUtc.Value
                : request.OccurredAtUtc.Value.Kind == DateTimeKind.Local
                    ? request.OccurredAtUtc.Value.ToUniversalTime()
                    : DateTime.SpecifyKind(request.OccurredAtUtc.Value, DateTimeKind.Utc))
            : (DateTime?)null;

        var movement = new CashMovementInput(
            EntryType: entryType,
            Amount: request.Amount,
            SourceType: CashbookSourceTypes.Manual,
            ReferenceCode: refCode,
            Description: description,
            Classification: new EntryClassification(code, label, request.IsTaxApplicable),
            CounterpartyType: counterpartyType,
            CounterpartyName: request.CounterpartyName,
            CustomEntryCode: string.IsNullOrWhiteSpace(request.EntryCode) ? null : request.EntryCode.Trim(),
            OccurredAtUtc: occurredAtUtc,
            InsufficientFundsErrorCode: isPayment ? "INSUFFICIENT_FUNDS" : null);

        return _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            // Khóa bi quan dòng tài khoản (FOR UPDATE) chống ghi đè số dư đồng thời
            var account = await _cashbookRepo.GetAccountWithLockAsync(request.AccountId, token)
                ?? throw new NotFoundException("Không tìm thấy tài khoản quỹ.");

            // Luật 2 két: Till chỉ dùng cho ca nhân viên, Chủ lập phiếu phải dùng Safe hoặc Bank
            if (account.AccountType == FinanceAccountType.Till)
            {
                throw new BusinessException(
                    "TILL_MANUAL_VOUCHER_DENIED",
                    "Két quầy (Till) chỉ dùng cho bán hàng và chi trong ca nhân viên. Chủ cửa hàng vui lòng chọn Két sắt chi nhánh (Safe) hoặc Tài khoản ngân hàng.");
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
            throw new BusinessException("REASON_REQUIRED", "Lý do gạch bỏ bút toán là bắt buộc.");

        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var origEntry = await _cashbookRepo.GetByIdAsync(entryId, token)
                ?? throw new NotFoundException($"Không tìm thấy bút toán sổ cái với Id: {entryId}");

            if (CashbookSourceTypes.IsReversal(origEntry.SourceType))
                throw new BusinessException("CANNOT_VOID_REVERSAL", "Không thể gạch bỏ bút toán bù trừ/đảo ngược.");

            // Chặn gạch bỏ trực tiếp phiếu tự động từ POS/Chi phí/Lương để tránh lệch công nợ và kho
            if (!string.IsNullOrWhiteSpace(origEntry.SourceType) &&
                !string.Equals(origEntry.SourceType, CashbookSourceTypes.Manual, StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessException(
                    "CANNOT_VOID_SYSTEM_ENTRY",
                    $"Không thể gạch bỏ trực tiếp bút toán hệ thống ({origEntry.SourceType}) tại Sổ quỹ để tránh lệch công nợ/kho/lương/chi phí. Vui lòng xử lý từ phân hệ gốc.");
            }

            var lockedAccount = await _cashbookRepo.GetAccountWithLockAsync(origEntry.AccountId, token)
                ?? throw new NotFoundException($"Không tìm thấy tài khoản quỹ với Id: {origEntry.AccountId}");

            // Chống gạch bỏ 2 lần trên cùng 1 phiếu gốc
            var existingReversal = await _cashbookRepo.FindAsync(
                e => (e.SourceType == CashbookSourceTypes.Compensating || e.SourceType == CashbookSourceTypes.Reversal || e.SourceType == CashbookSourceTypes.ExpenseReversal) &&
                     (e.SourceId == entryId || e.ReversedEntryId == entryId),
                token);
            if (existingReversal.Count > 0)
                throw new BusinessException("ALREADY_VOIDED", "Bút toán này đã được gạch bỏ trước đó.");

            var reverseType = origEntry.EntryType == CashbookEntryType.Receipt
                ? CashbookEntryType.Payment
                : CashbookEntryType.Receipt;

            // Kiểm tra số dư (nếu đảo phiếu Thu thành Chi) và ghi bút toán đảo ngay trong RecordCashMovementAsync
            var compEntry = await RecordCashMovementAsync(lockedAccount, new CashMovementInput(
                EntryType: reverseType,
                Amount: origEntry.Amount,
                SourceType: CashbookSourceTypes.Compensating,
                ReferenceCode: $"GB-{DateTime.UtcNow:yyyyMMdd}-{Random.Shared.Next(100, 999)}",
                Description: $"[BÚT TOÁN GẠCH BỎ] Lý do: {request.Reason.Trim()}. Bù trừ cho phiếu gốc {origEntry.EntryCode}",
                SourceId: origEntry.Id,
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
}
