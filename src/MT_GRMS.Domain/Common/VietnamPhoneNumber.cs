using System.Text.RegularExpressions;

namespace MT_GRMS.Domain.Common;

/// <summary>Chuẩn hóa SĐT Việt Nam: di động 10 số (03/05/07/08/09), cố định 11 số bắt đầu 02.</summary>
public static class VietnamPhoneNumber
{
    public const string ErrorMessage = "SĐT Việt Nam phải là di động 10 số (03, 05, 07, 08, 09) hoặc cố định 11 số bắt đầu 02; có thể dùng +84.";

    public static string Normalize(string? value)
    {
        var compact = Regex.Replace(value?.Trim() ?? "", @"[\s.()\-]", "");
        return compact.StartsWith("+84", StringComparison.Ordinal) ? "0" + compact[3..] : compact;
    }

    public static bool IsValid(string? value)
        => Regex.IsMatch(Normalize(value), @"^(0[35789][0-9]{8}|02[0-9]{9})$");
}
