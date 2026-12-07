namespace MT_GRMS.Application.Reports.Dtos;

public record DashboardScopeDto(
    DateTime FromUtc,
    DateTime ToUtc,
    DateTime AsOfUtc,
    Guid? BranchId,
    string BranchName);

public record DashboardRevenueTrendPointDto(DateTime Date, decimal Revenue);

public record DashboardTopProductDto(
    Guid ProductId,
    string ProductName,
    decimal QuantitySold,
    decimal Revenue);

public record DashboardSalesDto(
    decimal NetRevenue,
    int TotalOrders,
    decimal AverageOrderValue,
    decimal? RevenueGrowthPercent,
    IReadOnlyList<DashboardRevenueTrendPointDto> Trend,
    IReadOnlyList<DashboardTopProductDto> TopProducts);

public record DashboardExpenseLineDto(string Label, decimal Amount);

public record DashboardFinanceDto(
    decimal GrossSales,
    decimal DiscountAmount,
    decimal ReturnAmount,
    decimal RevenueDeductions,
    decimal NetRevenue,
    decimal Cogs,
    decimal GrossProfit,
    decimal OperatingExpenses,
    IReadOnlyList<DashboardExpenseLineDto> ExpenseBreakdown,
    decimal OtherIncome,
    decimal NetProfit,
    decimal CashBalance,
    decimal TillBalance,
    decimal SafeBalance,
    decimal BankBalance,
    decimal SharedBankBalance,
    decimal TotalFundBalance,
    string CogsSource,
    string? CogsWarningNotice);

public record DashboardInventorySummaryDto(
    int LowStockCount,
    int OutOfStockCount,
    int ExpiryWarningCount);

public record StoreOwnerDashboardResponse(
    DashboardScopeDto Scope,
    DashboardSalesDto Sales,
    DashboardFinanceDto Finance,
    DashboardInventorySummaryDto Inventory);
