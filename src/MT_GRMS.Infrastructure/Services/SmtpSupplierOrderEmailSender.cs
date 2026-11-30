using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;
using MT_GRMS.Application.PurchaseOrders.Dispatch;

namespace MT_GRMS.Infrastructure.Services;

public class SmtpSupplierOrderEmailSender : ISupplierOrderEmailSender
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<SmtpSupplierOrderEmailSender> _logger;
    private readonly EmailSettings? _emailSettings;
    private readonly IHostEnvironment? _environment;

    public SmtpSupplierOrderEmailSender(
        IConfiguration configuration,
        ILogger<SmtpSupplierOrderEmailSender> logger,
        IOptions<EmailSettings>? emailSettings = null,
        IHostEnvironment? environment = null)
    {
        _configuration = configuration;
        _logger = logger;
        _emailSettings = emailSettings?.Value;
        _environment = environment;
    }

    public async Task SendSupplierOrderAsync(SupplierOrderEmailMessage message, CancellationToken cancellationToken = default)
    {
        var cfg = ResolveSmtpConfig(_configuration, _emailSettings);

        if (string.IsNullOrWhiteSpace(cfg.Host) || string.IsNullOrWhiteSpace(cfg.From))
        {
            if (_environment != null && !_environment.IsDevelopment())
            {
                throw new InvalidOperationException(
                    "SMTP chưa được cấu hình (EmailSettings hoặc Smtp) để gửi email đơn đặt hàng tới nhà cung cấp.");
            }

            // Dev fallback: log-only sender để không chặn luồng khi chưa cấu hình SMTP
            _logger.LogWarning(
                "SMTP chưa cấu hình — giả lập gửi email To={To}, Cc={CcCount}, Subject={Subject}, Attachment={File} ({Bytes} bytes)",
                message.To,
                message.Cc.Count,
                message.Subject,
                message.AttachmentFileName,
                message.AttachmentBytes.Length);
            return;
        }

        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(cfg.FromName, cfg.From));
        mime.To.Add(MailboxAddress.Parse(message.To));
        foreach (var cc in message.Cc)
        {
            mime.Cc.Add(MailboxAddress.Parse(cc));
        }

        mime.Subject = message.Subject.Replace("\r", string.Empty).Replace("\n", string.Empty);

        var builder = new BodyBuilder { TextBody = message.BodyText };
        if (message.AttachmentBytes.Length > 0)
        {
            builder.Attachments.Add(
                message.AttachmentFileName,
                message.AttachmentBytes,
                new ContentType("application", "vnd.openxmlformats-officedocument.spreadsheetml.sheet"));
        }

        mime.Body = builder.ToMessageBody();

        using var client = new SmtpClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(30));

        await client.ConnectAsync(cfg.Host, cfg.Port, cfg.SecureOption, cts.Token);
        if (!string.IsNullOrWhiteSpace(cfg.User) && !string.IsNullOrWhiteSpace(cfg.Password))
        {
            await client.AuthenticateAsync(cfg.User, cfg.Password, cts.Token);
        }

        await client.SendAsync(mime, cts.Token);
        await client.DisconnectAsync(true, cts.Token);

        _logger.LogInformation(
            "Đã gửi email đơn hàng NCC tới {To} (Cc={Cc}) qua {Host}:{Port} ({Source}).",
            message.To,
            message.Cc.Count,
            cfg.Host,
            cfg.Port,
            cfg.ConfigSource);
    }

    /// <summary>
    /// Đồng bộ logic đọc cấu hình SMTP với EmailService (luồng đăng ký OTP):
    /// 1) Ưu tiên EmailSettings (IOptions hoặc IConfiguration EmailSettings:*) — cấu hình chuẩn trên VPS/Production.
    /// 2) Fallback sang SMTP_* hoặc Smtp:* (appsettings.Development.json / env riêng).
    /// </summary>
    public static ResolvedSmtpConfig ResolveSmtpConfig(IConfiguration configuration, EmailSettings? emailSettings)
    {
        var esUser = Clean(FirstNonEmpty(emailSettings?.SmtpUser, configuration["EmailSettings:SmtpUser"]));
        var esPass = Clean(FirstNonEmpty(emailSettings?.SmtpPass, configuration["EmailSettings:SmtpPass"]));

        if (!string.IsNullOrWhiteSpace(esUser) && !string.IsNullOrWhiteSpace(esPass))
        {
            var esHost = Clean(FirstNonEmpty(emailSettings?.SmtpHost, configuration["EmailSettings:SmtpHost"], "smtp.gmail.com"));
            var esPort = ResolvePort(
                emailSettings?.SmtpPort > 0 ? emailSettings.SmtpPort.ToString() : configuration["EmailSettings:SmtpPort"],
                587);
            var esEnableSsl = ResolveBool(
                configuration["EmailSettings:EnableSsl"],
                emailSettings?.EnableSsl ?? true);
            var esFrom = Clean(FirstNonEmpty(emailSettings?.SenderEmail, configuration["EmailSettings:SenderEmail"], esUser));
            var esFromName = Clean(FirstNonEmpty(emailSettings?.SenderName, configuration["EmailSettings:SenderName"], "THViet"));

            return new ResolvedSmtpConfig(
                Host: esHost,
                Port: esPort,
                User: esUser,
                Password: esPass,
                From: esFrom,
                FromName: esFromName,
                SecureOption: ResolveSecureOption(esPort, esEnableSsl),
                ConfigSource: "EmailSettings");
        }

        var host = Clean(FirstNonEmpty(configuration["SMTP_HOST"], configuration["Smtp:Host"]));
        var port = ResolvePort(FirstNonEmpty(configuration["SMTP_PORT"], configuration["Smtp:Port"]), 587);
        var user = Clean(FirstNonEmpty(configuration["SMTP_USER"], configuration["Smtp:User"]));
        var pass = Clean(FirstNonEmpty(configuration["SMTP_PASSWORD"], configuration["Smtp:Password"]));
        var from = Clean(FirstNonEmpty(configuration["SMTP_FROM"], configuration["Smtp:From"], user));
        var fromName = Clean(FirstNonEmpty(configuration["SMTP_FROM_NAME"], configuration["Smtp:FromName"], "THViet"));
        var useSsl = ResolveBool(FirstNonEmpty(configuration["SMTP_USE_SSL"], configuration["Smtp:UseSsl"]), port == 465);

        return new ResolvedSmtpConfig(
            Host: host,
            Port: port,
            User: user,
            Password: pass,
            From: from,
            FromName: fromName,
            SecureOption: ResolveSecureOption(port, useSsl || port == 587),
            ConfigSource: "Smtp");
    }

    private static SecureSocketOptions ResolveSecureOption(int port, bool enableSsl)
    {
        // Chuẩn giống EmailService: port 465 dùng SSL-on-connect, port 587 dùng STARTTLS (không ép SslOnConnect).
        return port == 465
            ? SecureSocketOptions.SslOnConnect
            : (enableSsl ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto);
    }

    private static int ResolvePort(string? raw, int fallback)
        => int.TryParse(Clean(raw), out var parsed) && parsed > 0 ? parsed : fallback;

    private static bool ResolveBool(string? raw, bool fallback)
        => bool.TryParse(Clean(raw), out var parsed) ? parsed : fallback;

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var v in values)
        {
            if (!string.IsNullOrWhiteSpace(v))
                return v;
        }
        return null;
    }

    private static string Clean(string? value)
        => string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().Trim('"', '\'');

    public sealed record ResolvedSmtpConfig(
        string Host,
        int Port,
        string User,
        string Password,
        string From,
        string FromName,
        SecureSocketOptions SecureOption,
        string ConfigSource);
}
