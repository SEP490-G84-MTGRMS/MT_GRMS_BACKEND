using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Tax;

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

    public async Task ValidateTaxPeriodUnlockedAsync(
        DateTime dateUtc,
        string actionDescription,
        CancellationToken cancellationToken = default)
    {
        var localDate = HouseholdTaxService.ConvertToVietnamDate(dateUtc);
        var quarter = (localDate.Month - 1) / 3 + 1;
        var filings = await _taxRepository.GetPeriodFilingsByYearAsync(localDate.Year, cancellationToken);

        var quarterLocked = filings.FirstOrDefault(f =>
            f.Status == TaxFilingStatus.Submitted && f.Quarter == quarter);

        if (quarterLocked != null)
        {
            throw new BusinessException(
                "TAX_PERIOD_LOCKED",
                $"Kỳ tính thuế Quý {quarterLocked.Quarter}/{localDate.Year} đã được đánh dấu đã nộp nên không thể {actionDescription} lùi vào thời gian này. Vui lòng lập hóa đơn điều chỉnh hoặc ghi nhận ở kỳ hiện tại.");
        }

        var annualLocked = filings.FirstOrDefault(f =>
            f.Status == TaxFilingStatus.Submitted && f.Quarter == 0);

        if (annualLocked == null)
        {
            return;
        }

        // Nhóm 2 (> 1 tỷ/năm) kê khai theo từng quý 1..4; bản ghi nộp cả năm (Quarter = 0) cũ của Nhóm 1 không khóa các quý chưa nộp.
        var annualSource = await _taxRepository.GetAnnualTaxSourceDataAsync(localDate.Year, cancellationToken);
        if (annualSource != null &&
            HouseholdTaxService.ComputeConsolidatedAnnualRevenue(annualSource) > HouseholdTaxService.ExemptionThresholdVnd)
        {
            return;
        }

        throw new BusinessException(
            "TAX_PERIOD_LOCKED",
            $"Kỳ tính thuế cả năm {localDate.Year} đã được đánh dấu đã nộp nên không thể {actionDescription} lùi vào thời gian này. Vui lòng lập hóa đơn điều chỉnh hoặc ghi nhận ở kỳ hiện tại.");
    }
}
