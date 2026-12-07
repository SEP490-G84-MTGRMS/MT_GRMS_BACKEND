using System.Text.RegularExpressions;
using FluentValidation;
using MT_GRMS.Application.Debt.Dtos;

namespace MT_GRMS.Application.Debt;

/// <summary>
/// Bộ quy tắc kiểm duyệt đầu vào (FluentValidation) cho Khách hàng và Thu nợ,
/// khớp 1-1 với độ dài cột DB trên Customers &amp; CashbookEntries.
/// </summary>
internal static class CustomerValidationRules
{
    internal static readonly Regex VnPhoneRegex =
        new(@"^(0|\+84)[35789]\d{8}$", RegexOptions.Compiled);

    internal static readonly Regex EmailRegex =
        new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.Compiled);

    internal static readonly Dictionary<string, string> CanonicalTiers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Standard"] = "Standard",
        ["Silver"] = "Silver",
        ["Gold"] = "Gold",
        ["Platinum"] = "Platinum",
        ["VIP"] = "VIP",
        ["Bronze"] = "Bronze",
        ["Diamond"] = "Diamond"
    };

    internal static bool IsSafeText(string? value)
        => string.IsNullOrEmpty(value) || (!value.Contains('<') && !value.Contains('>'));

    internal static bool IsValidTier(string? value)
        => string.IsNullOrWhiteSpace(value)
           || (value.Trim().Length <= 30 && CanonicalTiers.ContainsKey(value.Trim()));
}

public sealed class RepayDebtRequestValidator : AbstractValidator<RepayDebtRequest>
{
    public RepayDebtRequestValidator()
    {
        RuleFor(x => x.CustomerId)
            .NotEmpty().WithMessage("Vui lòng chọn khách hàng cần thu nợ.");

        RuleFor(x => x.PaymentSourceAccountId)
            .NotEmpty().WithMessage("Vui lòng chọn tài khoản quỹ nhận tiền thu nợ.");

        RuleFor(x => x.Amount)
            .GreaterThan(0m).WithMessage("Số tiền thu nợ phải lớn hơn 0.");

        RuleFor(x => x.ReferenceCode)
            .MaximumLength(100).WithMessage("Mã chứng từ không được vượt quá 100 ký tự.")
            .When(x => !string.IsNullOrWhiteSpace(x.ReferenceCode));

        RuleFor(x => x.Notes)
            .MaximumLength(500).WithMessage("Ghi chú phiếu thu không được vượt quá 500 ký tự.")
            .When(x => !string.IsNullOrWhiteSpace(x.Notes));
    }
}

public sealed class CreateCustomerRequestValidator : AbstractValidator<CreateCustomerRequest>
{
    public CreateCustomerRequestValidator()
    {
        RuleFor(x => x.FullName)
            .NotEmpty().WithMessage("Tên khách hàng không được để trống.")
            .Must(CustomerValidationRules.IsSafeText).WithMessage("Tên khách hàng không được chứa ký tự đặc biệt < hoặc >.")
            .Must(v => !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= 100)
            .WithMessage("Tên khách hàng không hợp lệ (tối đa 100 ký tự).");

        RuleFor(x => x.PhoneNumber)
            .NotEmpty().WithMessage("Số điện thoại không được để trống.")
            .Must(v => !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= 20 && CustomerValidationRules.VnPhoneRegex.IsMatch(v.Trim()))
            .WithMessage("Số điện thoại Việt Nam không đúng định dạng (10 chữ số, bắt đầu 03/05/07/08/09).");

        RuleFor(x => x.Email)
            .Must(v => v!.Trim().Length <= 100 && CustomerValidationRules.EmailRegex.IsMatch(v.Trim()))
            .WithMessage("Địa chỉ email không hợp lệ.")
            .When(x => !string.IsNullOrWhiteSpace(x.Email));

        RuleFor(x => x.Address)
            .Must(CustomerValidationRules.IsSafeText).WithMessage("Địa chỉ không được chứa ký tự đặc biệt < hoặc >.")
            .Must(v => v!.Trim().Length <= 255).WithMessage("Địa chỉ không được vượt quá 255 ký tự.")
            .When(x => !string.IsNullOrWhiteSpace(x.Address));

        RuleFor(x => x.MembershipTier)
            .Must(CustomerValidationRules.IsValidTier).WithMessage("Hạng thành viên không hợp lệ.")
            .When(x => !string.IsNullOrWhiteSpace(x.MembershipTier));
    }
}

public sealed class UpdateCustomerRequestValidator : AbstractValidator<UpdateCustomerRequest>
{
    public UpdateCustomerRequestValidator()
    {
        RuleFor(x => x.FullName)
            .Must(CustomerValidationRules.IsSafeText).WithMessage("Tên khách hàng không được chứa ký tự đặc biệt < hoặc >.")
            .Must(v => !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= 100)
            .WithMessage("Tên khách hàng không hợp lệ (tối đa 100 ký tự).")
            .When(x => x.FullName != null);

        RuleFor(x => x.Email)
            .Must(v => string.IsNullOrWhiteSpace(v) || (v.Trim().Length <= 100 && CustomerValidationRules.EmailRegex.IsMatch(v.Trim())))
            .WithMessage("Địa chỉ email không hợp lệ.")
            .When(x => x.Email != null);

        RuleFor(x => x.Address)
            .Must(CustomerValidationRules.IsSafeText).WithMessage("Địa chỉ không được chứa ký tự đặc biệt < hoặc >.")
            .Must(v => string.IsNullOrWhiteSpace(v) || v.Trim().Length <= 255)
            .WithMessage("Địa chỉ không được vượt quá 255 ký tự.")
            .When(x => x.Address != null);

        RuleFor(x => x.MembershipTier)
            .Must(CustomerValidationRules.IsValidTier).WithMessage("Hạng thành viên không hợp lệ.")
            .When(x => x.MembershipTier != null);
    }
}
