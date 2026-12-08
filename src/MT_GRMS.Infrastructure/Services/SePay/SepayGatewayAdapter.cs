using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using MT_GRMS.Application.Finance.FinanceAccounts;

namespace MT_GRMS.Infrastructure.Services.SePay;

/// <summary>
/// External SePay gateway adapter using IHttpClientFactory, IDataProtectionProvider, and IConfiguration.
/// </summary>
public class SepayGatewayAdapter : ISepayGateway
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IDataProtector _protector;
    private readonly IConfiguration _configuration;

    /// <summary>Khởi tạo adapter tích hợp SePay với Data Protection để mã hóa API Token.</summary>
    public SepayGatewayAdapter(
        IHttpClientFactory httpClientFactory,
        IDataProtectionProvider dataProtectionProvider,
        IConfiguration configuration)
    {
        _httpClientFactory = httpClientFactory;
        _protector = dataProtectionProvider.CreateProtector("MT_GRMS.SePay.ApiToken.v1");
        _configuration = configuration;
    }

    /// <summary>Mã hóa API Token SePay bằng Data Protection (tiền tố DP:) trước khi lưu DB.</summary>
    public string ProtectApiToken(string plainToken) => "DP:" + _protector.Protect(plainToken);

    /// <summary>Giải mã API Token SePay đã lưu (trả về null nếu rỗng hoặc lỗi giải mã).</summary>
    public string? UnprotectApiToken(string? storedValue)
    {
        if (string.IsNullOrWhiteSpace(storedValue)) return null;
        if (storedValue.StartsWith("DP:", StringComparison.Ordinal))
        {
            try { return _protector.Unprotect(storedValue[3..]); }
            catch { return null; }
        }
        return storedValue.StartsWith("AES256:", StringComparison.Ordinal) ? null : storedValue.Trim();
    }

    /// <summary>Gọi API SePay (production hoặc Test Mode) xác minh số tài khoản có tồn tại dưới API Token đã nhập.</summary>
    public async Task VerifyBankAccountAsync(string apiToken, string accountNumber, CancellationToken ct = default)
    {
        var client = _httpClientFactory.CreateClient()
            ?? throw new InvalidOperationException("Không thể khởi tạo kết nối HTTP tới SePay.");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiToken);

        var testMode = SePayTestMode.IsEnabled(_configuration);
        var url = testMode
            ? SePayTestMode.BankAccountsUrl(accountNumber)
            : "https://my.sepay.vn/userapi/bankaccounts/list?limit=100";

        using var response = await client.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("Không kết nối được SePay.");

        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var matched = testMode
            ? SePayTestMode.ContainsAccount(payload.RootElement, accountNumber)
            : ContainsAccountNumber(payload.RootElement, accountNumber);

        if (!matched)
            throw new InvalidOperationException("Số tài khoản chưa được liên kết trong tài khoản SePay này.");
    }

    /// <summary>Trả về URL công khai nhận webhook SePay POS từ cấu hình hoặc URL fallback của request hiện tại.</summary>
    public string ResolvePublicWebhookUrl(string fallbackWebhookUrl)
    {
        var publicBase = _configuration["SePay:PublicWebhookBaseUrl"]?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(publicBase)) return fallbackWebhookUrl;

        return publicBase.EndsWith("/api", StringComparison.OrdinalIgnoreCase)
            ? $"{publicBase}/payments/sepay-webhook"
            : $"{publicBase}/api/payments/sepay-webhook";
    }

    private static bool ContainsAccountNumber(JsonElement element, string accountNumber)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if ((property.NameEquals("account_number") || property.NameEquals("accountNumber")) &&
                    property.Value.ValueKind == JsonValueKind.String &&
                    string.Equals(property.Value.GetString(), accountNumber, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                if (ContainsAccountNumber(property.Value, accountNumber)) return true;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                if (ContainsAccountNumber(item, accountNumber)) return true;
            }
        }
        return false;
    }
}
