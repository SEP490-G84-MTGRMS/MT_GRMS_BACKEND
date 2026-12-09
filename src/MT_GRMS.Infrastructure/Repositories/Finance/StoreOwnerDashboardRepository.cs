using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Reports;
using MT_GRMS.Application.Reports.Dtos;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

/// <summary>
/// Repository duy nhất phục vụ Trang Tổng quan Chủ cửa hàng (Doanh thu, Giá vốn FEFO, Chi phí/Thu nhập khác từ Sổ quỹ, Hao hụt kho, Tồn quỹ live).
/// </summary>
public sealed class StoreOwnerDashboardRepository : IStoreOwnerDashboardRepository
{
    private static readonly string[] CashbookPnlSourceTypes =
    [
        CashbookSourceTypes.Manual,
        CashbookSourceTypes.Salary,
        CashbookSourceTypes.SalaryAdvance,
        CashbookSourceTypes.Payslip,
        CashbookSourceTypes.ShiftExpense
    ];

    private readonly AppDbContext _context;

    public StoreOwnerDashboardRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<IReadOnlyList<DashboardBranchInfo>> GetActiveBranchesAsync(
        string tenantId,
        CancellationToken ct = default)
    {
        return await _context.Branches
            .AsNoTracking()
            .Where(b => b.TenantId == tenantId && b.IsActive && !b.IsDeleted)
            .OrderBy(b => b.Name)
            .Select(b => new DashboardBranchInfo(b.Id, b.Name))
            .ToListAsync(ct);
    }

    public async Task<DashboardOrderSummary> GetOrderSummaryAsync(
        Guid? branchId,
        IReadOnlySet<Guid> activeBranchIds,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default)
    {
        var scopedBranchIds = branchId.HasValue
            ? activeBranchIds
            : await ResolveAllNonDeletedBranchIdsAsync(activeBranchIds, ct);

        var orders = await BuildScopedOrdersQuery(branchId, scopedBranchIds, fromUtc, toUtc, includeDetails: false)
            .Select(o => new
            {
                o.OrderCode,
                o.Note,
                o.TotalAmount,
                o.DiscountAmount,
                o.ReturnedAmount
            })
            .ToListAsync(ct);

        var grossSales = orders.Sum(o => o.TotalAmount);
        var discounts = orders.Sum(o => o.DiscountAmount);
        var returns = SumDeduplicatedReturns(orders.Select(o => (o.OrderCode, o.Note, o.ReturnedAmount)));

        return new DashboardOrderSummary(grossSales, discounts, returns, orders.Count);
    }

    public async Task<decimal> GetNetRevenueAsync(
        Guid? branchId,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default)
    {
        var activeBranchIds = branchId.HasValue
            ? new HashSet<Guid> { branchId.Value }
            : (await _context.Branches.AsNoTracking()
                .Where(b => !b.IsDeleted)
                .Select(b => b.Id)
                .ToListAsync(ct)).ToHashSet();

        var summary = await GetOrderSummaryAsync(branchId, activeBranchIds, fromUtc, toUtc, ct);
        return summary.GrossSales - summary.DiscountAmount - summary.ReturnAmount;
    }

    public async Task<DashboardCogsSummary> GetCogsSummaryAsync(
        Guid? branchId,
        IReadOnlySet<Guid> activeBranchIds,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default)
    {
        var scopedBranchIds = branchId.HasValue
            ? activeBranchIds
            : await ResolveAllNonDeletedBranchIdsAsync(activeBranchIds, ct);

        var orders = await BuildScopedOrdersQuery(branchId, scopedBranchIds, fromUtc, toUtc, includeDetails: true)
            .ToListAsync(ct);

        if (orders.Count == 0)
        {
            return new DashboardCogsSummary(0m, "ACTUAL", null);
        }

        var originCodes = orders
            .Where(o => o.ReturnedAmount > 0m)
            .Select(o => CogsCalculationHelper.ExtractExchangeOriginOrderCode(o.OrderCode, o.Note))
            .Where(code => !string.IsNullOrEmpty(code))
            .Select(code => code!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var (originOrdersByCode, totalDtReturnedByOrigin) =
            await LoadOriginOrdersForReturnsAsync(originCodes, ct);

        var productIds = orders.SelectMany(o => o.Details)
            .Concat(originOrdersByCode.Values.SelectMany(o => o.Details))
            .Select(d => d.ProductId)
            .Distinct()
            .ToList();

        var productCostMap = productIds.Count > 0
            ? await _context.Products.AsNoTracking()
                .Where(p => productIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.CostPrice ?? 0m, ct)
            : new Dictionary<Guid, decimal>();

        var inPeriodOrdersByCode = new Dictionary<string, Order>(StringComparer.OrdinalIgnoreCase);
        foreach (var order in orders)
        {
            inPeriodOrdersByCode[order.OrderCode] = order;
        }

        decimal actualCogs = 0m;
        decimal returnCogs = 0m;
        decimal orphanReturns = 0m;
        int itemsWithCost = 0;
        int totalItemsCount = 0;

        foreach (var order in orders)
        {
            var (orderActualCogs, orderExplicitRetFefo, hasExplicitReturn, lineItemsWithCost) =
                EvaluateOrderLinesCogs(order, productCostMap);

            totalItemsCount += order.Details.Count;
            itemsWithCost += lineItemsWithCost;
            actualCogs += orderActualCogs;

            if (order.ReturnedAmount <= 0m)
            {
                // Preserve historical period immutability: only account for returns on the return slip's own date.
                continue;
            }

            var originCode = CogsCalculationHelper.ExtractExchangeOriginOrderCode(order.OrderCode, order.Note);
            if (!string.IsNullOrEmpty(originCode))
            {
                if (inPeriodOrdersByCode.TryGetValue(originCode, out var inPeriodOrigin) && inPeriodOrigin.ReturnedAmount > 0m)
                {
                    // Legacy same-period case where the origin order itself already carries ReturnedAmount > 0.
                    continue;
                }

                if (originOrdersByCode.TryGetValue(originCode, out var originOrder))
                {
                    var totalDtReturned = Math.Max(
                        order.ReturnedAmount,
                        totalDtReturnedByOrigin.GetValueOrDefault(originCode, order.ReturnedAmount));
                    returnCogs += CalculateOriginOrderReturnCogs(order, originOrder, totalDtReturned, productCostMap);
                    continue;
                }
            }
            else if (hasExplicitReturn)
            {
                returnCogs += Math.Min(orderActualCogs, orderExplicitRetFefo);
                continue;
            }

            var postDiscountRev = Math.Max(0m, order.TotalAmount - order.DiscountAmount);
            if (postDiscountRev > 0m)
            {
                returnCogs += CogsCalculationHelper.CalculateFallbackReturnCogs(order.ReturnedAmount, postDiscountRev, orderActualCogs);
            }
            else
            {
                orphanReturns += order.ReturnedAmount;
            }
        }

        // Fallback cho phiếu trả hàng không tìm thấy đơn gốc
        var totalPostDiscountRevenue = orders.Sum(o => Math.Max(0m, o.TotalAmount - o.DiscountAmount));
        if (orphanReturns > 0m && totalPostDiscountRevenue > 0m)
        {
            returnCogs += CogsCalculationHelper.CalculateFallbackReturnCogs(orphanReturns, totalPostDiscountRevenue, actualCogs);
        }

        // Allow negative net COGS on pure-return days so Day 1 + Day 2 reconciles 100% with multi-day periods.
        var finalCogs = Math.Round(actualCogs - returnCogs, 0, MidpointRounding.AwayFromZero);

        if (totalItemsCount == 0)
        {
            return new DashboardCogsSummary(finalCogs, "ACTUAL", null);
        }

        if (itemsWithCost == 0)
        {
            return new DashboardCogsSummary(
                finalCogs,
                "MISSING_COST",
                "Chưa thiết lập giá vốn gốc cho sản phẩm trong kỳ. Hệ thống chỉ tính theo giá gốc thực tế, vui lòng bổ sung giá nhập.");
        }

        if (itemsWithCost < totalItemsCount)
        {
            return new DashboardCogsSummary(
                finalCogs,
                "MIXED",
                $"Có {totalItemsCount - itemsWithCost}/{totalItemsCount} mặt hàng chưa khai báo giá gốc (tạm ghi nhận 0 đ giá vốn).");
        }

        return new DashboardCogsSummary(finalCogs, "ACTUAL", null);
    }

    private async Task<(Dictionary<string, Order> OriginOrdersByCode, Dictionary<string, decimal> TotalDtReturnedByOrigin)>
        LoadOriginOrdersForReturnsAsync(IReadOnlyCollection<string> originCodes, CancellationToken ct)
    {
        var originOrdersByCode = new Dictionary<string, Order>(StringComparer.OrdinalIgnoreCase);
        var totalDtReturnedByOrigin = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

        if (originCodes.Count == 0)
        {
            return (originOrdersByCode, totalDtReturnedByOrigin);
        }

        var originOrders = await _context.Orders
            .AsNoTracking()
            .Include(o => o.Details)
            .Where(o => !o.IsDeleted && o.Status != "Cancelled" && originCodes.Contains(o.OrderCode))
            .ToListAsync(ct);

        foreach (var origin in originOrders)
        {
            originOrdersByCode[origin.OrderCode] = origin;
        }

        var originCodeSet = originOrdersByCode.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (originCodeSet.Count == 0)
        {
            return (originOrdersByCode, totalDtReturnedByOrigin);
        }

        var allDtReturns = await _context.Orders
            .AsNoTracking()
            .Where(o => !o.IsDeleted &&
                        o.Status != "Cancelled" &&
                        o.ReturnedAmount > 0m &&
                        o.Note != null &&
                        o.OrderCode.StartsWith("DT"))
            .Select(o => new { o.OrderCode, o.Note, o.ReturnedAmount })
            .ToListAsync(ct);

        foreach (var dt in allDtReturns)
        {
            var code = CogsCalculationHelper.ExtractExchangeOriginOrderCode(dt.OrderCode, dt.Note);
            if (!string.IsNullOrEmpty(code) && originCodeSet.Contains(code))
            {
                totalDtReturnedByOrigin[code] = totalDtReturnedByOrigin.GetValueOrDefault(code, 0m) + dt.ReturnedAmount;
            }
        }

        return (originOrdersByCode, totalDtReturnedByOrigin);
    }

    private static (decimal ActualCogs, decimal ExplicitReturnCogs, bool HasExplicitReturn, int ItemsWithCost)
        EvaluateOrderLinesCogs(Order order, IReadOnlyDictionary<Guid, decimal> productCostMap)
    {
        decimal orderActualCogs = 0m;
        decimal orderExplicitRetFefo = 0m;
        bool hasExplicitReturn = false;
        int itemsWithCost = 0;

        foreach (var item in order.Details)
        {
            var catalogCost = productCostMap.GetValueOrDefault(item.ProductId, 0m);
            var (itemCost, hasCost) = CogsCalculationHelper.ResolveEffectiveLineUnitCost(item, catalogCost);

            if (hasCost)
            {
                orderActualCogs += item.Qty * itemCost;
                itemsWithCost++;
            }

            if (CogsCalculationHelper.TryCalculateExplicitLineReturn(item, catalogCost, out _, out var lineRetFefo))
            {
                hasExplicitReturn = true;
                orderExplicitRetFefo += lineRetFefo;
            }
        }

        return (orderActualCogs, orderExplicitRetFefo, hasExplicitReturn, itemsWithCost);
    }

    private static decimal CalculateOriginOrderReturnCogs(
        Order dtOrder,
        Order originOrder,
        decimal totalDtReturnedForOrigin,
        IReadOnlyDictionary<Guid, decimal> productCostMap)
    {
        var (originActualCogs, originExplicitRetFefo, hasExplicitReturn, _) =
            EvaluateOrderLinesCogs(originOrder, productCostMap);

        if (hasExplicitReturn)
        {
            var cappedExplicit = Math.Min(originActualCogs, originExplicitRetFefo);
            if (totalDtReturnedForOrigin > dtOrder.ReturnedAmount)
            {
                return cappedExplicit * (dtOrder.ReturnedAmount / totalDtReturnedForOrigin);
            }

            return cappedExplicit;
        }

        var originPostDiscountRev = Math.Max(0m, originOrder.TotalAmount - originOrder.DiscountAmount);
        return CogsCalculationHelper.CalculateFallbackReturnCogs(
            dtOrder.ReturnedAmount,
            originPostDiscountRev,
            originActualCogs);
    }

    public async Task<DashboardCashbookFlows> GetCashbookPnlFlowsAsync(
        Guid? branchId,
        IReadOnlySet<Guid> activeBranchIds,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default)
    {
        // 1. Tải danh sách ID đã bị đảo để loại đối xứng cả phiếu gốc lẫn dòng COMPENSATING (tránh trừ âm khác kỳ)
        var voidedIds = await LoadVoidedCashbookEntryIdsAsync(ct);
        var scopedBranchIds = branchId.HasValue
            ? activeBranchIds
            : await ResolveAllNonDeletedBranchIdsAsync(activeBranchIds, ct);

        // 2. Truy vấn 1 lần toàn bộ dòng Sổ quỹ thuộc Whitelist 3 rổ P&L trong kỳ
        var query = _context.CashbookEntries
            .AsNoTracking()
            .Where(e => e.OccurredAtUtc >= fromUtc &&
                        e.OccurredAtUtc < toUtc &&
                        !voidedIds.Contains(e.Id) &&
                        CashbookPnlSourceTypes.Contains(e.SourceType));

        query = ApplyBranchScope(query, branchId, scopedBranchIds);

        var entries = await query
            .Select(e => new { e.SourceType, e.EntryType, e.CategoryCode, e.CategoryName, e.Amount })
            .ToListAsync(ct);

        decimal offPosSales = 0m;
        decimal otherIncome = 0m;
        var expensesByLabel = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

        foreach (var e in entries)
        {
            if (e.SourceType == CashbookSourceTypes.Manual && e.EntryType == CashbookEntryType.Receipt)
            {
                if (e.CategoryCode == "OFF_POS_SALE")
                {
                    offPosSales += e.Amount;
                }
                else if (e.CategoryCode is "OTHER_INCOME" or "BANK_INTEREST")
                {
                    otherIncome += e.Amount;
                }
                continue;
            }

            if (e.EntryType != CashbookEntryType.Payment)
            {
                continue;
            }

            string? label = null;
            if (e.SourceType == CashbookSourceTypes.Manual)
            {
                // PA-4A: Loại trừ rút vốn chủ và nộp thuế nhà nước khỏi Chi phí vận hành (6)
                if (e.CategoryCode is "OWNER_DRAW" or CashbookSourceTypes.TaxPayment)
                {
                    continue;
                }
                label = !string.IsNullOrWhiteSpace(e.CategoryName) ? e.CategoryName.Trim() : "Chi phí khác";
            }
            else if (e.SourceType is CashbookSourceTypes.Salary or CashbookSourceTypes.SalaryAdvance or CashbookSourceTypes.Payslip)
            {
                label = "Lương nhân viên";
            }
            else if (e.SourceType == CashbookSourceTypes.ShiftExpense)
            {
                label = !string.IsNullOrWhiteSpace(e.CategoryName) ? e.CategoryName.Trim() : "Chi phí tại quầy";
            }

            if (label is not null)
            {
                expensesByLabel[label] = expensesByLabel.GetValueOrDefault(label, 0m) + e.Amount;
            }
        }

        var breakdown = expensesByLabel
            .Where(kv => kv.Value > 0m)
            .OrderByDescending(kv => kv.Value)
            .Select(kv => new DashboardExpenseLineDto(kv.Key, kv.Value))
            .ToList();

        return new DashboardCashbookFlows(offPosSales, breakdown, otherIncome);
    }

    public async Task<decimal> GetShrinkageLossAsync(
        Guid? branchId,
        IReadOnlySet<Guid> activeBranchIds,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default)
    {
        var scopedBranchIds = branchId.HasValue
            ? activeBranchIds
            : await ResolveAllNonDeletedBranchIdsAsync(activeBranchIds, ct);

        var stocktakeQuery = _context.Stocktakes
            .AsNoTracking()
            .Include(s => s.Lines)
            .Where(s => !s.IsDeleted && (s.Status == "COMPLETED" || s.Status == "APPROVED"));

        if (branchId.HasValue)
            stocktakeQuery = stocktakeQuery.Where(s => s.BranchId == branchId.Value);
        else if (scopedBranchIds.Count > 0)
            stocktakeQuery = stocktakeQuery.Where(s => scopedBranchIds.Contains(s.BranchId));

        var approvedStocktakes = await stocktakeQuery
            .Where(s => (s.CompletedAt ?? s.UpdatedAt ?? s.StartedAt) >= fromUtc &&
                        (s.CompletedAt ?? s.UpdatedAt ?? s.StartedAt) < toUtc)
            .ToListAsync(ct);

        var transferQuery = _context.Transfers
            .AsNoTracking()
            .Include(t => t.Details)
            .Where(t => !t.IsDeleted &&
                        t.Status == TransferStatus.Completed &&
                        t.CompletedAt.HasValue &&
                        t.CompletedAt.Value >= fromUtc &&
                        t.CompletedAt.Value < toUtc);

        if (branchId.HasValue)
            transferQuery = transferQuery.Where(t => t.ToBranchId == branchId.Value);
        else if (scopedBranchIds.Count > 0)
            transferQuery = transferQuery.Where(t => scopedBranchIds.Contains(t.ToBranchId));

        var discrepancyTransfers = await transferQuery.ToListAsync(ct);

        var returnQuery = _context.GoodsReceiptReturns
            .AsNoTracking()
            .Include(r => r.Lines)
            .Where(r => !r.IsDeleted &&
                        r.Status == "COMPLETED" &&
                        r.CreatedAt >= fromUtc &&
                        r.CreatedAt < toUtc);

        if (branchId.HasValue)
            returnQuery = returnQuery.Where(r => r.BranchId == branchId.Value);
        else if (scopedBranchIds.Count > 0)
            returnQuery = returnQuery.Where(r => scopedBranchIds.Contains(r.BranchId));

        var completedReturns = await returnQuery.ToListAsync(ct);

        if (approvedStocktakes.Count == 0 && discrepancyTransfers.Count == 0 && completedReturns.Count == 0)
        {
            return 0m;
        }

        var allStocktakeLines = approvedStocktakes.SelectMany(s => s.Lines).Where(l => !l.IsDeleted).ToList();
        var allTransferLines = discrepancyTransfers.SelectMany(t => t.Details).Where(l => !l.IsDeleted).ToList();
        var allReturnLines = completedReturns.SelectMany(r => r.Lines).Where(l => !l.IsDeleted).ToList();

        decimal totalLoss = 0m;

        foreach (var line in allStocktakeLines)
        {
            var totalLossQty = line.VarianceQty < 0 ? Math.Abs(line.VarianceQty) : 0m;
            if (totalLossQty <= 0m || line.UnitCost <= 0m) continue;

            totalLoss += totalLossQty * line.UnitCost;
        }

        foreach (var line in allTransferLines)
        {
            var inTransitLossQty = Math.Max(0m, line.SentQuantity - line.ReceivedQuantity);
            if (inTransitLossQty <= 0m || line.UnitCost <= 0m) continue;

            totalLoss += inTransitLossQty * line.UnitCost;
        }

        foreach (var line in allReturnLines)
        {
            var inventoryOutValue = Math.Round(line.ReturnQty * line.ConversionRate * line.UnitCost, 2, MidpointRounding.AwayFromZero);
            totalLoss += inventoryOutValue - line.LineAmount;
        }

        return Math.Round(totalLoss, 0, MidpointRounding.AwayFromZero);
    }

    public async Task<DashboardFundBalances> GetLiveFundBalancesAsync(
        Guid? branchId,
        IReadOnlySet<Guid> activeBranchIds,
        CancellationToken ct = default)
    {
        var accounts = await _context.FinanceAccounts
            .AsNoTracking()
            .Where(a => a.IsActive && !a.IsDeleted)
            .Select(a => new { a.BranchId, a.AccountType, a.CurrentBalance })
            .ToListAsync(ct);

        var sharedBankBalance = accounts
            .Where(a => a.AccountType == FinanceAccountType.Bank && !a.BranchId.HasValue)
            .Sum(a => a.CurrentBalance);

        // PA-2A: Khi lọc 1 chi nhánh cụ thể chỉ cộng quỹ có BranchId == branchId; toàn chuỗi mới cộng thêm Bank dùng chung
        var scoped = branchId.HasValue
            ? accounts.Where(a => a.BranchId == branchId.Value)
            : accounts.Where(a => !a.BranchId.HasValue || activeBranchIds.Count == 0 || activeBranchIds.Contains(a.BranchId.Value));

        decimal till = 0m, safe = 0m, bank = 0m;
        foreach (var a in scoped)
        {
            switch (a.AccountType)
            {
                case FinanceAccountType.Till: till += a.CurrentBalance; break;
                case FinanceAccountType.Safe: safe += a.CurrentBalance; break;
                case FinanceAccountType.Bank: bank += a.CurrentBalance; break;
            }
        }

        return new DashboardFundBalances(till, safe, bank, sharedBankBalance);
    }

    public async Task<IReadOnlyList<DashboardRevenueTrendPointDto>> GetRevenueTrendAsync(
        Guid? branchId,
        IReadOnlySet<Guid> activeBranchIds,
        DateTime fromUtc,
        DateTime toUtc,
        bool hourly,
        TimeZoneInfo tz,
        CancellationToken ct = default)
    {
        var scopedBranchIds = branchId.HasValue
            ? activeBranchIds
            : await ResolveAllNonDeletedBranchIdsAsync(activeBranchIds, ct);

        var orders = await BuildScopedOrdersQuery(branchId, scopedBranchIds, fromUtc, toUtc, includeDetails: false)
            .Select(o => new
            {
                o.OrderDate,
                o.OrderCode,
                o.Note,
                o.TotalAmount,
                o.DiscountAmount,
                o.ReturnedAmount
            })
            .ToListAsync(ct);

        var returnedOrderCodes = orders
            .Where(o => o.ReturnedAmount > 0m)
            .Select(o => o.OrderCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        DateTime ToVnTime(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.SpecifyKind(utc, DateTimeKind.Utc), tz);

        if (hourly)
        {
            var netByHour = new decimal[24];
            foreach (var o in orders)
            {
                var hour = ToVnTime(o.OrderDate).Hour;
                var originCode = CogsCalculationHelper.ExtractExchangeOriginOrderCode(o.OrderCode, o.Note);
                var ret = !string.IsNullOrEmpty(originCode) && returnedOrderCodes.Contains(originCode) ? 0m : o.ReturnedAmount;
                netByHour[hour] += o.TotalAmount - o.DiscountAmount - ret;
            }

            var startDayVn = ToVnTime(fromUtc).Date;
            return Enumerable.Range(0, 24)
                .Select(h => new DashboardRevenueTrendPointDto(
                    TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(startDayVn.AddHours(h), DateTimeKind.Unspecified), tz),
                    netByHour[h]))
                .ToList();
        }

        var netByDay = new Dictionary<DateTime, decimal>();
        foreach (var o in orders)
        {
            var day = ToVnTime(o.OrderDate).Date;
            var originCode = CogsCalculationHelper.ExtractExchangeOriginOrderCode(o.OrderCode, o.Note);
            var ret = !string.IsNullOrEmpty(originCode) && returnedOrderCodes.Contains(originCode) ? 0m : o.ReturnedAmount;
            netByDay[day] = netByDay.GetValueOrDefault(day, 0m) + o.TotalAmount - o.DiscountAmount - ret;
        }

        var startDateVn = ToVnTime(fromUtc).Date;
        var endDateVn = ToVnTime(toUtc.AddTicks(-1)).Date;
        var points = new List<DashboardRevenueTrendPointDto>();
        for (var d = startDateVn; d <= endDateVn; d = d.AddDays(1))
        {
            points.Add(new DashboardRevenueTrendPointDto(
                TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(d, DateTimeKind.Unspecified), tz),
                netByDay.GetValueOrDefault(d, 0m)));
        }

        return points;
    }

    public async Task<IReadOnlyList<DashboardTopProductDto>> GetTopSellingProductsAsync(
        Guid? branchId,
        IReadOnlySet<Guid> activeBranchIds,
        DateTime fromUtc,
        DateTime toUtc,
        int limit,
        CancellationToken ct = default)
    {
        var scopedBranchIds = branchId.HasValue
            ? activeBranchIds
            : await ResolveAllNonDeletedBranchIdsAsync(activeBranchIds, ct);

        var orders = await BuildScopedOrdersQuery(branchId, scopedBranchIds, fromUtc, toUtc, includeDetails: true)
            .ToListAsync(ct);

        var returnedOriginCodesInPeriod = orders
            .Where(o => o.ReturnedAmount > 0m)
            .Select(o => CogsCalculationHelper.ExtractExchangeOriginOrderCode(o.OrderCode, o.Note))
            .Where(code => !string.IsNullOrEmpty(code))
            .Select(code => code!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var detailEntries = orders
            .SelectMany(o => o.Details.Select(d => new
            {
                Detail = d,
                ShouldApplyExplicitReturn = o.ReturnedAmount > 0m || returnedOriginCodesInPeriod.Contains(o.OrderCode)
            }))
            .ToList();

        if (detailEntries.Count == 0)
        {
            return Array.Empty<DashboardTopProductDto>();
        }

        var productIds = detailEntries.Select(x => x.Detail.ProductId).Distinct().ToList();
        var productMap = await _context.Products
            .AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Name, CostPrice = p.CostPrice ?? 0m })
            .ToDictionaryAsync(p => p.Id, p => new { p.Name, p.CostPrice }, ct);

        return detailEntries
            .GroupBy(x => x.Detail.ProductId)
            .Select(g =>
            {
                var prodInfo = productMap.GetValueOrDefault(g.Key);
                var name = !string.IsNullOrWhiteSpace(prodInfo?.Name)
                    ? prodInfo.Name
                    : (g.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.Detail.ProductName))?.Detail.ProductName ?? "Sản phẩm bán lẻ");

                decimal netQty = 0m;
                decimal netRev = 0m;

                foreach (var entry in g)
                {
                    var item = entry.Detail;
                    var convRate = CogsCalculationHelper.GetEffectiveConversionRate(item);
                    var catalogCost = prodInfo?.CostPrice ?? 0m;
                    var lineRev = CogsCalculationHelper.CalculateLineNetRevenue(item);
                    var lineQty = item.Qty;

                    if (entry.ShouldApplyExplicitReturn &&
                        CogsCalculationHelper.TryCalculateExplicitLineReturn(item, catalogCost, out var retBaseQty, out _))
                    {
                        var retSoldQty = Math.Min(item.Qty, retBaseQty / convRate);
                        lineQty = Math.Max(0m, item.Qty - retSoldQty);
                        var ratio = item.Qty > 0m ? (retSoldQty / item.Qty) : 0m;
                        lineRev = Math.Max(0m, lineRev - Math.Round(lineRev * ratio, 0, MidpointRounding.AwayFromZero));
                    }

                    netQty += lineQty;
                    netRev += lineRev;
                }

                return new DashboardTopProductDto(g.Key, name, netQty, netRev);
            })
            .Where(x => x.QuantitySold > 0m || x.Revenue > 0m)
            .OrderByDescending(x => x.Revenue)
            .ThenByDescending(x => x.QuantitySold)
            .Take(limit)
            .ToList();
    }

    public Task<int> GetExpiryWarningCountAsync(
        string tenantId,
        Guid? branchId,
        DateTime expiryCutoffUtc,
        CancellationToken ct = default)
    {
        return (from bs in _context.BranchStocks.AsNoTracking()
                join product in _context.Products.AsNoTracking() on bs.ProductId equals product.Id
                where bs.TenantId == tenantId && product.TenantId == tenantId &&
                      !bs.IsDeleted && !product.IsDeleted &&
                      (!branchId.HasValue || bs.BranchId == branchId.Value) &&
                      bs.QuantityOnHand > 0 &&
                      bs.ExpiryDate.HasValue &&
                      bs.ExpiryDate.Value < expiryCutoffUtc
                select bs.Id).CountAsync(ct);
    }

    private IQueryable<Order> BuildScopedOrdersQuery(
        Guid? branchId,
        IReadOnlySet<Guid> activeBranchIds,
        DateTime fromUtc,
        DateTime toUtc,
        bool includeDetails)
    {
        IQueryable<Order> query = _context.Orders.AsNoTracking();
        if (includeDetails)
        {
            query = query.Include(o => o.Details);
        }

        query = query.WhereBillableForRevenue(fromUtc, toUtc);

        if (branchId.HasValue)
            return query.Where(o => o.BranchId == branchId.Value);

        return activeBranchIds.Count > 0
            ? query.Where(o => activeBranchIds.Contains(o.BranchId))
            : query;
    }

    private static IQueryable<CashbookEntry> ApplyBranchScope(
        IQueryable<CashbookEntry> query,
        Guid? branchId,
        IReadOnlySet<Guid> activeBranchIds)
    {
        if (branchId.HasValue)
            return query.Where(e => e.BranchId == branchId.Value);

        return activeBranchIds.Count > 0
            ? query.Where(e => !e.BranchId.HasValue || activeBranchIds.Contains(e.BranchId.Value))
            : query;
    }

    private static decimal SumDeduplicatedReturns(IEnumerable<(string OrderCode, string? Note, decimal ReturnedAmount)> orders)
    {
        var all = orders.Where(o => o.ReturnedAmount > 0m).ToList();
        if (all.Count == 0) return 0m;

        var returnedCodes = all.Select(o => o.OrderCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        decimal total = 0m;
        foreach (var o in all)
        {
            var originCode = CogsCalculationHelper.ExtractExchangeOriginOrderCode(o.OrderCode, o.Note);
            if (!string.IsNullOrEmpty(originCode) && returnedCodes.Contains(originCode))
            {
                continue;
            }
            total += o.ReturnedAmount;
        }
        return total;
    }

    private async Task<IReadOnlySet<Guid>> ResolveAllNonDeletedBranchIdsAsync(
        IReadOnlySet<Guid> fallbackBranchIds,
        CancellationToken ct)
    {
        var nonDeletedBranchIds = await _context.Branches
            .AsNoTracking()
            .Where(b => !b.IsDeleted)
            .Select(b => b.Id)
            .ToListAsync(ct);

        if (nonDeletedBranchIds.Count == 0)
        {
            return fallbackBranchIds;
        }

        var merged = nonDeletedBranchIds.ToHashSet();
        foreach (var id in fallbackBranchIds)
        {
            merged.Add(id);
        }
        return merged;
    }

    private async Task<HashSet<Guid>> LoadVoidedCashbookEntryIdsAsync(CancellationToken ct)
    {
        var ids = await _context.CashbookEntries
            .AsNoTracking()
            .Where(r => r.SourceType == CashbookSourceTypes.Compensating ||
                        r.SourceType == CashbookSourceTypes.Reversal ||
                        r.SourceType == CashbookSourceTypes.ExpenseReversal)
            .Select(r => r.ReversedEntryId ?? r.SourceId)
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .ToListAsync(ct);

        return ids.ToHashSet();
    }
}
