using FluentValidation;
using MT_GRMS.Application.HR.ShiftConfigs.Dtos;

namespace MT_GRMS.Application.HR.ShiftConfigs.Validators;

public class CreateShiftConfigRequestValidator : AbstractValidator<CreateShiftConfigRequest>
{
    public CreateShiftConfigRequestValidator()
    {
        RuleFor(x => x.ShiftName)
            .NotEmpty().WithMessage("Tên ca không được để trống.")
            .Length(1, 100).WithMessage("Tên ca phải từ 1 đến 100 ký tự.");

        RuleFor(x => x)
            .Must(x => (x.BranchIds != null && x.BranchIds.Count > 0) || (x.BranchId.HasValue && x.BranchId.Value != Guid.Empty))
            .WithMessage("Phạm vi áp dụng (chi nhánh) là bắt buộc.");

        RuleFor(x => x.StartTime)
            .Must(t => t >= TimeSpan.Zero && t < TimeSpan.FromDays(1))
            .WithMessage("Giờ bắt đầu không hợp lệ (phải trong khoảng 00:00 - 23:59).");

        RuleFor(x => x.EndTime)
            .Must(t => t >= TimeSpan.Zero && t < TimeSpan.FromDays(1))
            .WithMessage("Giờ kết thúc không hợp lệ (phải trong khoảng 00:00 - 23:59).");

        When(x => !string.IsNullOrEmpty(x.ShiftCode), () =>
        {
            RuleFor(x => x.ShiftCode!)
                .Length(2, 30).WithMessage("Mã ca phải từ 2 đến 30 ký tự.")
                .Matches(@"^[A-Za-z0-9_-]+$").WithMessage("Mã ca chỉ gồm chữ cái không dấu, số, gạch ngang/dưới.");
        });

        RuleFor(x => x)
            .Must(x => x.StartTime != x.EndTime)
            .WithMessage("Giờ bắt đầu và giờ kết thúc ca không được trùng nhau (thời lượng ca phải lớn hơn 0).");

        RuleFor(x => x)
            .Must(x => CalculateDurationHours(x.StartTime, x.EndTime) <= 12m)
            .When(x => x.StartTime != x.EndTime)
            .WithMessage("Thời lượng ca làm việc không được vượt quá 12 giờ/ngày.");

        When(x => x.DurationHours.HasValue, () =>
        {
            RuleFor(x => x.DurationHours!.Value)
                .GreaterThan(0).WithMessage("Thời lượng ca làm việc phải lớn hơn 0.")
                .LessThanOrEqualTo(12).WithMessage("Thời lượng ca làm việc không được vượt quá 12 giờ/ngày.");
        });

        When(x => !string.IsNullOrEmpty(x.Description), () =>
        {
            RuleFor(x => x.Description)
                .MaximumLength(255).WithMessage("Ghi chú không được vượt quá 255 ký tự.");
        });
    }

    /// <summary>Tính thời lượng ca làm việc theo giờ giữa thời điểm bắt đầu và kết thúc.</summary>
    internal static decimal CalculateDurationHours(TimeSpan startTime, TimeSpan endTime)
    {
        TimeSpan diff = endTime >= startTime
            ? endTime - startTime
            : TimeSpan.FromDays(1) - startTime + endTime;
        return Math.Round((decimal)diff.TotalHours, 2);
    }
}

public class UpdateShiftConfigRequestValidator : AbstractValidator<UpdateShiftConfigRequest>
{
    public UpdateShiftConfigRequestValidator()
    {
        RuleFor(x => x.ShiftName)
            .NotEmpty().WithMessage("Tên ca không được để trống.")
            .Length(1, 100).WithMessage("Tên ca phải từ 1 đến 100 ký tự.");

        RuleFor(x => x.StartTime)
            .Must(t => t >= TimeSpan.Zero && t < TimeSpan.FromDays(1))
            .WithMessage("Giờ bắt đầu không hợp lệ (phải trong khoảng 00:00 - 23:59).");

        RuleFor(x => x.EndTime)
            .Must(t => t >= TimeSpan.Zero && t < TimeSpan.FromDays(1))
            .WithMessage("Giờ kết thúc không hợp lệ (phải trong khoảng 00:00 - 23:59).");

        When(x => !string.IsNullOrEmpty(x.ShiftCode), () =>
        {
            RuleFor(x => x.ShiftCode!)
                .Length(2, 30).WithMessage("Mã ca phải từ 2 đến 30 ký tự.")
                .Matches(@"^[A-Za-z0-9_-]+$").WithMessage("Mã ca chỉ gồm chữ cái không dấu, số, gạch ngang/dưới.");
        });

        RuleFor(x => x)
            .Must(x => x.StartTime != x.EndTime)
            .WithMessage("Giờ bắt đầu và giờ kết thúc ca không được trùng nhau (thời lượng ca phải lớn hơn 0).");

        RuleFor(x => x)
            .Must(x => CreateShiftConfigRequestValidator.CalculateDurationHours(x.StartTime, x.EndTime) <= 12m)
            .When(x => x.StartTime != x.EndTime)
            .WithMessage("Thời lượng ca làm việc không được vượt quá 12 giờ/ngày.");

        When(x => x.DurationHours.HasValue, () =>
        {
            RuleFor(x => x.DurationHours!.Value)
                .GreaterThan(0).WithMessage("Thời lượng ca làm việc phải lớn hơn 0.")
                .LessThanOrEqualTo(12).WithMessage("Thời lượng ca làm việc không được vượt quá 12 giờ/ngày.");
        });

        When(x => !string.IsNullOrEmpty(x.Description), () =>
        {
            RuleFor(x => x.Description)
                .MaximumLength(255).WithMessage("Ghi chú không được vượt quá 255 ký tự.");
        });
    }
}
