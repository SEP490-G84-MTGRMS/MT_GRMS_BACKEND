using MT_GRMS.Application.Tax;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Infrastructure.Services.Tax;

/// <summary>
/// Kiểm tra và khóa sửa/xóa/đảo ngược chứng từ có tính thuế lùi về kỳ đã đánh dấu Đã nộp trong bảng TaxPeriodFilings (T1).
/// Phạm vi: Toàn bộ hộ kinh doanh (Tenant-wide trên tất cả chi nhánh).
/// </summary>
public sealed class TaxPeriodLockGuard : ITaxPeriodLockGuard
{
    private readonly IHouseholdTaxRepository _taxRepository;

    public TaxPeriodLockGuard(IHouseholdTaxRepository taxRepository)
    {
        _taxRepository = taxRepository ?? throw new ArgumentNullException(nameof(taxRepository));
    }

    public async Task<bool> IsPeriodFinalizedAsync(
        DateTime dateUtc,
        CancellationToken cancellationToken = default)
    {
        var localDate = HouseholdTaxService.ConvertToVietnamDate(dateUtc);
        var quarter = (localDate.Month - 1) / 3 + 1;
        var filings = await _taxRepository.GetPeriodFilingsByYearAsync(localDate.Year, cancellationToken);

        return filings.Any(f =>
            f.Status == TaxFilingStatus.Submitted &&
            (f.Quarter == quarter || f.Quarter == 0));
    }

    public async Task ValidateTaxPeriodUnlockedAsync(
        DateTime dateUtc,
        string actionDescription,
        CancellationToken cancellationToken = default)
    {
        var localDate = HouseholdTaxService.ConvertToVietnamDate(dateUtc);
        var quarter = (localDate.Month - 1) / 3 + 1;
        var filings = await _taxRepository.GetPeriodFilingsByYearAsync(localDate.Year, cancellationToken);

        var locked = filings.FirstOrDefault(f =>
            f.Status == TaxFilingStatus.Submitted &&
            (f.Quarter == quarter || f.Quarter == 0));

        if (locked == null)
        {
            return;
        }

        var periodLabel = locked.Quarter == 0
            ? $"cả năm {localDate.Year}"
            : $"Quý {locked.Quarter}/{localDate.Year}";

        throw new BusinessException(
            "TAX_PERIOD_LOCKED",
            $"Kỳ tính thuế {periodLabel} đã được đánh dấu đã nộp nên không thể {actionDescription} lùi vào thời gian này. Vui lòng lập hóa đơn điều chỉnh hoặc ghi nhận ở kỳ hiện tại.");
    }
}
