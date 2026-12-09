using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Tax;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

/// <summary>
/// Repository truy vấn bảng Hóa đơn điện tử (EInvoices) với phân trang và batch lookup tại SQL.
/// </summary>
public sealed class EInvoiceRepository : IEInvoiceRepository
{
    private readonly AppDbContext _context;

    public EInvoiceRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<(IReadOnlyList<EInvoice> Items, int TotalItems)> GetPagedAsync(
        EInvoiceQuery query,
        CancellationToken cancellationToken = default)
    {
        var dbQuery = ApplyFilters(_context.EInvoices.AsNoTracking(), query);
        var total = await dbQuery.CountAsync(cancellationToken);

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 200);
        var items = await dbQuery
            .OrderByDescending(e => e.InvoiceDate)
            .ThenByDescending(e => e.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (items, total);
    }

    public async Task<IReadOnlyList<EInvoice>> GetListForExportAsync(
        ExportEInvoicesRequest request,
        CancellationToken cancellationToken = default)
    {
        IQueryable<EInvoice> dbQuery;

        if (request.InvoiceIds is { Count: > 0 })
        {
            dbQuery = _context.EInvoices
                .AsNoTracking()
                .Where(e => !e.IsDeleted && request.InvoiceIds.Contains(e.Id));
        }
        else
        {
            var filter = new EInvoiceQuery(
                Year: request.Year,
                Quarter: request.Quarter,
                FromDate: request.FromDate,
                ToDate: request.ToDate,
                BranchId: request.BranchId,
                SubmissionStatus: request.SubmissionStatus,
                Nature: request.Nature,
                Keyword: request.Keyword);
            dbQuery = ApplyFilters(_context.EInvoices.AsNoTracking(), filter);
        }

        return await dbQuery
            .OrderBy(e => e.InvoiceDate)
            .ThenBy(e => e.ReferenceCode)
            .ToListAsync(cancellationToken);
    }

    public Task<EInvoice?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        => _context.EInvoices.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id && !e.IsDeleted, cancellationToken);

    public Task<EInvoice?> GetByIdForUpdateAsync(Guid id, CancellationToken cancellationToken = default)
        => _context.EInvoices.FirstOrDefaultAsync(e => e.Id == id && !e.IsDeleted, cancellationToken);

    public async Task<IReadOnlyList<EInvoice>> GetByIdsForUpdateAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0) return Array.Empty<EInvoice>();
        return await _context.EInvoices
            .Where(e => ids.Contains(e.Id) && !e.IsDeleted)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, EInvoice>> GetByIdsAsNoTrackingMapAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0) return new Dictionary<Guid, EInvoice>();
        return await _context.EInvoices
            .AsNoTracking()
            .Where(e => ids.Contains(e.Id) && !e.IsDeleted)
            .ToDictionaryAsync(e => e.Id, cancellationToken);
    }

    public Task<bool> ExistsForOrderAsync(Guid orderId, CancellationToken cancellationToken = default)
        => _context.EInvoices.AsNoTracking()
            .AnyAsync(e => e.OrderId == orderId && e.Nature == EInvoiceNature.Original && !e.IsDeleted, cancellationToken);

    public Task<bool> HasActiveEInvoiceForOrderAsync(Guid orderId, CancellationToken cancellationToken = default)
        => _context.EInvoices.AsNoTracking()
            .AnyAsync(e => e.OrderId == orderId && !e.IsDeleted, cancellationToken);

    public Task<bool> HasSubmittedEInvoiceForOrderAsync(Guid orderId, CancellationToken cancellationToken = default)
        => _context.EInvoices.AsNoTracking()
            .AnyAsync(e => e.OrderId == orderId && !e.IsDeleted && e.SubmissionStatus == EInvoiceSubmissionStatus.Submitted, cancellationToken);

    public async Task<(decimal SumIncrease, decimal SumDecrease)> GetAdjustmentTotalsAsync(
        string tenantId,
        Guid originalInvoiceId,
        CancellationToken cancellationToken = default)
    {
        // Chỉ tính Increase đã Submitted vào trần giảm trừ; tính tất cả Decrease chưa xóa để chống tạo nháp Tăng rồi xóa để lách trần.
        var totals = await _context.EInvoices
            .AsNoTracking()
            .Where(e => !e.IsDeleted &&
                        e.TenantId == tenantId &&
                        e.OriginalInvoiceId == originalInvoiceId &&
                        e.Nature == EInvoiceNature.Adjusted &&
                        ((e.AdjustmentType == EInvoiceAdjustmentType.Increase && e.SubmissionStatus == EInvoiceSubmissionStatus.Submitted) ||
                         e.AdjustmentType == EInvoiceAdjustmentType.Decrease))
            .GroupBy(e => e.AdjustmentType!.Value)
            .Select(g => new { Type = g.Key, Sum = g.Sum(x => x.Amount) })
            .ToListAsync(cancellationToken);

        var sumIncrease = totals.Where(x => x.Type == EInvoiceAdjustmentType.Increase).Sum(x => x.Sum);
        var sumDecrease = totals.Where(x => x.Type == EInvoiceAdjustmentType.Decrease).Sum(x => x.Sum);
        return (sumIncrease, sumDecrease);
    }

    public Task<bool> ExistsInvoiceNumberAsync(
        string tenantId,
        string invoiceSymbol,
        string invoiceNumber,
        Guid excludeInvoiceId,
        CancellationToken cancellationToken = default)
        => _context.EInvoices.AsNoTracking()
            .AnyAsync(e => !e.IsDeleted &&
                           e.TenantId == tenantId &&
                           e.InvoiceSymbol == invoiceSymbol &&
                           e.InvoiceNumber == invoiceNumber &&
                           e.Id != excludeInvoiceId,
                cancellationToken);

    public async Task<int> GetNextAdjustmentSequenceAsync(
        string tenantId,
        Guid originalInvoiceId,
        CancellationToken cancellationToken = default)
    {
        // Bỏ qua query filter IsDeleted để hậu tố -DC không bao giờ sinh trùng sau khi xóa mềm bản nháp
        var codes = await _context.EInvoices
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(e => e.TenantId == tenantId && e.OriginalInvoiceId == originalInvoiceId)
            .Select(e => e.ReferenceCode)
            .ToListAsync(cancellationToken);

        var maxSeq = 0;
        foreach (var code in codes)
        {
            var idx = code.LastIndexOf("-DC", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0 && int.TryParse(code[(idx + 3)..], out var seq) && seq > maxSeq)
            {
                maxSeq = seq;
            }
        }
        return maxSeq + 1;
    }

    public Task<Order?> GetOrderWithDetailsAsync(Guid orderId, CancellationToken cancellationToken = default)
        => _context.Orders
            .AsNoTracking()
            .Include(o => o.Details.Where(d => !d.IsDeleted))
            .FirstOrDefaultAsync(o => o.Id == orderId && !o.IsDeleted, cancellationToken);

    public async Task<IReadOnlyList<OrderDetail>> GetOrderDetailsByOrderIdAsync(
        Guid orderId,
        CancellationToken cancellationToken = default)
    {
        return await _context.OrderDetails
            .AsNoTracking()
            .Include(d => d.Product)
            .Where(d => d.OrderId == orderId && !d.IsDeleted)
            .OrderBy(d => d.LineNumber)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<OrderDetail>>> GetOrderDetailsByOrderIdsMapAsync(
        IReadOnlyCollection<Guid> orderIds,
        CancellationToken cancellationToken = default)
    {
        if (orderIds.Count == 0)
            return new Dictionary<Guid, IReadOnlyList<OrderDetail>>();

        var rows = await _context.OrderDetails
            .AsNoTracking()
            .Include(d => d.Product)
            .Where(d => orderIds.Contains(d.OrderId) && !d.IsDeleted)
            .OrderBy(d => d.LineNumber)
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(d => d.OrderId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<OrderDetail>)g.ToList());
    }

    public Task<Branch?> GetBranchAsync(Guid branchId, CancellationToken cancellationToken = default)
        => _context.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == branchId && !b.IsDeleted, cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, Branch>> GetBranchesMapAsync(
        IReadOnlyCollection<Guid> branchIds,
        CancellationToken cancellationToken = default)
    {
        if (branchIds.Count == 0) return new Dictionary<Guid, Branch>();
        return await _context.Branches
            .AsNoTracking()
            .Where(b => branchIds.Contains(b.Id) && !b.IsDeleted)
            .ToDictionaryAsync(b => b.Id, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, string>> GetOrderCodesMapAsync(
        IReadOnlyCollection<Guid> orderIds,
        CancellationToken cancellationToken = default)
    {
        if (orderIds.Count == 0) return new Dictionary<Guid, string>();
        return await _context.Orders
            .AsNoTracking()
            .Where(o => orderIds.Contains(o.Id) && !o.IsDeleted)
            .ToDictionaryAsync(o => o.Id, o => o.OrderCode, cancellationToken);
    }

    public async Task AddAsync(EInvoice invoice, CancellationToken cancellationToken = default)
        => await _context.EInvoices.AddAsync(invoice, cancellationToken);

    private static IQueryable<EInvoice> ApplyFilters(IQueryable<EInvoice> dbQuery, EInvoiceQuery query)
    {
        dbQuery = dbQuery.Where(e => !e.IsDeleted);

        if (query.Year.HasValue)
        {
            var (startDate, endDate) = query.Quarter.HasValue
                ? GetQuarterDateBounds(query.Year.Value, query.Quarter.Value)
                : (new DateOnly(query.Year.Value, 1, 1), new DateOnly(query.Year.Value + 1, 1, 1));
            dbQuery = dbQuery.Where(e => e.InvoiceDate >= startDate && e.InvoiceDate < endDate);
        }

        if (query.FromDate.HasValue)
            dbQuery = dbQuery.Where(e => e.InvoiceDate >= query.FromDate.Value);
        if (query.ToDate.HasValue)
            dbQuery = dbQuery.Where(e => e.InvoiceDate <= query.ToDate.Value);
        if (query.BranchId.HasValue)
            dbQuery = dbQuery.Where(e => e.BranchId == query.BranchId.Value);
        if (query.SubmissionStatus.HasValue)
            dbQuery = dbQuery.Where(e => e.SubmissionStatus == query.SubmissionStatus.Value);
        if (query.Nature.HasValue)
            dbQuery = dbQuery.Where(e => e.Nature == query.Nature.Value);

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim().ToLower();
            dbQuery = dbQuery.Where(e =>
                e.ReferenceCode.ToLower().Contains(kw) ||
                (e.InvoiceNumber != null && e.InvoiceNumber.ToLower().Contains(kw)) ||
                (e.BuyerName != null && e.BuyerName.ToLower().Contains(kw)) ||
                (e.BuyerLegalName != null && e.BuyerLegalName.ToLower().Contains(kw)) ||
                (e.BuyerTaxCode != null && e.BuyerTaxCode.ToLower().Contains(kw)));
        }

        return dbQuery;
    }

    private static (DateOnly StartDate, DateOnly EndDate) GetQuarterDateBounds(int year, int quarter)
    {
        if (quarter is < 1 or > 4)
            throw new ArgumentOutOfRangeException(nameof(quarter), "Quý phải nằm trong khoảng từ 1 đến 4.");

        var startMonth = ((quarter - 1) * 3) + 1;
        var start = new DateOnly(year, startMonth, 1);
        var end = quarter == 4 ? new DateOnly(year + 1, 1, 1) : new DateOnly(year, startMonth + 3, 1);
        return (start, end);
    }
}
