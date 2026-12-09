using FluentValidation;
using MT_GRMS.Application.Catalog.Dtos;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.Catalog.Validators;

public class ProductCreateRequestValidator : AbstractValidator<ProductCreateRequest>
{
    public ProductCreateRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Tên sản phẩm không được để trống.")
            .MaximumLength(200).WithMessage("Tên sản phẩm không được vượt quá 200 ký tự.");

        RuleFor(x => x.CategoryId)
            .NotEmpty().WithMessage("Vui lòng chọn nhóm hàng hợp lệ.");

        RuleFor(x => x.SellingPrice)
            .GreaterThanOrEqualTo(0).WithMessage("Giá bán không được nhỏ hơn 0.")
            .LessThanOrEqualTo(1_000_000_000m).WithMessage("Giá bán không được vượt quá 1.000.000.000 đ.");

        RuleFor(x => x.CostPrice)
            .GreaterThanOrEqualTo(0).When(x => x.CostPrice.HasValue, ApplyConditionTo.CurrentValidator).WithMessage("Giá vốn không được nhỏ hơn 0.")
            .LessThanOrEqualTo(1_000_000_000m).When(x => x.CostPrice.HasValue, ApplyConditionTo.CurrentValidator).WithMessage("Giá vốn không được vượt quá 1.000.000.000 đ.");

        When(HasInitialStock, () =>
        {
            RuleFor(x => x.CostPrice)
                .NotNull().WithMessage("Khi nhập số lượng tồn kho ban đầu, giá vốn phải lớn hơn 0.")
                .GreaterThan(0m).When(x => x.CostPrice.HasValue, ApplyConditionTo.CurrentValidator)
                .WithMessage("Khi nhập số lượng tồn kho ban đầu, giá vốn phải lớn hơn 0.");

            RuleFor(x => x.SellingPrice)
                .GreaterThan(0m).WithMessage("Khi nhập số lượng tồn kho ban đầu, giá bán phải lớn hơn 0.");

            RuleForEach(x => x.Units)
                .Must(u => u.Price > 0m)
                .When(x => x.Units != null)
                .WithMessage("Khi nhập số lượng tồn kho ban đầu, giá bán của đơn vị quy đổi phải lớn hơn 0.");
        });

        RuleFor(x => x.ProductCode)
            .MaximumLength(50).When(x => !string.IsNullOrWhiteSpace(x.ProductCode))
            .Matches(@"^[A-Za-z0-9_-]{1,50}$").When(x => !string.IsNullOrWhiteSpace(x.ProductCode))
            .WithMessage("Mã hàng không được vượt quá 50 ký tự và chỉ gồm chữ cái không dấu, số, gạch ngang/dưới.");

        RuleFor(x => x.Barcode)
            .MaximumLength(50).When(x => !string.IsNullOrWhiteSpace(x.Barcode))
            .Must(b => string.IsNullOrWhiteSpace(b) || !b.Trim().Any(char.IsWhiteSpace))
            .WithMessage("Mã vạch không hợp lệ (tối đa 50 ký tự, không chứa khoảng trắng).");

        RuleFor(x => x.BaseUnit)
            .NotEmpty().WithMessage("Tên đơn vị cơ bản không được để trống.")
            .MaximumLength(30).WithMessage("Tên đơn vị cơ bản không được vượt quá 30 ký tự.");

        RuleFor(x => x.Description)
            .MaximumLength(1000).When(x => !string.IsNullOrWhiteSpace(x.Description))
            .WithMessage("Mô tả sản phẩm không được vượt quá 1000 ký tự.");

        RuleFor(x => x.InternalNote)
            .MaximumLength(500).When(x => !string.IsNullOrWhiteSpace(x.InternalNote))
            .WithMessage("Ghi chú nội bộ không được vượt quá 500 ký tự.");

        RuleFor(x => x.VatRate)
            .InclusiveBetween(0m, 100m).WithMessage("Thuế suất VAT phải nằm trong khoảng 0% đến 100%.");

        RuleFor(x => x.MinStock)
            .GreaterThanOrEqualTo(0m).WithMessage("Định mức tồn kho tối thiểu không được âm.");

        RuleFor(x => x.MaxStock)
            .GreaterThanOrEqualTo(x => x.MinStock).WithMessage("Định mức tồn kho tối đa phải lớn hơn hoặc bằng tồn tối thiểu.");

        RuleFor(x => x.NearExpiryThresholdDays)
            .InclusiveBetween(1, 3650).When(x => x.NearExpiryThresholdDays.HasValue)
            .WithMessage("Số ngày cảnh báo cận hạn phải nằm trong khoảng từ 1 đến 3650 ngày.");

        RuleFor(x => x.Status)
            .Must(s => string.IsNullOrWhiteSpace(s) || Enum.TryParse<ProductStatus>(s.Trim(), true, out _))
            .WithMessage("Trạng thái sản phẩm không hợp lệ (chỉ chấp nhận Active, Inactive, Discontinued).");
    }

    private static bool HasInitialStock(ProductCreateRequest x)
    {
        if (x.HasBatches)
        {
            return (x.InitialLots != null && x.InitialLots.Any(l => l.Quantity > 0m))
                || (x.InitialStock.HasValue && x.InitialStock.Value > 0m);
        }

        return x.InitialStock.HasValue && x.InitialStock.Value > 0m;
    }
}
