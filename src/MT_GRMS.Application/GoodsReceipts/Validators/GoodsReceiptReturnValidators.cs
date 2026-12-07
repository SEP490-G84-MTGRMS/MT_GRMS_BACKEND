using System;
using System.Linq;
using FluentValidation;
using MT_GRMS.Application.GoodsReceipts.Dtos;

namespace MT_GRMS.Application.GoodsReceipts.Validators;

/// <summary>Kiểm tra dữ liệu đầu vào cho từng dòng hàng hóa xuất trả trong phiếu trả hàng nhập.</summary>
public class CreateGoodsReceiptReturnLineRequestValidator : AbstractValidator<CreateGoodsReceiptReturnLineRequest>
{
    public CreateGoodsReceiptReturnLineRequestValidator()
    {
        RuleFor(x => x.ReturnQty)
            .GreaterThan(0m).WithMessage("Số lượng xuất trả phải lớn hơn 0.");

        RuleFor(x => x.ReturnUnitPrice)
            .GreaterThanOrEqualTo(0m).WithMessage("Giá trả hàng (số tiền NCC đồng ý bù) không được âm.")
            .When(x => x.ReturnUnitPrice.HasValue);
    }
}

/// <summary>Kiểm tra dữ liệu đầu vào khi tạo phiếu trả hàng nhập cho Nhà cung cấp.</summary>
public class CreateGoodsReceiptReturnRequestValidator : AbstractValidator<CreateGoodsReceiptReturnRequest>
{
    public CreateGoodsReceiptReturnRequestValidator()
    {
        RuleFor(x => x.BranchId)
            .NotEmpty().WithMessage("Vui lòng chọn chi nhánh xuất trả.")
            .When(x => !HasLinkedReceipt(x));

        RuleFor(x => x.SupplierId)
            .NotEmpty().WithMessage("Vui lòng chọn nhà cung cấp.")
            .When(x => !HasLinkedReceipt(x));

        RuleFor(x => x.RefundAmount)
            .GreaterThanOrEqualTo(0m).WithMessage("Số tiền nhà cung cấp hoàn lại không được âm.");

        RuleFor(x => x.RefundMethod)
            .Must(method =>
            {
                var normalized = (method ?? string.Empty).Trim().ToUpperInvariant();
                return normalized is "CASH" or "BANK_TRANSFER" or "BANK";
            })
            .WithMessage("Phương thức hoàn tiền chỉ hỗ trợ CASH hoặc BANK_TRANSFER.")
            .When(x => x.RefundAmount > 0m);

        RuleFor(x => x.Note)
            .MaximumLength(1000).WithMessage("Ghi chú phiếu trả hàng tối đa 1000 ký tự.")
            .When(x => !string.IsNullOrWhiteSpace(x.Note));

        RuleFor(x => x.Lines)
            .NotEmpty().WithMessage("Phiếu trả hàng phải có ít nhất 1 dòng hàng hóa.");

        RuleForEach(x => x.Lines)
            .SetValidator(new CreateGoodsReceiptReturnLineRequestValidator());

        When(HasLinkedReceipt, () =>
        {
            RuleFor(x => x.Lines)
                .Must(lines => lines == null || lines.Select(l => l.GoodsReceiptDetailId).Distinct().Count() == lines.Count)
                .WithMessage("Không được chọn trùng cùng một dòng phiếu nhập gốc trong cùng phiếu trả hàng.");

            RuleForEach(x => x.Lines).ChildRules(line =>
            {
                line.RuleFor(x => x.GoodsReceiptDetailId)
                    .NotEmpty().WithMessage("Thiếu mã dòng chi tiết phiếu nhập gốc cần trả.");
            });
        });

        When(x => !HasLinkedReceipt(x), () =>
        {
            RuleForEach(x => x.Lines).ChildRules(line =>
            {
                line.RuleFor(x => x.ProductId)
                    .NotEmpty().WithMessage("Thiếu mã sản phẩm cần trả.");
            });
        });
    }

    private static bool HasLinkedReceipt(CreateGoodsReceiptReturnRequest req)
        => req.GoodsReceiptId.HasValue && req.GoodsReceiptId.Value != Guid.Empty;
}
