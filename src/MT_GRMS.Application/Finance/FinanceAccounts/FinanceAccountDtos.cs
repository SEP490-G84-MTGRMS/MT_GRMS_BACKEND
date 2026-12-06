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
    bool CanDelete = false);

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

public record SetFinanceAccountStatusRequest(bool IsActive);

public record ConnectSepayRequest(string ApiToken);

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

/// <summary>
/// Kết quả thao tác nghiệp vụ Tài khoản quỹ / Két / SePay, giúp Controller ánh xạ đồng nhất sang ApiResponse và mã HTTP.
/// </summary>
public sealed record FinanceAccountOpResult<T>(
    bool IsSuccess,
    int StatusCode,
    T? Data,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    string? SuccessMessage = null)
{
    public static FinanceAccountOpResult<T> Ok(T data, string? message = null) =>
        new(true, 200, data, null, null, message);

    public static FinanceAccountOpResult<T> BadRequest(string errorCode, string errorMessage) =>
        new(false, 400, default, errorCode, errorMessage);

    public static FinanceAccountOpResult<T> NotFound(string errorCode, string errorMessage) =>
        new(false, 404, default, errorCode, errorMessage);

    public static FinanceAccountOpResult<T> Conflict(string errorCode, string errorMessage) =>
        new(false, 409, default, errorCode, errorMessage);
}
