namespace MT_GRMS.Application.Finance.FinanceAccounts;

/// <summary>
/// Port tách biệt phần mã hóa Token và gọi API xác minh SePay ở tầng Web khỏi tầng nghiệp vụ Infrastructure.
/// </summary>
public interface ISepayGateway
{
    /// <summary>Mã hóa API Token SePay bằng DataProtection trước khi lưu DB.</summary>
    string ProtectApiToken(string plainToken);

    /// <summary>Giải mã API Token đã lưu; trả null nếu không hợp lệ hoặc rỗng.</summary>
    string? UnprotectApiToken(string? storedValue);

    /// <summary>Kiểm tra API Token với hệ thống SePay xem số tài khoản đã liên kết hay chưa.</summary>
    Task VerifyBankAccountAsync(string apiToken, string accountNumber, CancellationToken ct = default);

    /// <summary>Xác định URL webhook công khai cho SePay gọi về.</summary>
    string ResolvePublicWebhookUrl(string fallbackWebhookUrl);
}
