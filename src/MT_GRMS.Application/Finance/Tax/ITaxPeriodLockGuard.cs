using System;
using System.Threading;
using System.Threading.Tasks;

namespace MT_GRMS.Application.Tax;

/// <summary>
/// Kiểm tra và bảo vệ kỳ tính thuế đã đánh dấu Đã nộp trong bảng TaxPeriodFilings (T1).
/// Chặn lập mới, sửa, hủy hoặc đảo chứng từ có tính thuế lùi về kỳ đã nộp.
/// </summary>
public interface ITaxPeriodLockGuard
{
    /// <summary>
    /// Kiểm tra xem một mốc thời gian (UTC) có rơi vào kỳ tính thuế đã đánh dấu Đã nộp hay không.
    /// </summary>
    Task<bool> IsPeriodFinalizedAsync(
        DateTime dateUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Ném ngoại lệ BusinessException("TAX_PERIOD_LOCKED") nếu kỳ thuế chứa mốc thời gian này đã nộp.
    /// </summary>
    Task ValidateTaxPeriodUnlockedAsync(
        DateTime dateUtc,
        string actionDescription,
        CancellationToken cancellationToken = default);
}
