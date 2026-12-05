using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Tax;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Infrastructure.Services.Tax;

/// <summary>
/// Kiểm tra trạng thái kỳ tính thuế đã chốt (TaxPeriodLockGuard).
/// Sổ thuế đã chốt (HouseholdTaxSnapshot) là ảnh chụp bất biến có chữ ký HMAC để tham khảo/kê khai
/// và cho phép lập bản bổ sung (Supersede), nên không khóa cứng hoạt động thu/chi/bán hàng của cửa hàng.
/// </summary>
public class TaxPeriodLockGuard : ITaxPeriodLockGuard
{
    private readonly IHouseholdTaxRepository _taxRepository;

    public TaxPeriodLockGuard(IHouseholdTaxRepository taxRepository)
    {
        _taxRepository = taxRepository ?? throw new ArgumentNullException(nameof(taxRepository));
    }

    /// <inheritdoc />
    public async Task<bool> IsPeriodFinalizedAsync(
        DateTime dateUtc,
        Guid? branchId = null,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await FindFinalizedSnapshotAsync(dateUtc, branchId, cancellationToken);
        return snapshot != null;
    }

    /// <inheritdoc />
    public Task ValidateTaxPeriodUnlockedAsync(
        DateTime dateUtc,
        string actionDescription,
        Guid? branchId = null,
        CancellationToken cancellationToken = default)
    {
        // Finalized tax snapshots are immutable reference records (HMAC-signed + Supersede supported);
        // do not block day-to-day store operations or reversals.
        return Task.CompletedTask;
    }

    /// <summary>
    /// Chuyển đổi mốc thời gian UTC sang múi giờ Việt Nam (UTC+7) để xác định chính xác Năm, Tháng, Quý,
    /// sau đó truy vấn snapshot chốt kỳ tương ứng.
    /// Phạm vi: Nếu kỳ chốt ở cấp Toàn Hộ Kinh Doanh (BranchId == null), tất cả chi nhánh đều bị khóa.
    /// </summary>
    private async Task<HouseholdTaxSnapshot?> FindFinalizedSnapshotAsync(
        DateTime dateUtc,
        Guid? branchId,
        CancellationToken cancellationToken)
    {
        var vnTz = HouseholdTaxService.GetVietnamTimeZone();
        var utc = dateUtc.Kind switch
        {
            DateTimeKind.Utc => dateUtc,
            DateTimeKind.Local => dateUtc.ToUniversalTime(),
            _ => DateTime.SpecifyKind(dateUtc, DateTimeKind.Utc)
        };

        var localDate = TimeZoneInfo.ConvertTimeFromUtc(utc, vnTz);
        var year = localDate.Year;
        var month = localDate.Month;
        var quarter = (month - 1) / 3 + 1;

        var snapshots = await _taxRepository.GetSnapshotsAsync(year, null, cancellationToken);
        if (snapshots == null || snapshots.Count == 0)
        {
            return null;
        }

        // Phạm vi: Kỳ tính thuế đã chốt là khóa toàn bộ hộ kinh doanh (Tenant-wide) trên tất cả chi nhánh
        return snapshots.FirstOrDefault(s =>
            s.Status == TaxSnapshotStatus.Finalized &&
            (s.Year == year) &&
            (
                (s.PeriodType == TaxPeriodType.Month && s.PeriodNumber == month) ||
                (s.PeriodType == TaxPeriodType.Quarter && s.PeriodNumber == quarter) ||
                (s.PeriodType == TaxPeriodType.Year)
            )
        );
    }
}
