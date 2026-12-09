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

/// <summary>Kết quả khởi tạo két sắt và két quầy mặc định cho một chi nhánh.</summary>
public record EnsureBranchFundsResultDto(
    Guid BranchId,
    int CreatedCount,
    List<FinanceAccountDto> Funds);

/// <summary>Thông tin tài khoản ngân hàng mặc định phục vụ sinh mã VietQR động thanh toán POS.</summary>
public record VietQrAccountDto(
    Guid Id,
    string BankCode,
    string BankName,
    string AccountNumber,
    string AccountHolderName,
    string VerificationMode = "MANUAL");

/// <summary>Tùy chọn tài khoản ngân hàng đang hoạt động (chi nhánh hoặc dùng chung toàn cửa hàng) cho dropdown POS.</summary>
public record VietQrOptionDto(
    Guid Id,
    string AccountName,
    string BankCode,
    string BankName,
    string AccountNumber,
    string AccountHolderName,
    string Scope,
    bool IsDefaultForVietQr);
