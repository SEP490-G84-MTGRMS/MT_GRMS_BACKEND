using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Tax;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

/// <summary>
/// Repository truy vấn nguồn dữ liệu tính thuế HKD 100% động từ Orders, CashbookEntries, EInvoices và TaxPeriodFilings.
/// </summary>
public sealed class HouseholdTaxRepository : IHouseholdTaxRepository
{
    private static readonly Regex ReturnFromOrderRegex = new(@"Đổi/Trả từ đơn '([^']+)'", RegexOptions.Compiled);

    private readonly AppDbContext _context;
    private readonly ITenantContext _tenantContext;

    public HouseholdTaxRepository(AppDbContext context, ITenantContext tenantContext)
    {
        _context = context;
        _tenantContext = tenantContext;
    }

    public async Task<Tenant?> GetCurrentTenantAsync(CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.CurrentTenantId;
        if (string.IsNullOrWhiteSpace(tenantId)) return null;

        return await _context.Tenants
            .FirstOrDefaultAsync(t => t.Id == tenantId && !t.IsDeleted, cancellationToken);
    }

    public async Task<Branch?> GetPrimaryActiveBranchAsync(CancellationToken cancellationToken = default)
    {
        return await _context.Branches
            .AsNoTracking()
            .Where(b => b.IsActive && !b.IsDeleted)
            .OrderByDescending(b => b.IsHeadquarter)
            .ThenBy(b => b.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<AnnualTaxSourceData> GetAnnualTaxSourceDataAsync(int year, CancellationToken cancellationToken = default)
    {
        var (fromUtc, toUtc) = GetYearBoundsUtc(year);
        var branchMap = await _context.Branches
            .AsNoTracking()
            .Where(b => !b.IsDeleted)
            .ToDictionaryAsync(b => b.Id, b => (b.BranchCode, b.Name), cancellationToken);
        var validBranchIds = branchMap.Keys.ToHashSet();

        // 1. Lấy các đơn hàng POS hợp lệ trong năm (dùng chung bộ lọc với Trang Tổng quan, bao gồm chi nhánh đã ngừng hoạt động để giữ lịch sử)
        var orderHeaders = await _context.Orders
            .AsNoTracking()
            .WhereBillableForRevenue(fromUtc, toUtc)
            .Where(o => validBranchIds.Contains(o.BranchId))
            .Select(o => new
            {
                o.Id,
                o.BranchId,
                o.OrderCode,
                o.OrderDate,
                o.TotalAmount,
                o.DiscountAmount,
                o.ReturnedAmount,
                o.FinalAmount,
                o.Note
            })
            .ToListAsync(cancellationToken);

        var origCodesNeeded = orderHeaders
            .Where(o => o.ReturnedAmount > 0m)
            .Select(o => ExtractOriginalOrderCode(o.Note))
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var origOrderIdByCode = await LoadOrderIdsByCodeMapAsync(origCodesNeeded, cancellationToken);
        var allOrderIdsForVat = orderHeaders.Select(o => o.Id).Concat(origOrderIdByCode.Values).Distinct().ToList();
        var vatSplitByOrder = await LoadOrderVatSplitMapAsync(allOrderIdsForVat, cancellationToken);

        var returnedLegacyOriginCodes = orderHeaders
            .Where(o => o.ReturnedAmount > 0m && !o.OrderCode.StartsWith("DT", StringComparison.OrdinalIgnoreCase))
            .Select(o => o.OrderCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var orders = orderHeaders.Select(o =>
        {
            var b = branchMap.GetValueOrDefault(o.BranchId, (string.Empty, string.Empty));
            var gross = o.TotalAmount;
            var discount = o.DiscountAmount;
            var origCode = o.ReturnedAmount > 0m ? ExtractOriginalOrderCode(o.Note) : null;
            var returned = (!string.IsNullOrWhiteSpace(origCode) && returnedLegacyOriginCodes.Contains(origCode))
                ? 0m
                : o.ReturnedAmount;
            Guid? origOrderId = origCode != null && origOrderIdByCode.TryGetValue(origCode, out var oid) ? oid : null;
            var (taxable, nonTaxable) = SplitOrderWithReturnVatAmounts(
                gross, discount, returned, o.Id, origOrderId, vatSplitByOrder);

            return new TaxOrderRevenueRow(
                o.Id, o.BranchId, b.Item1, b.Item2, o.OrderDate,
                gross, discount, returned, taxable, nonTaxable);
        }).ToList();

        // 2. Lấy thu ngoài POS từ Sổ quỹ — loại bỏ đối xứng mọi cặp đã đảo trực tiếp tại SQL (NOT EXISTS)
        var rawReceipts = await _context.CashbookEntries
            .AsNoTracking()
            .Where(e => e.OccurredAtUtc >= fromUtc && e.OccurredAtUtc < toUtc &&
                        e.SourceType == CashbookSourceTypes.Manual &&
                        e.EntryType == CashbookEntryType.Receipt &&
                        e.IsTaxApplicable &&
                        !_context.CashbookEntries.Any(r =>
                            !r.IsDeleted &&
                            (r.ReversedEntryId == e.Id || (r.ReversedEntryId == null && r.SourceId == e.Id)) &&
                            (r.SourceType == CashbookSourceTypes.Compensating ||
                             r.SourceType == CashbookSourceTypes.Reversal ||
                             r.SourceType == CashbookSourceTypes.ExpenseReversal)))
            .Select(e => new { e.Id, e.BranchId, e.OccurredAtUtc, e.Amount })
            .ToListAsync(cancellationToken);

        var receipts = rawReceipts
            .Where(e => !e.BranchId.HasValue || validBranchIds.Contains(e.BranchId.Value))
            .Select(e =>
            {
                var b = e.BranchId.HasValue ? branchMap.GetValueOrDefault(e.BranchId.Value, (string.Empty, string.Empty)) : (string.Empty, "Toàn hệ thống");
                return new TaxCashbookReceiptRow(e.Id, e.BranchId, b.Item1, b.Item2, e.OccurredAtUtc, e.Amount);
            })
            .ToList();

        // 3. Lấy hóa đơn điều chỉnh đã nộp (PA1: chỉ chứng từ đã phát hành chính thức mới cộng vào Tờ khai)
        var startYearDate = new DateOnly(year, 1, 1);
        var endYearDate = new DateOnly(year + 1, 1, 1);

        var adjustmentsRaw = await _context.EInvoices
            .AsNoTracking()
            .Where(e => e.Nature == EInvoiceNature.Adjusted &&
                        e.SubmissionStatus == EInvoiceSubmissionStatus.Submitted &&
                        e.OriginalInvoiceId.HasValue &&
                        e.OriginalInvoice != null &&
                        !e.OriginalInvoice.IsDeleted &&
                        e.OriginalInvoice.InvoiceDate >= startYearDate &&
                        e.OriginalInvoice.InvoiceDate < endYearDate &&
                        e.AdjustmentType.HasValue &&
                        validBranchIds.Contains(e.BranchId))
            .Select(e => new
            {
                e.Id,
                e.BranchId,
                OriginDate = e.OriginalInvoice!.InvoiceDate,
                AdjustmentType = e.AdjustmentType!.Value,
                e.Amount,
                e.VatTaxable
            })
            .ToListAsync(cancellationToken);

        var adjustments = adjustmentsRaw.Select(a =>
        {
            var b = branchMap.GetValueOrDefault(a.BranchId, (string.Empty, string.Empty));
            return new TaxAdjustmentInvoiceRow(a.Id, a.BranchId, b.Item1, b.Item2, a.OriginDate, a.AdjustmentType, a.Amount, a.VatTaxable);
        }).ToList();

        // 4. Trạng thái nộp kỳ trong bảng TaxPeriodFilings
        var filings = await GetPeriodFilingsByYearAsync(year, cancellationToken);

        return new AnnualTaxSourceData(orders, receipts, adjustments, filings);
    }

    public async Task<PagedResult<TaxRevenueBookRowDto>> GetRevenueBookPageAsync(
        TaxRevenueBookQuery query,
        CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 200);
        var (fromUtc, toUtc) = query.Quarter.HasValue
            ? GetQuarterBoundsUtc(query.Year, query.Quarter.Value)
            : GetYearBoundsUtc(query.Year);
        var fromDateOnly = HouseholdTaxService.ConvertToVietnamDate(fromUtc);
        var toDateOnly = HouseholdTaxService.ConvertToVietnamDate(toUtc);
        var keyword = query.Keyword?.Trim().ToLower();

        // 1. Truy vấn phần Đơn POS đẩy filter + Skip/Take xuống SQL (giữ lịch sử cả chi nhánh đã ngừng hoạt động)
        var ordersQuery = _context.Orders
            .AsNoTracking()
            .WhereBillableForRevenue(fromUtc, toUtc, includeExcluded: query.IncludeExcluded)
            .Where(o => o.Branch != null && !o.Branch.IsDeleted);

        if (query.BranchId.HasValue)
            ordersQuery = ordersQuery.Where(o => o.BranchId == query.BranchId.Value);
        if (!string.IsNullOrWhiteSpace(keyword))
            ordersQuery = ordersQuery.Where(o => o.OrderCode.ToLower().Contains(keyword) ||
                                                 (o.Note != null && o.Note.ToLower().Contains(keyword)));

        // 2. Truy vấn thu ngoài POS từ Sổ quỹ (giữ toàn bộ chi nhánh chưa xóa mềm giống Tờ khai)
        var validBranchIds = await _context.Branches
            .AsNoTracking()
            .Where(b => !b.IsDeleted)
            .Select(b => b.Id)
            .ToListAsync(cancellationToken);

        var receiptsQuery = _context.CashbookEntries
            .AsNoTracking()
            .Where(e => e.OccurredAtUtc >= fromUtc && e.OccurredAtUtc < toUtc &&
                        e.SourceType == CashbookSourceTypes.Manual &&
                        e.EntryType == CashbookEntryType.Receipt &&
                        e.IsTaxApplicable &&
                        (!e.BranchId.HasValue || validBranchIds.Contains(e.BranchId.Value)) &&
                        !_context.CashbookEntries.Any(r =>
                            !r.IsDeleted &&
                            (r.ReversedEntryId == e.Id || (r.ReversedEntryId == null && r.SourceId == e.Id)) &&
                            (r.SourceType == CashbookSourceTypes.Compensating ||
                             r.SourceType == CashbookSourceTypes.Reversal ||
                             r.SourceType == CashbookSourceTypes.ExpenseReversal)));

        if (query.BranchId.HasValue)
            receiptsQuery = receiptsQuery.Where(e => e.BranchId == query.BranchId.Value);
        if (!string.IsNullOrWhiteSpace(keyword))
            receiptsQuery = receiptsQuery.Where(e => e.EntryCode.ToLower().Contains(keyword) ||
                                                     e.Description.ToLower().Contains(keyword));

        // 3. Truy vấn HĐĐT điều chỉnh đã nộp thuộc kỳ gốc (TT 152/2025: giữ 1 dòng trên Sổ doanh thu theo ngày lập HĐĐC kèm tham chiếu HĐ gốc)
        var adjustmentsQuery = _context.EInvoices
            .AsNoTracking()
            .Where(e => e.Nature == EInvoiceNature.Adjusted &&
                        e.SubmissionStatus == EInvoiceSubmissionStatus.Submitted &&
                        e.OriginalInvoiceId.HasValue &&
                        e.OriginalInvoice != null &&
                        !e.OriginalInvoice.IsDeleted &&
                        e.OriginalInvoice.InvoiceDate >= fromDateOnly &&
                        e.OriginalInvoice.InvoiceDate < toDateOnly &&
                        validBranchIds.Contains(e.BranchId));

        if (query.BranchId.HasValue)
            adjustmentsQuery = adjustmentsQuery.Where(e => e.BranchId == query.BranchId.Value);
        if (!string.IsNullOrWhiteSpace(keyword))
            adjustmentsQuery = adjustmentsQuery.Where(e => e.ReferenceCode.ToLower().Contains(keyword) ||
                                                           (e.AdjustmentReason != null && e.AdjustmentReason.ToLower().Contains(keyword)));

        var ordersCount = await ordersQuery.CountAsync(cancellationToken);
        var receiptsCount = await receiptsQuery.CountAsync(cancellationToken);
        var adjCount = await adjustmentsQuery.CountAsync(cancellationToken);
        var totalItems = ordersCount + receiptsCount + adjCount;

        // Cắt trang tuần tự qua 3 nguồn ngay tại SQL (Orders -> CashbookReceipts -> Adjustments)
        var offset = (page - 1) * pageSize;
        var remaining = pageSize;
        var rows = new List<TaxRevenueBookRowDto>(pageSize);

        if (offset < ordersCount && remaining > 0)
        {
            var takeOrders = Math.Min(remaining, ordersCount - offset);
            var orderSlice = await ordersQuery
                .OrderByDescending(o => o.OrderDate)
                .Skip(offset)
                .Take(takeOrders)
                .Select(o => new
                {
                    o.Id,
                    o.OrderCode,
                    o.OrderDate,
                    o.BranchId,
                    o.TotalAmount,
                    o.DiscountAmount,
                    o.ReturnedAmount,
                    o.PaymentMethod,
                    o.PaymentSplitsJson,
                    o.TaxExcludeReason,
                    o.Note
                })
                .ToListAsync(cancellationToken);

            var sliceIds = orderSlice.Select(x => x.Id).ToList();
            var sliceOrigCodes = orderSlice
                .Where(o => o.ReturnedAmount > 0m)
                .Select(o => ExtractOriginalOrderCode(o.Note))
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => c!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var origOrderIdByCode = await LoadOrderIdsByCodeMapAsync(sliceOrigCodes, cancellationToken);
            var allVatIds = sliceIds.Concat(origOrderIdByCode.Values).Distinct().ToList();

            var sliceBranchIds = orderSlice.Select(x => x.BranchId).Distinct().ToList();
            var branchNames = await _context.Branches.AsNoTracking()
                .Where(b => sliceBranchIds.Contains(b.Id))
                .ToDictionaryAsync(b => b.Id, b => b.Name, cancellationToken);
            var vatMap = await LoadOrderVatSplitMapAsync(allVatIds, cancellationToken);
            var eInvRows = await _context.EInvoices.AsNoTracking()
                .Where(e => e.OrderId.HasValue && sliceIds.Contains(e.OrderId.Value) && e.Nature == EInvoiceNature.Original)
                .Select(e => new { OrderId = e.OrderId!.Value, e.Id, e.ReferenceCode, e.SubmissionStatus })
                .ToListAsync(cancellationToken);
            var eInvMap = eInvRows
                .GroupBy(x => x.OrderId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.SubmissionStatus == EInvoiceSubmissionStatus.Submitted).First());

            foreach (var o in orderSlice)
            {
                var net = o.TotalAmount - o.DiscountAmount - o.ReturnedAmount;
                var origCode = o.ReturnedAmount > 0m ? ExtractOriginalOrderCode(o.Note) : null;
                Guid? origOrderId = origCode != null && origOrderIdByCode.TryGetValue(origCode, out var oid) ? oid : null;
                var (vatTaxable, vatNonTaxable) = SplitOrderWithReturnVatAmounts(
                    o.TotalAmount, o.DiscountAmount, o.ReturnedAmount, o.Id, origOrderId, vatMap);
                eInvMap.TryGetValue(o.Id, out var inv);

                rows.Add(new TaxRevenueBookRowDto(
                    SourceKind: "POS_ORDER",
                    SourceId: o.Id,
                    DocumentCode: o.OrderCode,
                    DocumentDate: HouseholdTaxService.ConvertToVietnamDate(o.OrderDate),
                    Description: "Bán hàng hóa lẻ tại quầy",
                    BranchId: o.BranchId,
                    BranchName: branchNames.GetValueOrDefault(o.BranchId),
                    GrossAmount: o.TotalAmount,
                    DiscountAmount: o.DiscountAmount,
                    ReturnAmount: o.ReturnedAmount,
                    NetAmount: net,
                    VatTaxableAmount: vatTaxable,
                    VatNonTaxableAmount: vatNonTaxable,
                    PaymentMethod: EInvoiceService.ResolvePaymentMethodForOrder(o.PaymentMethod, o.PaymentSplitsJson),
                    IsExcluded: !string.IsNullOrWhiteSpace(o.TaxExcludeReason),
                    ExcludeReason: o.TaxExcludeReason,
                    EInvoiceId: inv?.Id,
                    EInvoiceReferenceCode: inv?.ReferenceCode,
                    EInvoiceStatus: inv?.SubmissionStatus));
            }

            remaining -= orderSlice.Count;
            offset = 0;
        }
        else
        {
            offset = Math.Max(0, offset - ordersCount);
        }

        if (offset < receiptsCount && remaining > 0)
        {
            var takeReceipts = Math.Min(remaining, receiptsCount - offset);
            var receiptSlice = await receiptsQuery
                .OrderByDescending(e => e.OccurredAtUtc)
                .Skip(offset)
                .Take(takeReceipts)
                .Select(e => new
                {
                    e.Id,
                    e.EntryCode,
                    e.OccurredAtUtc,
                    e.BranchId,
                    e.Description,
                    e.Amount,
                    AccountType = e.Account != null ? e.Account.AccountType : FinanceAccountType.Safe
                })
                .ToListAsync(cancellationToken);

            var sliceBranchIds = receiptSlice.Where(x => x.BranchId.HasValue).Select(x => x.BranchId!.Value).Distinct().ToList();
            var branchNames = sliceBranchIds.Count == 0
                ? new Dictionary<Guid, string>()
                : await _context.Branches.AsNoTracking()
                    .Where(b => sliceBranchIds.Contains(b.Id))
                    .ToDictionaryAsync(b => b.Id, b => b.Name, cancellationToken);

            foreach (var r in receiptSlice)
            {
                rows.Add(new TaxRevenueBookRowDto(
                    SourceKind: "CASHBOOK_RECEIPT",
                    SourceId: r.Id,
                    DocumentCode: r.EntryCode,
                    DocumentDate: HouseholdTaxService.ConvertToVietnamDate(r.OccurredAtUtc),
                    Description: r.Description,
                    BranchId: r.BranchId,
                    BranchName: r.BranchId.HasValue ? branchNames.GetValueOrDefault(r.BranchId.Value) : "Toàn hệ thống",
                    GrossAmount: r.Amount,
                    DiscountAmount: 0m,
                    ReturnAmount: 0m,
                    NetAmount: r.Amount,
                    VatTaxableAmount: r.Amount,
                    VatNonTaxableAmount: 0m,
                    PaymentMethod: r.AccountType == FinanceAccountType.Bank ? "CK" : "TM",
                    IsExcluded: false,
                    ExcludeReason: null,
                    EInvoiceId: null,
                    EInvoiceReferenceCode: null,
                    EInvoiceStatus: null));
            }

            remaining -= receiptSlice.Count;
            offset = 0;
        }
        else
        {
            offset = Math.Max(0, offset - receiptsCount);
        }

        if (offset < adjCount && remaining > 0)
        {
            var adjSlice = await adjustmentsQuery
                .OrderByDescending(e => e.InvoiceDate)
                .Skip(offset)
                .Take(remaining)
                .Select(e => new
                {
                    e.Id,
                    e.ReferenceCode,
                    e.InvoiceDate,
                    e.BranchId,
                    e.AdjustmentType,
                    e.AdjustmentReason,
                    e.Amount,
                    e.VatTaxable,
                    e.PaymentMethod,
                    e.SubmissionStatus,
                    OriginReferenceCode = e.OriginalInvoice!.ReferenceCode,
                    OriginInvoiceDate = e.OriginalInvoice!.InvoiceDate
                })
                .ToListAsync(cancellationToken);

            var sliceBranchIds = adjSlice.Select(x => x.BranchId).Distinct().ToList();
            var branchNames = sliceBranchIds.Count == 0
                ? new Dictionary<Guid, string>()
                : await _context.Branches.AsNoTracking()
                    .Where(b => sliceBranchIds.Contains(b.Id))
                    .ToDictionaryAsync(b => b.Id, b => b.Name, cancellationToken);

            foreach (var a in adjSlice)
            {
                var signedDelta = a.AdjustmentType switch
                {
                    EInvoiceAdjustmentType.Increase => a.Amount,
                    EInvoiceAdjustmentType.Decrease => -a.Amount,
                    _ => 0m
                };
                var adjTypeLabel = a.AdjustmentType switch
                {
                    EInvoiceAdjustmentType.Increase => "tăng",
                    EInvoiceAdjustmentType.Decrease => "giảm",
                    EInvoiceAdjustmentType.Info => "thông tin",
                    _ => string.Empty
                };
                var origQuarter = (a.OriginInvoiceDate.Month - 1) / 3 + 1;
                var reasonSuffix = string.IsNullOrWhiteSpace(a.AdjustmentReason) ? string.Empty : $" — {a.AdjustmentReason.Trim()}";
                var description = $"Điều chỉnh {adjTypeLabel} cho HĐ gốc {a.OriginReferenceCode} ngày {a.OriginInvoiceDate:dd/MM/yyyy} (kê khai về Q{origQuarter}/{a.OriginInvoiceDate.Year}){reasonSuffix}";

                rows.Add(new TaxRevenueBookRowDto(
                    SourceKind: "EINVOICE_ADJUSTMENT",
                    SourceId: a.Id,
                    DocumentCode: a.ReferenceCode,
                    DocumentDate: a.InvoiceDate,
                    Description: description,
                    BranchId: a.BranchId,
                    BranchName: branchNames.GetValueOrDefault(a.BranchId),
                    GrossAmount: signedDelta,
                    DiscountAmount: 0m,
                    ReturnAmount: 0m,
                    NetAmount: signedDelta,
                    VatTaxableAmount: a.VatTaxable ? signedDelta : 0m,
                    VatNonTaxableAmount: a.VatTaxable ? 0m : signedDelta,
                    PaymentMethod: a.PaymentMethod,
                    IsExcluded: false,
                    ExcludeReason: null,
                    EInvoiceId: a.Id,
                    EInvoiceReferenceCode: a.ReferenceCode,
                    EInvoiceStatus: a.SubmissionStatus));
            }
        }

        return new PagedResult<TaxRevenueBookRowDto>
        {
            Items = rows,
            Page = page,
            PageSize = pageSize,
            TotalItems = totalItems
        };
    }

    public Task<Order?> GetOrderByIdForUpdateAsync(Guid orderId, CancellationToken cancellationToken = default)
        => _context.Orders.FirstOrDefaultAsync(o => o.Id == orderId && !o.IsDeleted, cancellationToken);

    public Task<bool> HasActiveEInvoiceForOrderAsync(Guid orderId, CancellationToken cancellationToken = default)
        => _context.EInvoices.AsNoTracking().AnyAsync(e => e.OrderId == orderId && !e.IsDeleted, cancellationToken);

    public Task<TaxPeriodFiling?> GetPeriodFilingAsync(int year, int quarter, CancellationToken cancellationToken = default)
        => _context.TaxPeriodFilings.FirstOrDefaultAsync(f => f.Year == year && f.Quarter == quarter && !f.IsDeleted, cancellationToken);

    public async Task AddPeriodFilingAsync(TaxPeriodFiling filing, CancellationToken cancellationToken = default)
        => await _context.TaxPeriodFilings.AddAsync(filing, cancellationToken);

    public async Task<IReadOnlyList<TaxPeriodFiling>> GetPeriodFilingsByYearAsync(int year, CancellationToken cancellationToken = default)
        => await _context.TaxPeriodFilings.AsNoTracking()
            .Where(f => f.Year == year && !f.IsDeleted)
            .OrderBy(f => f.Quarter)
            .ToListAsync(cancellationToken);

    private async Task<Dictionary<Guid, (decimal TaxableRaw, decimal NonTaxableRaw)>> LoadOrderVatSplitMapAsync(
        IReadOnlyCollection<Guid> orderIds,
        CancellationToken cancellationToken)
    {
        if (orderIds.Count == 0) return new();

        var grouped = await _context.OrderDetails
            .AsNoTracking()
            .Where(d => orderIds.Contains(d.OrderId) && !d.IsDeleted && !d.IsGift)
            .GroupBy(d => new { d.OrderId, IsVat = d.AppliedVatRate > 0m })
            .Select(g => new
            {
                g.Key.OrderId,
                g.Key.IsVat,
                Total = g.Sum(d => d.ActualPrice * d.Qty)
            })
            .ToListAsync(cancellationToken);

        var map = new Dictionary<Guid, (decimal TaxableRaw, decimal NonTaxableRaw)>();
        foreach (var row in grouped)
        {
            var cur = map.GetValueOrDefault(row.OrderId);
            if (row.IsVat)
                map[row.OrderId] = (cur.TaxableRaw + Math.Max(0m, row.Total), cur.NonTaxableRaw);
            else
                map[row.OrderId] = (cur.TaxableRaw, cur.NonTaxableRaw + Math.Max(0m, row.Total));
        }

        return map;
    }

    private async Task<Dictionary<string, Guid>> LoadOrderIdsByCodeMapAsync(
        IReadOnlyCollection<string> orderCodes,
        CancellationToken cancellationToken)
    {
        if (orderCodes.Count == 0) return new(StringComparer.OrdinalIgnoreCase);

        var rows = await _context.Orders
            .AsNoTracking()
            .Where(o => !o.IsDeleted && orderCodes.Contains(o.OrderCode))
            .Select(o => new { o.OrderCode, o.Id })
            .ToListAsync(cancellationToken);

        var map = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            map.TryAdd(row.OrderCode, row.Id);
        }
        return map;
    }

    private static string? ExtractOriginalOrderCode(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return null;
        var match = ReturnFromOrderRegex.Match(note);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }

    private static (decimal Taxable, decimal NonTaxable) SplitOrderWithReturnVatAmounts(
        decimal gross,
        decimal discount,
        decimal returned,
        Guid orderId,
        Guid? originalOrderId,
        Dictionary<Guid, (decimal TaxableRaw, decimal NonTaxableRaw)> vatSplitByOrder)
    {
        var newNet = gross - discount;
        if (returned <= 0m)
        {
            return SplitVatAmounts(newNet, vatSplitByOrder.GetValueOrDefault(orderId));
        }

        var (newTaxable, newNonTaxable) = newNet != 0m
            ? SplitVatAmounts(newNet, vatSplitByOrder.GetValueOrDefault(orderId))
            : (0m, 0m);

        var origSplit = originalOrderId.HasValue
            ? vatSplitByOrder.GetValueOrDefault(originalOrderId.Value)
            : default;
        var (retTaxable, retNonTaxable) = SplitVatAmounts(returned, origSplit);

        return (newTaxable - retTaxable, newNonTaxable - retNonTaxable);
    }

    private static (decimal Taxable, decimal NonTaxable) SplitVatAmounts(
        decimal netOrderAmount,
        (decimal TaxableRaw, decimal NonTaxableRaw) split)
    {
        var rawSum = split.TaxableRaw + split.NonTaxableRaw;
        if (rawSum <= 0m)
        {
            // Đơn không có chi tiết mặt hàng -> mặc định hàng bán lẻ thông thường chịu 1% GTGT
            return (netOrderAmount, 0m);
        }

        var taxable = Math.Round(netOrderAmount * (split.TaxableRaw / rawSum), 0, MidpointRounding.AwayFromZero);
        var nonTaxable = netOrderAmount - taxable;
        return (taxable, nonTaxable);
    }

    private static (DateTime FromUtc, DateTime ToUtc) GetYearBoundsUtc(int year)
    {
        var tz = HouseholdTaxService.GetVietnamTimeZone();
        var startVn = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var endVn = new DateTime(year + 1, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
        return (TimeZoneInfo.ConvertTimeToUtc(startVn, tz), TimeZoneInfo.ConvertTimeToUtc(endVn, tz));
    }

    private static (DateTime FromUtc, DateTime ToUtc) GetQuarterBoundsUtc(int year, int quarter)
    {
        var tz = HouseholdTaxService.GetVietnamTimeZone();
        var startMonth = ((quarter - 1) * 3) + 1;
        var startVn = new DateTime(year, startMonth, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var endVn = quarter == 4
            ? new DateTime(year + 1, 1, 1, 0, 0, 0, DateTimeKind.Unspecified)
            : new DateTime(year, startMonth + 3, 1, 0, 0, 0, DateTimeKind.Unspecified);
        return (TimeZoneInfo.ConvertTimeToUtc(startVn, tz), TimeZoneInfo.ConvertTimeToUtc(endVn, tz));
    }
}
