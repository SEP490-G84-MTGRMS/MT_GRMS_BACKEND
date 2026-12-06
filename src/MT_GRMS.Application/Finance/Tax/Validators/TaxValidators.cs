using FluentValidation;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.Tax.Validators;

public sealed class UpdateTaxProfileRequestValidator : AbstractValidator<UpdateTaxProfileRequest>
{
    public UpdateTaxProfileRequestValidator()
    {
        RuleFor(x => x.TaxAuthorityName).MaximumLength(200)
            .WithMessage("Tên cơ quan thuế quản lý không được vượt quá 200 ký tự.");
        RuleFor(x => x.TaxSignerName).MaximumLength(150)
            .WithMessage("Tên người đại diện ký không được vượt quá 150 ký tự.");
        RuleFor(x => x.DefaultInvoiceSymbol)
            .MaximumLength(10)
            .Matches(@"^2C\d{2}[A-Z0-9]{1,6}$")
            .When(x => !string.IsNullOrWhiteSpace(x.DefaultInvoiceSymbol))
            .WithMessage("Ký hiệu hóa đơn hộ kinh doanh phải bắt đầu bằng 2C, hai chữ số năm và chữ ký hiệu (ví dụ: 2C26MMT).");
    }
}

public sealed class UpdatePeriodFilingStatusRequestValidator : AbstractValidator<UpdatePeriodFilingStatusRequest>
{
    public UpdatePeriodFilingStatusRequestValidator()
    {
        RuleFor(x => x.Year).InclusiveBetween(2020, 2100)
            .WithMessage("Năm kê khai thuế phải nằm trong khoảng từ 2020 đến 2100.");
        RuleFor(x => x.Quarter).InclusiveBetween(0, 4)
            .WithMessage("Kỳ kê khai phải là cả năm (0) hoặc từ quý 1 đến quý 4.");
    }
}

public sealed class ExcludeOrderFromTaxRequestValidator : AbstractValidator<ExcludeOrderFromTaxRequest>
{
    public ExcludeOrderFromTaxRequestValidator()
    {
        RuleFor(x => x.Reason)
            .NotEmpty().WithMessage("Vui lòng nhập lý do loại bỏ đơn hàng khỏi sổ doanh thu thuế.")
            .MaximumLength(300).WithMessage("Lý do loại bỏ không được vượt quá 300 ký tự.");
    }
}

public sealed class CreateEInvoiceFromOrderRequestValidator : AbstractValidator<CreateEInvoiceFromOrderRequest>
{
    private static readonly string[] ValidPayments = ["TM", "CK", "TM/CK", "KHAC"];

    public CreateEInvoiceFromOrderRequestValidator()
    {
        RuleFor(x => x.OrderId).NotEmpty()
            .WithMessage("Vui lòng chọn đơn hàng cần lập hóa đơn điện tử.");
        RuleFor(x => x.InvoiceSymbol)
            .MaximumLength(10)
            .Matches(@"^2C\d{2}[A-Z0-9]{1,6}$")
            .When(x => !string.IsNullOrWhiteSpace(x.InvoiceSymbol))
            .WithMessage("Ký hiệu hóa đơn hộ kinh doanh phải bắt đầu bằng 2C, hai chữ số năm và chữ ký hiệu (ví dụ: 2C26MMT).");
        RuleFor(x => x.PaymentMethod)
            .Must(m => ValidPayments.Contains(m!.Trim().ToUpperInvariant()))
            .When(x => !string.IsNullOrWhiteSpace(x.PaymentMethod))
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

public sealed class UpdateEInvoiceBuyerRequestValidator : AbstractValidator<UpdateEInvoiceBuyerRequest>
{
    private static readonly string[] ValidPayments = ["TM", "CK", "TM/CK", "KHAC"];

    public UpdateEInvoiceBuyerRequestValidator()
    {
        RuleFor(x => x.InvoiceSymbol)
            .MaximumLength(10)
            .Matches(@"^2C\d{2}[A-Z0-9]{1,6}$")
            .When(x => !string.IsNullOrWhiteSpace(x.InvoiceSymbol))
            .WithMessage("Ký hiệu hóa đơn hộ kinh doanh phải bắt đầu bằng 2C, hai chữ số năm và chữ ký hiệu (ví dụ: 2C26MMT).");
        RuleFor(x => x.PaymentMethod)
            .Must(m => ValidPayments.Contains(m!.Trim().ToUpperInvariant()))
            .When(x => !string.IsNullOrWhiteSpace(x.PaymentMethod))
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

public sealed class CreateAdjustmentEInvoiceRequestValidator : AbstractValidator<CreateAdjustmentEInvoiceRequest>
{
    private static readonly string[] ValidPayments = ["TM", "CK", "TM/CK", "KHAC"];

    public CreateAdjustmentEInvoiceRequestValidator()
    {
        RuleFor(x => x.OriginalInvoiceId).NotEmpty()
            .WithMessage("Vui lòng chọn hóa đơn gốc cần điều chỉnh.");
        RuleFor(x => x.AdjustmentReason)
            .NotEmpty().WithMessage("Vui lòng nhập lý do điều chỉnh hóa đơn.")
            .MaximumLength(500).WithMessage("Lý do điều chỉnh không được vượt quá 500 ký tự.");
        RuleFor(x => x.Amount).Equal(0m)
            .When(x => x.AdjustmentType == EInvoiceAdjustmentType.Info)
            .WithMessage("Hóa đơn điều chỉnh thông tin bắt buộc có số tiền bằng 0 đồng.");
        RuleFor(x => x.Amount).GreaterThan(0m)
            .When(x => x.AdjustmentType is EInvoiceAdjustmentType.Increase or EInvoiceAdjustmentType.Decrease)
            .WithMessage("Số tiền điều chỉnh tăng hoặc giảm phải lớn hơn 0 đồng.");
        RuleFor(x => x.PaymentMethod)
            .Must(m => ValidPayments.Contains(m!.Trim().ToUpperInvariant()))
            .When(x => !string.IsNullOrWhiteSpace(x.PaymentMethod))
            .WithMessage("Hình thức thanh toán chỉ chấp nhận Tiền mặt, Chuyển khoản, Tiền mặt và Chuyển khoản hoặc Khác.");
    }
}

public sealed class MarkEInvoicesSubmittedRequestValidator : AbstractValidator<MarkEInvoicesSubmittedRequest>
{
    public MarkEInvoicesSubmittedRequestValidator()
    {
        RuleFor(x => x.Items).NotEmpty()
            .WithMessage("Vui lòng chọn ít nhất một hóa đơn điện tử để xác nhận đã nộp.");
        RuleForEach(x => x.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.Id).NotEmpty()
                .WithMessage("Mã hóa đơn cần xác nhận đã nộp không hợp lệ.");
            item.RuleFor(i => i.InvoiceNumber)
                .Matches(@"^\d{1,8}$")
                .When(i => !string.IsNullOrWhiteSpace(i.InvoiceNumber))
                .WithMessage("Số hóa đơn chỉ được gồm từ 1 đến 8 chữ số (ví dụ: 00000123).");
        });
    }
}
