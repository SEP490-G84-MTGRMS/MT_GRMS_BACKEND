using MT_GRMS.Domain.Common;
using FluentValidation;
using MT_GRMS.Application.Suppliers.Dtos;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.Suppliers.Validators;

public class CreateSupplierCommandValidator : AbstractValidator<CreateSupplierCommand>
{
    /// <summary>Khai báo các điều kiện hợp lệ cho dữ liệu thêm mới NCC.</summary>
    public CreateSupplierCommandValidator()
    {
        RuleFor(x => x.BranchId).NotEmpty().WithMessage("Vui lòng chọn chi nhánh cho nhà cung cấp.");
        RuleFor(x => x.TradeName).MaximumLength(255);

        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Tên nhà cung cấp không được để trống.")
            .Must(x => !string.IsNullOrWhiteSpace(x)).WithMessage("Tên nhà cung cấp không được chỉ chứa khoảng trắng.")
            .MaximumLength(200).WithMessage("Tên nhà cung cấp tối đa 200 ký tự.");

        RuleFor(x => x.Code).MaximumLength(50);
        RuleFor(x => x.ContactPerson).MaximumLength(150);
        RuleFor(x => x.Address).MaximumLength(300);
        RuleFor(x => x.Notes).MaximumLength(500);
        RuleFor(x => x.BankName).MaximumLength(100);
        RuleFor(x => x.BankAccountNumber).MaximumLength(50);
        RuleFor(x => x.BankAccountHolder).MaximumLength(150);

        RuleFor(x => x.Phone)
            .NotEmpty().WithMessage("Số điện thoại không được để trống.")
            .Must(x => !string.IsNullOrWhiteSpace(x)).WithMessage("Số điện thoại không được chỉ chứa khoảng trắng.")
            .Must(VietnamPhoneNumber.IsValid).WithMessage(VietnamPhoneNumber.ErrorMessage);

        RuleFor(x => x.Status)
            .IsInEnum().WithMessage("Trạng thái nhà cung cấp không hợp lệ.");

        // Email không bắt buộc; kiểm tra giá trị đã bỏ khoảng trắng giống dữ liệu được lưu.
        RuleFor(x => x.Email)
            .Cascade(CascadeMode.Stop)
            .Must(email => string.IsNullOrWhiteSpace(email) || email.Trim().Length <= 150)
            .WithMessage("Email tối đa 150 ký tự.")
            .Must(email => string.IsNullOrWhiteSpace(email) ||
                System.Text.RegularExpressions.Regex.IsMatch(email.Trim(), @"^[^\s@]+@[^\s@]+\.[^\s@]+$"))
            .WithMessage("Địa chỉ email không hợp lệ.");

        When(x => !string.IsNullOrWhiteSpace(x.TaxCode), () =>
        {
            RuleFor(x => x.TaxCode)
                .Matches(@"^[0-9]{10}(-[0-9]{3})?$|^[0-9]{13}$").WithMessage("Mã số thuế phải đúng định dạng 10 hoặc 13 chữ số.")
                .MaximumLength(50).WithMessage("Mã số thuế tối đa 50 ký tự.");
        });


    }
}

public class UpdateBasicSupplierCommandValidator : AbstractValidator<UpdateBasicSupplierCommand>
{
    /// <summary>Khai báo các điều kiện hợp lệ khi sửa thông tin cơ bản NCC.</summary>
    public UpdateBasicSupplierCommandValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Tên nhà cung cấp không được để trống.")
            .Must(x => !string.IsNullOrWhiteSpace(x)).WithMessage("Tên nhà cung cấp không được chỉ chứa khoảng trắng.")
            .MaximumLength(200).WithMessage("Tên nhà cung cấp tối đa 200 ký tự.");

        RuleFor(x => x.Phone)
            .NotEmpty().WithMessage("Số điện thoại không được để trống.")
            .Must(x => !string.IsNullOrWhiteSpace(x)).WithMessage("Số điện thoại không được chỉ chứa khoảng trắng.")
            .Must(VietnamPhoneNumber.IsValid).WithMessage(VietnamPhoneNumber.ErrorMessage);

        RuleFor(x => x.Status)
            .IsInEnum().WithMessage("Trạng thái nhà cung cấp không hợp lệ.");

        When(x => !string.IsNullOrWhiteSpace(x.ContactPerson), () =>
        {
            RuleFor(x => x.ContactPerson)
                .MaximumLength(100).WithMessage("Người liên hệ tối đa 100 ký tự.");
        });

        When(x => !string.IsNullOrWhiteSpace(x.TaxCode), () =>
        {
            RuleFor(x => x.TaxCode)
                .Matches(@"^[0-9]{10}(-[0-9]{3})?$|^[0-9]{13}$").WithMessage("Mã số thuế phải đúng định dạng 10 hoặc 13 chữ số.")
                .MaximumLength(50).WithMessage("Mã số thuế tối đa 50 ký tự.");
        });

        When(x => !string.IsNullOrWhiteSpace(x.Address), () =>
        {
            RuleFor(x => x.Address)
                .MaximumLength(300).WithMessage("Địa chỉ không vượt quá 300 ký tự.");
        });

        // Email không bắt buộc; kiểm tra giá trị đã bỏ khoảng trắng giống dữ liệu được lưu.
        RuleFor(x => x.Email)
            .Cascade(CascadeMode.Stop)
            .Must(email => string.IsNullOrWhiteSpace(email) || email.Trim().Length <= 150)
            .WithMessage("Email tối đa 150 ký tự.")
            .Must(email => string.IsNullOrWhiteSpace(email) ||
                System.Text.RegularExpressions.Regex.IsMatch(email.Trim(), @"^[^\s@]+@[^\s@]+\.[^\s@]+$"))
            .WithMessage("Địa chỉ email không hợp lệ.");

        When(x => !string.IsNullOrWhiteSpace(x.Notes), () =>
        {
            RuleFor(x => x.Notes)
                .MaximumLength(500).WithMessage("Ghi chú không vượt quá 500 ký tự.");
        });
    }
}

public class UpdateSupplierBankCommandValidator : AbstractValidator<UpdateSupplierBankCommand>
{
    /// <summary>Kiểm tra bộ thông tin ngân hàng: nếu có nhập thì các trường liên quan phải đầy đủ và hợp lệ.</summary>
    public UpdateSupplierBankCommandValidator()
    {
        When(x => !string.IsNullOrWhiteSpace(x.BankName) || !string.IsNullOrWhiteSpace(x.BankAccountNumber) || !string.IsNullOrWhiteSpace(x.BankAccountHolder), () =>
        {
            RuleFor(x => x.BankName)
                .NotEmpty().WithMessage("Vui lòng chọn hoặc nhập tên ngân hàng.")
                .MaximumLength(100).WithMessage("Tên ngân hàng tối đa 100 ký tự.");

            RuleFor(x => x.BankAccountNumber)
                .NotEmpty().WithMessage("Vui lòng nhập số tài khoản ngân hàng.")
                .Matches(@"^[0-9]+$").WithMessage("Số tài khoản ngân hàng chỉ được chứa chữ số.")
                .MaximumLength(50).WithMessage("Số tài khoản tối đa 50 ký tự.");

            RuleFor(x => x.BankAccountHolder)
                .NotEmpty().WithMessage("Vui lòng nhập tên chủ tài khoản.")
                .MaximumLength(100).WithMessage("Tên chủ tài khoản tối đa 100 ký tự.");
        });
    }
}

public class UpdateSupplierVatCommandValidator : AbstractValidator<UpdateSupplierVatCommand>
{
    /// <summary>Kiểm tra bộ thông tin hóa đơn VAT khi người dùng nhập dữ liệu hóa đơn.</summary>
    public UpdateSupplierVatCommandValidator()
    {
        When(x => !string.IsNullOrWhiteSpace(x.CompanyName) || !string.IsNullOrWhiteSpace(x.TaxCode) || !string.IsNullOrWhiteSpace(x.InvoiceAddress), () =>
        {
            RuleFor(x => x.CompanyName)
                .NotEmpty().WithMessage("Tên công ty xuất hóa đơn không được để trống.")
                .MaximumLength(200).WithMessage("Tên công ty tối đa 200 ký tự.");

            RuleFor(x => x.TaxCode)
                .NotEmpty().WithMessage("Mã số thuế không được để trống.")
                .Matches(@"^[0-9]{10}(-[0-9]{3})?$|^[0-9]{13}$").WithMessage("Mã số thuế phải đúng định dạng 10 hoặc 13 chữ số.");

            When(x => !string.IsNullOrWhiteSpace(x.InvoiceAddress), () =>
            {
                RuleFor(x => x.InvoiceAddress)
                    .MaximumLength(300).WithMessage("Địa chỉ xuất hóa đơn tối đa 300 ký tự.");
            });
        });
    }
}

public class UpdateSupplierCommandValidator : AbstractValidator<UpdateSupplierCommand>
{
    /// <summary>Kiểm tra dữ liệu của API cập nhật đầy đủ NCC.</summary>
    public UpdateSupplierCommandValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Tên nhà cung cấp không được để trống.")
            .Must(x => !string.IsNullOrWhiteSpace(x)).WithMessage("Tên nhà cung cấp không được chỉ chứa khoảng trắng.")
            .MaximumLength(200).WithMessage("Tên nhà cung cấp tối đa 200 ký tự.");

        RuleFor(x => x.Phone)
            .NotEmpty().WithMessage("Số điện thoại không được để trống.")
            .Must(x => !string.IsNullOrWhiteSpace(x)).WithMessage("Số điện thoại không được chỉ chứa khoảng trắng.")
            .Must(VietnamPhoneNumber.IsValid).WithMessage(VietnamPhoneNumber.ErrorMessage);

        When(x => x.Status.HasValue, () =>
        {
            RuleFor(x => x.Status!.Value)
                .IsInEnum().WithMessage("Trạng thái nhà cung cấp không hợp lệ.");
        });

        // Email không bắt buộc; kiểm tra giá trị đã bỏ khoảng trắng giống dữ liệu được lưu.
        RuleFor(x => x.Email)
            .Cascade(CascadeMode.Stop)
            .Must(email => string.IsNullOrWhiteSpace(email) || email.Trim().Length <= 150)
            .WithMessage("Email tối đa 150 ký tự.")
            .Must(email => string.IsNullOrWhiteSpace(email) ||
                System.Text.RegularExpressions.Regex.IsMatch(email.Trim(), @"^[^\s@]+@[^\s@]+\.[^\s@]+$"))
            .WithMessage("Địa chỉ email không hợp lệ.");


    }
}

public class RecordAPTransactionCommandValidator : AbstractValidator<RecordAPTransactionCommand>
{
    private static readonly string[] AllowedPaymentMethods = ["CASH", "BANK_TRANSFER", "OTHER"];

    /// <summary>Kiểm tra tiền, chiều giao dịch, chứng từ và quỹ nguồn khớp hình thức thanh toán.</summary>
    public RecordAPTransactionCommandValidator()
    {
        RuleFor(x => x.SupplierId)
            .NotEmpty().WithMessage("ID nhà cung cấp không được để trống.");

        RuleFor(x => x.DocNo)
            .MaximumLength(100).WithMessage("Mã chứng từ tối đa 100 ký tự.");

        RuleFor(x => x.DocNo)
            .NotEmpty().WithMessage("Mã chứng từ không được để trống.")
            .When(x => x.DocType != APDocType.PaymentVoucher);

        RuleFor(x => x.Amount)
            .GreaterThan(0).WithMessage("Số tiền giao dịch phải lớn hơn 0.");

        RuleFor(x => x.Direction)
            .Must(d => d == 1 || d == -1).WithMessage("Chiều biến động công nợ chỉ có thể là +1 (tăng nợ) hoặc -1 (giảm nợ).");

        RuleFor(x => x.PaymentMethod)
            .MaximumLength(30).WithMessage("Hình thức thanh toán tối đa 30 ký tự.")
            .Must(m => string.IsNullOrWhiteSpace(m) || AllowedPaymentMethods.Contains(m.Trim().ToUpperInvariant()))
            .WithMessage("Hình thức thanh toán phải là CASH, BANK_TRANSFER hoặc OTHER.");

        RuleFor(x => x.ReferenceNo)
            .MaximumLength(100).WithMessage("Số tham chiếu tối đa 100 ký tự.");

        RuleFor(x => x.Description)
            .MaximumLength(500).WithMessage("Diễn giải tối đa 500 ký tự.");

        // Thanh toán CASH/BANK_TRANSFER phải chọn tài khoản quỹ để sinh phiếu chi sổ quỹ
        When(x =>
                x.DocType == APDocType.PaymentVoucher &&
                x.Direction == -1 &&
                !string.IsNullOrWhiteSpace(x.PaymentMethod) &&
                (x.PaymentMethod.Trim().Equals("CASH", StringComparison.OrdinalIgnoreCase) ||
                 x.PaymentMethod.Trim().Equals("BANK_TRANSFER", StringComparison.OrdinalIgnoreCase)),
            () =>
            {
                RuleFor(x => x.PaymentSourceAccountId)
                    .NotEmpty()
                    .WithMessage("Vui lòng chọn tài khoản quỹ nguồn để xuất chi thanh toán NCC.");

                RuleFor(x => x.PaymentSourceType)
                    .NotNull()
                    .WithMessage("Loại tài khoản quỹ nguồn không được để trống.");

                RuleFor(x => x)
                    .Must(x =>
                    {
                        if (!x.PaymentSourceType.HasValue) return true;
                        var method = x.PaymentMethod!.Trim().ToUpperInvariant();
                        var type = x.PaymentSourceType.Value;
                        if (method == "CASH")
                            return type is FinanceAccountType.Till or FinanceAccountType.Safe;
                        if (method == "BANK_TRANSFER")
                            return type == FinanceAccountType.Bank;
                        return true;
                    })
                    .WithMessage("Hình thức thanh toán không khớp loại tài khoản quỹ (CASH → Till/Safe, BANK_TRANSFER → Bank).");
            });
    }
}


public class SupplierQueryFilterValidator : AbstractValidator<SupplierQueryFilter>
{
    /// <summary>Kiểm tra phân trang, enum và từ chối các bộ lọc sản phẩm/danh mục chưa được hỗ trợ.</summary>
    public SupplierQueryFilterValidator()
    {
        RuleFor(x => x.PageIndex).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
        RuleFor(x => x.Status).IsInEnum().When(x => x.Status.HasValue);
        RuleFor(x => x).Must(x => x.CategoryId == null && string.IsNullOrWhiteSpace(x.Category)
            && (x.ProductIds == null || x.ProductIds.Count == 0))
            .WithMessage("Danh sách nhà cung cấp không hỗ trợ lọc theo sản phẩm hoặc danh mục.");
    }
}
