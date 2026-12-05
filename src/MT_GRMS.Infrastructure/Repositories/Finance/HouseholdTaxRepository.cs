using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Tax;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public partial class HouseholdTaxRepository : IHouseholdTaxRepository
{
    private readonly AppDbContext _context;

    public HouseholdTaxRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<HouseholdTaxpayerProfileDto> GetTaxpayerProfileAsync(
        Guid? branchId,
        CancellationToken cancellationToken = default)
    {
        var branchQuery = _context.Branches
            .AsNoTracking()
            .Include(b => b.Tenant)
            .Where(b => b.IsActive);

        var branch = branchId.HasValue
            ? await branchQuery.FirstOrDefaultAsync(b => b.Id == branchId.Value, cancellationToken)
            : await branchQuery.OrderByDescending(b => b.IsHeadquarter).ThenBy(b => b.CreatedAt).FirstOrDefaultAsync(cancellationToken);

        var tenant = branch?.Tenant;
        return new HouseholdTaxpayerProfileDto
        {
            TaxpayerName = tenant?.Name ?? string.Empty,
            TaxCode = tenant?.TaxCode ?? string.Empty,
            BusinessLocation = branch?.Address ?? tenant?.Address ?? string.Empty,
            PhoneNumber = branch?.Phone ?? tenant?.Hotline ?? string.Empty,
            TaxAuthorityName = string.Empty
        };
    }

    public async Task<decimal> GetAnnualAccumulatedRevenueAsync(int year, DateTime upToDateUtc, CancellationToken cancellationToken = default)
    {
        var vnTz = HouseholdTaxService.GetVietnamTimeZone();
        var startOfYearVn = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var startOfYearUtc = TimeZoneInfo.ConvertTimeToUtc(startOfYearVn, vnTz);

        var annualOrderQuery = _context.Orders
            .AsNoTracking()
            .Where(o => o.CreatedAt >= startOfYearUtc && o.CreatedAt < upToDateUtc &&
                        (o.PaymentStatus == "PAID" || o.PaymentStatus == "Paid" || o.PaymentStatus == "DEBT" || o.PaymentStatus == "Debt") &&
                        o.Status != "Cancelled");

        var orderGross = await annualOrderQuery.SumAsync(o => (decimal?)o.TotalAmount, cancellationToken) ?? 0m;
        var orderDiscounts = await annualOrderQuery.SumAsync(o => (decimal?)o.DiscountAmount, cancellationToken) ?? 0m;

        var annualReturnRows = await _context.Orders
            .AsNoTracking()
            .Where(o => o.CreatedAt >= startOfYearUtc && o.CreatedAt < upToDateUtc &&
                        o.Status != "Cancelled" &&
                        o.ReturnedAmount > 0m)
            .Select(o => new { o.OrderCode, o.Note, o.ReturnedAmount })
            .ToListAsync(cancellationToken);

        var annualReturnedOrderCodes = annualReturnRows
            .Select(o => o.OrderCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        decimal returns = 0m;
        foreach (var ro in annualReturnRows)
        {
            var originCode = CogsCalculationHelper.ExtractExchangeOriginOrderCode(
                new Domain.Entities.Sales.Order { OrderCode = ro.OrderCode, Note = ro.Note });
            if (!string.IsNullOrEmpty(originCode) && annualReturnedOrderCodes.Contains(originCode))
            {
                continue;
            }
            returns += ro.ReturnedAmount;
        }

        // Manual off-POS revenue is not represented by an Order. Include only
        // entries explicitly classified by the backend and net compensating
        // payments so a voided receipt cannot inflate taxable revenue.
        var manualTaxableReceipts = await _context.CashbookEntries
            .Where(e => e.OccurredAtUtc >= startOfYearUtc && e.OccurredAtUtc < upToDateUtc &&
                        e.IsTaxApplicable &&
                        ((e.SourceType == "MANUAL" && e.EntryType == CashbookEntryType.Receipt) ||
                         (e.SourceType == "COMPENSATING" && e.EntryType == CashbookEntryType.Payment)))
            .SumAsync(e => (decimal?)(e.EntryType == CashbookEntryType.Receipt ? e.Amount : -e.Amount), cancellationToken) ?? 0m;

        var netRevenue = orderGross - orderDiscounts - returns + manualTaxableReceipts;
        return netRevenue;
    }

    public async Task<(decimal GrossRevenue, decimal DiscountAmount, decimal ReturnAmount)> GetPeriodRevenueAsync(
        DateTime fromDateUtc,
        DateTime toDateUtc,
        Guid? branchId,
        CancellationToken cancellationToken = default)
    {
        var orderQuery = _context.Orders.AsQueryable();
        if (branchId.HasValue)
        {
            orderQuery = orderQuery.Where(o => o.BranchId == branchId.Value);
        }

        orderQuery = orderQuery.Where(o => o.CreatedAt >= fromDateUtc && o.CreatedAt < toDateUtc && (o.PaymentStatus == "PAID" || o.PaymentStatus == "Paid" || o.PaymentStatus == "DEBT" || o.PaymentStatus == "Debt") && o.Status != "Cancelled");

        var gross = await orderQuery.SumAsync(o => (decimal?)o.TotalAmount, cancellationToken) ?? 0m;
        var discounts = await orderQuery.SumAsync(o => (decimal?)o.DiscountAmount, cancellationToken) ?? 0m;

        var returnQuery = _context.Orders.AsNoTracking().AsQueryable();
        if (branchId.HasValue)
        {
            returnQuery = returnQuery.Where(o => o.BranchId == branchId.Value);
        }

        var returnRows = await returnQuery
            .Where(o => o.CreatedAt >= fromDateUtc && o.CreatedAt < toDateUtc &&
                        o.Status != "Cancelled" &&
                        o.ReturnedAmount > 0m)
            .Select(o => new { o.OrderCode, o.Note, o.ReturnedAmount })
            .ToListAsync(cancellationToken);

        var periodReturnedOrderCodes = returnRows
            .Select(o => o.OrderCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        decimal returns = 0m;
        foreach (var ro in returnRows)
        {
            var originCode = CogsCalculationHelper.ExtractExchangeOriginOrderCode(
                new Domain.Entities.Sales.Order { OrderCode = ro.OrderCode, Note = ro.Note });
            if (!string.IsNullOrEmpty(originCode) && periodReturnedOrderCodes.Contains(originCode))
            {
                continue;
            }
            returns += ro.ReturnedAmount;
        }

        var manualRevenueQuery = _context.CashbookEntries.Where(e =>
            e.OccurredAtUtc >= fromDateUtc && e.OccurredAtUtc < toDateUtc &&
            e.IsTaxApplicable &&
            ((e.SourceType == "MANUAL" && e.EntryType == CashbookEntryType.Receipt) ||
             (e.SourceType == "COMPENSATING" && e.EntryType == CashbookEntryType.Payment)));
        if (branchId.HasValue)
        {
            manualRevenueQuery = manualRevenueQuery.Where(e => e.BranchId == branchId.Value);
        }
        var manualTaxableRevenue = await manualRevenueQuery
            .SumAsync(e => (decimal?)(e.EntryType == CashbookEntryType.Receipt ? e.Amount : -e.Amount), cancellationToken) ?? 0m;

        return (gross + manualTaxableRevenue, discounts, returns);
    }

    private const decimal DefaultCashlessExpenseThreshold = 5_000_000m;

    private static bool IsCapitalOrEquityCategory(string? category)
    {
        var lower = (category ?? string.Empty).ToLowerInvariant();
        return lower.Contains("capital") ||
               lower.Contains("equity") ||
               lower.Contains("vốn") ||
               lower.Contains("rút vốn");
    }

    private static bool IsOwnerOrFamilySalary(string? category, string? note)
    {
        var text = $"{category} {note}".ToLowerInvariant();
        if (text.Contains("bảo hiểm bắt buộc") || text.Contains("bhxh bắt buộc"))
        {
            return false;
        }

        return text.Contains("lương chủ hộ") ||
               text.Contains("tiền lương chủ hộ") ||
               text.Contains("tiền công chủ hộ") ||
               text.Contains("thù lao chủ hộ") ||
               text.Contains("lương thành viên hộ") ||
               text.Contains("owner salary");
    }

    public async Task<decimal> GetPeriodOpexAsync(
        DateTime fromDateUtc,
        DateTime toDateUtc,
        Guid? branchId,
        CancellationToken cancellationToken = default)
    {
        var voucherQuery = _context.ExpenseVouchers.AsNoTracking().Where(v =>
            v.ExpenseDate >= fromDateUtc &&
            v.ExpenseDate < toDateUtc &&
            (v.Status == ExpenseVoucherStatus.Paid || v.Status == ExpenseVoucherStatus.Approved) &&
            v.Nature == FinancialNature.OperatingExpense &&
            v.IsTaxDeductible);

        if (branchId.HasValue)
        {
            voucherQuery = voucherQuery.Where(v => v.BranchId == branchId.Value);
        }

        var rawVouchers = await voucherQuery.ToListAsync(cancellationToken);
        // Điều 6 NĐ 68/2026: Loại rút vốn, loại lương chủ hộ/thành viên hộ, loại chi tiền mặt >= 5 triệu (bắt buộc chuyển khoản)
        var voucherExpenses = rawVouchers
            .Where(v => !IsCapitalOrEquityCategory(v.Category) &&
                        !IsOwnerOrFamilySalary(v.Category, v.Note) &&
                        (v.Amount < DefaultCashlessExpenseThreshold || v.PaymentSourceType == FinanceAccountType.Bank))
            .Sum(v => v.Amount);

        var manualExpenseQuery = _context.CashbookEntries.AsNoTracking()
            .Include(e => e.Account)
            .Where(e =>
                e.OccurredAtUtc >= fromDateUtc && e.OccurredAtUtc < toDateUtc &&
                e.IsTaxApplicable &&
                ((e.SourceType == "MANUAL" && e.EntryType == CashbookEntryType.Payment) ||
                 (e.SourceType == "COMPENSATING" && e.EntryType == CashbookEntryType.Receipt)));
        if (branchId.HasValue)
        {
            manualExpenseQuery = manualExpenseQuery.Where(e => e.BranchId == branchId.Value);
        }

        var rawManualEntries = await manualExpenseQuery.ToListAsync(cancellationToken);
        var manualDeductibleExpenses = rawManualEntries
            .Where(e => !IsOwnerOrFamilySalary(e.CategoryCode, e.Description) &&
                        (e.EntryType != CashbookEntryType.Payment ||
                         e.Amount < DefaultCashlessExpenseThreshold ||
                         e.Account?.AccountType == FinanceAccountType.Bank))
            .Sum(e => e.EntryType == CashbookEntryType.Payment ? e.Amount : -e.Amount);

        return Math.Max(0m, voucherExpenses + manualDeductibleExpenses);
    }

    public async Task<TaxExpenseComplianceSummaryDto> GetExpenseComplianceSummaryAsync(
        DateTime fromDateUtc,
        DateTime toDateUtc,
        Guid? branchId,
        decimal cashlessThreshold = DefaultCashlessExpenseThreshold,
        CancellationToken cancellationToken = default)
    {
        var summary = new TaxExpenseComplianceSummaryDto();

        var voucherQuery = _context.ExpenseVouchers.AsNoTracking().Where(v =>
            v.ExpenseDate >= fromDateUtc &&
            v.ExpenseDate < toDateUtc &&
            (v.Status == ExpenseVoucherStatus.Paid || v.Status == ExpenseVoucherStatus.Approved) &&
            v.Nature == FinancialNature.OperatingExpense &&
            v.IsTaxDeductible);
        if (branchId.HasValue)
        {
            voucherQuery = voucherQuery.Where(v => v.BranchId == branchId.Value);
        }

        var vouchers = await voucherQuery.ToListAsync(cancellationToken);
        foreach (var v in vouchers.Where(v => !IsCapitalOrEquityCategory(v.Category)))
        {
            if (IsOwnerOrFamilySalary(v.Category, v.Note))
            {
                summary.ExcludedOwnerSalaryAmount += v.Amount;
                summary.ExcludedOwnerSalaryCount++;
            }
            else if (v.Amount >= cashlessThreshold && v.PaymentSourceType != FinanceAccountType.Bank)
            {
                summary.ExcludedCashExpensesAmount += v.Amount;
                summary.ExcludedCashExpensesCount++;
            }
        }

        var manualQuery = _context.CashbookEntries.AsNoTracking()
            .Include(e => e.Account)
            .Where(e =>
                e.OccurredAtUtc >= fromDateUtc &&
                e.OccurredAtUtc < toDateUtc &&
                e.SourceType == "MANUAL" &&
                e.IsTaxApplicable &&
                e.EntryType == CashbookEntryType.Payment);
        if (branchId.HasValue)
        {
            manualQuery = manualQuery.Where(e => e.BranchId == branchId.Value);
        }

        var manualPayments = await manualQuery.ToListAsync(cancellationToken);
        foreach (var e in manualPayments)
        {
            if (IsOwnerOrFamilySalary(e.CategoryCode, e.Description))
            {
                summary.ExcludedOwnerSalaryAmount += e.Amount;
                summary.ExcludedOwnerSalaryCount++;
            }
            else if (e.Amount >= cashlessThreshold && e.Account?.AccountType != FinanceAccountType.Bank)
            {
                summary.ExcludedCashExpensesAmount += e.Amount;
                summary.ExcludedCashExpensesCount++;
            }
        }

        // Kiểm soát Phiếu nhập kho (GoodsReceipts): cảnh báo phiếu >= 5 triệu trả tiền mặt (CASH) hoặc thiếu số hóa đơn đầu vào
        var receiptQuery = _context.GoodsReceipts
            .AsNoTracking()
            .Where(g => g.ReceivedAtUtc >= fromDateUtc &&
                        g.ReceivedAtUtc < toDateUtc &&
                        (g.Status == "CONFIRMED" || g.Status == "COMPLETED"));
        if (branchId.HasValue)
        {
            receiptQuery = receiptQuery.Where(g => g.BranchId == branchId.Value);
        }

        var receipts = await receiptQuery
            .OrderByDescending(g => g.ReceivedAtUtc)
            .Select(g => new
            {
                g.Id,
                g.Code,
                g.ReceivedAtUtc,
                SupplierName = g.Supplier != null ? g.Supplier.Name : null,
                g.GrandTotal,
                g.PaymentMethod,
                g.InvoiceNo
            })
            .ToListAsync(cancellationToken);
        foreach (var g in receipts)
        {
            var isCashOverThreshold = g.GrandTotal >= cashlessThreshold
                && string.Equals(g.PaymentMethod, "CASH", StringComparison.OrdinalIgnoreCase);
            var isMissingInvoice = string.IsNullOrWhiteSpace(g.InvoiceNo);

            if (!isCashOverThreshold && !isMissingInvoice) continue;

            var reasons = new List<string>();
            if (isCashOverThreshold)
                reasons.Add($"Thanh toán tiền mặt ≥ {cashlessThreshold:N0}đ (Điều 6 NĐ 68/2026 yêu cầu không dùng tiền mặt)");
            if (isMissingInvoice)
                reasons.Add("Thiếu số hóa đơn đầu vào (InvoiceNo)");

            summary.RiskyGoodsReceipts.Add(new RiskyGoodsReceiptDto
            {
                Id = g.Id,
                Code = g.Code,
                ReceivedAtUtc = g.ReceivedAtUtc,
                SupplierName = g.SupplierName ?? "Nhà cung cấp",
                GrandTotal = g.GrandTotal,
                PaymentMethod = g.PaymentMethod,
                InvoiceNo = g.InvoiceNo,
                RiskReason = $"{string.Join("; ", reasons)} (cảnh báo tuân thủ — chưa tự động loại khỏi COGS, cần bổ sung chứng từ trước khi quyết toán)"
            });
        }

        return summary;
    }

    public Task<decimal> GetPeriodDeductibleExpensesAsync(
        DateTime fromDateUtc,
        DateTime toDateUtc,
        Guid? branchId,
        CancellationToken cancellationToken = default)
    {
        return GetPeriodOpexAsync(fromDateUtc, toDateUtc, branchId, cancellationToken);
    }

    public async Task<List<ExpenseVoucher>> GetDeductibleExpenseVouchersAsync(
        DateTime fromDateUtc,
        DateTime toDateUtc,
        Guid? branchId,
        CancellationToken cancellationToken = default)
    {
        var query = _context.ExpenseVouchers.AsNoTracking().Where(v =>
            v.ExpenseDate >= fromDateUtc &&
            v.ExpenseDate < toDateUtc &&
            v.Nature == FinancialNature.OperatingExpense &&
            v.IsTaxDeductible &&
            (v.Status == ExpenseVoucherStatus.Paid || v.Status == ExpenseVoucherStatus.Approved));

        if (branchId.HasValue)
        {
            query = query.Where(v => v.BranchId == branchId.Value);
        }

        var vouchers = await query.OrderBy(v => v.ExpenseDate).ToListAsync(cancellationToken);
        return vouchers
            .Where(v => !IsCapitalOrEquityCategory(v.Category) &&
                        !IsOwnerOrFamilySalary(v.Category, v.Note) &&
                        (v.Amount < DefaultCashlessExpenseThreshold || v.PaymentSourceType == FinanceAccountType.Bank))
            .ToList();
    }

    public async Task<(decimal TotalCogs, bool IsEstimated)> GetPeriodCogsAsync(
        DateTime fromDateUtc,
        DateTime toDateUtc,
        Guid? branchId,
        CancellationToken cancellationToken = default)
    {
        var (documentedCogs, hasMissingCostItems, _) = await GetPeriodCogsDetailedAsync(fromDateUtc, toDateUtc, branchId, cancellationToken);
        return (documentedCogs, hasMissingCostItems);
    }

    public async Task<(decimal DocumentedCogs, bool HasMissingCostItems, decimal EstimatedMissingCogsWarning)> GetPeriodCogsDetailedAsync(
        DateTime fromDateUtc,
        DateTime toDateUtc,
        Guid? branchId,
        CancellationToken cancellationToken = default)
    {
        var orderQuery = _context.Orders.Include(o => o.Details).AsQueryable();
        if (branchId.HasValue)
        {
            orderQuery = orderQuery.Where(o => o.BranchId == branchId.Value);
        }
        orderQuery = orderQuery.Where(o => o.CreatedAt >= fromDateUtc && o.CreatedAt < toDateUtc && (o.PaymentStatus == "PAID" || o.PaymentStatus == "Paid" || o.PaymentStatus == "DEBT" || o.PaymentStatus == "Debt") && o.Status != "Cancelled");

        var orders = await orderQuery.ToListAsync(cancellationToken);
        if (orders.Count == 0)
        {
            return (0m, false, 0m);
        }

        // Lấy danh sách Product IDs từ các orders
        var productIds = orders.SelectMany(o => o.Items).Select(i => i.ProductId).Distinct().ToList();
        var productCostDict = await _context.Products
            .AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, CostPrice = p.CostPrice ?? 0m })
            .ToDictionaryAsync(p => p.Id, p => p.CostPrice, cancellationToken);

        decimal documentedCogs = 0m;
        decimal returnCogs = 0m;
        decimal orphanReturns = 0m;
        decimal estimatedMissingCogsWarning = 0m;
        int totalItemsCount = 0;
        int itemsWithRealCost = 0;

        var orderCodeSet = orders.Select(o => o.OrderCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var order in orders)
        {
            decimal orderDocumentedCogs = 0m;
            decimal orderExplicitRetCogs = 0m;
            bool hasExplicitReturn = false;

            foreach (var item in order.Items)
            {
                totalItemsCount++;
                var catalogCost = productCostDict.GetValueOrDefault(item.ProductId, 0m);
                var (itemCost, itemHasCost) = CogsCalculationHelper.ResolveEffectiveLineUnitCost(item, catalogCost);

                if (itemHasCost)
                {
                    itemsWithRealCost++;
                    orderDocumentedCogs += item.Quantity * itemCost;
                }
                else
                {
                    // Điều 6 NĐ 68/2026: KHÔNG đưa giá vốn ước tính 70% vào chi phí được trừ;
                    // chỉ ghi nhận vào cảnh báo nội bộ để chủ hộ bổ sung chứng từ/giá vốn.
                    estimatedMissingCogsWarning += Math.Round(item.Quantity * item.UnitPrice * 0.70m, 0, MidpointRounding.AwayFromZero);
                }

                // Phương án B: trừ giá vốn đích danh theo đúng lô & số lượng thực trả (StockAllocationsJson.ReturnedBase)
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

            documentedCogs += orderDocumentedCogs;

            if (hasExplicitReturn)
            {
                returnCogs += Math.Min(orderDocumentedCogs, orderExplicitRetCogs);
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
                    returnCogs += CogsCalculationHelper.CalculateFallbackReturnCogs(order.ReturnedAmount, orderPostDiscountRev, orderDocumentedCogs);
                }
                else
                {
                    orphanReturns += order.ReturnedAmount;
                }
            }
        }

        // Fallback cho đơn trả hàng phát sinh từ đơn gốc ở kỳ trước (mẫu số là doanh thu sau chiết khấu)
        var totalPostDiscountRevenue = orders.Sum(o => Math.Max(0m, o.TotalAmount - o.DiscountAmount));
        if (orphanReturns > 0m && totalPostDiscountRevenue > 0m && documentedCogs > 0m)
        {
            returnCogs += CogsCalculationHelper.CalculateFallbackReturnCogs(orphanReturns, totalPostDiscountRevenue, documentedCogs);
        }

        var finalCogs = Math.Max(0m, documentedCogs - returnCogs);
        var hasMissingCostItems = totalItemsCount > 0 && itemsWithRealCost < totalItemsCount;
        return (finalCogs, hasMissingCostItems, estimatedMissingCogsWarning);
    }

    public async Task<HouseholdTaxSnapshot?> GetSnapshotAsync(
        int year,
        TaxPeriodType periodType,
        int periodNumber,
        Guid? branchId,
        CancellationToken cancellationToken = default)
    {
        var query = _context.HouseholdTaxSnapshots
            .Where(s =>
                s.Year == year &&
                s.PeriodType == periodType &&
                s.PeriodNumber == periodNumber &&
                s.Status != TaxSnapshotStatus.Superseded);

        if (branchId.HasValue)
        {
            query = query.Where(s => s.BranchId == branchId.Value || s.BranchId == null)
                         .OrderByDescending(s => s.BranchId.HasValue)
                         .ThenByDescending(s => s.RevisionNumber);
        }
        else
        {
            // Tenant-wide: Ưu tiên bản ghi toàn hộ (BranchId == null), fallback về bản ghi theo chi nhánh nếu có
            query = query.OrderBy(s => s.BranchId.HasValue)
                         .ThenByDescending(s => s.RevisionNumber);
        }

        return await query.FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<HouseholdTaxSnapshot?> GetSnapshotByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.HouseholdTaxSnapshots
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
    }

    public Task<HouseholdTaxSnapshot?> GetSnapshotForUpdateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (!_context.Database.IsNpgsql()) return GetSnapshotByIdAsync(id, cancellationToken);

        return _context.HouseholdTaxSnapshots
            .FromSqlInterpolated($"SELECT * FROM \"HouseholdTaxSnapshots\" WHERE \"Id\" = {id} FOR UPDATE")
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<List<HouseholdTaxSnapshot>> GetSnapshotsAsync(int? year, Guid? branchId, CancellationToken cancellationToken = default)
    {
        var query = _context.HouseholdTaxSnapshots.AsQueryable();

        if (year.HasValue)
        {
            query = query.Where(s => s.Year == year.Value);
        }

        if (branchId.HasValue)
        {
            query = query.Where(s => s.BranchId == branchId.Value || s.BranchId == null);
        }

        return await query
            .OrderByDescending(s => s.Year)
            .ThenByDescending(s => s.PeriodNumber)
            .ThenByDescending(s => s.RevisionNumber)
            .ToListAsync(cancellationToken);
    }

    public async Task<HouseholdTaxSnapshot> AddSnapshotAsync(HouseholdTaxSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        try
        {
            _context.HouseholdTaxSnapshots.Add(snapshot);
            await _context.SaveChangesAsync(cancellationToken);
            return snapshot;
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" } ||
                                           ex.GetBaseException() is Npgsql.PostgresException { SqlState: "23505" })
        {
            // Bắt ngoại lệ vi phạm Unique Index khi có race condition (chốt kỳ song song)
            throw new MT_GRMS.Domain.Exceptions.BusinessException("TAX_PERIOD_LOCKED", $"Kỳ tính thuế {snapshot.PeriodType} {snapshot.PeriodNumber}/{snapshot.Year} đã được chốt và khóa sổ.");
        }
    }

    public async Task UpdateSnapshotAsync(HouseholdTaxSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        var entry = _context.Entry(snapshot);
        if (entry.State == EntityState.Detached)
        {
            _context.HouseholdTaxSnapshots.Attach(snapshot);
        }
        entry.Property(s => s.Status).IsModified = true;
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task<(decimal ReducedVatRevenue, decimal StandardVatRevenue)> GetPeriodRevenueSplitAsync(
        DateTime fromDateUtc,
        DateTime toDateUtc,
        Guid? branchId,
        CancellationToken cancellationToken = default)
    {
        var itemQuery = _context.OrderDetails
            .Where(d =>
                d.Order != null &&
                d.Order.CreatedAt >= fromDateUtc &&
                d.Order.CreatedAt <= toDateUtc &&
                (d.Order.PaymentStatus == "PAID" || d.Order.PaymentStatus == "Paid" || d.Order.PaymentStatus == "DEBT" || d.Order.PaymentStatus == "Debt") &&
                d.Order.Status != "Cancelled");

        if (branchId.HasValue)
        {
            itemQuery = itemQuery.Where(d => d.Order!.BranchId == branchId.Value);
        }

        // Ưu tiên tỷ lệ thuế đã áp dụng tại thời điểm bán (d.AppliedVatRate > 0)
        // Fallback về cờ sản phẩm chỉ áp dụng khi AppliedVatRate == 0 (dữ liệu cũ trước migration)
        var grossReduced = await itemQuery
            .Where(d => d.AppliedVatRate == 0.008m || (d.AppliedVatRate == 0m && d.Product != null && d.Product.EligibleForVatReduction))
            .SumAsync(d => (decimal?)(d.Qty * d.UnitPrice), cancellationToken) ?? 0m;

        var grossStandard = await itemQuery
            .Where(d => (d.AppliedVatRate > 0m && d.AppliedVatRate != 0.008m) || (d.AppliedVatRate == 0m && (d.Product == null || !d.Product.EligibleForVatReduction)))
            .SumAsync(d => (decimal?)(d.Qty * d.UnitPrice), cancellationToken) ?? 0m;

        var grossTotal = grossReduced + grossStandard;

        // Phân bổ chiết khấu + trả hàng theo tỷ lệ gross
        // Giả định: Chiết khấu và hàng trả lại phân bổ đều theo tỷ lệ gross
        var (gross, discount, returns) = await GetPeriodRevenueAsync(fromDateUtc, toDateUtc, branchId, cancellationToken);
        var netTotal = gross - discount - returns;

        if (grossTotal <= 0)
        {
            // Nếu kỳ này không phát sinh bán hàng (chỉ có trả hàng hoặc gross = 0)
            // Phân bổ phần âm trả hàng theo tỷ lệ doanh thu bán hàng cả năm YTD
            var vnTz = HouseholdTaxService.GetVietnamTimeZone();
            var startOfYearVn = new DateTime(fromDateUtc.Year, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
            var startOfYearUtc = TimeZoneInfo.ConvertTimeToUtc(startOfYearVn, vnTz);

            var ytdReduced = await _context.OrderDetails
                .Where(d => d.Order != null && d.Order.CreatedAt >= startOfYearUtc && d.Order.CreatedAt < toDateUtc && (d.Order.PaymentStatus == "PAID" || d.Order.PaymentStatus == "Paid" || d.Order.PaymentStatus == "DEBT" || d.Order.PaymentStatus == "Debt") && d.Order.Status != "Cancelled")
                .Where(d => d.AppliedVatRate == 0.008m || (d.AppliedVatRate == 0m && d.Product != null && d.Product.EligibleForVatReduction))
                .SumAsync(d => (decimal?)(d.Qty * d.UnitPrice), cancellationToken) ?? 0m;

            var ytdStandard = await _context.OrderDetails
                .Where(d => d.Order != null && d.Order.CreatedAt >= startOfYearUtc && d.Order.CreatedAt < toDateUtc && (d.Order.PaymentStatus == "PAID" || d.Order.PaymentStatus == "Paid" || d.Order.PaymentStatus == "DEBT" || d.Order.PaymentStatus == "Debt") && d.Order.Status != "Cancelled")
                .Where(d => (d.AppliedVatRate > 0m && d.AppliedVatRate != 0.008m) || (d.AppliedVatRate == 0m && (d.Product == null || !d.Product.EligibleForVatReduction)))
                .SumAsync(d => (decimal?)(d.Qty * d.UnitPrice), cancellationToken) ?? 0m;

            var ytdGrossTotal = ytdReduced + ytdStandard;
            if (ytdGrossTotal > 0)
            {
                var ytdRatioReduced = ytdReduced / ytdGrossTotal;
                var splitReduced = Math.Round(netTotal * ytdRatioReduced, 0, MidpointRounding.AwayFromZero);
                return (splitReduced, netTotal - splitReduced);
            }

            // Fallback thận trọng khi cả YTD Gross cũng = 0 (ví dụ đầu năm chỉ có khách trả hàng của năm ngoái):
            // Gán toàn bộ số âm vào nhóm 0.8% (netTotal, 0m) theo nguyên tắc thận trọng (giảm trừ thuế ít hơn, không ước tính thiếu thuế)
            return (netTotal, 0m);
        }

        var ratioReduced = grossReduced / grossTotal;
        var reduced = Math.Round(netTotal * ratioReduced, 0, MidpointRounding.AwayFromZero);
        var standard = netTotal - reduced;

        return (reduced, standard);
    }

}
