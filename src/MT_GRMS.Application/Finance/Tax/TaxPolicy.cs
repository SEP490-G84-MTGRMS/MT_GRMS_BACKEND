using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace MT_GRMS.Application.Tax;

/// <summary>
/// Chính sách thuế GTGT theo thời gian hiệu lực (NQ 204/2025/QH15 giảm 20% mức tỷ lệ % đến hết 31/12/2026 giờ VN).
/// </summary>
public sealed record TaxPolicy(
    string Version,
    decimal ExemptionThreshold,
    DateTime VatReductionDeadlineUtc)
{
    /// <summary>
    /// Trả về true nếu chính sách giảm 20% tỷ lệ tính GTGT (NQ 204/2025/QH15) còn hiệu lực tại thời điểm bán.
    /// </summary>
    public bool IsVatReductionActive(DateTime utcTimestamp)
    {
        var utc = utcTimestamp.Kind == DateTimeKind.Local
            ? utcTimestamp.ToUniversalTime()
            : DateTime.SpecifyKind(utcTimestamp, DateTimeKind.Utc);
        return utc < VatReductionDeadlineUtc;
    }

    public static TaxPolicy Load(IConfiguration? configuration)
    {
        TaxPolicy policy;
        var json = configuration?["TaxSettings:PolicyJson"];

        if (!string.IsNullOrWhiteSpace(json))
        {
            policy = JsonSerializer.Deserialize<TaxPolicy>(json)
                ?? throw new InvalidOperationException("TaxSettings:PolicyJson is empty.");
        }
        else
        {
            var section = configuration?.GetSection("TaxSettings:Policy");
            if (section != null && section.Exists())
            {
                var defaults = Default;
                var version = section["Version"] ?? defaults.Version;
                var exemption = decimal.TryParse(section["ExemptionThreshold"], NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedExemption)
                    ? parsedExemption
                    : defaults.ExemptionThreshold;
                var vatDeadline = DateTime.TryParse(section["VatReductionDeadlineUtc"], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedDate)
                    ? parsedDate
                    : defaults.VatReductionDeadlineUtc;
                policy = new TaxPolicy(version, exemption, vatDeadline);
            }
            else
            {
                policy = Default;
            }
        }

        if (string.IsNullOrWhiteSpace(policy.Version) ||
            policy.ExemptionThreshold <= 0 ||
            policy.VatReductionDeadlineUtc.Kind != DateTimeKind.Utc)
        {
            throw new InvalidOperationException("TaxSettings policy configuration is invalid.");
        }

        return policy;
    }

    public static TaxPolicy Default { get; } = new(
        "2026-2027-nd68-nd141",
        1_000_000_000m,
        new DateTime(2026, 12, 31, 17, 0, 0, DateTimeKind.Utc));
}
