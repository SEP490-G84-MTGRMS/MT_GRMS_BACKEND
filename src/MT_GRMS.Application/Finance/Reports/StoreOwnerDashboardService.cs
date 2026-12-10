using System.Globalization;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Inventory;
using MT_GRMS.Application.Inventory.Dtos;
using MT_GRMS.Application.Reports.Dtos;
using MT_GRMS.Application.Tax;
using MT_GRMS.Domain.Constants;

namespace MT_GRMS.Application.Reports;

/// <summary>
/// Service điều phối Trang Tổng quan Chủ cửa hàng: gom Báo cáo KQKD 8 dòng KiotViet và Tồn quỹ 2 két + ngân hàng về một luồng duy nhất.
/// </summary>
public sealed class StoreOwnerDashboardService : IStoreOwnerDashboardService
{
    private static readonly CultureInfo ViVnCulture = CultureInfo.GetCultureInfo("vi-VN");
    private readonly IStoreOwnerDashboardRepository _repo;
    private readonly IInventoryService _inventory;
    private readonly ITenantContext _tenant;

    public StoreOwnerDashboardService(
        IStoreOwnerDashboardRepository repo,
        IInventoryService inventory,
        ITenantContext tenant)
    {
        _repo = repo;
        _inventory = inventory;
        _tenant = tenant;
    }

    public async Task<StoreOwnerDashboardResponse?> GetAsync(
        string period,
        Guid? branchId,
        CancellationToken ct = default)
    {
        TenantRoleGuard.RequireStoreOwner(_tenant, "tổng quan kinh doanh");
        var tenantId = _tenant.CurrentTenantId;
        if (string.IsNullOrWhiteSpace(tenantId)) return null;

        var branches = await _repo.GetActiveBranchesAsync(tenantId, ct);
        var branchNames = branches.ToDictionary(b => b.Id, b => b.Name);
        if (branchId.HasValue && !branchNames.ContainsKey(branchId.Value)) return null;
        var activeBranchIds = branchNames.Keys.ToHashSet();

        // 1. Quy đổi khung thời gian lọc (today, yesterday, last7days, thisMonth) theo múi giờ Việt Nam (UTC+7)
        var asOfUtc = DateTime.UtcNow;
        var vnZone = HouseholdTaxService.GetVietnamTimeZone();
        var todayVn = TimeZoneInfo.ConvertTimeFromUtc(asOfUtc, vnZone).Date;
        var fromVn = period switch
        {
            "yesterday" => todayVn.AddDays(-1),
            "last7days" => todayVn.AddDays(-6),
            "thisMonth" => new DateTime(todayVn.Year, todayVn.Month, 1),
            _ => todayVn
        };
        var fromUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(fromVn, DateTimeKind.Unspecified), vnZone);
        var toUtc = period == "yesterday"
            ? TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(todayVn, DateTimeKind.Unspecified), vnZone)
            : asOfUtc;
        var previousDuration = toUtc - fromUtc;
        var prevFromUtc = fromUtc - previousDuration;
        var prevToUtc = fromUtc;

        // 2. Truy vấn tuần tự trên cùng DbContext (EF Core không cho phép chạy song song trên cùng DbContext)
        var orderSummary = await _repo.GetOrderSummaryAsync(branchId, activeBranchIds, fromUtc, toUtc, ct);
        var cashbookFlows = await _repo.GetCashbookPnlFlowsAsync(branchId, activeBranchIds, fromUtc, toUtc, ct);
        var cogsSummary = await _repo.GetCogsSummaryAsync(branchId, activeBranchIds, fromUtc, toUtc, ct);
        var shrinkageLoss = await _repo.GetShrinkageLossAsync(branchId, activeBranchIds, fromUtc, toUtc, ct);
        var subscriptionExpense = (!branchId.HasValue || branches.Count <= 1)
            ? await _repo.GetSubscriptionExpenseAsync(tenantId, fromUtc, toUtc, ct)
            : 0m;
        var prevNetRevenue = await _repo.GetNetRevenueAsync(branchId, prevFromUtc, prevToUtc, ct);
        var fundBalances = await _repo.GetLiveFundBalancesAsync(branchId, activeBranchIds, ct);

        var hourly = period is "today" or "yesterday";
        var trend = await _repo.GetRevenueTrendAsync(branchId, activeBranchIds, fromUtc, toUtc, hourly, vnZone, ct);
        var topProducts = await _repo.GetTopSellingProductsAsync(branchId, activeBranchIds, fromUtc, toUtc, 5, ct);

        var stock = await _inventory.GetPagedStockSummaryAsync(
            new InventoryFilterQuery { BranchId = branchId, Status = "LOW_STOCK", PageIndex = 1, PageSize = 1 }, ct);
        var expiryCutoffUtc = TimeZoneInfo.ConvertTimeToUtc(
            DateTime.SpecifyKind(todayVn.AddDays(31), DateTimeKind.Unspecified), vnZone);
        var expiryCount = await _repo.GetExpiryWarningCountAsync(tenantId, branchId, expiryCutoffUtc, ct);

        // 3. Lắp ráp chuẩn 8 dòng Báo cáo Kết quả hoạt động kinh doanh KiotViet (thuần doanh thu & giá vốn POS)
        var grossSales = orderSummary.GrossSales;
        var discountAmount = orderSummary.DiscountAmount;
        var returnAmount = orderSummary.ReturnAmount;
        var revenueDeductions = discountAmount + returnAmount;
        var netRevenue = grossSales - revenueDeductions;
        var cogs = cogsSummary.Cogs;
        var grossProfit = netRevenue - cogs;
        var warningNotice = BuildPnlWarningNotice(cogsSummary.CogsWarningNotice, cashbookFlows.OffPosSales);

        var expenseBreakdown = cashbookFlows.ExpenseBreakdown.ToList();
        if (shrinkageLoss > 0m)
        {
            expenseBreakdown.Add(new DashboardExpenseLineDto("Hao hụt kiểm kho & điều chuyển", shrinkageLoss));
        }
        if (subscriptionExpense > 0m)
        {
            expenseBreakdown.Add(new DashboardExpenseLineDto("Dịch vụ gói hệ thống", subscriptionExpense));
        }
        if (shrinkageLoss > 0m || subscriptionExpense > 0m)
        {
            expenseBreakdown = expenseBreakdown.OrderByDescending(x => x.Amount).ToList();
        }
        var operatingExpenses = expenseBreakdown.Sum(x => x.Amount);
        var otherIncome = cashbookFlows.OtherIncome;
        var netProfit = grossProfit - operatingExpenses + otherIncome;

        // 4. Tính tồn quỹ hiện tại (Till + Safe + Bank)
        var cashBalance = fundBalances.TillBalance + fundBalances.SafeBalance;
        var totalFundBalance = cashBalance + fundBalances.BankBalance;

        var averageOrderValue = orderSummary.TotalOrders > 0
            ? Math.Round(netRevenue / orderSummary.TotalOrders, 0, MidpointRounding.AwayFromZero)
            : 0m;
        decimal? growth = prevNetRevenue > 0m
            ? Math.Round((netRevenue - prevNetRevenue) / prevNetRevenue * 100m, 1, MidpointRounding.AwayFromZero)
            : null;

        return new StoreOwnerDashboardResponse(
            new DashboardScopeDto(
                fromUtc,
                toUtc,
                asOfUtc,
                branchId,
                branchId.HasValue ? branchNames[branchId.Value] : "Toàn bộ chi nhánh"),
            new DashboardSalesDto(
                netRevenue,
                orderSummary.TotalOrders,
                averageOrderValue,
                growth,
                trend,
                topProducts),
            new DashboardFinanceDto(
                grossSales,
                discountAmount,
                returnAmount,
                revenueDeductions,
                netRevenue,
                cogs,
                grossProfit,
                operatingExpenses,
                expenseBreakdown,
                otherIncome,
                netProfit,
                cashBalance,
                fundBalances.TillBalance,
                fundBalances.SafeBalance,
                fundBalances.BankBalance,
                fundBalances.SharedBankBalance,
                totalFundBalance,
                cogsSummary.CogsSource,
                warningNotice),
            new DashboardInventorySummaryDto(
                stock.KpiSummary.LowStockCount,
                stock.KpiSummary.OutOfStockCount,
                expiryCount));
    }

    private static string? BuildPnlWarningNotice(string? cogsNotice, decimal offPosSales)
    {
        string? offPosNotice = null;
        if (offPosSales > 0m)
        {
            var formattedAmount = Math.Round(offPosSales, 0, MidpointRounding.AwayFromZero)
                .ToString("#,##0", ViVnCulture);
            offPosNotice = $"Không gồm {formattedAmount} ₫ thu bán hàng ngoài POS (theo dõi riêng tại Sổ quỹ & Thuế HKD).";
        }

        if (string.IsNullOrWhiteSpace(cogsNotice))
        {
            return offPosNotice;
        }

        if (offPosNotice is null)
        {
            return cogsNotice;
        }

        return $"{cogsNotice} {offPosNotice}";
    }
}
