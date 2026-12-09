using FluentValidation;
using MT_GRMS.Application.PosShifts.Dtos;

namespace MT_GRMS.Application.PosShifts.Validators;

public class CashMovementRequestValidator : AbstractValidator<CashMovementRequest>
{
    public CashMovementRequestValidator()
    {
        RuleFor(x => x.MovementType).IsInEnum();
        RuleFor(x => x.Category).IsInEnum();
        RuleFor(x => x.Amount).GreaterThan(0).LessThanOrEqualTo(999_999_999_999m);
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
        RuleFor(x => x.CreatedByName).MaximumLength(150);
    }
}

public class ForceCloseShiftRequestValidator : AbstractValidator<ForceCloseShiftRequest>
{
    public ForceCloseShiftRequestValidator()
    {
        RuleFor(x => x.ActualCashCounted).GreaterThanOrEqualTo(0).LessThanOrEqualTo(999_999_999_999m);
        RuleFor(x => x.RetainedFloatAmount).GreaterThanOrEqualTo(0).LessThanOrEqualTo(999_999_999_999m);
        RuleFor(x => x.DroppedToSafeAmount).GreaterThanOrEqualTo(0).LessThanOrEqualTo(999_999_999_999m);
        RuleFor(x => x).Must(x => Math.Abs(x.RetainedFloatAmount + x.DroppedToSafeAmount - x.ActualCashCounted) <= 0.01m)
            .WithMessage("Tiền để lại két cộng tiền nộp két phải bằng tiền thực đếm.");
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
        RuleFor(x => x.Notes).MaximumLength(500);
    }
}

public class ConfirmHandoverRequestValidator : AbstractValidator<ConfirmHandoverRequest>
{
    public ConfirmHandoverRequestValidator()
    {
        RuleFor(x => x.Status).Must(x => x is Domain.Enums.HandoverStatus.CONFIRMED or Domain.Enums.HandoverStatus.DISPUTED);
        RuleFor(x => x.DisputeReason).NotEmpty().When(x => x.Status == Domain.Enums.HandoverStatus.DISPUTED);
        RuleFor(x => x.DisputeReason).MaximumLength(500);
        RuleFor(x => x.ResolutionNote).MaximumLength(500);

        When(x => x.Status == Domain.Enums.HandoverStatus.CONFIRMED && HasVerifiedCashOverride(x), () =>
        {
            RuleFor(x => x.VerifiedActualCashCounted)
                .NotNull().GreaterThanOrEqualTo(0).LessThanOrEqualTo(999_999_999_999m);
            RuleFor(x => x.VerifiedRetainedFloatAmount)
                .NotNull().GreaterThanOrEqualTo(0).LessThanOrEqualTo(999_999_999_999m);
            RuleFor(x => x.VerifiedDroppedToSafeAmount)
                .NotNull().GreaterThanOrEqualTo(0).LessThanOrEqualTo(999_999_999_999m);
            RuleFor(x => x)
                .Must(x => x.VerifiedActualCashCounted.HasValue
                    && x.VerifiedRetainedFloatAmount.HasValue
                    && x.VerifiedDroppedToSafeAmount.HasValue
                    && Math.Abs(x.VerifiedRetainedFloatAmount.Value + x.VerifiedDroppedToSafeAmount.Value - x.VerifiedActualCashCounted.Value) <= 0.01m)
                .WithMessage("Tiền để lại két cộng tiền nộp két sắt phải bằng tiền thực nhận sau đối soát.");
            RuleFor(x => x.ResolutionNote)
                .NotEmpty().WithMessage("Bắt buộc nhập lý do khi điều chỉnh lại số tiền thực nhận.");
        });
    }

    private static bool HasVerifiedCashOverride(ConfirmHandoverRequest request) =>
        request.VerifiedActualCashCounted.HasValue
        || request.VerifiedRetainedFloatAmount.HasValue
        || request.VerifiedDroppedToSafeAmount.HasValue;
}
