using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.Cashbook;

/// <summary>
/// Hợp đồng dịch vụ Sổ quỹ hai két (TILL / SAFE) và Ngân hàng (BANK).
/// </summary>
public interface ICashbookService
{
    Task<ShiftResponse> OpenShiftAsync(OpenShiftRequest request, CancellationToken ct = default);
    Task<ShiftResponse> CloseShiftZReportAsync(CloseShiftRequest request, CancellationToken ct = default);
    Task<bool> ProcessCashDropAsync(CashDropRequest request, CancellationToken ct = default);

    /// <summary>Ghi một khoản chi tự động từ phân hệ gốc (POS, Chi phí, Lương, Chốt ca...).</summary>
    Task<CashbookEntryResponse> DisburseCashAsync(Guid accountId, FinanceAccountType accountType, decimal amount, string sourceType, Guid? sourceId, string referenceCode, string description, CancellationToken ct = default);

    /// <summary>Ghi một khoản thu tự động từ phân hệ gốc (POS, Thu nợ, Bàn giao ca...).</summary>
    Task<CashbookEntryResponse> ReceiveCashAsync(Guid accountId, FinanceAccountType accountType, decimal amount, string sourceType, Guid? sourceId, string referenceCode, string description, CancellationToken ct = default);

    Task<List<CashbookEntryResponse>> GetEntriesAsync(Guid? accountId, Guid? branchId, DateTime? fromDate, DateTime? toDate, int page = 1, int pageSize = 50, CashbookEntryType? entryType = null, string? sourceType = null, string? keyword = null, CancellationToken ct = default);

    Task<PagedResult<CashbookEntryResponse>> GetEntriesPageAsync(Guid? accountId, Guid? branchId, DateTime? fromDate, DateTime? toDate,
        int page, int pageSize, CashbookEntryType? entryType, string? sourceType, string? keyword, string? status,
        string? counterparty, CancellationToken ct)
        => throw new NotSupportedException();

    Task<PagedResult<CashbookEntryResponse>> GetEntriesPageAsync(Guid? accountId, Guid? branchId, DateTime? fromDate, DateTime? toDate,
        int page, int pageSize, CashbookEntryType? entryType, string? sourceType, string? keyword, string? status,
        string? counterparty, string? fundType, string? accountingMode, CancellationToken ct)
        => GetEntriesPageAsync(accountId, branchId, fromDate, toDate, page, pageSize, entryType, sourceType, keyword, status, counterparty, ct);

    Task<FinanceAccount> GetOrCreateTillAsync(Guid branchId, string tillName, CancellationToken ct = default);
    Task<FinanceAccount> GetOrCreateSafeAsync(Guid branchId, CancellationToken ct = default);

    Task<FinanceAccount> ResolveDisbursementAccountAsync(
        Guid branchId,
        string paymentMethod,
        Guid? cashbookAccountId = null,
        CancellationToken ct = default)
    {
        var normalized = (paymentMethod ?? string.Empty).Trim().ToUpperInvariant();
        var isBank = normalized.Contains("BANK")
            || normalized.Contains("TRANSFER")
            || normalized.Contains("VIETQR")
            || normalized == "QR";

        return isBank
            ? GetOrCreateBankAccountAsync(branchId, ct: ct)
            : GetOrCreateSafeAsync(branchId, ct);
    }

    Task<FinanceAccount> GetOrCreateBankAccountAsync(Guid? branchId = null, string? bankName = null, string? accountNumber = null, string? accountHolderName = null, CancellationToken ct = default) =>
        Task.FromResult(new FinanceAccount
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            AccountType = FinanceAccountType.Bank,
            AccountName = string.IsNullOrWhiteSpace(bankName) ? "Tài khoản Ngân hàng cửa hàng" : bankName,
            BankName = string.IsNullOrWhiteSpace(bankName) ? "Ngân hàng cửa hàng" : bankName,
            AccountNumber = accountNumber,
            AccountHolderName = accountHolderName,
            CurrentBalance = 0m,
            IsActive = true
        });

    Task<List<CashAccountResponse>> GetAccountsAsync(Guid? branchId = null, CancellationToken ct = default) =>
        Task.FromResult(new List<CashAccountResponse>());

    Task<CashbookSummaryResponse> GetSummaryAsync(Guid? branchId = null, CancellationToken ct = default) =>
        Task.FromResult(new CashbookSummaryResponse(0, 0, 0, 0, 0, 0, 0));

    Task<CashbookSummaryResponse> GetSummaryAsync(
        Guid? branchId,
        string? fundType,
        DateTime? fromDate,
        DateTime? toDate,
        CancellationToken ct = default) =>
        GetSummaryAsync(branchId, ct);

    Task<CashbookEntryResponse> CreateReceiptAsync(CreateReceiptRequest request, CancellationToken ct = default) =>
        Task.FromResult(new CashbookEntryResponse(Guid.NewGuid(), "CB-REC", request.AccountId, "Safe", null, "Receipt", request.Amount, request.Amount, "MANUAL", null, request.ReferenceCode ?? "", request.Description ?? "", DateTime.UtcNow));

    /// <summary>Chủ nạp nhanh tiền vốn vào Két sắt chi nhánh.</summary>
    Task<CashbookEntryResponse> DepositOwnerCashAsync(OwnerSafeDepositRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<CashbookEntryResponse> CreatePaymentAsync(CreatePaymentRequest request, CancellationToken ct = default) =>
        Task.FromResult(new CashbookEntryResponse(Guid.NewGuid(), "CB-PAY", request.AccountId, "Safe", null, "Payment", request.Amount, 0, "MANUAL", null, request.ReferenceCode ?? "", request.Description ?? "", DateTime.UtcNow));

    Task<TaxPaymentResponse> RecordTaxPaymentAsync(RecordTaxPaymentRequest request, CancellationToken ct = default) =>
        Task.FromResult(new TaxPaymentResponse(Guid.NewGuid(), request.HouseholdTaxSnapshotId, new CashbookEntryResponse(Guid.NewGuid(), "CB-TAX", request.SourceAccountId, "Bank", null, "Payment", request.Amount, 0, "TAX_PAYMENT", null, request.PaymentReference, request.Note ?? string.Empty, DateTime.UtcNow)));

    Task<TransferFundResponse> TransferFundsAsync(TransferFundRequest request, CancellationToken ct = default) =>
        Task.FromResult(new TransferFundResponse(
            new CashbookEntryResponse(Guid.NewGuid(), "CB-TRF-OUT", request.FromAccountId, "Safe", null, "Payment", request.Amount, 0, "INTERNAL_TRANSFER", null, "", request.Note ?? "", DateTime.UtcNow),
            new CashbookEntryResponse(Guid.NewGuid(), "CB-TRF-IN", request.ToAccountId, "Bank", null, "Receipt", request.Amount, request.Amount, "INTERNAL_TRANSFER", null, "", request.Note ?? "", DateTime.UtcNow)
        ));

    /// <summary>Kiểm tra ngữ cảnh chuyển tiền 2 két của chi nhánh (Setup / Bù két / Bị chặn).</summary>
    Task<DrawerTransferContextResponse> GetDrawerTransferContextAsync(Guid branchId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    /// <summary>Thực hiện chuyển tiền nguyên tử giữa 2 két Safe &lt;-&gt; Till cùng chi nhánh.</summary>
    Task<DrawerTransferResponse> TransferBetweenDrawersAsync(DrawerTransferRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<CashbookEntryResponse> VoidTransactionAsync(Guid entryId, VoidEntryRequest request, CancellationToken ct = default) =>
        Task.FromResult(new CashbookEntryResponse(Guid.NewGuid(), "CB-VOID", Guid.NewGuid(), "Safe", null, "Payment", 0, 0, "COMPENSATING", entryId, "", request.Reason, DateTime.UtcNow));
}
