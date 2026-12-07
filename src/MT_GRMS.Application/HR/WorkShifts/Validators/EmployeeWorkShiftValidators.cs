using System;
using FluentValidation;
using MT_GRMS.Application.HR.WorkShifts.Dtos;

namespace MT_GRMS.Application.HR.WorkShifts.Validators;

/// <summary>
/// Validator cho yêu cầu mở ca làm việc của nhân viên (POST /api/hr/work-shifts/open).
/// </summary>
public class OpenEmployeeWorkShiftRequestValidator : AbstractValidator<OpenEmployeeWorkShiftRequest>
{
    public const decimal MaxCashAmount = 999_999_999_999m;

    public OpenEmployeeWorkShiftRequestValidator()
    {
        RuleFor(x => x.BranchId)
            .NotEmpty()
            .WithMessage("Vui lòng chọn chi nhánh mở ca.");

        RuleFor(x => x.OpeningFloat)
            .GreaterThanOrEqualTo(0m)
            .WithMessage("Tiền mặt đầu ca không được âm.")
            .LessThanOrEqualTo(MaxCashAmount)
            .WithMessage("Tiền mặt đầu ca tối đa 999.999.999.999đ.");

        RuleFor(x => x.ShiftName)
            .MaximumLength(150)
            .WithMessage("Tên ca làm việc tối đa 150 ký tự.");

        RuleFor(x => x.Notes)
            .MaximumLength(500)
            .WithMessage("Ghi chú mở ca tối đa 500 ký tự.");
    }
}

/// <summary>
/// Validator cho yêu cầu chốt ca làm việc của nhân viên (POST /api/hr/work-shifts/{id}/close).
/// </summary>
public class CloseEmployeeWorkShiftRequestValidator : AbstractValidator<CloseEmployeeWorkShiftRequest>
{
    public const decimal MaxCashAmount = 999_999_999_999m;

    public CloseEmployeeWorkShiftRequestValidator()
    {
        RuleFor(x => x.ActualCashCounted)
            .GreaterThanOrEqualTo(0m)
            .WithMessage("Tiền mặt cuối ca thực đếm không được âm.")
            .LessThanOrEqualTo(MaxCashAmount)
            .WithMessage("Tiền mặt cuối ca tối đa 999.999.999.999đ.");

        RuleFor(x => x.RetainedFloatAmount)
            .GreaterThanOrEqualTo(0m)
            .WithMessage("Tiền để lại két không được âm.")
            .LessThanOrEqualTo(MaxCashAmount)
            .WithMessage("Tiền để lại két tối đa 999.999.999.999đ.");

        RuleFor(x => x.DroppedToSafeAmount)
            .GreaterThanOrEqualTo(0m)
            .WithMessage("Tiền nộp két sắt không được âm.")
            .LessThanOrEqualTo(MaxCashAmount)
            .WithMessage("Tiền nộp két sắt tối đa 999.999.999.999đ.");

        RuleFor(x => x)
            .Must(x => Math.Abs(x.RetainedFloatAmount + x.DroppedToSafeAmount - x.ActualCashCounted) <= 0.01m)
            .WithMessage("Tổng tiền để lại két và tiền nộp két sắt phải bằng tiền mặt thực đếm.");

        RuleFor(x => x.Notes)
            .MaximumLength(1000)
            .WithMessage("Ghi chú chốt ca tối đa 1000 ký tự.");
    }
}
