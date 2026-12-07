namespace MT_GRMS.Application.Finance.FinanceAccounts;

public record FinanceAccountDto(
    Guid Id,
    Guid? BranchId,
    string BranchName,
    string AccountName,
    string AccountType,
    string? BankCode,
    string? BankName,
    string? MaskedAccountNumber,
    string? AccountHolderName,
    decimal CurrentBalance,
    bool IsActive,
    bool IsDefaultForVietQr,
    string SepayConnectionStatus,
    DateTime? SepayLastVerifiedAtUtc,
    string? SepayLastError,
    string? AccountNumber = null,
    bool HasTransactions = false,
    bool CanEditIdentity = false,
    bool CanDelete = false,
    string Scope = "Branch",
    bool CanRename = true,
    bool CanToggleStatus = true,
    string? ToggleStatusBlockedReason = null);

public record SaveFinanceAccountRequest(
    string AccountName,
    string AccountType,
    Guid? BranchId,
    string? BankCode,
    string? BankName,
    string? AccountNumber,
    string? AccountHolderName,
    bool IsDefaultForVietQr,
    bool IsActive = true);

public record RenameFinanceAccountRequest(string AccountName);

public record SetFinanceAccountStatusRequest(bool IsActive);

public record ConnectSepayRequest(string ApiToken);

public record SepayTransactionQuery(
    Guid? BranchId = null,
    Guid? FinanceAccountId = null,
    string? Keyword = null,
    int Page = 1,
    int PageSize = 9);

public record EnsureBranchFundsResultDto(
    Guid BranchId,
    int CreatedCount,
    List<FinanceAccountDto> Funds);

public record SepayConnectionDto(
    string Status,
    DateTime? VerifiedAtUtc,
    string? Error,
    string? WebhookUrl,
    string? WebhookAuthenticationKey);

public record VietQrAccountDto(
    Guid Id,
    string BankCode,
    string BankName,
    string AccountNumber,
    string AccountHolderName,
    bool IsSepayEnabled = false,
    string VerificationMode = "MANUAL");

public record SepayTransactionItemDto(
    Guid Id,
    Guid? OrderId,
    string? OrderCode,
    Guid? BranchId,
    string? BranchName,
    Guid? FinanceAccountId,
    string? AccountName,
    string? AccountNumber,
    string? AccountHolderName,
    string? BankName,
    string? BankCode,
    Guid? AccountBranchId,
    string? AccountBranchName,
    string BankTransactionId,
    DateTime TransactionDate,
    decimal AmountIn,
    string TransactionContent,
    string? ReferenceNumber,
    string Gateway,
    bool VerifiedBySepayApi);

public record SepayTransactionPageDto(
    List<SepayTransactionItemDto> Items,
    int TotalCount,
    int Page,
    int PageSize);
