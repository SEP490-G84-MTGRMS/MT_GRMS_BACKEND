using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.SaaS.Dtos;
using MT_GRMS.Application.SaaS.Services;

namespace MT_GRMS.Api.Controllers;

/// <summary>Controller tiếp nhận webhook SePay riêng cho luồng nạp ví SaaS (không phải webhook đơn hàng POS).</summary>
[ApiController]
[Route("api/webhooks/sepay")]
public class SepayWebhookController : ControllerBase
{
    private readonly IWalletService _walletService;
    private readonly SePaySettings _sepaySettings;
    private readonly ILogger<SepayWebhookController> _logger;

    /// <summary>Khởi tạo controller webhook nạp ví SaaS.</summary>
    public SepayWebhookController(
        IWalletService walletService,
        IOptions<SePaySettings> sepayOptions,
        ILogger<SepayWebhookController> logger)
    {
        _walletService = walletService;
        _sepaySettings = sepayOptions.Value;
        _logger = logger;
    }

    /// <summary>
    /// Tiếp nhận Webhook tức thời (IPN) từ SePay cho giao dịch nạp ví SaaS của chủ cửa hàng.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> ReceiveSepayWebhook(
        [FromBody] SepayWebhookPayload payload,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation("[SePay Webhook] Nhận giao dịch {Id}: Số tiền={Amount}, Nội dung='{Content}', Ref={RefCode}",
            payload.Id, payload.TransferAmount, payload.Content, payload.ReferenceCode);

        if (string.IsNullOrWhiteSpace(_sepaySettings.ApiKey) || _sepaySettings.ApiKey == "SEPAY_API_KEY_SECRET")
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { success = false, message = "Webhook SePay chưa được cấu hình." });
        }

        var authHeader = Request.Headers.Authorization.ToString();
        if (!System.Net.Http.Headers.AuthenticationHeaderValue.TryParse(authHeader, out var authorization))
        {
            _logger.LogWarning("[SePay Webhook] Xác thực token thất bại.");
            return Unauthorized(new { success = false, message = "Mã xác thực SePay không hợp lệ." });
        }

        var isSupportedScheme = authorization.Scheme.Equals("Apikey", StringComparison.OrdinalIgnoreCase)
            || authorization.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase);
        if (!isSupportedScheme || !IsValidApiKey(authorization.Parameter, _sepaySettings.ApiKey))
        {
            _logger.LogWarning("[SePay Webhook] Xác thực token thất bại.");
            return Unauthorized(new { success = false, message = "Mã xác thực SePay không hợp lệ." });
        }

        // 2. Xử lý nghiệp vụ cộng tiền và ghi nhận sổ cái giao dịch
        var result = await _walletService.ProcessSepayWebhookAsync(payload, cancellationToken);

        if (!result.Success)
        {
            _logger.LogWarning("[SePay Webhook] Xử lý không thành công: {Message}", result.Message);
            // SePay khuyến nghị trả về 200 kèm success: false để tránh bị retry vô tận với các đơn không khớp
            return Ok(new
            {
                success = false,
                message = result.Message,
                orderCode = result.OrderCode
            });
        }

        _logger.LogInformation("[SePay Webhook] Đã xử lý giao dịch cho gian hàng {TenantId}: {Message}",
            result.TenantId, result.Message);

        return Ok(new
        {
            success = true,
            message = result.Message,
            orderCode = result.OrderCode,
            tenantId = result.TenantId,
            amount = result.Amount
        });
    }

    private static bool IsValidApiKey(string? providedKey, string expectedKey)
    {
        if (string.IsNullOrEmpty(providedKey) || string.IsNullOrEmpty(expectedKey))
        {
            return false;
        }

        var providedBytes = Encoding.UTF8.GetBytes(providedKey);
        var expectedBytes = Encoding.UTF8.GetBytes(expectedKey);
        return providedBytes.Length == expectedBytes.Length
            && CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
    }
}

