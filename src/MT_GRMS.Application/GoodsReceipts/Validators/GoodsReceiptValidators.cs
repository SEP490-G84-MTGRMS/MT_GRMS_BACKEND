using System;
using FluentValidation;
using MT_GRMS.Application.GoodsReceipts.Dtos;

namespace MT_GRMS.Application.GoodsReceipts.Validators;

/// <summary>Kiểm tra dữ liệu đầu vào cho từng dòng hàng hóa trong phiếu nhập.</summary>
public class CreateGoodsReceiptLineRequestValidator : AbstractValidator<CreateGoodsReceiptLineRequest>
{
    public CreateGoodsReceiptLineRequestValidator()
    {
        RuleFor(x => x.ProductId)
            .NotEmpty().WithMessage("Thiếu mã sản phẩm trên dòng hàng.");

        RuleFor(x => x.ReceivedQty)
            .GreaterThan(0m).WithMessage("Số lượng thực nhận phải lớn hơn 0.");

        RuleFor(x => x.UnitPrice)
            .GreaterThanOrEqualTo(0m).WithMessage("Đơn giá nhập không được âm.");

        RuleFor(x => x.DiscountAmount)
            .GreaterThanOrEqualTo(0m).WithMessage("Giảm giá dòng hàng không được âm.")
            .LessThanOrEqualTo(x => x.ReceivedQty * x.UnitPrice)
            .WithMessage("Giảm giá dòng hàng không được lớn hơn thành tiền trước giảm giá.");

        RuleFor(x => x.BatchCode)
            .MaximumLength(100).WithMessage("Mã lô hàng tối đa 100 ký tự.")
            .When(x => !string.IsNullOrWhiteSpace(x.BatchCode));

        RuleFor(x => x.ExpiryDate)
            .Must(exp => exp!.Value.Date >= DateTime.UtcNow.AddHours(7).Date)
            .WithMessage(x => string.IsNullOrWhiteSpace(x.BatchCode)
                ? "Hạn sử dụng không được nằm trong quá khứ."
                : $"Lô {x.BatchCode.Trim()} có hạn sử dụng ở trong quá khứ, không thể nhập kho.")
            .When(x => x.ExpiryDate.HasValue);

        RuleFor(x => x.Note)
            .MaximumLength(500).WithMessage("Ghi chú dòng hàng tối đa 500 ký tự.")
            .When(x => !string.IsNullOrWhiteSpace(x.Note));
    }
}

/// <summary>Kiểm tra dữ liệu đầu vào khi tạo mới phiếu nhập hàng.</summary>
public class CreateGoodsReceiptRequestValidator : AbstractValidator<CreateGoodsReceiptRequest>
{
    public CreateGoodsReceiptRequestValidator()
    {
        RuleFor(x => x.BranchId)
            .NotEmpty().WithMessage("Vui lòng chọn chi nhánh nhập hàng.");

        RuleFor(x => x.SupplierId)
            .NotEmpty().WithMessage("Vui lòng chọn nhà cung cấp.");

        RuleFor(x => x.DiscountAmount)
            .GreaterThanOrEqualTo(0m).WithMessage("Giảm giá toàn phiếu không được âm.");

        RuleFor(x => x.PaidAmount)
            .GreaterThanOrEqualTo(0m).WithMessage("Số tiền thanh toán ngay không được âm.");

        RuleFor(x => x.InvoiceNo)
            .MaximumLength(100).WithMessage("Số hóa đơn NCC tối đa 100 ký tự.")
            .When(x => !string.IsNullOrWhiteSpace(x.InvoiceNo));

        RuleFor(x => x.Note)
            .MaximumLength(1000).WithMessage("Ghi chú phiếu nhập tối đa 1000 ký tự.")
            .When(x => !string.IsNullOrWhiteSpace(x.Note));

        RuleFor(x => x.Lines)
            .NotEmpty().WithMessage("Phiếu nhập phải có ít nhất 1 mặt hàng.");

        RuleForEach(x => x.Lines)
            .SetValidator(new CreateGoodsReceiptLineRequestValidator());
    }
}

/// <summary>Kiểm tra dữ liệu đầu vào khi cập nhật phiếu nhập nháp.</summary>
public class UpdateDraftGoodsReceiptRequestValidator : AbstractValidator<UpdateDraftGoodsReceiptRequest>
{
    public UpdateDraftGoodsReceiptRequestValidator()
    {
        Include(new CreateGoodsReceiptRequestValidator());
    }
}

/// <summary>Kiểm tra dữ liệu đầu vào khi hủy phiếu nhập.</summary>
public class CancelGoodsReceiptRequestValidator : AbstractValidator<CancelGoodsReceiptRequest>
{
    public CancelGoodsReceiptRequestValidator()
    {
        RuleFor(x => x.Reason)
            .NotEmpty().WithMessage("Vui lòng nhập lý do hủy phiếu nhập.")
            .MaximumLength(500).WithMessage("Lý do hủy tối đa 500 ký tự.");
    }
}
