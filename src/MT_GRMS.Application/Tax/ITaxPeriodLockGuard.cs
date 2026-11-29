using System;
using System.Threading;
using System.Threading.Tasks;

namespace MT_GRMS.Application.Tax;

/// <summary>
/// Kiểm tra trạng thái kỳ tính thuế đã chốt (tham khảo / báo cáo).
/// Lưu ý: Bản chốt sổ thuế (HouseholdTaxSnapshot) là ảnh chụp bất biến có chữ ký HMAC-SHA256
/// và hỗ trợ lập tờ khai bổ sung (Supersede), nên KHÔNG khóa cứng hoạt động vận hành cửa hàng.
/// </summary>
public interface ITaxPeriodLockGuard
{
    /// <summary>
    /// Kiểm tra xem một mốc thời gian (UTC) có rơi vào kỳ tính thuế đã chốt sổ hay không.
    /// Phạm vi chốt sổ mặc định là toàn bộ hộ kinh doanh (Tenant-wide, BranchId == null).
    /// </summary>
    /// <param name="dateUtc">Mốc thời gian phát sinh chứng từ (UTC).</param>
    /// <param name="branchId">Mã chi nhánh phát sinh chứng từ (tùy chọn).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True nếu kỳ thuế chứa ngày này đã có bản chốt sổ; ngược lại False.</returns>
    Task<bool> IsPeriodFinalizedAsync(
        DateTime dateUtc,
        Guid? branchId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Không chặn cứng thao tác vận hành khi kỳ thuế đã chốt (no-op để giữ tương thích interface).
    /// </summary>
    Task ValidateTaxPeriodUnlockedAsync(
        DateTime dateUtc,
        string actionDescription,
        Guid? branchId = null,
        CancellationToken cancellationToken = default);
}
