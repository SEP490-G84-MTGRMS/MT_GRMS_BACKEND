using MT_GRMS.Domain.Entities.GoodsReceipts;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Reports;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public class PnLReportRepository : IPnLReportRepository
{
    private readonly AppDbContext _context;

    public PnLReportRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<string?> GetBranchNameAsync(Guid branchId, CancellationToken ct = default)
    {
        return await _context.Branches.AsNoTracking()
            .Where(b => b.Id == branchId)
            .Select(b => b.Name)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<RevenueAggregation> GetRevenueAsync(Guid? branchId, DateTime fromDate, DateTime toDate, CancellationToken ct = default)
    {
        // Bao gồm cả đơn đã thanh toán (PAID) và đơn bán nợ (DEBT) theo nguyên tắc dồn tích doanh thu
        var query = BuildBillableOrdersQuery(branchId, fromDate, toDate, includeDetails: false);

        var gross = await query.SumAsync(o => (decimal?)o.TotalAmount, ct) ?? 0m;
        var discounts = await query.SumAsync(o => (decimal?)o.DiscountAmount, ct) ?? 0m;
        var totalOrders = await query.CountAsync(ct);

        // Doanh thu hàng trả lại từ các đơn hợp lệ (loại đơn hủy và tránh cộng đúp khi cả DT... lẫn đơn gốc đều ghi ReturnedAmount > 0)
        var returnQuery = _context.Orders.AsNoTracking().AsQueryable();
        if (branchId.HasValue)
        {
            returnQuery = returnQuery.Where(o => o.BranchId == branchId.Value);
        }
        var returnOrders = await returnQuery
            .Where(o => o.CreatedAt >= fromDate && o.CreatedAt <= toDate &&
                        o.Status != "Cancelled" &&
                        o.ReturnedAmount > 0m)
            .Select(o => new { o.OrderCode, o.Note, o.ReturnedAmount })
            .ToListAsync(ct);

        var returnedOrderCodes = returnOrders
            .Select(o => o.OrderCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        decimal salesReturns = 0m;
        foreach (var ro in returnOrders)
        {
            var originCode = CogsCalculationHelper.ExtractExchangeOriginOrderCode(
                new Order { OrderCode = ro.OrderCode, Note = ro.Note });
            if (!string.IsNullOrEmpty(originCode) && returnedOrderCodes.Contains(originCode))
            {
                continue;
            }
            salesReturns += ro.ReturnedAmount;
        }

        // Cộng thêm doanh thu ngoài POS (phiếu thu tay Sổ quỹ có IsTaxApplicable = true) để khớp 100% với Thuế & Sổ S2c
        var manualRevenueQuery = _context.CashbookEntries.AsNoTracking().Where(e =>
            e.OccurredAtUtc >= fromDate &&
            e.OccurredAtUtc <= toDate &&
            e.IsTaxApplicable &&
            ((e.SourceType == "MANUAL" && e.EntryType == CashbookEntryType.Receipt) ||
             (e.SourceType == "COMPENSATING" && e.EntryType == CashbookEntryType.Payment)));
        if (branchId.HasValue)
        {
            manualRevenueQuery = manualRevenueQuery.Where(e => e.BranchId == branchId.Value);
        }
        var manualTaxableRevenue = await manualRevenueQuery
            .SumAsync(e => (decimal?)(e.EntryType == CashbookEntryType.Receipt ? e.Amount : -e.Amount), ct) ?? 0m;

        return new RevenueAggregation(gross + manualTaxableRevenue, discounts, salesReturns, totalOrders);
    }

    public async Task<CogsAggregation> GetCogsAsync(Guid? branchId, DateTime fromDate, DateTime toDate, CancellationToken ct = default)
    {
        var orders = await BuildBillableOrdersQuery(branchId, fromDate, toDate, includeDetails: true)
            .ToListAsync(ct);

        var productIds = orders.SelectMany(o => o.Details).Select(i => i.ProductId).Distinct().ToList();
        var productCostDict = await LoadProductCostMapAsync(productIds, ct);
        var weightedBaseCostByProduct = await LoadWeightedBaseCostByProductAsync(productIds, branchId, toDate, ct);

        decimal actualCogs = 0m;
        decimal weightedAvgRawCogs = 0m;
        decimal fefoSpecificRawCogs = 0m;
        decimal returnCogs = 0m;
        decimal returnWeightedCogs = 0m;
        decimal returnFefoCogs = 0m;
        decimal orphanReturns = 0m;
        int itemsWithCost = 0;
        int totalItemsCount = 0;

        var orderCodeSet = orders.Select(o => o.OrderCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var order in orders)
        {
            decimal orderActualCogs = 0m;
            decimal orderFefoCogs = 0m;
            decimal orderWeightedCogs = 0m;
            decimal orderExplicitRetFefo = 0m;
            decimal orderExplicitRetWeighted = 0m;
            bool hasExplicitReturn = false;

            foreach (var item in order.Details)
            {
                totalItemsCount++;
                var convRate = CogsCalculationHelper.GetEffectiveConversionRate(item);
                var catalogCost = productCostDict.GetValueOrDefault(item.ProductId, 0m);
                var (itemCost, hasCost) = CogsCalculationHelper.ResolveEffectiveLineUnitCost(item, catalogCost);

                decimal fefoUnitCost = hasCost ? itemCost : 0m;
                var grnAvgBaseCost = weightedBaseCostByProduct.GetValueOrDefault(item.ProductId, 0m);
                decimal weightedUnitCost;
                if (grnAvgBaseCost > 0m)
                {
                    weightedUnitCost = grnAvgBaseCost * convRate;
                }
                else if (catalogCost > 0m)
                {
                    weightedUnitCost = catalogCost * convRate;
                }
                else if (hasCost)
                {
                    weightedUnitCost = itemCost;
                }
                else
                {
                    weightedUnitCost = 0m;
                }

                if (hasCost)
                {
                    orderActualCogs += item.Quantity * itemCost;
                    itemsWithCost++;
                }

                orderFefoCogs += item.Quantity * fefoUnitCost;
                orderWeightedCogs += item.Quantity * weightedUnitCost;

                // Phương án B: ưu tiên trừ COGS đích danh theo đúng lô/số lượng thực trả (StockAllocationsJson.ReturnedBase)
                decimal? effectiveWeightedBase = grnAvgBaseCost > 0m
                    ? grnAvgBaseCost
                    : (catalogCost > 0m ? catalogCost : (decimal?)null);

                if (CogsCalculationHelper.TryCalculateExplicitLineReturn(
                    item,
                    catalogCost,
                    effectiveWeightedBase,
                    out _,
                    out var lineRetFefo,
                    out var lineRetWeighted))
                {
                    hasExplicitReturn = true;
                    orderExplicitRetFefo += lineRetFefo;
                    orderExplicitRetWeighted += lineRetWeighted;
                }
            }

            actualCogs += orderActualCogs;
            fefoSpecificRawCogs += orderFefoCogs;
            weightedAvgRawCogs += orderWeightedCogs;

            if (hasExplicitReturn)
            {
                returnCogs += Math.Min(orderActualCogs, orderExplicitRetFefo);
                returnFefoCogs += Math.Min(orderFefoCogs, orderExplicitRetFefo);
                returnWeightedCogs += Math.Min(orderWeightedCogs, orderExplicitRetWeighted);
            }
            else if (order.ReturnedAmount > 0m)
            {
                var originCode = CogsCalculationHelper.ExtractExchangeOriginOrderCode(order);
                if (!string.IsNullOrEmpty(originCode) && orderCodeSet.Contains(originCode))
                {
                    continue;
                }

                var orderPostDiscountRev = Math.Max(0m, order.TotalAmount - order.DiscountAmount);
                if (orderPostDiscountRev > 0m)
                {
                    returnCogs += CogsCalculationHelper.CalculateFallbackReturnCogs(order.ReturnedAmount, orderPostDiscountRev, orderActualCogs);
                    returnFefoCogs += CogsCalculationHelper.CalculateFallbackReturnCogs(order.ReturnedAmount, orderPostDiscountRev, orderFefoCogs);
                    returnWeightedCogs += CogsCalculationHelper.CalculateFallbackReturnCogs(order.ReturnedAmount, orderPostDiscountRev, orderWeightedCogs);
                }
                else
                {
                    orphanReturns += order.ReturnedAmount;
                }
            }
        }

        if (totalItemsCount == 0 && orders.Count == 0)
        {
            return new CogsAggregation(0m, "ACTUAL", 0m, null, 0m, 0m);
        }

        // Fallback cho các khoản trả hàng phát sinh từ đơn kỳ trước (không thuộc tập đơn bán kỳ này)
        var totalPostDiscountRevenue = orders.Sum(o => Math.Max(0m, o.TotalAmount - o.DiscountAmount));
        if (orphanReturns > 0m && totalPostDiscountRevenue > 0m)
        {
            returnCogs += CogsCalculationHelper.CalculateFallbackReturnCogs(orphanReturns, totalPostDiscountRevenue, actualCogs);
            returnFefoCogs += CogsCalculationHelper.CalculateFallbackReturnCogs(orphanReturns, totalPostDiscountRevenue, fefoSpecificRawCogs);
            returnWeightedCogs += CogsCalculationHelper.CalculateFallbackReturnCogs(orphanReturns, totalPostDiscountRevenue, weightedAvgRawCogs);
        }

        var finalCogs = Math.Max(0m, actualCogs - returnCogs);
        var finalWeightedCogs = Math.Max(0m, weightedAvgRawCogs - returnWeightedCogs);
        var finalFefoCogs = Math.Max(0m, fefoSpecificRawCogs - returnFefoCogs);

        if (itemsWithCost == 0)
        {
            return new CogsAggregation(
                0m,
                "MISSING_COST",
                0m,
                "Chưa thiết lập giá vốn gốc cho sản phẩm trong kỳ. Hệ thống chỉ tính theo giá gốc thực tế (không ước tính 70%), vui lòng bổ sung giá nhập.",
                finalWeightedCogs,
                0m
            );
        }

        if (itemsWithCost < totalItemsCount)
        {
            return new CogsAggregation(
                finalCogs,
                "MIXED",
                0m,
                $"Có {totalItemsCount - itemsWithCost}/{totalItemsCount} mặt hàng chưa khai báo giá gốc (ghi nhận 0đ giá vốn theo quy tắc giá gốc thực tế, vui lòng bổ sung giá nhập).",
                finalWeightedCogs,
                finalFefoCogs
            );
        }

        return new CogsAggregation(finalCogs, "ACTUAL", 0m, null, finalWeightedCogs, finalFefoCogs);
    }

    public async Task<List<CategoryExpenseItem>> GetOperatingExpensesAsync(Guid? branchId, DateTime fromDate, DateTime toDate, CancellationToken ct = default)
    {
        var query = _context.ExpenseVouchers.AsQueryable();

        if (branchId.HasValue)
        {
            query = query.Where(e => e.BranchId == branchId.Value);
        }

        // Lọc nhất quán theo đúng 1 mốc hạch toán ExpenseDate (đồng nhất với S2c-HKD, tránh double-count qua 2 kỳ)
        query = query.Where(e =>
            e.ExpenseDate >= fromDate && e.ExpenseDate <= toDate &&
            (e.Status == ExpenseVoucherStatus.Approved || e.Status == ExpenseVoucherStatus.Paid) &&
            e.Nature == FinancialNature.OperatingExpense &&
            !e.Category.ToLower().Contains("capital") &&
            !e.Category.ToLower().Contains("equity") &&
            !e.Category.ToLower().Contains("vốn") &&
            !e.Category.ToLower().Contains("rút vốn"));

        var groups = await query
            .GroupBy(e => e.Category)
            .Select(g => new CategoryExpenseItem(g.Key, g.Sum(x => x.Amount)))
            .ToListAsync(ct);

        // Cộng thêm các phiếu chi chi phí dịch vụ lập trực tiếp từ Sổ quỹ (kiểu KiotViet, không đi qua ExpenseVouchers)
        var manualOpexQuery = _context.CashbookEntries.AsNoTracking().Where(e =>
            e.OccurredAtUtc >= fromDate && e.OccurredAtUtc <= toDate &&
            ((e.SourceType == "MANUAL" && e.EntryType == CashbookEntryType.Payment) ||
             (e.SourceType == "COMPENSATING" && e.EntryType == CashbookEntryType.Receipt)) &&
            e.CategoryCode != "OWNER_DRAW" &&
            e.CategoryCode != "ASSET_PURCHASE" &&
            e.CategoryCode != "TAX_PAYMENT");
        if (branchId.HasValue)
        {
            manualOpexQuery = manualOpexQuery.Where(e => e.BranchId == branchId.Value);
        }

        var manualOpexList = await manualOpexQuery
            .Select(e => new { e.CategoryName, e.Description, e.EntryType, e.Amount })
            .ToListAsync(ct);

        var combined = groups.ToDictionary(x => x.Category, x => x.Amount, StringComparer.OrdinalIgnoreCase);
        foreach (var item in manualOpexList)
        {
            var categoryLabel = !string.IsNullOrWhiteSpace(item.CategoryName)
                ? item.CategoryName
                : (!string.IsNullOrWhiteSpace(item.Description) ? item.Description : "Chi phí khác");
            var signedAmount = item.EntryType == CashbookEntryType.Payment ? item.Amount : -item.Amount;
            combined[categoryLabel] = combined.GetValueOrDefault(categoryLabel, 0m) + signedAmount;
        }

        return combined
            .Where(kv => kv.Value > 0m)
            .Select(kv => new CategoryExpenseItem(kv.Key, kv.Value))
            .OrderByDescending(x => x.Amount)
            .ToList();
    }

    public async Task<List<TopProductPnLItem>> GetTopProductsAsync(Guid? branchId, DateTime fromDate, DateTime toDate, int limit = 10, CancellationToken ct = default)
    {
        var orders = await BuildBillableOrdersQuery(branchId, fromDate, toDate, includeDetails: true)
            .ToListAsync(ct);

        var allDetails = orders.SelectMany(o => o.Details).ToList();
        if (allDetails.Count == 0)
        {
            return new List<TopProductPnLItem>();
        }

        var productIds = allDetails.Select(d => d.ProductId).Distinct().ToList();
        var productDict = await _context.Products
            .AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, p.ProductCode, p.Name, CostPrice = p.CostPrice ?? 0m })
            .ToDictionaryAsync(p => p.Id, p => new { p.ProductCode, p.Name, p.CostPrice }, ct);

        var grouped = allDetails
            .GroupBy(d => d.ProductId)
            .Select(g =>
            {
                var prodInfo = productDict.GetValueOrDefault(g.Key);
                var code = !string.IsNullOrWhiteSpace(prodInfo?.ProductCode)
                    ? prodInfo.ProductCode
                    : $"SP-{g.Key.ToString()[..6].ToUpperInvariant()}";
                var name = !string.IsNullOrWhiteSpace(prodInfo?.Name)
                    ? prodInfo.Name
                    : (g.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.ProductName))?.ProductName ?? "Sản phẩm bán lẻ");

                decimal qty = 0m;
                decimal rev = 0m;
                decimal cogs = 0m;

                foreach (var item in g)
                {
                    var itemQty = item.Qty;
                    var convRate = CogsCalculationHelper.GetEffectiveConversionRate(item);
                    var catalogCost = prodInfo?.CostPrice ?? 0m;
                    var lineRev = CogsCalculationHelper.CalculateLineNetRevenue(item);
                    var (unitCost, _) = CogsCalculationHelper.ResolveEffectiveLineUnitCost(item, catalogCost);
                    var lineCogs = itemQty * unitCost;

                    var netQty = itemQty;
                    if (CogsCalculationHelper.TryCalculateExplicitLineReturn(
                        item,
                        catalogCost,
                        null,
                        out var returnedBaseQty,
                        out var returnedCogs,
                        out _))
                    {
                        var returnedSoldQty = Math.Min(itemQty, returnedBaseQty / convRate);
                        netQty = Math.Max(0m, itemQty - returnedSoldQty);
                        var returnedRevRatio = itemQty > 0m ? (returnedSoldQty / itemQty) : 0m;
                        lineRev = Math.Max(0m, lineRev - Math.Round(lineRev * returnedRevRatio, 2, MidpointRounding.AwayFromZero));
                        lineCogs = Math.Max(0m, lineCogs - returnedCogs);
                    }

                    qty += netQty;
                    rev += lineRev;
                    cogs += lineCogs;
                }

                var profit = rev - cogs;
                var marginPct = rev > 0 ? Math.Round((profit / rev) * 100m, 1, MidpointRounding.AwayFromZero) : 0m;

                return new TopProductPnLItem(
                    g.Key,
                    code,
                    name,
                    qty,
                    rev,
                    cogs,
                    profit,
                    marginPct
                );
            })
            .OrderByDescending(x => x.Profit)
            .ThenByDescending(x => x.Revenue)
            .Take(limit)
            .ToList();

        return grouped;
    }

    public async Task<List<DailyPnLItem>> GetDailyTrendAsync(Guid? branchId, DateTime fromDate, DateTime toDate, CancellationToken ct = default)
    {
        // 1. Gom Orders & bảng giá vốn trong toàn kỳ
        var orders = await BuildBillableOrdersQuery(branchId, fromDate, toDate, includeDetails: true)
            .ToListAsync(ct);
        var productIds = orders.SelectMany(o => o.Details).Select(i => i.ProductId).Distinct().ToList();
        var productCostDict = await LoadProductCostMapAsync(productIds, ct);

        // 2. Gom chi phí trong toàn kỳ (1 query)
        var expenseQuery = _context.ExpenseVouchers.AsNoTracking().AsQueryable();
        if (branchId.HasValue) expenseQuery = expenseQuery.Where(e => e.BranchId == branchId.Value);
        var expenses = await expenseQuery
            .Where(e =>
                e.ExpenseDate >= fromDate && e.ExpenseDate <= toDate &&
                (e.Status == ExpenseVoucherStatus.Approved || e.Status == ExpenseVoucherStatus.Paid) &&
                e.Nature == FinancialNature.OperatingExpense &&
                !e.Category.ToLower().Contains("capital") &&
                !e.Category.ToLower().Contains("equity") &&
                !e.Category.ToLower().Contains("vốn") &&
                !e.Category.ToLower().Contains("rút vốn"))
            .ToListAsync(ct);

        // 2B. Cộng thêm phiếu chi chi phí vận hành lập trực tiếp từ Sổ quỹ (không cộng đúp ExpenseVouchers)
        var manualOpexQuery = _context.CashbookEntries.AsNoTracking().Where(e =>
            e.OccurredAtUtc >= fromDate && e.OccurredAtUtc <= toDate &&
            ((e.SourceType == "MANUAL" && e.EntryType == CashbookEntryType.Payment) ||
             (e.SourceType == "COMPENSATING" && e.EntryType == CashbookEntryType.Receipt)) &&
            e.CategoryCode != "OWNER_DRAW" &&
            e.CategoryCode != "ASSET_PURCHASE" &&
            e.CategoryCode != "TAX_PAYMENT");
        if (branchId.HasValue) manualOpexQuery = manualOpexQuery.Where(e => e.BranchId == branchId.Value);
        var manualOpexEntries = await manualOpexQuery
            .Select(e => new { e.OccurredAtUtc, e.EntryType, e.Amount })
            .ToListAsync(ct);

        // 3. Gom doanh thu ngoài POS theo ngày (khớp 100% với GetRevenueAsync và S2c-HKD)
        var manualRevenueQuery = _context.CashbookEntries.AsNoTracking().Where(e =>
            e.OccurredAtUtc >= fromDate &&
            e.OccurredAtUtc <= toDate &&
            e.IsTaxApplicable &&
            ((e.SourceType == "MANUAL" && e.EntryType == CashbookEntryType.Receipt) ||
             (e.SourceType == "COMPENSATING" && e.EntryType == CashbookEntryType.Payment)));
        if (branchId.HasValue) manualRevenueQuery = manualRevenueQuery.Where(e => e.BranchId == branchId.Value);
        var manualRevenues = await manualRevenueQuery
            .Select(e => new { e.OccurredAtUtc, e.EntryType, e.Amount })
            .ToListAsync(ct);

        // Chuẩn hóa ngày báo cáo theo múi giờ Việt Nam (UTC+7)
        var vnTz = MT_GRMS.Application.Tax.HouseholdTaxService.GetVietnamTimeZone();
        DateTime ToReportDate(DateTime dt) =>
            (dt.Kind == DateTimeKind.Utc ? TimeZoneInfo.ConvertTimeFromUtc(dt, vnTz) : dt).Date;
        DateTime GetEffectiveExpenseDate(ExpenseVoucher e) => e.ExpenseDate;

        var orderCodeSet = orders.Select(o => o.OrderCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var returnedOrderCodeSet = orders
            .Where(o => o.ReturnedAmount > 0m)
            .Select(o => o.OrderCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ordersByDay = orders.GroupBy(o => ToReportDate(o.CreatedAt)).ToDictionary(g => g.Key, g => g.ToList());
        var expensesByDay = expenses.GroupBy(e => ToReportDate(GetEffectiveExpenseDate(e))).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
        foreach (var opexGroup in manualOpexEntries.GroupBy(e => ToReportDate(e.OccurredAtUtc)))
        {
            var netOpex = opexGroup.Sum(x => x.EntryType == CashbookEntryType.Payment ? x.Amount : -x.Amount);
            expensesByDay[opexGroup.Key] = expensesByDay.GetValueOrDefault(opexGroup.Key, 0m) + netOpex;
        }
        var manualRevByDay = manualRevenues
            .GroupBy(e => ToReportDate(e.OccurredAtUtc))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.EntryType == CashbookEntryType.Receipt ? x.Amount : -x.Amount));

        var result = new List<DailyPnLItem>();
        var current = ToReportDate(fromDate);
        var end = ToReportDate(toDate);

        while (current <= end)
        {
            decimal grossRev = manualRevByDay.GetValueOrDefault(current, 0m);
            decimal discounts = 0m;
            decimal dayReturns = 0m;
            decimal dayCogs = 0m;
            decimal dayOrphanReturns = 0m;

            if (ordersByDay.TryGetValue(current, out var dayOrders))
            {
                grossRev += dayOrders.Sum(o => o.TotalAmount);
                discounts = dayOrders.Sum(o => o.DiscountAmount);

                foreach (var order in dayOrders)
                {
                    decimal orderCogs = 0m;
                    decimal orderExplicitRetCogs = 0m;
                    bool hasExplicitReturn = false;

                    foreach (var item in order.Details)
                    {
                        var catalogCost = productCostDict.GetValueOrDefault(item.ProductId, 0m);
                        var (itemCost, hasCost) = CogsCalculationHelper.ResolveEffectiveLineUnitCost(item, catalogCost);
                        if (hasCost)
                        {
                            orderCogs += item.Quantity * itemCost;
                        }

                        if (CogsCalculationHelper.TryCalculateExplicitLineReturn(
                            item,
                            catalogCost,
                            null,
                            out _,
                            out var lineRetCogs,
                            out _))
                        {
                            hasExplicitReturn = true;
                            orderExplicitRetCogs += lineRetCogs;
                        }
                    }

                    var originCode = CogsCalculationHelper.ExtractExchangeOriginOrderCode(order);
                    var isDuplicateRevenueReturn = !string.IsNullOrEmpty(originCode) && returnedOrderCodeSet.Contains(originCode);
                    var isDuplicateReturnRecord = !string.IsNullOrEmpty(originCode) && orderCodeSet.Contains(originCode);
                    if (!isDuplicateRevenueReturn && order.ReturnedAmount > 0m)
                    {
                        dayReturns += order.ReturnedAmount;
                    }

                    if (hasExplicitReturn)
                    {
                        dayCogs += Math.Max(0m, orderCogs - Math.Min(orderCogs, orderExplicitRetCogs));
                    }
                    else if (!isDuplicateReturnRecord && order.ReturnedAmount > 0m)
                    {
                        var orderPostDiscountRev = Math.Max(0m, order.TotalAmount - order.DiscountAmount);
                        if (orderPostDiscountRev > 0m)
                        {
                            var orderRetCogs = CogsCalculationHelper.CalculateFallbackReturnCogs(order.ReturnedAmount, orderPostDiscountRev, orderCogs);
                            dayCogs += Math.Max(0m, orderCogs - orderRetCogs);
                        }
                        else
                        {
                            dayCogs += orderCogs;
                            dayOrphanReturns += order.ReturnedAmount;
                        }
                    }
                    else
                    {
                        dayCogs += orderCogs;
                    }
                }
            }

            var dayPostDiscountRev = Math.Max(0m, grossRev - discounts);
            if (dayOrphanReturns > 0m && dayPostDiscountRev > 0m && dayCogs > 0m)
            {
                var orphanRetCogs = CogsCalculationHelper.CalculateFallbackReturnCogs(dayOrphanReturns, dayPostDiscountRev, dayCogs);
                dayCogs = Math.Max(0m, dayCogs - orphanRetCogs);
            }

            var netRev = Math.Max(0m, grossRev - discounts - dayReturns);
            var dayExp = expensesByDay.GetValueOrDefault(current, 0m);

            result.Add(new DailyPnLItem(
                current,
                netRev,
                dayCogs,
                dayExp
            ));

            current = current.AddDays(1);
        }

        return result;
    }

    public async Task<decimal> GetShrinkageLossAsync(Guid? branchId, DateTime fromDate, DateTime toDate, CancellationToken ct = default)
    {
        var stocktakeQuery = _context.Stocktakes
            .AsNoTracking()
            .Include(s => s.Lines)
            .Where(s => !s.IsDeleted && s.Status == "APPROVED");

        if (branchId.HasValue)
        {
            stocktakeQuery = stocktakeQuery.Where(s => s.BranchId == branchId.Value);
        }

        var approvedStocktakes = await stocktakeQuery
            .Where(s => (s.ReviewedAt ?? s.UpdatedAt ?? s.StartedAt) >= fromDate &&
                        (s.ReviewedAt ?? s.UpdatedAt ?? s.StartedAt) <= toDate)
            .ToListAsync(ct);

        // Include both missing and damaged items from completed inter-branch transfers (Sent - Received).
        // Damaged items are no longer added into BranchStocks.QuantityOnHand, so recognizing them here does not double-count.
        var transferQuery = _context.Transfers
            .AsNoTracking()
            .Include(t => t.Details)
            .Where(t => !t.IsDeleted &&
                        t.Status == TransferStatus.Completed &&
                        t.CompletionResult == TransferCompletionResult.ReceivedWithDiscrepancy &&
                        t.ReceivedAt.HasValue &&
                        t.ReceivedAt.Value >= fromDate &&
                        t.ReceivedAt.Value <= toDate);

        if (branchId.HasValue)
        {
            transferQuery = transferQuery.Where(t => t.ToBranchId == branchId.Value);
        }

        var discrepancyTransfers = await transferQuery.ToListAsync(ct);

        // Include chênh lệch xuất trả hàng nhập (InventoryOutValue - LineAmount) từ các phiếu trả hàng COMPLETED.
        var returnQuery = _context.GoodsReceiptReturns
            .AsNoTracking()
            .Include(r => r.Lines)
            .Where(r => !r.IsDeleted &&
                        r.Status == "COMPLETED" &&
                        r.CreatedAt >= fromDate &&
                        r.CreatedAt <= toDate);

        if (branchId.HasValue)
        {
            returnQuery = returnQuery.Where(r => r.BranchId == branchId.Value);
        }

        var completedReturns = await returnQuery.ToListAsync(ct);

        if (approvedStocktakes.Count == 0 && discrepancyTransfers.Count == 0 && completedReturns.Count == 0)
        {
            return 0m;
        }

        var allStocktakeLines = approvedStocktakes.SelectMany(s => s.Lines).Where(l => !l.IsDeleted).ToList();
        var allTransferLines = discrepancyTransfers.SelectMany(t => t.Details).Where(l => !l.IsDeleted).ToList();
        var allReturnLines = completedReturns.SelectMany(r => r.Lines).Where(l => !l.IsDeleted).ToList();

        var missingCostProductIds = allStocktakeLines
            .Where(l => l.UnitCost <= 0m)
            .Select(l => l.ProductId)
            .Concat(allTransferLines.Where(l => l.UnitPrice <= 0m).Select(l => l.ProductId))
            .Distinct()
            .ToList();

        var productCostDict = missingCostProductIds.Count > 0
            ? await _context.Products.AsNoTracking()
                .Where(p => missingCostProductIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.CostPrice ?? 0m, ct)
            : new Dictionary<Guid, decimal>();

        decimal totalLoss = 0m;
        foreach (var line in allStocktakeLines)
        {
            var missingQty = line.VarianceQty < 0 ? Math.Abs(line.VarianceQty) : 0m;
            var damagedWriteOffQty = line.DamagedQty > 0 && (string.IsNullOrWhiteSpace(line.DamagedAction) || string.Equals(line.DamagedAction, "WRITE_OFF", StringComparison.OrdinalIgnoreCase))
                ? line.DamagedQty
                : 0m;
            var expiredWriteOffQty = line.ExpiredQty > 0 && (string.IsNullOrWhiteSpace(line.ExpiredAction) || string.Equals(line.ExpiredAction, "WRITE_OFF", StringComparison.OrdinalIgnoreCase))
                ? line.ExpiredQty
                : 0m;
            var totalLossQty = missingQty + damagedWriteOffQty + expiredWriteOffQty;
            if (totalLossQty <= 0m) continue;

            var unitCost = line.UnitCost > 0m
                ? line.UnitCost
                : productCostDict.GetValueOrDefault(line.ProductId, 0m);
            totalLoss += totalLossQty * unitCost;
        }

        foreach (var line in allTransferLines)
        {
            var inTransitLossQty = Math.Max(0m, line.SentQuantity - line.ReceivedQuantity);
            if (inTransitLossQty <= 0m) continue;

            var unitCost = line.UnitPrice > 0m
                ? line.UnitPrice
                : productCostDict.GetValueOrDefault(line.ProductId, 0m);
            totalLoss += inTransitLossQty * unitCost;
        }

        foreach (var line in allReturnLines)
        {
            var inventoryOutValue = Math.Round(line.ReturnQty * line.ConversionRate * line.UnitCost, 2, MidpointRounding.AwayFromZero);
            totalLoss += inventoryOutValue - line.LineAmount;
        }

        return Math.Round(totalLoss, 0, MidpointRounding.AwayFromZero);
    }

    private IQueryable<Domain.Entities.Sales.Order> BuildBillableOrdersQuery(
        Guid? branchId,
        DateTime fromDate,
        DateTime toDate,
        bool includeDetails)
    {
        IQueryable<Domain.Entities.Sales.Order> query = _context.Orders.AsNoTracking();
        if (includeDetails)
            query = query.Include(o => o.Details);
        if (branchId.HasValue)
            query = query.Where(o => o.BranchId == branchId.Value);

        return query.Where(o =>
            o.CreatedAt >= fromDate && o.CreatedAt <= toDate &&
            (o.PaymentStatus == "PAID" || o.PaymentStatus == "Paid" || o.PaymentStatus == "DEBT" || o.PaymentStatus == "Debt") &&
            o.Status != "Cancelled");
    }

    private Task<Dictionary<Guid, decimal>> LoadProductCostMapAsync(
        IReadOnlyCollection<Guid> productIds,
        CancellationToken ct)
    {
        return _context.Products
            .AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, CostPrice = p.CostPrice ?? 0m })
            .ToDictionaryAsync(p => p.Id, p => p.CostPrice, ct);
    }

    private async Task<Dictionary<Guid, decimal>> LoadWeightedBaseCostByProductAsync(
        IReadOnlyCollection<Guid> productIds,
        Guid? branchId,
        DateTime toDate,
        CancellationToken ct)
    {
        var grnQuery = _context.GoodsReceiptDetails
            .AsNoTracking()
            .Include(l => l.GoodsReceipt)
            .Include(l => l.Product)
                .ThenInclude(p => p!.Units)
            .Where(l => productIds.Contains(l.ProductId) &&
                        !l.IsDeleted &&
                        l.GoodsReceipt != null &&
                        !l.GoodsReceipt.IsDeleted &&
                        l.GoodsReceipt.Status == "COMPLETED" &&
                        l.GoodsReceipt.CreatedAt <= toDate);

        if (branchId.HasValue)
            grnQuery = grnQuery.Where(l => l.GoodsReceipt!.BranchId == branchId.Value);

        var grnLines = await grnQuery.ToListAsync(ct);

        return grnLines
            .GroupBy(l => l.ProductId)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var totalBaseQty = g.Sum(CogsCalculationHelper.CalculateReceiptBaseQuantity);
                    var totalNetAmt = g.Sum(CogsCalculationHelper.CalculateNetReceiptLineCost);
                    return totalBaseQty > 0m ? Math.Round(totalNetAmt / totalBaseQty, 4, MidpointRounding.AwayFromZero) : 0m;
                });
    }
}
