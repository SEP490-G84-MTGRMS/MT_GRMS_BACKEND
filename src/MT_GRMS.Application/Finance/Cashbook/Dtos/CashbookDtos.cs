using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.Cashbook.Dtos;

/// <summary>
/// DTO trả về cho một dòng Sổ quỹ (CashbookEntries).
/// Backend chủ động ghép sẵn AccountType, AccountName (từ FinanceAccounts) và CreatedByName (từ Users)
/// để Frontend hiển thị trực tiếp, không phải gọi thêm API hay tự "JOIN" bằng Map trên trình duyệt.
/// </summary>
public record CashbookEntryResponse(
    Guid Id,
    string EntryCode,
    Guid AccountId,
    string AccountType,
    Guid? BranchId,
    string EntryType,
    decimal Amount,
    decimal BalanceAfter,
    string SourceType,
    Guid? SourceId,
    string ReferenceCode,
    string Description,
    DateTime OccurredAtUtc,
    string CategoryCode = "OTHER",
    bool IsTaxApplicable = false,
    bool IsVoided = false,
    Guid? OperationId = null,
    Guid? ShiftId = null,
    string? Category = null,
    string? CounterpartyType = null,
    string? CounterpartyName = null,
    string? AccountName = null,
    string? CreatedByName = null,
    Guid? ReversedEntryId = null
);

public record CashAccountResponse(
    Guid Id,
    Guid? BranchId,
    string BranchName,
    string AccountName,
    string AccountType,
    string? BankName,
    string? AccountNumber,
    decimal CurrentBalance,
    bool IsActive,
    bool IsSafeDeposit,
    string? BankCode = null,
    string? AccountHolderName = null,
    bool IsDefaultForVietQr = false,
    string? TenantPrefix = null
);

/// <summary>
/// Yêu cầu ghi khoản thu tự động từ phân hệ gốc (Công nợ, Bán hàng...) kèm đối tượng nộp và kiểm soát Luật 2 két.
/// </summary>
public sealed record SystemCashReceiptRequest(
    Guid AccountId,
    decimal Amount,
    string SourceType,
    Guid? SourceId,
    string ReferenceCode,
    string Description,
    CounterpartyType? CounterpartyType = null,
    string? CounterpartyName = null,
    bool DisallowTill = false,
    DateTime? OccurredAtUtc = null,
    bool AllowInactiveAccount = false,
    Guid? BranchId = null,
    Guid? ShiftId = null,
    Guid? OperationId = null
);

/// <summary>
/// Yêu cầu ghi khoản chi tự động từ phân hệ gốc (Chốt ca, Hoàn tiền, Lương...) kèm BranchId/ShiftId/OperationId.
/// </summary>
public sealed record SystemCashDisbursementRequest(
    Guid AccountId,
    decimal Amount,
    string SourceType,
    Guid? SourceId,
    string ReferenceCode,
    string Description,
    CounterpartyType? CounterpartyType = null,
    string? CounterpartyName = null,
    DateTime? OccurredAtUtc = null,
    bool AllowInactiveAccount = false,
    Guid? BranchId = null,
    Guid? ShiftId = null,
    Guid? OperationId = null
);

/// <summary>Thông tin tóm tắt bút toán Sổ quỹ đang hiệu lực (chưa xóa và chưa đảo sổ) gắn với chứng từ nghiệp vụ gốc.</summary>
public sealed record SourceCashbookEntrySummary(
    Guid EntryId,
    Guid AccountId,
    FinanceAccountType AccountType,
    CashbookEntryType EntryType,
    decimal Amount,
    Guid? BranchId
);

/// <summary>
/// Bộ tham số truy vấn danh sách bút toán Sổ quỹ (dùng chung cho Controller [FromQuery] và Service).
/// </summary>
public sealed record CashbookEntryQuery(
    Guid? AccountId = null,
    Guid? BranchId = null,
    DateTime? FromDate = null,
    DateTime? ToDate = null,
    CashbookEntryType? EntryType = null,
    string? SourceType = null,
    string? Keyword = null,
    int Page = 1,
    int PageSize = 50,
    string? Status = null,
    string? Counterparty = null,
    string? FundType = null,
    string? AccountingMode = null
);

/// <summary>
/// Lớp cơ sở chung cho yêu cầu lập Phiếu thu / Phiếu chi thủ công (chỉ từ Két sắt Safe hoặc Ngân hàng Bank).
/// </summary>
public record CreateManualVoucherRequest(
    Guid AccountId,
    decimal Amount,
    string Category,
    string? Description,
    string? ReferenceCode,
    string CategoryCode,
    bool IsTaxApplicable = false,
    string? EntryCode = null,
    DateTime? OccurredAtUtc = null,
    string? CounterpartyType = null,
    string? CounterpartyName = null
);

/// <summary>
/// Request lập Phiếu thu thủ công (chỉ cho phép vào Két sắt Safe hoặc Ngân hàng Bank).
/// </summary>
public record CreateReceiptRequest(
    Guid AccountId,
    decimal Amount,
    string Category,
    string? Description,
    string? ReferenceCode,
    string CategoryCode = "OTHER_INCOME",
    bool IsTaxApplicable = false,
    string? EntryCode = null,
    DateTime? OccurredAtUtc = null,
    string? CounterpartyType = null,
    string? CounterpartyName = null
) : CreateManualVoucherRequest(
    AccountId, Amount, Category, Description, ReferenceCode, CategoryCode,
    IsTaxApplicable, EntryCode, OccurredAtUtc, CounterpartyType, CounterpartyName);

/// <summary>
/// Request lập Phiếu chi thủ công (chi dịch vụ cố định, nộp thuế, chi khác từ Két sắt Safe hoặc Ngân hàng Bank).
/// </summary>
public record CreatePaymentRequest(
    Guid AccountId,
    decimal Amount,
    string Category,
    string? Description,
    string? ReferenceCode,
    string CategoryCode = "OTHER_PAYMENT",
    bool IsTaxApplicable = false,
    string? EntryCode = null,
    DateTime? OccurredAtUtc = null,
    string? CounterpartyType = null,
    string? CounterpartyName = null
) : CreateManualVoucherRequest(
    AccountId, Amount, Category, Description, ReferenceCode, CategoryCode,
    IsTaxApplicable, EntryCode, OccurredAtUtc, CounterpartyType, CounterpartyName);

public record TransferFundRequest(
    Guid FromAccountId,
    Guid ToAccountId,
    decimal Amount,
    string? Note
);

public record VoidEntryRequest(
    string Reason
);

public record TransferFundResponse(
    CashbookEntryResponse Payment,
    CashbookEntryResponse Receipt
);
