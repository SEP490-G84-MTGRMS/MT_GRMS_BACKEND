using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.Cashbook.Dtos;

public record OpenShiftRequest(
    Guid TillId,
    decimal CountedFloat,
    string? Notes
);

public record CloseShiftRequest(
    Guid ShiftId,
    decimal ActualCashCounted,
    decimal RetainedFloatAmount,
    string? Notes
);

public record CashDropRequest(
    Guid ShiftId,
    decimal Amount,
    Guid ManagerUserId,
    string? Notes
);

public record ShiftResponse(
    Guid Id,
    Guid TillId,
    Guid CashierUserId,
    decimal OpeningFloat,
    decimal TotalCashIn,
    decimal TotalCashOut,
    decimal ExpectedCash,
    decimal? ActualCashCounted,
    decimal? Discrepancy,
    decimal RetainedFloatAmount,
    decimal DroppedToSafeAmount,
    string Status,
    DateTime OpenedAtUtc,
    DateTime? ClosedAtUtc
);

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
    bool IsDefaultForVietQr = false
);

/// <summary>
/// 4 chỉ số tổng hợp đầu trang Sổ quỹ: Quỹ đầu kỳ, Tổng thu, Tổng chi, Tồn quỹ cuối kỳ.
/// </summary>
public record CashbookSummaryResponse(
    decimal TotalOpeningBalance,
    decimal TotalReceipts,
    decimal TotalPayments,
    decimal TotalClosingBalance,
    decimal TotalCashInDrawers,
    decimal TotalBankDeposits,
    decimal TotalSafeDepositBalance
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
/// Bộ tham số truy vấn tổng hợp 4 chỉ số KPI Sổ quỹ (dùng chung cho Controller [FromQuery] và Service).
/// </summary>
public sealed record CashbookSummaryQuery(
    Guid? BranchId = null,
    string? FundType = null,
    DateTime? FromDate = null,
    DateTime? ToDate = null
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

/// <summary>
/// Request chuyển tiền giữa 2 két cùng chi nhánh (SETUP trước ca hoặc TILL_TOP_UP bù két trong ca nhân viên).
/// </summary>
public record DrawerTransferRequest(
    Guid BranchId,
    Guid FromAccountId,
    Guid ToAccountId,
    decimal Amount,
    string Purpose,
    Guid? ShiftId = null,
    string? Note = null
);

/// <summary>
/// Kết quả chuyển tiền 2 két: trả về OperationId chung cùng cặp bút toán Payment &amp; Receipt.
/// </summary>
public record DrawerTransferResponse(
    Guid OperationId,
    string Purpose,
    Guid BranchId,
    Guid? ShiftId,
    CashbookEntryResponse Payment,
    CashbookEntryResponse Receipt
);

/// <summary>
/// Trạng thái do Backend quyết định cho modal Chuyển giữa hai két (SETUP / TILL_TOP_UP / BLOCKED).
/// </summary>
public record DrawerTransferContextResponse(
    Guid BranchId,
    string Mode,
    string StatusMessage,
    bool CanTransfer,
    bool AllowReverseDirection,
    CashAccountResponse? SafeAccount,
    CashAccountResponse? TillAccount,
    Guid? ActiveShiftId,
    string? ActiveShiftCode,
    bool IsEmployeeShift
);
