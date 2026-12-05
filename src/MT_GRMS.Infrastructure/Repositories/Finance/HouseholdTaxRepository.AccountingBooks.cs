using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Tax;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Infrastructure.Repositories;

public partial class HouseholdTaxRepository
{
    public async Task<List<AccountingBookEntryDto>> GetBookEntriesAsync(
        DateTime fromDateUtc,
        DateTime toDateUtc,
        Guid? branchId,
        HouseholdTaxGroup group,
        TaxCalculationMethod method,
        AccountingBookType? bookType,
        CancellationToken cancellationToken = default)
    {
        var result = new List<AccountingBookEntryDto>();

        var needsOrders = !bookType.HasValue || bookType.Value is
            AccountingBookType.S1a_RevenueGroup1 or
            AccountingBookType.S2a_RevenueGroup2 or
            AccountingBookType.S2b_RevenueDeclaration or
            AccountingBookType.S2c_RevenueAndExpense or
            AccountingBookType.S2d_MaterialsAndGoods;

        var needsManualRevenue = !bookType.HasValue || bookType.Value is
            AccountingBookType.S1a_RevenueGroup1 or
            AccountingBookType.S2a_RevenueGroup2 or
            AccountingBookType.S2b_RevenueDeclaration or
            AccountingBookType.S2c_RevenueAndExpense;

        var needsVouchers = !bookType.HasValue || bookType.Value is
            AccountingBookType.S2c_RevenueAndExpense or
            AccountingBookType.S2d_MaterialsAndGoods or
            AccountingBookType.S2e_CashAndBank or
            AccountingBookType.S3a_TaxObligation;

        var orders = new List<Domain.Entities.Sales.Order>();
        if (needsOrders)
        {
            var orderQuery = _context.Orders.AsNoTracking().Include(o => o.Details).AsQueryable();
            if (branchId.HasValue)
            {
                orderQuery = orderQuery.Where(o => o.BranchId == branchId.Value);
            }
            orderQuery = orderQuery.Where(o => o.CreatedAt >= fromDateUtc && o.CreatedAt < toDateUtc && (o.PaymentStatus == "PAID" || o.PaymentStatus == "Paid" || o.PaymentStatus == "DEBT" || o.PaymentStatus == "Debt") && o.Status != "Cancelled");

            orders = await orderQuery
                .OrderBy(o => o.CreatedAt)
                .ToListAsync(cancellationToken);
        }

        var manualTaxableEntries = new List<CashbookEntry>();
        if (needsManualRevenue)
        {
            var manualRevenueQuery = _context.CashbookEntries.AsNoTracking().Where(e =>
                e.OccurredAtUtc >= fromDateUtc &&
                e.OccurredAtUtc < toDateUtc &&
                e.IsTaxApplicable &&
                ((e.SourceType == "MANUAL" && e.EntryType == CashbookEntryType.Receipt) ||
                 (e.SourceType == "COMPENSATING" && e.EntryType == CashbookEntryType.Payment)));
            if (branchId.HasValue)
            {
                manualRevenueQuery = manualRevenueQuery.Where(e => e.BranchId == branchId.Value);
            }
            manualTaxableEntries = await manualRevenueQuery
                .OrderBy(e => e.OccurredAtUtc)
                .ToListAsync(cancellationToken);
        }

        var vouchers = new List<ExpenseVoucher>();
        if (needsVouchers)
        {
            var voucherQuery = _context.ExpenseVouchers.AsNoTracking().AsQueryable();
            if (branchId.HasValue)
            {
                voucherQuery = voucherQuery.Where(v => v.BranchId == branchId.Value);
            }
            voucherQuery = voucherQuery.Where(v =>
                v.ExpenseDate >= fromDateUtc &&
                v.ExpenseDate < toDateUtc &&
                (v.Status == ExpenseVoucherStatus.Paid || v.Status == ExpenseVoucherStatus.Approved));

            vouchers = await voucherQuery
                .Where(v => !v.Category.ToLower().Contains("capital") &&
                            !v.Category.ToLower().Contains("equity") &&
                            !v.Category.ToLower().Contains("vốn") &&
                            !v.Category.ToLower().Contains("rút vốn"))
                .OrderBy(v => v.ExpenseDate)
                .ToListAsync(cancellationToken);
        }


        var includeDeclarationBooks = !bookType.HasValue && (method == TaxCalculationMethod.DeclarationBased || group == HouseholdTaxGroup.Group4_Over50B);

        if ((!bookType.HasValue && group == HouseholdTaxGroup.Group1_Under1B) || bookType == AccountingBookType.S1a_RevenueGroup1)
            AppendS1aEntries(result, orders, manualTaxableEntries);

        if ((!bookType.HasValue && group == HouseholdTaxGroup.Group2_1BTo3B && method == TaxCalculationMethod.RevenuePercentage) || bookType == AccountingBookType.S2a_RevenueGroup2)
            AppendS2aEntries(result, orders, manualTaxableEntries);

        if (includeDeclarationBooks || bookType == AccountingBookType.S2b_RevenueDeclaration)
            AppendS2bEntries(result, orders, manualTaxableEntries);

        if (includeDeclarationBooks || bookType == AccountingBookType.S2c_RevenueAndExpense)
            await AppendS2cEntriesAsync(result, orders, manualTaxableEntries, vouchers, fromDateUtc, toDateUtc, branchId, cancellationToken);

        if (includeDeclarationBooks || bookType == AccountingBookType.S2d_MaterialsAndGoods)
            await AppendS2dEntriesAsync(result, orders, vouchers, fromDateUtc, toDateUtc, branchId, cancellationToken);

        if (includeDeclarationBooks || bookType == AccountingBookType.S2e_CashAndBank)
            await AppendS2eEntriesAsync(result, vouchers, fromDateUtc, toDateUtc, branchId, cancellationToken);

        if (includeDeclarationBooks || bookType == AccountingBookType.S3a_TaxObligation)
            await AppendS3aEntriesAsync(result, vouchers, fromDateUtc, toDateUtc, branchId, bookType, cancellationToken);

        return result;
    }

    private static void AppendS1aEntries(
        List<AccountingBookEntryDto> result,
        List<Domain.Entities.Sales.Order> orders,
        List<CashbookEntry> manualTaxableEntries)
    {
        result.AddRange(orders.Select(o =>
        {
            var netAmount = Math.Max(0m, o.TotalAmount - o.DiscountAmount);
            return new AccountingBookEntryDto
            {
                VoucherNumber = o.OrderCode,
                VoucherDate = o.CreatedAt,
                Description = $"Bán lẻ hàng hóa (Nhóm 1) {o.OrderCode}",
                Amount = netAmount,
                Category = "Doanh thu bán lẻ (Nhóm 1)",
                SectionGroup = "Doanh thu bán lẻ",
                BookType = AccountingBookType.S1a_RevenueGroup1,
                BookCode = "S1a-HKD"
            };
        }));
        result.AddRange(manualTaxableEntries.Select(e =>
        {
            var signedAmount = e.EntryType == CashbookEntryType.Receipt ? e.Amount : -e.Amount;
            return new AccountingBookEntryDto
            {
                VoucherNumber = e.EntryCode,
                VoucherDate = e.OccurredAtUtc,
                Description = !string.IsNullOrWhiteSpace(e.Description) ? e.Description : $"Doanh thu ngoài POS ({e.EntryCode})",
                Amount = signedAmount,
                Category = "Doanh thu ngoài POS chịu thuế",
                SectionGroup = "Doanh thu bán lẻ",
                BookType = AccountingBookType.S1a_RevenueGroup1,
                BookCode = "S1a-HKD",
                InvoiceNumber = e.ReferenceCode
            };
        }));
    }

    private static void AppendS2aEntries(
        List<AccountingBookEntryDto> result,
        List<Domain.Entities.Sales.Order> orders,
        List<CashbookEntry> manualTaxableEntries)
    {
        result.AddRange(orders.Select(o =>
        {
            var netAmount = Math.Max(0m, o.TotalAmount - o.DiscountAmount);
            return new AccountingBookEntryDto
            {
                VoucherNumber = o.OrderCode,
                VoucherDate = o.CreatedAt,
                Description = $"Bán lẻ hàng hóa chịu thuế tỷ lệ % {o.OrderCode}",
                Amount = netAmount,
                Category = "Doanh thu bán lẻ chịu thuế",
                SectionGroup = "1. Phân phối, cung cấp hàng hóa",
                TaxRate = 1.0m,
                TaxAmount = Math.Round(netAmount * 0.01m, 0, MidpointRounding.AwayFromZero),
                BookType = AccountingBookType.S2a_RevenueGroup2,
                BookCode = "S2a-HKD"
            };
        }));
        result.AddRange(manualTaxableEntries.Select(e =>
        {
            var signedAmount = e.EntryType == CashbookEntryType.Receipt ? e.Amount : -e.Amount;
            return new AccountingBookEntryDto
            {
                VoucherNumber = e.EntryCode,
                VoucherDate = e.OccurredAtUtc,
                Description = !string.IsNullOrWhiteSpace(e.Description) ? e.Description : $"Doanh thu ngoài POS chịu thuế ({e.EntryCode})",
                Amount = signedAmount,
                Category = "Doanh thu ngoài POS chịu thuế",
                SectionGroup = "1. Phân phối, cung cấp hàng hóa",
                TaxRate = 1.0m,
                TaxAmount = Math.Round(signedAmount * 0.01m, 0, MidpointRounding.AwayFromZero),
                BookType = AccountingBookType.S2a_RevenueGroup2,
                BookCode = "S2a-HKD",
                InvoiceNumber = e.ReferenceCode
            };
        }));
    }

    private static void AppendS2bEntries(
        List<AccountingBookEntryDto> result,
        List<Domain.Entities.Sales.Order> orders,
        List<CashbookEntry> manualTaxableEntries)
    {
        result.AddRange(orders.Select(o =>
        {
            var netAmount = Math.Max(0m, o.TotalAmount - o.DiscountAmount);
            return new AccountingBookEntryDto
            {
                VoucherNumber = o.OrderCode,
                VoucherDate = o.CreatedAt,
                Description = $"Doanh thu bán hàng kê khai {o.OrderCode}",
                Amount = netAmount,
                Category = "Doanh thu bán lẻ kê khai",
                SectionGroup = "1. Phân phối, cung cấp hàng hóa",
                TaxRate = 1.0m,
                TaxAmount = Math.Round(netAmount * 0.01m, 0, MidpointRounding.AwayFromZero),
                BookType = AccountingBookType.S2b_RevenueDeclaration,
                BookCode = "S2b-HKD"
            };
        }));
        result.AddRange(manualTaxableEntries.Select(e =>
        {
            var signedAmount = e.EntryType == CashbookEntryType.Receipt ? e.Amount : -e.Amount;
            return new AccountingBookEntryDto
            {
                VoucherNumber = e.EntryCode,
                VoucherDate = e.OccurredAtUtc,
                Description = !string.IsNullOrWhiteSpace(e.Description) ? e.Description : $"Doanh thu ngoài POS kê khai ({e.EntryCode})",
                Amount = signedAmount,
                Category = "Doanh thu ngoài POS kê khai",
                SectionGroup = "1. Phân phối, cung cấp hàng hóa",
                TaxRate = 1.0m,
                TaxAmount = Math.Round(signedAmount * 0.01m, 0, MidpointRounding.AwayFromZero),
                BookType = AccountingBookType.S2b_RevenueDeclaration,
                BookCode = "S2b-HKD",
                InvoiceNumber = e.ReferenceCode
            };
        }));
    }

    private async Task AppendS2cEntriesAsync(
        List<AccountingBookEntryDto> result, List<Domain.Entities.Sales.Order> orders, List<CashbookEntry> manualTaxableEntries, List<ExpenseVoucher> vouchers, DateTime fromDateUtc, DateTime toDateUtc, Guid? branchId, CancellationToken cancellationToken)
    {
        // Doanh thu bán hàng lẻ
        result.AddRange(orders.Select(o =>
        {
            var netAmount = Math.Max(0m, o.TotalAmount - o.DiscountAmount);
            return new AccountingBookEntryDto
            {
                VoucherNumber = o.OrderCode,
                VoucherDate = o.CreatedAt,
                Description = $"[Thu] Bán lẻ đơn hàng {o.OrderCode}",
                Amount = netAmount,
                Category = "Doanh thu",
                SectionGroup = "1. Doanh thu",
                BookType = AccountingBookType.S2c_RevenueAndExpense,
                BookCode = "S2c-HKD"
            };
        }));
        result.AddRange(manualTaxableEntries.Select(e =>
        {
            var signedAmount = e.EntryType == CashbookEntryType.Receipt ? e.Amount : -e.Amount;
            return new AccountingBookEntryDto
            {
                VoucherNumber = e.EntryCode,
                VoucherDate = e.OccurredAtUtc,
                Description = $"[Thu] {(!string.IsNullOrWhiteSpace(e.Description) ? e.Description : $"Doanh thu ngoài POS ({e.EntryCode})")}",
                Amount = signedAmount,
                Category = "Doanh thu",
                SectionGroup = "1. Doanh thu",
                BookType = AccountingBookType.S2c_RevenueAndExpense,
                BookCode = "S2c-HKD",
                InvoiceNumber = e.ReferenceCode
            };
        }));

        // Kết chuyển COGS thực tế có chứng từ trong kỳ (Điều 6 NĐ 68/2026: không tự cộng 70% ước tính)
        var cogs = await GetPeriodCogsAsync(fromDateUtc, toDateUtc, branchId, cancellationToken);
        if (cogs.TotalCogs > 0)
        {
            var vnTz = HouseholdTaxService.GetVietnamTimeZone();
            var utcStart = fromDateUtc.Kind == DateTimeKind.Utc
                ? fromDateUtc
                : DateTime.SpecifyKind(fromDateUtc, DateTimeKind.Utc);
            var periodStartVn = TimeZoneInfo.ConvertTimeFromUtc(utcStart, vnTz);

            result.Add(new AccountingBookEntryDto
            {
                VoucherNumber = $"COGS-{periodStartVn:yyyyMM}",
                VoucherDate = toDateUtc.AddSeconds(-1),
                Description = cogs.IsEstimated
                    ? "Giá vốn hàng bán thực tế có chứng từ trong kỳ (lưu ý: còn mặt hàng thiếu giá vốn chưa được trừ)"
                    : "Giá vốn hàng bán thực tế trong kỳ (theo giá vốn hàng xuất kho)",
                Amount = cogs.TotalCogs,
                SectionGroup = "2.a) Chi phí nguyên liệu, vật liệu, nhiên liệu, hàng hóa",
                Category = "Giá vốn hàng bán (COGS)",
                BookType = AccountingBookType.S2c_RevenueAndExpense,
                BookCode = "S2c-HKD"
            });
        }

        // Chi phí SXKD hợp lý từ ExpenseVouchers (đáp ứng Điều 6 NĐ 68/2026: không tiền mặt >= 5tr, loại lương chủ hộ)
        result.AddRange(vouchers
            .Where(v => v.Nature == FinancialNature.OperatingExpense &&
                        v.IsTaxDeductible &&
                        !IsOwnerOrFamilySalary(v.Category, v.Note) &&
                        (v.Amount < DefaultCashlessExpenseThreshold || v.PaymentSourceType == FinanceAccountType.Bank))
            .Select(v => new AccountingBookEntryDto
        {
            VoucherNumber = v.VoucherCode ?? string.Empty,
            VoucherDate = v.ExpenseDate,
            Description = $"[Chi] {(!string.IsNullOrEmpty(v.Note) ? v.Note : $"{v.Category} - {v.BeneficiaryName}")}",
            Amount = v.Amount,
            Category = v.Category ?? string.Empty,
            SectionGroup = ClassifyS2cExpenseGroup(v.Category, v.Note),
            BookType = AccountingBookType.S2c_RevenueAndExpense,
            BookCode = "S2c-HKD",
            BeneficiaryName = v.BeneficiaryName,
            InvoiceNumber = v.InvoiceNumber
        }));
    }

    private async Task AppendS2dEntriesAsync(
        List<AccountingBookEntryDto> result,
        List<Domain.Entities.Sales.Order> orders,
        List<ExpenseVoucher> vouchers,
        DateTime fromDateUtc,
        DateTime toDateUtc,
        Guid? branchId,
        CancellationToken cancellationToken)
    {
        // 1. Nhập kho từ Nhà cung cấp (GoodsReceipts) — quy đổi số lượng về ĐVT gốc (BaseUnit)
        var receiptQuery = _context.GoodsReceipts
            .AsNoTracking()
            .Include(g => g.Supplier)
            .Include(g => g.Lines)
                .ThenInclude(l => l.Product)
                    .ThenInclude(p => p!.Units)
            .AsQueryable();
        if (branchId.HasValue)
        {
            receiptQuery = receiptQuery.Where(g => g.BranchId == branchId.Value);
        }
        receiptQuery = receiptQuery.Where(g => g.ReceivedAtUtc >= fromDateUtc && g.ReceivedAtUtc < toDateUtc && (g.Status == "CONFIRMED" || g.Status == "COMPLETED"));
        var receipts = await receiptQuery
            .OrderBy(g => g.ReceivedAtUtc)
            .ToListAsync(cancellationToken);

        result.AddRange(receipts.Select(g =>
        {
            var inQuantity = g.Lines.Sum(CogsCalculationHelper.CalculateReceiptBaseQuantity);
            var inAmount = g.GrandTotal;
            var unitPrice = inQuantity > 0m ? inAmount / inQuantity : 0m;

            return new AccountingBookEntryDto
            {
                VoucherNumber = g.Code,
                VoucherDate = g.ReceivedAtUtc,
                Description = $"[Nhập kho] Nhập hàng từ NCC {(!string.IsNullOrWhiteSpace(g.Supplier?.Name) ? g.Supplier!.Name : "Nhà cung cấp")}",
                Amount = inAmount,
                InQuantity = inQuantity,
                InAmount = inAmount,
                UnitPrice = Math.Round(unitPrice, 2, MidpointRounding.AwayFromZero),
                Unit = "ĐVT gốc",
                SectionGroup = "Nhập kho trong kỳ",
                Category = "Nhập kho hàng hóa",
                BookType = AccountingBookType.S2d_MaterialsAndGoods,
                BookCode = "S2d-HKD",
                BeneficiaryName = g.Supplier?.Name,
                InvoiceNumber = g.InvoiceNo
            };
        }));

        // 2. Xuất kho bán lẻ POS & Hoàn nhập hàng trả lại (quy về ĐVT gốc, khớp 100% COGS S2c-HKD)
        var missingS2dCostProductIds = orders
            .SelectMany(o => o.Details)
            .Where(d => d.CostPriceAtSale <= 0m)
            .Select(d => d.ProductId)
            .Distinct()
            .ToList();
        var s2dProductCostDict = missingS2dCostProductIds.Count > 0
            ? await _context.Products.AsNoTracking()
                .Where(p => missingS2dCostProductIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.CostPrice ?? 0m, cancellationToken)
            : new Dictionary<Guid, decimal>();

        var s2dOrderCodes = orders.Select(o => o.OrderCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var o in orders)
        {
            var outQuantity = o.Details.Sum(d => d.Qty * CogsCalculationHelper.GetEffectiveConversionRate(d));
            decimal outAmount = 0m;
            decimal explicitReturnBaseQty = 0m;
            decimal explicitReturnCogs = 0m;
            bool hasExplicitReturn = false;

            foreach (var d in o.Details)
            {
                var catalogCost = s2dProductCostDict.GetValueOrDefault(d.ProductId, 0m);
                var (unitCost, _) = CogsCalculationHelper.ResolveEffectiveLineUnitCost(d, catalogCost);
                outAmount += unitCost * d.Qty;

                if (CogsCalculationHelper.TryCalculateExplicitLineReturn(
                    d,
                    catalogCost,
                    null,
                    out var lineRetBaseQty,
                    out var lineRetCogs,
                    out _))
                {
                    hasExplicitReturn = true;
                    explicitReturnBaseQty += lineRetBaseQty;
                    explicitReturnCogs += lineRetCogs;
                }
            }

            if (outQuantity > 0m || outAmount > 0m)
            {
                var unitPrice = outQuantity > 0m ? outAmount / outQuantity : 0m;
                result.Add(new AccountingBookEntryDto
                {
                    VoucherNumber = o.OrderCode,
                    VoucherDate = o.CreatedAt,
                    Description = $"[Xuất kho] Xuất bán lẻ đơn hàng {o.OrderCode}",
                    Amount = outAmount,
                    OutQuantity = outQuantity,
                    OutAmount = outAmount,
                    UnitPrice = Math.Round(unitPrice, 2, MidpointRounding.AwayFromZero),
                    Unit = "ĐVT gốc",
                    SectionGroup = "Xuất kho trong kỳ",
                    Category = "Xuất kho bán lẻ",
                    BookType = AccountingBookType.S2d_MaterialsAndGoods,
                    BookCode = "S2d-HKD"
                });
            }

            // Bút toán hoàn nhập hàng trả lại để Xuất thuần trên S2d khớp 100% với COGS trên S2c
            decimal returnInQty = 0m;
            decimal returnInAmt = 0m;
            if (hasExplicitReturn)
            {
                returnInQty = explicitReturnBaseQty;
                returnInAmt = Math.Min(outAmount, explicitReturnCogs);
            }
            else if (o.ReturnedAmount > 0m)
            {
                var originCode = CogsCalculationHelper.ExtractExchangeOriginOrderCode(o);
                var isDuplicate = !string.IsNullOrEmpty(originCode) && s2dOrderCodes.Contains(originCode);
                var postDiscountRev = Math.Max(0m, o.TotalAmount - o.DiscountAmount);
                if (!isDuplicate && postDiscountRev > 0m && outAmount > 0m)
                {
                    returnInAmt = CogsCalculationHelper.CalculateFallbackReturnCogs(o.ReturnedAmount, postDiscountRev, outAmount);
                    var ratio = Math.Min(1m, o.ReturnedAmount / postDiscountRev);
                    returnInQty = Math.Round(outQuantity * ratio, 3, MidpointRounding.AwayFromZero);
                }
            }

            if (returnInQty > 0m || returnInAmt > 0m)
            {
                var returnUnitPrice = returnInQty > 0m ? returnInAmt / returnInQty : 0m;
                result.Add(new AccountingBookEntryDto
                {
                    VoucherNumber = $"RT-{o.OrderCode}",
                    VoucherDate = o.UpdatedAt ?? o.CreatedAt,
                    Description = $"[Hoàn nhập] Khách trả hàng đơn {o.OrderCode}",
                    Amount = returnInAmt,
                    InQuantity = returnInQty,
                    InAmount = returnInAmt,
                    UnitPrice = Math.Round(returnUnitPrice, 2, MidpointRounding.AwayFromZero),
                    Unit = "ĐVT gốc",
                    SectionGroup = "Nhập kho trong kỳ",
                    Category = "Hoàn nhập hàng bán trả lại",
                    BookType = AccountingBookType.S2d_MaterialsAndGoods,
                    BookCode = "S2d-HKD"
                });
            }
        }

        // 3. Chi phí bao bì, dụng cụ, vật tư tiêu hao
        var materialVouchers = vouchers.Where(v =>
        {
            var cat = (v.Category ?? string.Empty).ToUpperInvariant();
            return cat.Contains("BAO BÌ") || cat.Contains("PACKAGING") || cat.Contains("VẬT TƯ") ||
                   cat.Contains("CONSUMABLE") || cat.Contains("DỤNG CỤ") || cat.Contains("TOOL") ||
                   cat.Contains("VẬT LIỆU") || cat.Contains("HÀNG HÓA");
        });

        result.AddRange(materialVouchers.Select(v => new AccountingBookEntryDto
        {
            VoucherNumber = v.VoucherCode ?? string.Empty,
            VoucherDate = v.ExpenseDate,
            Description = !string.IsNullOrEmpty(v.Note) ? v.Note : $"[Vật tư] {v.Category} - {v.BeneficiaryName}",
            Amount = v.Amount,
            InAmount = v.Amount,
            Unit = "Khoản",
            SectionGroup = "Vật liệu, dụng cụ tiêu hao",
            Category = v.Category ?? string.Empty,
            BookType = AccountingBookType.S2d_MaterialsAndGoods,
            BookCode = "S2d-HKD",
            BeneficiaryName = v.BeneficiaryName,
            InvoiceNumber = v.InvoiceNumber
        }));
    }

    private async Task AppendS2eEntriesAsync(
        List<AccountingBookEntryDto> result,
        List<ExpenseVoucher> vouchers,
        DateTime fromDateUtc,
        DateTime toDateUtc,
        Guid? branchId,
        CancellationToken cancellationToken)
    {
        // Truy vấn số dư đầu kỳ trước fromDateUtc bằng 1 truy vấn gộp, join FinanceAccounts để lấy AccountType chuẩn 3NF
        var priorCashbookQuery = _context.CashbookEntries.AsNoTracking()
            .Where(c => c.Account != null);
        if (branchId.HasValue)
        {
            priorCashbookQuery = priorCashbookQuery.Where(c =>
                c.BranchId == branchId.Value ||
                (c.Account!.AccountType == FinanceAccountType.Bank && c.BranchId == null));
        }
        var priorGrouped = await priorCashbookQuery
            .Where(c => c.OccurredAtUtc < fromDateUtc)
            .GroupBy(c => new { IsBank = c.Account!.AccountType == FinanceAccountType.Bank, c.EntryType })
            .Select(g => new { g.Key.IsBank, g.Key.EntryType, Total = g.Sum(x => x.Amount) })
            .ToListAsync(cancellationToken);

        var openingCashReceipts = priorGrouped.Where(x => !x.IsBank && x.EntryType == CashbookEntryType.Receipt).Sum(x => x.Total);
        var openingCashPayments = priorGrouped.Where(x => !x.IsBank && x.EntryType == CashbookEntryType.Payment).Sum(x => x.Total);
        var openingCash = openingCashReceipts - openingCashPayments;

        var openingBankReceipts = priorGrouped.Where(x => x.IsBank && x.EntryType == CashbookEntryType.Receipt).Sum(x => x.Total);
        var openingBankPayments = priorGrouped.Where(x => x.IsBank && x.EntryType == CashbookEntryType.Payment).Sum(x => x.Total);
        var openingBank = openingBankReceipts - openingBankPayments;

        // Truy vấn phát sinh trong kỳ kèm thông tin quỹ
        var cashbookQuery = _context.CashbookEntries.AsNoTracking()
            .Include(c => c.Account)
            .AsQueryable();
        if (branchId.HasValue)
        {
            cashbookQuery = cashbookQuery.Where(c =>
                c.BranchId == branchId.Value ||
                (c.Account != null && c.Account.AccountType == FinanceAccountType.Bank && c.BranchId == null));
        }
        cashbookQuery = cashbookQuery.Where(c => c.OccurredAtUtc >= fromDateUtc && c.OccurredAtUtc <= toDateUtc);
        var cashEntries = await cashbookQuery.OrderBy(c => c.OccurredAtUtc).ToListAsync(cancellationToken);

        // Khối I: Quỹ Tiền mặt
        result.Add(new AccountingBookEntryDto
        {
            VoucherNumber = "DK-CASH",
            VoucherDate = fromDateUtc,
            Description = "Số dư đầu kỳ",
            Amount = openingCash,
            BalanceAmount = openingCash,
            SectionGroup = "Khối I - Quỹ Tiền mặt",
            Category = "Số dư đầu kỳ",
            BookType = AccountingBookType.S2e_CashAndBank,
            BookCode = "S2e-HKD",
            IsSummaryRow = true
        });

        var cashTransactions = cashEntries
            .Where(c => c.Account?.AccountType != FinanceAccountType.Bank)
            .ToList();

        decimal runningCash = openingCash;
        foreach (var c in cashTransactions)
        {
            var isReceipt = c.EntryType == CashbookEntryType.Receipt;
            var inAmt = isReceipt ? c.Amount : 0m;
            var outAmt = isReceipt ? 0m : c.Amount;
            runningCash += (inAmt - outAmt);

            var accName = c.Account?.AccountType switch
            {
                FinanceAccountType.Till => "Két quầy",
                FinanceAccountType.Safe => "Két sắt",
                _ => "Quỹ tiền mặt"
            };

            result.Add(new AccountingBookEntryDto
            {
                VoucherNumber = c.EntryCode,
                VoucherDate = c.OccurredAtUtc,
                Description = isReceipt ? $"[Thu tiền {accName}] {c.Description}" : $"[Chi tiền {accName}] {c.Description}",
                Amount = c.Amount,
                InAmount = inAmt,
                OutAmount = outAmt,
                BalanceAmount = runningCash,
                SectionGroup = "Khối I - Quỹ Tiền mặt",
                Category = isReceipt ? $"Thu quỹ ({accName})" : $"Chi quỹ ({accName})",
                BookType = AccountingBookType.S2e_CashAndBank,
                BookCode = "S2e-HKD",
                BeneficiaryName = accName,
                InvoiceNumber = c.ReferenceCode
            });
        }

        // Fallback chi tiền mặt từ ExpenseVouchers nếu CashbookEntries trống hoàn toàn
        if (cashEntries.Count == 0)
        {
            var cashVouchers = vouchers.Where(v => v.PaymentSourceType != FinanceAccountType.Bank).ToList();
            foreach (var v in cashVouchers)
            {
                runningCash -= v.Amount;
                result.Add(new AccountingBookEntryDto
                {
                    VoucherNumber = v.VoucherCode ?? string.Empty,
                    VoucherDate = v.ExpenseDate,
                    Description = $"[Chi tiền mặt] {(!string.IsNullOrEmpty(v.Note) ? v.Note : $"{v.Category} - {v.BeneficiaryName}")}",
                    Amount = v.Amount,
                    InAmount = 0m,
                    OutAmount = v.Amount,
                    BalanceAmount = runningCash,
                    SectionGroup = "Khối I - Quỹ Tiền mặt",
                    Category = "Chi tiền mặt",
                    BookType = AccountingBookType.S2e_CashAndBank,
                    BookCode = "S2e-HKD",
                    BeneficiaryName = v.BeneficiaryName,
                    InvoiceNumber = v.InvoiceNumber
                });
            }
        }

        // Khối II: Tiền gửi Ngân hàng
        result.Add(new AccountingBookEntryDto
        {
            VoucherNumber = "DK-BANK",
            VoucherDate = fromDateUtc,
            Description = "Số dư đầu kỳ",
            Amount = openingBank,
            BalanceAmount = openingBank,
            SectionGroup = "Khối II - Tiền gửi Ngân hàng",
            Category = "Số dư đầu kỳ",
            BookType = AccountingBookType.S2e_CashAndBank,
            BookCode = "S2e-HKD",
            IsSummaryRow = true
        });

        var bankTransactions = cashEntries
            .Where(c => c.Account?.AccountType == FinanceAccountType.Bank)
            .ToList();

        decimal runningBank = openingBank;
        foreach (var c in bankTransactions)
        {
            var isReceipt = c.EntryType == CashbookEntryType.Receipt;
            var inAmt = isReceipt ? c.Amount : 0m;
            var outAmt = isReceipt ? 0m : c.Amount;
            runningBank += (inAmt - outAmt);

            result.Add(new AccountingBookEntryDto
            {
                VoucherNumber = c.EntryCode,
                VoucherDate = c.OccurredAtUtc,
                Description = isReceipt ? $"[Gửi vào NH] {c.Description}" : $"[Rút ra NH] {c.Description}",
                Amount = c.Amount,
                InAmount = inAmt,
                OutAmount = outAmt,
                BalanceAmount = runningBank,
                SectionGroup = "Khối II - Tiền gửi Ngân hàng",
                Category = isReceipt ? "Tiền gửi vào ngân hàng" : "Tiền rút từ ngân hàng",
                BookType = AccountingBookType.S2e_CashAndBank,
                BookCode = "S2e-HKD",
                BeneficiaryName = "Ngân hàng",
                InvoiceNumber = c.ReferenceCode
            });
        }

        // Fallback chi ngân hàng từ ExpenseVouchers nếu CashbookEntries trống hoàn toàn
        if (cashEntries.Count == 0)
        {
            var bankVouchers = vouchers.Where(v => v.PaymentSourceType == FinanceAccountType.Bank).ToList();
            foreach (var v in bankVouchers)
            {
                runningBank -= v.Amount;
                result.Add(new AccountingBookEntryDto
                {
                    VoucherNumber = v.VoucherCode ?? string.Empty,
                    VoucherDate = v.ExpenseDate,
                    Description = $"[Chi tiền gửi NH] {(!string.IsNullOrEmpty(v.Note) ? v.Note : $"{v.Category} - {v.BeneficiaryName}")}",
                    Amount = v.Amount,
                    InAmount = 0m,
                    OutAmount = v.Amount,
                    BalanceAmount = runningBank,
                    SectionGroup = "Khối II - Tiền gửi Ngân hàng",
                    Category = "Chi tiền gửi ngân hàng",
                    BookType = AccountingBookType.S2e_CashAndBank,
                    BookCode = "S2e-HKD",
                    BeneficiaryName = v.BeneficiaryName,
                    InvoiceNumber = v.InvoiceNumber
                });
            }
        }
    }

    private async Task AppendS3aEntriesAsync(
        List<AccountingBookEntryDto> result,
        List<ExpenseVoucher> vouchers,
        DateTime fromDateUtc,
        DateTime toDateUtc,
        Guid? branchId,
        AccountingBookType? bookType,
        CancellationToken cancellationToken)
    {
        // 1. Số dư đầu kỳ thuế phải nộp trước fromDateUtc
        var priorSnapshotQuery = _context.HouseholdTaxSnapshots.AsQueryable();
        if (branchId.HasValue)
        {
            priorSnapshotQuery = priorSnapshotQuery.Where(s => s.BranchId == branchId.Value || s.BranchId == null);
        }
        var priorTaxAccrued = await priorSnapshotQuery
            .Where(s => s.Status == TaxSnapshotStatus.Finalized && s.CreatedAt < fromDateUtc)
            .SumAsync(s => (decimal?)s.TotalTaxAmount, cancellationToken) ?? 0m;

        var priorVoucherQuery = _context.ExpenseVouchers.AsQueryable();
        if (branchId.HasValue)
        {
            priorVoucherQuery = priorVoucherQuery.Where(v => v.BranchId == branchId.Value);
        }
        var priorTaxPaid = await priorVoucherQuery
            .Where(v => v.ExpenseDate < fromDateUtc && (v.Status == ExpenseVoucherStatus.Paid || v.Status == ExpenseVoucherStatus.Approved))
            .Where(v => v.Category.ToLower().Contains("thuế") || v.Category.ToLower().Contains("tax") || v.Category.ToLower().Contains("nsnn") || v.Category.ToLower().Contains("kho bạc"))
            .SumAsync(v => (decimal?)v.Amount, cancellationToken) ?? 0m;

        var openingTaxDue = priorTaxAccrued - priorTaxPaid;

        if (bookType == AccountingBookType.S3a_TaxObligation || openingTaxDue != 0)
        {
            result.Add(new AccountingBookEntryDto
            {
                VoucherNumber = "DK-TAX",
                VoucherDate = fromDateUtc,
                Description = "Số dư nghĩa vụ thuế đầu kỳ",
                Amount = openingTaxDue,
                BalanceAmount = openingTaxDue,
                SectionGroup = "Nghĩa vụ thuế đầu kỳ",
                Category = "Số dư đầu kỳ",
                BookType = AccountingBookType.S3a_TaxObligation,
                BookCode = "S3a-HKD",
                IsSummaryRow = true
            });
        }

        decimal runningTaxDue = openingTaxDue;

        // 2. Nghĩa vụ thuế phát sinh từ các kỳ đã chốt thuế thuộc phạm vi kỳ kế toán
        var periodFromVn = fromDateUtc.AddHours(7);
        var periodToVn = toDateUtc.AddHours(7);
        var snapshotQuery = _context.HouseholdTaxSnapshots.AsQueryable();
        if (branchId.HasValue)
        {
            snapshotQuery = snapshotQuery.Where(s => s.BranchId == branchId.Value || s.BranchId == null);
        }
        var candidateSnapshots = await snapshotQuery
            .Where(s => s.Status == TaxSnapshotStatus.Finalized && s.Year >= periodFromVn.Year && s.Year <= periodToVn.Year)
            .OrderBy(s => s.Year).ThenBy(s => s.PeriodNumber)
            .ToListAsync(cancellationToken);

        var snapshots = candidateSnapshots.Where(s =>
        {
            var pStart = s.PeriodType switch
            {
                TaxPeriodType.Month => new DateTime(s.Year, Math.Clamp(s.PeriodNumber, 1, 12), 1),
                TaxPeriodType.Quarter => new DateTime(s.Year, (Math.Clamp(s.PeriodNumber, 1, 4) - 1) * 3 + 1, 1),
                _ => new DateTime(s.Year, 1, 1),
            };
            return pStart >= periodFromVn.Date && pStart <= periodToVn.Date;
        }).ToList();

        foreach (var s in snapshots)
        {
            var pCode = s.PeriodType switch
            {
                TaxPeriodType.Month => $"T{s.PeriodNumber}",
                TaxPeriodType.Quarter => $"Q{s.PeriodNumber}",
                _ => "NAM",
            };
            var pText = s.PeriodType switch
            {
                TaxPeriodType.Month => $"Tháng {s.PeriodNumber}/{s.Year}",
                TaxPeriodType.Quarter => $"Quý {s.PeriodNumber}/{s.Year}",
                _ => $"Năm {s.Year}",
            };

            // Thuế GTGT phát sinh
            if (s.VatAmount > 0)
            {
                runningTaxDue += s.VatAmount;
                result.Add(new AccountingBookEntryDto
                {
                    VoucherNumber = $"TAX-VAT-{s.Year}-{pCode}",
                    VoucherDate = s.FinalizedAtUtc != default ? s.FinalizedAtUtc : s.CreatedAt,
                    Description = $"[Nghĩa vụ thuế] Thuế GTGT phát sinh {pText}",
                    Amount = s.VatAmount,
                    InAmount = s.VatAmount,
                    OutAmount = 0m,
                    BalanceAmount = runningTaxDue,
                    TaxAmount = s.VatAmount,
                    SectionGroup = "1. Thuế Giá trị gia tăng (GTGT)",
                    Category = "Thuế GTGT phải nộp",
                    BookType = AccountingBookType.S3a_TaxObligation,
                    BookCode = "S3a-HKD",
                    BeneficiaryName = "Ngân sách Nhà nước"
                });
            }

            // Thuế TNCN phát sinh
            if (s.PitAmount > 0)
            {
                runningTaxDue += s.PitAmount;
                result.Add(new AccountingBookEntryDto
                {
                    VoucherNumber = $"TAX-PIT-{s.Year}-{pCode}",
                    VoucherDate = s.FinalizedAtUtc != default ? s.FinalizedAtUtc : s.CreatedAt,
                    Description = $"[Nghĩa vụ thuế] Thuế TNCN phát sinh {pText}",
                    Amount = s.PitAmount,
                    InAmount = s.PitAmount,
                    OutAmount = 0m,
                    BalanceAmount = runningTaxDue,
                    TaxAmount = s.PitAmount,
                    SectionGroup = "2. Thuế Thu nhập cá nhân (TNCN)",
                    Category = "Thuế TNCN phải nộp",
                    BookType = AccountingBookType.S3a_TaxObligation,
                    BookCode = "S3a-HKD",
                    BeneficiaryName = "Ngân sách Nhà nước"
                });
            }

            // Fallback nếu cả 2 = 0 nhưng TotalTaxAmount > 0
            if (s.VatAmount == 0 && s.PitAmount == 0 && s.TotalTaxAmount > 0)
            {
                runningTaxDue += s.TotalTaxAmount;
                result.Add(new AccountingBookEntryDto
                {
                    VoucherNumber = $"TAX-SNP-{s.Year}-Q{s.PeriodNumber}",
                    VoucherDate = s.CreatedAt,
                    Description = $"[Nghĩa vụ thuế] Chốt thuế Q{s.PeriodNumber}/{s.Year}",
                    Amount = s.TotalTaxAmount,
                    InAmount = s.TotalTaxAmount,
                    OutAmount = 0m,
                    BalanceAmount = runningTaxDue,
                    TaxAmount = s.TotalTaxAmount,
                    SectionGroup = "1. Thuế Giá trị gia tăng (GTGT)",
                    Category = "Nghĩa vụ thuế phát sinh",
                    BookType = AccountingBookType.S3a_TaxObligation,
                    BookCode = "S3a-HKD",
                    BeneficiaryName = "Ngân sách Nhà nước"
                });
            }
        }

        // 3. Chứng từ chi nộp thuế vào NSNN
        var taxVouchers = vouchers.Where(v =>
        {
            var cat = (v.Category ?? string.Empty).ToUpperInvariant();
            var note = (v.Note ?? string.Empty).ToUpperInvariant();
            return cat.Contains("THUẾ") || cat.Contains("TAX") || cat.Contains("NSNN") || cat.Contains("KHO BẠC") ||
                   cat.Contains("MÔN BÀI") || cat.Contains("LỆ PHÍ") ||
                   note.Contains("THUẾ") || note.Contains("TAX") || note.Contains("NSNN") || note.Contains("KHO BẠC") ||
                   note.Contains("MÔN BÀI") || note.Contains("LỆ PHÍ");
        }).ToList();

        foreach (var v in taxVouchers)
        {
            runningTaxDue -= v.Amount;
            var text = $"{v.Category} {v.Note}".ToLowerInvariant();
            string sectionGroup = text.Contains("tncn") || text.Contains("pit") || text.Contains("thu nhập cá nhân")
                ? "2. Thuế Thu nhập cá nhân (TNCN)"
                : (text.Contains("gtgt") || text.Contains("vat")
                    ? "1. Thuế Giá trị gia tăng (GTGT)"
                    : "3. Các loại thuế, phí, lệ phí khác");

            result.Add(new AccountingBookEntryDto
            {
                VoucherNumber = v.VoucherCode ?? string.Empty,
                VoucherDate = v.ExpenseDate,
                Description = !string.IsNullOrEmpty(v.Note) ? v.Note : $"[Nộp thuế] {v.Category} - {v.BeneficiaryName}",
                Amount = v.Amount,
                InAmount = 0m,
                OutAmount = v.Amount,
                BalanceAmount = runningTaxDue,
                SectionGroup = sectionGroup,
                Category = "Đã nộp thuế NSNN",
                BookType = AccountingBookType.S3a_TaxObligation,
                BookCode = "S3a-HKD",
                BeneficiaryName = v.BeneficiaryName,
                InvoiceNumber = v.InvoiceNumber
            });
        }
    }

    /// <summary>
    /// Phân loại chi phí hợp lý vào 6 nhóm theo chuẩn S2c-HKD Thông tư 152/2025/TT-BTC.
    /// </summary>
    private static string ClassifyS2cExpenseGroup(string? category, string? note)
    {
        var text = $"{category} {note}".ToLowerInvariant();

        // 2.a) Chi phí nguyên liệu, vật liệu, nhiên liệu, hàng hóa
        if (text.Contains("nguyên liệu") || text.Contains("vật liệu") || text.Contains("nhiên liệu") ||
            text.Contains("hàng hóa") || text.Contains("bao bì") || text.Contains("vật tư") ||
            text.Contains("packaging") || text.Contains("material") || text.Contains("xăng") ||
            text.Contains("dầu") || text.Contains("cogs") || text.Contains("giá vốn"))
        {
            return "2.a) Chi phí nguyên liệu, vật liệu, nhiên liệu, hàng hóa";
        }

        // 2.b) Chi phí tiền lương, tiền công, thù lao
        if (text.Contains("lương") || text.Contains("salary") || text.Contains("wage") ||
            text.Contains("thù lao") || text.Contains("tiền công") || text.Contains("thưởng") ||
            text.Contains("bonus") || text.Contains("phụ cấp") || text.Contains("nhân viên") ||
            text.Contains("nhân sự"))
        {
            return "2.b) Chi phí tiền lương, tiền công, thù lao";
        }

        // 2.c) Chi phí thuê mặt bằng, kho bãi, máy móc
        if (text.Contains("mặt bằng") || text.Contains("kho bãi") || text.Contains("thuê kho") ||
            text.Contains("thuê nhà") || text.Contains("tiền thuê") || text.Contains("rent") ||
            text.Contains("premise") || text.Contains("máy móc") || text.Contains("thiết bị thuê"))
        {
            return "2.c) Chi phí thuê mặt bằng, kho bãi, máy móc";
        }

        // 2.d) Chi phí dịch vụ mua ngoài
        if (text.Contains("điện") || text.Contains("nước") || text.Contains("internet") ||
            text.Contains("viễn thông") || text.Contains("dịch vụ") || text.Contains("mua ngoài") ||
            text.Contains("vệ sinh") || text.Contains("rác") || text.Contains("sửa chữa") ||
            text.Contains("bảo trì") || text.Contains("vận chuyển") || text.Contains("giao hàng") ||
            text.Contains("ship") || text.Contains("quảng cáo") || text.Contains("marketing") ||
            text.Contains("utility"))
        {
            return "2.d) Chi phí dịch vụ mua ngoài";
        }

        // 2.e) Thuế, phí, lệ phí được trừ
        if (text.Contains("thuế") || text.Contains("phí") || text.Contains("lệ phí") ||
            text.Contains("tax") || text.Contains("fee") || text.Contains("môn bài") ||
            text.Contains("công chứng") || text.Contains("hải quan"))
        {
            return "2.e) Thuế, phí, lệ phí được trừ";
        }

        // 2.đ) Chi phí khác liên quan kinh doanh (mặc định)
        return "2.đ) Chi phí khác liên quan kinh doanh";
    }

}