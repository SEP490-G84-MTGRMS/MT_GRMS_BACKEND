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
        var query = _context.Orders.AsQueryable();

        if (branchId.HasValue)
        {
            query = query.Where(o => o.BranchId == branchId.Value);
        }

        // Bao gồm cả đơn đã thanh toán (PAID) và đơn bán nợ (DEBT) theo nguyên tắc dồn tích doanh thu
        query = query.Where(o => o.CreatedAt >= fromDate && o.CreatedAt <= toDate &&
                                 (o.PaymentStatus == "PAID" || o.PaymentStatus == "Paid" || o.PaymentStatus == "DEBT" || o.PaymentStatus == "Debt") &&
                                 o.Status != "Cancelled");

        var gross = await query.SumAsync(o => (decimal?)o.TotalAmount, ct) ?? 0m;
        var discounts = await query.SumAsync(o => (decimal?)o.DiscountAmount, ct) ?? 0m;
        var totalOrders = await query.CountAsync(ct);

        // Doanh thu hàng trả lại từ các bút toán hoàn hàng trong sổ nợ/sổ quỹ
        var returnQuery = _context.Orders.AsQueryable();
        if (branchId.HasValue)
        {
            returnQuery = returnQuery.Where(o => o.BranchId == branchId.Value);
        }
        var salesReturns = await returnQuery
            .Where(o => o.CreatedAt >= fromDate && o.CreatedAt <= toDate)
            .SumAsync(o => (decimal?)o.ReturnedAmount, ct) ?? 0m;

        return new RevenueAggregation(gross, discounts, salesReturns, totalOrders);
    }

    public async Task<CogsAggregation> GetCogsAsync(Guid? branchId, DateTime fromDate, DateTime toDate, CancellationToken ct = default)
    {
        var query = _context.Orders.Include(o => o.Details).AsQueryable();

        if (branchId.HasValue)
        {
            query = query.Where(o => o.BranchId == branchId.Value);
        }

        var orders = await query
            .Where(o => o.CreatedAt >= fromDate && o.CreatedAt <= toDate &&
                        (o.PaymentStatus == "PAID" || o.PaymentStatus == "Paid" || o.PaymentStatus == "DEBT" || o.PaymentStatus == "Debt") &&
                        o.Status != "Cancelled")
            .ToListAsync(ct);

        var productIds = orders.SelectMany(o => o.Details).Select(i => i.ProductId).Distinct().ToList();
        var productCostDict = await _context.Products
            .AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, CostPrice = p.CostPrice ?? 0m })
            .ToDictionaryAsync(p => p.Id, p => p.CostPrice, ct);

        // Truy vấn giá nhập bình quân gia quyền từ các phiếu nhập kho (GoodsReceiptLines) và lô tồn (BranchStocks)
        var grnLines = await _context.GoodsReceiptLines
            .Include(l => l.GoodsReceipt)
            .Where(l => productIds.Contains(l.ProductId) &&
                        l.GoodsReceipt != null &&
                        l.GoodsReceipt.ReceivedAtUtc <= toDate &&
                        (l.GoodsReceipt.Status == "CONFIRMED" || l.GoodsReceipt.Status == "COMPLETED"))
            .ToListAsync(ct);

        var weightedCostByProduct = grnLines
            .GroupBy(l => l.ProductId)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var totalQty = g.Sum(x => x.AcceptedQty > 0 ? x.AcceptedQty : (x.DeliveredQty > 0 ? x.DeliveredQty : x.OrderedQty));
                    var totalAmt = g.Sum(x => x.LineAmount > 0 ? x.LineAmount : (x.UnitPrice * (x.AcceptedQty > 0 ? x.AcceptedQty : x.OrderedQty)));
                    return totalQty > 0 ? Math.Round(totalAmt / totalQty, 2, MidpointRounding.AwayFromZero) : 0m;
                }
            );

        decimal actualCogs = 0m;
        decimal weightedAvgRawCogs = 0m;
        decimal fefoSpecificRawCogs = 0m;
        int itemsWithCost = 0;
        int totalItemsCount = 0;

        foreach (var order in orders)
        {
            foreach (var item in order.Details)
            {
                totalItemsCount++;
                decimal itemCost = 0m;
                bool hasCost = false;

                // Ưu tiên 1: Giá vốn đã chốt cứng tại thời điểm xuất bán (CostPriceAtSale - FEFO / Thực tế đích danh)
                if (item.CostPriceAtSale > 0)
                {
                    itemCost = item.CostPriceAtSale;
                    hasCost = true;
                }
                // Ưu tiên 2: Fallback giá vốn trong danh mục sản phẩm hiện hành (nếu đơn cũ chưa có CostPriceAtSale)
                else if (productCostDict.TryGetValue(item.ProductId, out var catalogCost) && catalogCost > 0)
                {
                    itemCost = catalogCost;
                    hasCost = true;
                }

                decimal fefoUnitCost = hasCost ? itemCost : 0m;
                decimal weightedUnitCost = 0m;

                if (weightedCostByProduct.TryGetValue(item.ProductId, out var grnAvgCost) && grnAvgCost > 0)
                {
                    weightedUnitCost = grnAvgCost;
                }
                else if (productCostDict.TryGetValue(item.ProductId, out var catCost) && catCost > 0)
                {
                    weightedUnitCost = catCost;
                }
                else if (hasCost)
                {
                    weightedUnitCost = itemCost;
                }

                if (hasCost)
                {
                    actualCogs += item.Quantity * itemCost;
                    itemsWithCost++;
                }

                fefoSpecificRawCogs += item.Quantity * fefoUnitCost;
                weightedAvgRawCogs += item.Quantity * weightedUnitCost;
            }
        }

        // Tính hàng trả lại trong kỳ để đối soát đồng nhất 100% với Sổ S2c-HKD (FE-19)
        var returnQuery = _context.Orders.AsQueryable();
        if (branchId.HasValue)
        {
            returnQuery = returnQuery.Where(o => o.BranchId == branchId.Value);
        }
        var salesReturns = await returnQuery
            .Where(o => o.CreatedAt >= fromDate && o.CreatedAt <= toDate)
            .SumAsync(o => (decimal?)o.ReturnedAmount, ct) ?? 0m;

        if (totalItemsCount == 0 && orders.Count == 0)
        {
            return new CogsAggregation(0m, "ACTUAL", 0m, null, 0m, 0m);
        }

        // Trừ giá vốn hàng trả lại theo tỷ lệ giá vốn thực tế trên doanh thu gộp (đồng nhất 100% với S2c-HKD FE-19)
        var totalGrossRevenue = orders.Sum(o => o.TotalAmount);
        decimal returnCogs = 0m;
        decimal returnWeightedCogs = 0m;
        decimal returnFefoCogs = 0m;
        if (totalGrossRevenue > 0 && salesReturns > 0)
        {
            if (actualCogs > 0)
            {
                returnCogs = Math.Round(salesReturns * (actualCogs / totalGrossRevenue), 0, MidpointRounding.AwayFromZero);
            }
            if (weightedAvgRawCogs > 0)
            {
                returnWeightedCogs = Math.Round(salesReturns * (weightedAvgRawCogs / totalGrossRevenue), 0, MidpointRounding.AwayFromZero);
            }
            if (fefoSpecificRawCogs > 0)
            {
                returnFefoCogs = Math.Round(salesReturns * (fefoSpecificRawCogs / totalGrossRevenue), 0, MidpointRounding.AwayFromZero);
            }
        }

        var finalCogs = Math.Max(0, actualCogs - returnCogs);
        var finalWeightedCogs = Math.Max(0, weightedAvgRawCogs - returnWeightedCogs);
        var finalFefoCogs = Math.Max(0, fefoSpecificRawCogs - returnFefoCogs);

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

        return groups;
    }

    public async Task<List<TopProductPnLItem>> GetTopProductsAsync(Guid? branchId, DateTime fromDate, DateTime toDate, int limit = 10, CancellationToken ct = default)
    {
        var orderQuery = _context.Orders.Include(o => o.Details).AsQueryable();
        if (branchId.HasValue)
        {
            orderQuery = orderQuery.Where(o => o.BranchId == branchId.Value);
        }

        var orders = await orderQuery
            .Where(o => o.CreatedAt >= fromDate && o.CreatedAt <= toDate &&
                        (o.PaymentStatus == "PAID" || o.PaymentStatus == "Paid" || o.PaymentStatus == "DEBT" || o.PaymentStatus == "Debt") &&
                        o.Status != "Cancelled")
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
                    var unitSell = item.ActualPrice > 0 ? item.ActualPrice : item.UnitPrice;
                    var lineRev = Math.Max(0m, (unitSell * itemQty) - item.DiscountAmount);
                    var unitCost = item.CostPriceAtSale > 0
                        ? item.CostPriceAtSale
                        : (prodInfo != null && prodInfo.CostPrice > 0 ? prodInfo.CostPrice : 0m);

                    qty += itemQty;
                    rev += lineRev;
                    cogs += itemQty * unitCost;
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
        // 1. Gom Orders trong toàn kỳ (1 query)
        var orderQuery = _context.Orders.Include(o => o.Details).AsQueryable();
        if (branchId.HasValue) orderQuery = orderQuery.Where(o => o.BranchId == branchId.Value);

        var orders = await orderQuery
            .Where(o => o.CreatedAt >= fromDate && o.CreatedAt <= toDate &&
                        (o.PaymentStatus == "PAID" || o.PaymentStatus == "Paid" || o.PaymentStatus == "DEBT" || o.PaymentStatus == "Debt") &&
                        o.Status != "Cancelled")
            .ToListAsync(ct);

        // Lấy bảng giá vốn cho các sản phẩm liên quan (1 query)
        var productIds = orders.SelectMany(o => o.Details).Select(i => i.ProductId).Distinct().ToList();
        var productCostDict = await _context.Products
            .AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, CostPrice = p.CostPrice ?? 0m })
            .ToDictionaryAsync(p => p.Id, p => p.CostPrice, ct);

        // 2. Gom chi phí trong toàn kỳ (1 query)
        var expenseQuery = _context.ExpenseVouchers.AsQueryable();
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

        // Chuẩn hóa ngày báo cáo theo múi giờ Việt Nam (UTC+7)
        var vnTz = MT_GRMS.Application.Tax.HouseholdTaxService.GetVietnamTimeZone();
        DateTime ToReportDate(DateTime dt) =>
            (dt.Kind == DateTimeKind.Utc ? TimeZoneInfo.ConvertTimeFromUtc(dt, vnTz) : dt).Date;
        DateTime GetEffectiveExpenseDate(ExpenseVoucher e) => e.ExpenseDate;

        var ordersByDay = orders.GroupBy(o => ToReportDate(o.CreatedAt)).ToDictionary(g => g.Key, g => g.ToList());
        var expensesByDay = expenses.GroupBy(e => ToReportDate(GetEffectiveExpenseDate(e))).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
        var returnsByDay = orders.Where(o => o.ReturnedAmount > 0)
            .GroupBy(o => ToReportDate(o.CreatedAt)).ToDictionary(g => g.Key, g => g.Sum(x => x.ReturnedAmount));

        var result = new List<DailyPnLItem>();
        var current = ToReportDate(fromDate);
        var end = ToReportDate(toDate);

        while (current <= end)
        {
            decimal grossRev = 0m;
            decimal discounts = 0m;
            decimal dayCogs = 0m;

            if (ordersByDay.TryGetValue(current, out var dayOrders))
            {
                grossRev = dayOrders.Sum(o => o.TotalAmount);
                discounts = dayOrders.Sum(o => o.DiscountAmount);

                foreach (var order in dayOrders)
                {
                    foreach (var item in order.Details)
                    {
                        decimal itemCost = 0m;
                        if (item.CostPriceAtSale > 0)
                        {
                            itemCost = item.CostPriceAtSale;
                        }
                        else if (productCostDict.TryGetValue(item.ProductId, out var cost) && cost > 0)
                        {
                            itemCost = cost;
                        }

                        dayCogs += item.Quantity * itemCost;
                    }
                }
            }

            var dayReturns = returnsByDay.GetValueOrDefault(current, 0m);
            if (grossRev > 0 && dayReturns > 0)
            {
                var cogsRatio = dayCogs / grossRev;
                var returnCogs = Math.Round(dayReturns * cogsRatio, 0, MidpointRounding.AwayFromZero);
                dayCogs = Math.Max(0m, dayCogs - returnCogs);
            }
            var netRev = Math.Max(0, grossRev - discounts - dayReturns);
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

        // Also include in-transit missing items from completed inter-branch transfers (Sent - Received - Damaged).
        // Damaged items are intentionally excluded here because they enter QuantityQuarantined at the receiving branch
        // and are only recognized as loss if subsequently written off via Stocktake (preventing double-counting).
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

        if (approvedStocktakes.Count == 0 && discrepancyTransfers.Count == 0)
        {
            return 0m;
        }

        var allStocktakeLines = approvedStocktakes.SelectMany(s => s.Lines).Where(l => !l.IsDeleted).ToList();
        var allTransferLines = discrepancyTransfers.SelectMany(t => t.Details).Where(l => !l.IsDeleted).ToList();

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
            var inTransitMissingQty = Math.Max(0m, line.SentQuantity - line.ReceivedQuantity - line.DamagedQuantity);
            if (inTransitMissingQty <= 0m) continue;

            var unitCost = line.UnitPrice > 0m
                ? line.UnitPrice
                : productCostDict.GetValueOrDefault(line.ProductId, 0m);
            totalLoss += inTransitMissingQty * unitCost;
        }

        return Math.Round(totalLoss, 0, MidpointRounding.AwayFromZero);
    }
}
