using System.Text.RegularExpressions;
using FluentValidation;
using MT_GRMS.Application.HR.Payslips.Dtos;

namespace MT_GRMS.Application.HR.Payslips.Validators;

public class GeneratePayrollBatchRequestValidator : AbstractValidator<GeneratePayrollBatchRequest>
{
    private static readonly Regex PeriodMonthRegex = new(@"^\d{4}-(0[1-9]|1[0-2])$", RegexOptions.Compiled);

    /// <summary>Khởi tạo bộ kiểm tra dữ liệu yêu cầu tạo bảng lương hàng tháng.</summary>
    public GeneratePayrollBatchRequestValidator()
    {
        RuleFor(x => x.PeriodMonth)
            .NotEmpty().WithMessage("Kỳ tính lương (PeriodMonth) không được để trống.")
            .Matches(PeriodMonthRegex).WithMessage("Kỳ tính lương phải có định dạng yyyy-MM (Ví dụ: 2026-11).");

        RuleFor(x => x.Note)
            .MaximumLength(500).WithMessage("Ghi chú không được vượt quá 500 ký tự.");
    }
}

public class PayPayslipRequestValidator : AbstractValidator<PayPayslipRequest>
{
    private static readonly string[] AllowedPaymentMethods = { "CASH", "VIETQR", "BANK_TRANSFER" };
    private static readonly DateTime MinAllowedPaidAt = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Khởi tạo bộ kiểm tra dữ liệu yêu cầu thanh toán phiếu lương.</summary>
    public PayPayslipRequestValidator()
    {
        RuleFor(x => x.PaymentMethod)
            .NotEmpty().WithMessage("Phương thức thanh toán không được để trống.")
            .Must(m => !string.IsNullOrWhiteSpace(m) && AllowedPaymentMethods.Contains(m.Trim().ToUpperInvariant()))
            .WithMessage("Phương thức thanh toán phải là CASH, VIETQR hoặc BANK_TRANSFER.");

        RuleFor(x => x.CashbookAccountId)
            .Must(id => !id.HasValue || id.Value != Guid.Empty)
            .WithMessage("Tài khoản nguồn quỹ không hợp lệ.");

        RuleFor(x => x.PaidAt)
            .Must(BeValidPaidAt)
            .WithMessage("Thời gian thanh toán không hợp lệ hoặc không được ở tương lai.");

        RuleFor(x => x.Note)
            .MaximumLength(500).WithMessage("Ghi chú thanh toán không được vượt quá 500 ký tự.");
    }

    /// <summary>Kiểm tra thời gian thanh toán hợp lệ và không vượt quá giới hạn cho phép.</summary>
    private static bool BeValidPaidAt(DateTime? paidAt)
    {
        if (!paidAt.HasValue)
        {
            return true;
        }

        DateTime value = paidAt.Value;
        return value >= MinAllowedPaidAt && value <= DateTime.UtcNow.AddDays(1);
    }
}

public class SalaryAdvanceRequestValidator : AbstractValidator<SalaryAdvanceRequest>
{
    private static readonly string[] AllowedPaymentMethods = { "CASH", "VIETQR", "BANK_TRANSFER" };
    private static readonly DateTime MinAllowedPaidAt = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private const decimal MaxAdvanceAmount = 1_000_000_000m;

    /// <summary>Khởi tạo bộ kiểm tra dữ liệu yêu cầu tạm ứng lương.</summary>
    public SalaryAdvanceRequestValidator()
    {
        RuleFor(x => x.Amount)
            .GreaterThan(0m).WithMessage("Số tiền tạm ứng phải lớn hơn 0.")
            .LessThanOrEqualTo(MaxAdvanceAmount).WithMessage("Số tiền tạm ứng không được vượt quá 1,000,000,000 VNĐ.");

        RuleFor(x => x.PaymentMethod)
            .NotEmpty().WithMessage("Phương thức thanh toán không được để trống.")
            .Must(m => !string.IsNullOrWhiteSpace(m) && AllowedPaymentMethods.Contains(m.Trim().ToUpperInvariant()))
            .WithMessage("Phương thức thanh toán phải là CASH, VIETQR hoặc BANK_TRANSFER.");

        RuleFor(x => x.CashbookAccountId)
            .Must(id => !id.HasValue || id.Value != Guid.Empty)
            .WithMessage("Tài khoản nguồn quỹ không hợp lệ.");

        RuleFor(x => x.PaidAt)
            .Must(BeValidPaidAt)
            .WithMessage("Thời gian lập phiếu chi không hợp lệ hoặc không được ở tương lai.");

        RuleFor(x => x.Note)
            .MaximumLength(500).WithMessage("Ghi chú tạm ứng không được vượt quá 500 ký tự.");
    }

    /// <summary>Kiểm tra thời gian lập phiếu chi tạm ứng hợp lệ và không ở tương lai.</summary>
    private static bool BeValidPaidAt(DateTime? paidAt)
    {
        if (!paidAt.HasValue)
        {
            return true;
        }

        DateTime value = paidAt.Value;
        return value >= MinAllowedPaidAt && value <= DateTime.UtcNow.AddDays(1);
    }
}
