using System.Text.RegularExpressions;
using FluentValidation;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.Finance.FinanceAccounts;

/// <summary>
/// Kiểm tra hợp lệ đầu vào khi tạo mới hoặc cập nhật tài khoản ngân hàng / két quỹ.
/// Khớp 1-1 giới hạn cột bảng FinanceAccounts và trả thông báo tiếng Việt thân thiện 100%.
/// </summary>
public sealed class SaveFinanceAccountRequestValidator : AbstractValidator<SaveFinanceAccountRequest>
{
    private static readonly Regex AccountNumberRegex = new("^[0-9]{6,19}$", RegexOptions.Compiled);

    public SaveFinanceAccountRequestValidator()
    {
        RuleFor(x => x.AccountName)
            .NotEmpty().WithMessage("Tên hiển thị tài khoản hoặc két quỹ là bắt buộc.")
            .MaximumLength(150).WithMessage("Tên hiển thị không được vượt quá 150 ký tự.");

        RuleFor(x => x.AccountType)
            .NotEmpty().WithMessage("Loại quỹ là bắt buộc.")
            .Must(IsSupportedAccountType)
            .WithMessage("Loại quỹ chỉ được là Tài khoản ngân hàng, Két sắt hoặc Két quầy.");

        When(x => IsAccountType(x.AccountType, FinanceAccountType.Till) ||
                  IsAccountType(x.AccountType, FinanceAccountType.Safe), () =>
        {
            RuleFor(x => x.BranchId)
                .NotNull().WithMessage("Két quầy và két sắt bắt buộc thuộc một chi nhánh.")
                .Must(id => !id.HasValue || id.Value != Guid.Empty)
                .WithMessage("Chi nhánh được chọn không hợp lệ.");
        });

        When(x => IsAccountType(x.AccountType, FinanceAccountType.Bank), () =>
        {
            RuleFor(x => x.BankCode)
                .NotEmpty().WithMessage("Vui lòng chọn ngân hàng.")
                .MaximumLength(30).WithMessage("Mã ngân hàng không được vượt quá 30 ký tự.");

            RuleFor(x => x.BankName)
                .MaximumLength(100).WithMessage("Tên ngân hàng không được vượt quá 100 ký tự.")
                .When(x => !string.IsNullOrWhiteSpace(x.BankName));

            RuleFor(x => x.AccountNumber)
                .NotEmpty().WithMessage("Số tài khoản ngân hàng là bắt buộc.")
                .Must(IsValidAccountNumber)
                .WithMessage("Số tài khoản ngân hàng chỉ được gồm 6 đến 19 chữ số (không chứa chữ cái hoặc ký tự đặc biệt).");

            RuleFor(x => x.AccountHolderName)
                .NotEmpty().WithMessage("Tên chủ tài khoản là bắt buộc.")
                .Must(holder =>
                {
                    var trimmedLength = (holder ?? string.Empty).Trim().Length;
                    return trimmedLength is >= 2 and <= 100;
                })
                .WithMessage("Tên chủ tài khoản phải từ 2 đến 100 ký tự.");

            RuleFor(x => x.BranchId)
                .Must(id => !id.HasValue || id.Value != Guid.Empty)
                .WithMessage("Chi nhánh được chọn không hợp lệ.");
        });
    }

    private static bool IsSupportedAccountType(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        if (!Enum.TryParse<FinanceAccountType>(raw.Trim(), true, out var parsed)) return false;
        return parsed is FinanceAccountType.Till or FinanceAccountType.Safe or FinanceAccountType.Bank;
    }

    private static bool IsAccountType(string? raw, FinanceAccountType target) =>
        !string.IsNullOrWhiteSpace(raw) &&
        Enum.TryParse<FinanceAccountType>(raw.Trim(), true, out var parsed) &&
        parsed == target;

    private static bool IsValidAccountNumber(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var digits = Regex.Replace(raw, @"\s+", string.Empty).Trim();
        return AccountNumberRegex.IsMatch(digits);
    }
}

/// <summary>
/// Kiểm tra đầu vào khi đổi tên hiển thị của két quỹ hoặc tài khoản ngân hàng.
/// </summary>
public sealed class RenameFinanceAccountRequestValidator : AbstractValidator<RenameFinanceAccountRequest>
{
    public RenameFinanceAccountRequestValidator()
    {
        RuleFor(x => x.AccountName)
            .NotEmpty().WithMessage("Tên hiển thị tài khoản hoặc két quỹ là bắt buộc.")
            .MaximumLength(150).WithMessage("Tên hiển thị không được vượt quá 150 ký tự.");
    }
}

/// <summary>
/// Kiểm tra đầu vào khi kết nối API Token SePay cho tài khoản ngân hàng.
/// </summary>
public sealed class ConnectSepayRequestValidator : AbstractValidator<ConnectSepayRequest>
{
    public ConnectSepayRequestValidator()
    {
        RuleFor(x => x.ApiToken)
            .NotEmpty().WithMessage("Mã kết nối SePay là bắt buộc.")
            .MaximumLength(500).WithMessage("Mã kết nối SePay không được vượt quá 500 ký tự.");
    }
}
