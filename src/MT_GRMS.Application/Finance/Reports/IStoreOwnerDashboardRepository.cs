using MT_GRMS.Application.Reports.Dtos;

namespace MT_GRMS.Application.Reports;

public record DashboardBranchInfo(Guid Id, string Name);

public record DashboardOrderSummary(
    decimal GrossSales,
    decimal DiscountAmount,
    decimal ReturnAmount,
    int TotalOrders);

public record DashboardCogsSummary(
    decimal Cogs,
    string CogsSource,
    string? CogsWarningNotice);

public record DashboardCashbookFlows(
    decimal OffPosSales,
    IReadOnlyList<DashboardExpenseLineDto> ExpenseBreakdown,
    decimal OtherIncome);

public record DashboardFundBalances(
    decimal TillBalance,
    decimal SafeBalance,
    decimal BankBalance,
    decimal SharedBankBalance);

public interface IStoreOwnerDashboardRepository
{
    Task<IReadOnlyList<DashboardBranchInfo>> GetActiveBranchesAsync(string tenantId, CancellationToken ct = default);

    Task<DashboardOrderSummary> GetOrderSummaryAsync(
        Guid? branchId,
        IReadOnlySet<Guid> activeBranchIds,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default);

    /// <summary>
    /// Truy vấn nhẹ tính doanh thu thuần (POS + thu ngoài POS đã loại cặp đảo) phục vụ so sánh kỳ trước và cảnh báo doanh thu tuần.
    /// </summary>
    Task<decimal> GetNetRevenueAsync(
        Guid? branchId,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default);

    Task<DashboardCogsSummary> GetCogsSummaryAsync(
        Guid? branchId,
        IReadOnlySet<Guid> activeBranchIds,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default);

    Task<DashboardCashbookFlows> GetCashbookPnlFlowsAsync(
        Guid? branchId,
        IReadOnlySet<Guid> activeBranchIds,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default);

    Task<decimal> GetShrinkageLossAsync(
        Guid? branchId,
        IReadOnlySet<Guid> activeBranchIds,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default);

    Task<decimal> GetSubscriptionExpenseAsync(
        string tenantId,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default);

    Task<DashboardFundBalances> GetLiveFundBalancesAsync(
        Guid? branchId,
        IReadOnlySet<Guid> activeBranchIds,
        CancellationToken ct = default);

    Task<IReadOnlyList<DashboardRevenueTrendPointDto>> GetRevenueTrendAsync(
        Guid? branchId,
        IReadOnlySet<Guid> activeBranchIds,
        DateTime fromUtc,
        DateTime toUtc,
        bool hourly,
        TimeZoneInfo tz,
        CancellationToken ct = default);

    Task<IReadOnlyList<DashboardTopProductDto>> GetTopSellingProductsAsync(
        Guid? branchId,
        IReadOnlySet<Guid> activeBranchIds,
        DateTime fromUtc,
        DateTime toUtc,
        int limit,
        CancellationToken ct = default);

    Task<int> GetExpiryWarningCountAsync(
        string tenantId,
        Guid? branchId,
        DateTime expiryCutoffUtc,
        CancellationToken ct = default);
}
