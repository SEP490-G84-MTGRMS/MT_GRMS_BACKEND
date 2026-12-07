namespace MT_GRMS.Application.Finance.FinanceAccounts;

/// <summary>Thông tin hiển thị một tài khoản ngân hàng hoặc két quỹ (Till/Safe) của cửa hàng.</summary>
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

/// <summary>Yêu cầu tạo mới hoặc cập nhật thông tin tài khoản ngân hàng / két quỹ.</summary>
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

/// <summary>Yêu cầu đổi tên hiển thị của tài khoản ngân hàng hoặc két quỹ.</summary>
public record RenameFinanceAccountRequest(string AccountName);

/// <summary>Yêu cầu bật hoặc tắt trạng thái hoạt động của tài khoản tài chính.</summary>
public record SetFinanceAccountStatusRequest(bool IsActive);

/// <summary>Yêu cầu kết nối tài khoản ngân hàng với cổng SePay bằng API Token.</summary>
public record ConnectSepayRequest(string ApiToken);

/// <summary>Bộ lọc truy vấn lịch sử giao dịch chuyển khoản SePay có phân trang.</summary>
public record SepayTransactionQuery(
    Guid? BranchId = null,
    Guid? FinanceAccountId = null,
    string? Keyword = null,
    int Page = 1,
    int PageSize = 9);

/// <summary>Kết quả khởi tạo két sắt và két quầy mặc định cho một chi nhánh.</summary>
public record EnsureBranchFundsResultDto(
    Guid BranchId,
    int CreatedCount,
    List<FinanceAccountDto> Funds);

/// <summary>Kết quả kết nối hoặc xác thực SePay (gồm URL webhook và khóa bí mật trả về 1 lần khi tạo).</summary>
public record SepayConnectionDto(
    string Status,
    DateTime? VerifiedAtUtc,
    string? Error,
    string? WebhookUrl,
    string? WebhookAuthenticationKey);

/// <summary>Thông tin tài khoản ngân hàng mặc định phục vụ sinh mã VietQR thanh toán POS.</summary>
public record VietQrAccountDto(
    Guid Id,
    string BankCode,
    string BankName,
    string AccountNumber,
    string AccountHolderName,
    bool IsSepayEnabled = false,
    string VerificationMode = "MANUAL");

/// <summary>Một dòng lịch sử giao dịch chuyển khoản ngân hàng nhận từ webhook SePay.</summary>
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

/// <summary>Trang kết quả phân trang lịch sử giao dịch chuyển khoản SePay.</summary>
public record SepayTransactionPageDto(
    List<SepayTransactionItemDto> Items,
    int TotalCount,
    int Page,
    int PageSize);
