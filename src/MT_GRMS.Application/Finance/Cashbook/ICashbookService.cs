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
    /// <summary>Ghi một khoản chi tự động từ phân hệ gốc (POS, Chi phí, Lương, Chốt ca...).</summary>
    Task<CashbookEntryResponse> DisburseCashAsync(Guid accountId, FinanceAccountType accountType, decimal amount, string sourceType, Guid? sourceId, string referenceCode, string description, CancellationToken ct = default);

    /// <summary>Ghi một khoản thu tự động từ phân hệ gốc (POS, Thu nợ, Bàn giao ca...).</summary>
    Task<CashbookEntryResponse> ReceiveCashAsync(Guid accountId, FinanceAccountType accountType, decimal amount, string sourceType, Guid? sourceId, string referenceCode, string description, CancellationToken ct = default);

    /// <summary>Ghi một khoản thu tự động có đối tượng nộp và ràng buộc quỹ (Luật 2 két).</summary>
    Task<CashbookEntryResponse> ReceiveCashAsync(SystemCashReceiptRequest request, CancellationToken ct = default)
        => throw new NotSupportedException();

    /// <summary>Ghi một khoản chi tự động kèm đầy đủ BranchId, ShiftId và OperationId.</summary>
    Task<CashbookEntryResponse> DisburseCashAsync(SystemCashDisbursementRequest request, CancellationToken ct = default)
        => throw new NotSupportedException();

    Task<List<CashbookEntryResponse>> GetEntriesAsync(Guid? accountId, Guid? branchId, DateTime? fromDate, DateTime? toDate, int page = 1, int pageSize = 50, CashbookEntryType? entryType = null, string? sourceType = null, string? keyword = null, CancellationToken ct = default);

    Task<PagedResult<CashbookEntryResponse>> GetEntriesPageAsync(CashbookEntryQuery query, CancellationToken ct = default)
        => throw new NotSupportedException();

    Task<FinanceAccount> GetOrCreateTillAsync(Guid branchId, string tillName, CancellationToken ct = default);
    Task<FinanceAccount?> GetTillByIdAsync(Guid tillId, Guid branchId, CancellationToken ct = default)
        => Task.FromResult<FinanceAccount?>(null);
    Task<FinanceAccount> GetOrCreateSafeAsync(Guid branchId, CancellationToken ct = default);

    Task<FinanceAccount> ResolveDisbursementAccountAsync(
        Guid branchId,
        string paymentMethod,
        Guid? cashbookAccountId = null,
        CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<FinanceAccount> GetOrCreateBankAccountAsync(
        Guid? branchId = null,
        string? bankName = null,
        string? accountNumber = null,
        string? accountHolderName = null,
        CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<List<CashAccountResponse>> GetAccountsAsync(Guid? branchId = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<CashbookEntryResponse> CreateReceiptAsync(CreateReceiptRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<CashbookEntryResponse> CreatePaymentAsync(CreatePaymentRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<TransferFundResponse> TransferFundsAsync(TransferFundRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<CashbookEntryResponse> VoidTransactionAsync(Guid entryId, VoidEntryRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();

    /// <summary>Lấy danh sách bút toán Sổ quỹ đang hiệu lực (chưa đảo sổ) theo chứng từ nghiệp vụ gốc.</summary>
    Task<IReadOnlyList<SourceCashbookEntrySummary>> GetActiveEntriesBySourceAsync(
        string sourceType,
        Guid sourceId,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SourceCashbookEntrySummary>>(Array.Empty<SourceCashbookEntrySummary>());
}
