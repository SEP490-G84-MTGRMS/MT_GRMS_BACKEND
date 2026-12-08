using System.Text.RegularExpressions;
using FluentValidation;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Tax.Validators;

/// <summary>Helper dùng chung để kích hoạt FluentValidation trong tầng Service Thuế &amp; HĐĐT.</summary>
internal static class TaxRequestValidation
{
    public static async Task EnsureValidAsync<T>(
        IValidator<T> validator,
        T request,
        CancellationToken cancellationToken)
    {
        var result = await validator.ValidateAsync(request, cancellationToken);
        if (result.IsValid) return;

        var first = result.Errors[0];
        var errorCode = string.IsNullOrWhiteSpace(first.ErrorCode)
            || first.ErrorCode.EndsWith("Validator", StringComparison.Ordinal)
            ? "VALIDATION_ERROR"
            : first.ErrorCode;
        throw new BusinessException(errorCode, first.ErrorMessage);
    }
}

/// <summary>Validator dùng chung cho bộ thông tin người mua và phương thức thanh toán trên mọi Request HĐĐT.</summary>
internal sealed class BuyerInvoiceRequestValidator : AbstractValidator<IBuyerInvoiceRequest>
{
    private static readonly string[] ValidPayments = ["TM", "CK", "TM/CK", "KHAC"];

    public BuyerInvoiceRequestValidator()
    {
        RuleFor(x => x.PaymentMethod)
            .Must(m => ValidPayments.Contains(m!.Trim().ToUpperInvariant()))
            .When(x => !string.IsNullOrWhiteSpace(x.PaymentMethod))
            .WithErrorCode("INVALID_PAYMENT_METHOD")
            .WithMessage("Hình thức thanh toán chỉ chấp nhận Tiền mặt, Chuyển khoản, Tiền mặt và Chuyển khoản hoặc Khác.");
        RuleFor(x => x.BuyerName).MaximumLength(200).WithMessage("Tên người mua không được vượt quá 200 ký tự.");
        RuleFor(x => x.BuyerLegalName).MaximumLength(200).WithMessage("Tên đơn vị mua hàng không được vượt quá 200 ký tự.");
        RuleFor(x => x.BuyerTaxCode).MaximumLength(20).WithMessage("Mã số thuế bên mua không được vượt quá 20 ký tự.");
        RuleFor(x => x.BuyerNationalId).MaximumLength(20).WithMessage("Số căn cước công dân không được vượt quá 20 ký tự.");
        RuleFor(x => x.BuyerAddress).MaximumLength(400).WithMessage("Địa chỉ người mua không được vượt quá 400 ký tự.");
        RuleFor(x => x.BuyerEmail).MaximumLength(150).WithMessage("Thư điện tử người mua không được vượt quá 150 ký tự.");
        RuleFor(x => x.BuyerPhone).MaximumLength(20).WithMessage("Số điện thoại người mua không được vượt quá 20 ký tự.");
        RuleFor(x => x.BuyerCode).MaximumLength(50).WithMessage("Mã khách hàng không được vượt quá 50 ký tự.");
    }
}

public sealed class UpdateTaxProfileRequestValidator : AbstractValidator<UpdateTaxProfileRequest>
{
    public UpdateTaxProfileRequestValidator()
    {
        RuleFor(x => x.TaxCode)
            .MaximumLength(50)
            .WithMessage("Mã số thuế không được vượt quá 50 ký tự.")
            .Must(s => Regex.IsMatch(s!.Trim(), @"^(\d{10}(-\d{3})?|\d{12}|\d{13})$"))
            .When(x => !string.IsNullOrWhiteSpace(x.TaxCode))
            .WithMessage("Mã số thuế phải gồm 10, 12 (CCCD) hoặc 13 chữ số (có thể kèm hậu tố -001).");
        RuleFor(x => x.TaxAuthorityName).MaximumLength(200)
            .WithMessage("Tên cơ quan thuế quản lý không được vượt quá 200 ký tự.");
        RuleFor(x => x.TaxSignerName).MaximumLength(150)
            .WithMessage("Tên người đại diện ký không được vượt quá 150 ký tự.");
        RuleFor(x => x.DefaultInvoiceSymbol)
            .Must(s => s!.Trim().Length <= 10 && Regex.IsMatch(s.Trim(), @"^2C\d{2}[A-Z0-9]{1,6}$", RegexOptions.IgnoreCase))
            .When(x => !string.IsNullOrWhiteSpace(x.DefaultInvoiceSymbol))
            .WithMessage("Ký hiệu hóa đơn hộ kinh doanh phải bắt đầu bằng 2C, hai chữ số năm và chữ ký hiệu (ví dụ: 2C26MMT).");
    }
}

public sealed class UpdatePeriodFilingStatusRequestValidator : AbstractValidator<UpdatePeriodFilingStatusRequest>
{
    public UpdatePeriodFilingStatusRequestValidator()
    {
        RuleFor(x => x.Year).InclusiveBetween(2020, 2100)
            .WithErrorCode("INVALID_TAX_PERIOD")
            .WithMessage("Năm kê khai thuế phải nằm trong khoảng từ 2020 đến 2100.");
        RuleFor(x => x.Quarter).InclusiveBetween(0, 4)
            .WithErrorCode("INVALID_TAX_PERIOD")
            .WithMessage("Kỳ kê khai phải là cả năm (0) hoặc từ quý 1 đến quý 4.");
        RuleFor(x => x.Status).IsInEnum()
            .WithMessage("Trạng thái kê khai thuế không hợp lệ.");
    }
}

public sealed class ExcludeOrderFromTaxRequestValidator : AbstractValidator<ExcludeOrderFromTaxRequest>
{
    public ExcludeOrderFromTaxRequestValidator()
    {
        RuleFor(x => x.Reason)
            .NotEmpty()
            .WithErrorCode("EXCLUDE_REASON_REQUIRED")
            .WithMessage("Vui lòng nhập lý do loại bỏ đơn hàng khỏi sổ doanh thu thuế.")
            .MaximumLength(300)
            .WithMessage("Lý do loại bỏ không được vượt quá 300 ký tự.");
    }
}

public sealed class CreateEInvoiceFromOrderRequestValidator : AbstractValidator<CreateEInvoiceFromOrderRequest>
{
    public CreateEInvoiceFromOrderRequestValidator()
    {
        RuleFor(x => x.OrderId).NotEmpty()
            .WithMessage("Vui lòng chọn đơn hàng cần lập hóa đơn điện tử.");
        RuleFor(x => x.InvoiceSymbol)
            .Must(s => s!.Trim().Length <= 10 && Regex.IsMatch(s.Trim(), @"^2C\d{2}[A-Z0-9]{1,6}$", RegexOptions.IgnoreCase))
            .When(x => !string.IsNullOrWhiteSpace(x.InvoiceSymbol))
            .WithMessage("Ký hiệu hóa đơn hộ kinh doanh phải bắt đầu bằng 2C, hai chữ số năm và chữ ký hiệu (ví dụ: 2C26MMT).");
        RuleFor(x => x.BuyerType).IsInEnum()
            .WithMessage("Loại người mua hóa đơn không hợp lệ.");
        Include(new BuyerInvoiceRequestValidator());
    }
}

public sealed class UpdateEInvoiceBuyerRequestValidator : AbstractValidator<UpdateEInvoiceBuyerRequest>
{
    public UpdateEInvoiceBuyerRequestValidator()
    {
        RuleFor(x => x.InvoiceSymbol)
            .Must(s => s!.Trim().Length <= 10 && Regex.IsMatch(s.Trim(), @"^2C\d{2}[A-Z0-9]{1,6}$", RegexOptions.IgnoreCase))
            .When(x => !string.IsNullOrWhiteSpace(x.InvoiceSymbol))
            .WithMessage("Ký hiệu hóa đơn hộ kinh doanh phải bắt đầu bằng 2C, hai chữ số năm và chữ ký hiệu (ví dụ: 2C26MMT).");
        RuleFor(x => x.BuyerType).IsInEnum()
            .WithMessage("Loại người mua hóa đơn không hợp lệ.");
        Include(new BuyerInvoiceRequestValidator());
    }
}

public sealed class CreateAdjustmentEInvoiceRequestValidator : AbstractValidator<CreateAdjustmentEInvoiceRequest>
{
    public CreateAdjustmentEInvoiceRequestValidator()
    {
        RuleFor(x => x.OriginalInvoiceId).NotEmpty()
            .WithMessage("Vui lòng chọn hóa đơn gốc cần điều chỉnh.");
        RuleFor(x => x.AdjustmentType).IsInEnum()
            .WithMessage("Loại điều chỉnh hóa đơn không hợp lệ.");
        RuleFor(x => x.BuyerType).IsInEnum()
            .When(x => x.BuyerType.HasValue)
            .WithMessage("Loại người mua hóa đơn không hợp lệ.");
        RuleFor(x => x.AdjustmentReason)
            .NotEmpty()
            .WithErrorCode("ADJUSTMENT_REASON_REQUIRED")
            .WithMessage("Vui lòng nhập lý do điều chỉnh hóa đơn.")
            .MaximumLength(500)
            .WithMessage("Lý do điều chỉnh không được vượt quá 500 ký tự.");
        RuleFor(x => x.Amount).Equal(0m)
            .When(x => x.AdjustmentType == EInvoiceAdjustmentType.Info)
            .WithErrorCode("INVALID_INFO_ADJUSTMENT_AMOUNT")
            .WithMessage("Hóa đơn điều chỉnh thông tin không thay đổi số tiền nên giá trị bắt buộc bằng 0 đồng.");
        RuleFor(x => x.Amount).GreaterThan(0m)
            .When(x => x.AdjustmentType is EInvoiceAdjustmentType.Increase or EInvoiceAdjustmentType.Decrease)
            .WithErrorCode("INVALID_AMOUNT")
            .WithMessage("Số tiền điều chỉnh tăng hoặc giảm phải lớn hơn 0 đồng.");
        RuleFor(x => x.Amount).LessThanOrEqualTo(9_999_999_999_999m)
            .When(x => x.AdjustmentType is EInvoiceAdjustmentType.Increase or EInvoiceAdjustmentType.Decrease)
            .WithErrorCode("AMOUNT_TOO_LARGE")
            .WithMessage("Số tiền điều chỉnh không được vượt quá 9.999.999.999.999 đồng.");
        Include(new BuyerInvoiceRequestValidator());
    }
}

public sealed class MarkEInvoicesSubmittedRequestValidator : AbstractValidator<MarkEInvoicesSubmittedRequest>
{
    public MarkEInvoicesSubmittedRequestValidator()
    {
        RuleFor(x => x.Items).NotEmpty()
            .WithErrorCode("ITEMS_REQUIRED")
            .WithMessage("Vui lòng chọn ít nhất một hóa đơn điện tử để xác nhận đã nộp.");
        RuleForEach(x => x.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.Id).NotEmpty()
                .WithMessage("Mã hóa đơn cần xác nhận đã nộp không hợp lệ.");
            item.RuleFor(i => i.InvoiceNumber)
                .Must(n => Regex.IsMatch(n!.Trim(), @"^\d{1,8}$"))
                .When(i => !string.IsNullOrWhiteSpace(i.InvoiceNumber))
                .WithErrorCode("INVALID_INVOICE_NUMBER")
                .WithMessage("Số hóa đơn chỉ được gồm từ 1 đến 8 chữ số (ví dụ: 00000123).");
        });
    }
}
