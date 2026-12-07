using MT_GRMS.Domain.Entities.Sales;

namespace MT_GRMS.Infrastructure.Repositories;

/// <summary>
/// Bộ lọc đơn hàng hợp lệ dùng chung cho cả Trang Tổng quan (P&amp;L) và Sổ doanh thu Thuế HKD.
/// Thống nhất trục thời gian OrderDate, chặn đơn hủy/chờ thanh toán/chờ nhận hàng,
/// và hỗ trợ đầy đủ đơn trả một phần (PARTIALLY_PAID).
/// </summary>
internal static class FinanceOrderFilters
{
    private static readonly string[] ExcludedStatuses =
    [
        "Cancelled",
        "PendingPayment",
        "PendingPickup"
    ];

    private static readonly string[] BillablePaymentStatuses =
    [
        "PAID", "Paid",
        "DEBT", "Debt",
        "PARTIALLY_PAID", "PartiallyPaid"
    ];

    public static IQueryable<Order> WhereBillableForRevenue(
        this IQueryable<Order> query,
        DateTime fromUtc,
        DateTime toUtc,
        bool includeExcluded = false)
    {
        var filtered = query.Where(o =>
            o.OrderDate >= fromUtc &&
            o.OrderDate < toUtc &&
            !ExcludedStatuses.Contains(o.Status) &&
            BillablePaymentStatuses.Contains(o.PaymentStatus));

        return includeExcluded
            ? filtered
            : filtered.Where(o => o.TaxExcludeReason == null);
    }
}
