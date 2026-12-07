using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.GoodsReceipts;
using MT_GRMS.Application.GoodsReceipts.Dtos;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.GoodsReceipts;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

/// <summary>Repository EF Core truy vấn dữ liệu phiếu nhập hàng, tồn kho theo lô và sổ công nợ NCC.</summary>
public class GoodsReceiptRepository : IGoodsReceiptRepository
{
    private readonly AppDbContext _db;

    public GoodsReceiptRepository(AppDbContext db)
    {
        _db = db;
    }

    /// <summary>Lấy chi tiết phiếu nhập (tracked) kèm chi nhánh, NCC và các dòng hàng chưa xóa mềm.</summary>
    public Task<GoodsReceipt?> GetByIdWithDetailsAsync(Guid id, CancellationToken ct = default)
        => _db.GoodsReceipts
            .Include(g => g.Branch)
            .Include(g => g.Supplier)
            .Include(g => g.Lines.Where(l => !l.IsDeleted))
                .ThenInclude(l => l.Product)
                    .ThenInclude(p => p!.Units.Where(u => !u.IsDeleted))
            .FirstOrDefaultAsync(g => g.Id == id && !g.IsDeleted, ct);

    /// <summary>Truy vấn danh sách phiếu nhập có phân trang và lọc theo chi nhánh/NCC/trạng thái/ngày/từ khóa.</summary>
    public async Task<(IReadOnlyList<GoodsReceipt> Items, int TotalCount)> GetPagedAsync(
        GoodsReceiptQueryFilter filter,
        Guid? effectiveBranchId,
        CancellationToken ct = default)
    {
        var query = _db.GoodsReceipts
            .AsNoTracking()
            .Include(g => g.Branch)
            .Include(g => g.Supplier)
            .Include(g => g.Lines.Where(l => !l.IsDeleted))
                .ThenInclude(l => l.Product)
            .Where(g => !g.IsDeleted);

        if (effectiveBranchId.HasValue)
            query = query.Where(g => g.BranchId == effectiveBranchId.Value);

        if (filter.SupplierId.HasValue)
            query = query.Where(g => g.SupplierId == filter.SupplierId.Value);

        if (!string.IsNullOrWhiteSpace(filter.Status))
            query = query.Where(g => g.Status == filter.Status.Trim().ToUpperInvariant());

        if (filter.FromDate.HasValue)
            query = query.Where(g => g.CreatedAt >= filter.FromDate.Value);

        if (filter.ToDate.HasValue)
            query = query.Where(g => g.CreatedAt <= filter.ToDate.Value);

        if (!string.IsNullOrWhiteSpace(filter.Keyword))
        {
            var kw = filter.Keyword.Trim().ToLower();
            query = query.Where(g =>
                g.Code.ToLower().Contains(kw) ||
                (g.InvoiceNo != null && g.InvoiceNo.ToLower().Contains(kw)) ||
                (g.Supplier != null && g.Supplier.Name.ToLower().Contains(kw)));
        }

        var total = await query.CountAsync(ct);
        var pageIndex = Math.Max(1, filter.PageIndex);
        var pageSize = Math.Clamp(filter.PageSize, 1, 100);

        var items = await query
            .OrderByDescending(g => g.CreatedAt)
            .Skip((pageIndex - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return (items, total);
    }

    /// <summary>Đếm số phiếu đã tồn tại (kể cả đã xóa mềm) theo tiền tố mã để tránh trùng unique index (TenantId, Code).</summary>
    public Task<int> CountByCodePrefixAsync(string prefix, CancellationToken ct = default)
        => _db.GoodsReceipts
            .IgnoreQueryFilters()
            .CountAsync(g => g.Code.StartsWith(prefix), ct);

    /// <summary>Thêm mới phiếu nhập vào DbContext.</summary>
    public async Task AddAsync(GoodsReceipt receipt, CancellationToken ct = default)
        => await _db.GoodsReceipts.AddAsync(receipt, ct);

    /// <summary>Xóa mềm các dòng chi tiết cũ của phiếu DRAFT và chèn danh sách dòng mới.</summary>
    public async Task ReplaceLinesAsync(
        GoodsReceipt receipt,
        IReadOnlyList<GoodsReceiptDetail> newLines,
        CancellationToken ct = default)
    {
        var existing = await _db.GoodsReceiptDetails
            .Where(l => l.GoodsReceiptId == receipt.Id && !l.IsDeleted)
            .ToListAsync(ct);

        var nowUtc = DateTime.UtcNow;
        foreach (var oldLine in existing)
        {
            oldLine.IsDeleted = true;
            oldLine.UpdatedAt = nowUtc;
        }

        await _db.GoodsReceiptDetails.AddRangeAsync(newLines, ct);
    }

    /// <summary>Nạp sản phẩm (tracked) kèm ProductUnits để kiểm tra đơn vị quy đổi và cập nhật Products.CostPrice.</summary>
    public async Task<Dictionary<Guid, Product>> GetProductsWithUnitsAsync(
        IReadOnlyCollection<Guid> productIds,
        CancellationToken ct = default)
    {
        if (productIds.Count == 0) return new Dictionary<Guid, Product>();

        return await _db.Products
            .Include(p => p.Units.Where(u => !u.IsDeleted))
            .Where(p => productIds.Contains(p.Id) && !p.IsDeleted)
            .ToDictionaryAsync(p => p.Id, ct);
    }

    /// <summary>Tính tổng tồn kho hiện tại (Q_old) theo đơn vị cơ sở cho từng sản phẩm tại chi nhánh.</summary>
    public async Task<Dictionary<Guid, decimal>> GetStockQuantityByProductAsync(
        Guid branchId,
        IReadOnlyCollection<Guid> productIds,
        CancellationToken ct = default)
    {
        if (productIds.Count == 0) return new Dictionary<Guid, decimal>();

        return await _db.BranchStocks
            .AsNoTracking()
            .Where(s => s.BranchId == branchId && productIds.Contains(s.ProductId) && !s.IsDeleted)
            .GroupBy(s => s.ProductId)
            .Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.QuantityOnHand) })
            .ToDictionaryAsync(x => x.ProductId, x => x.Qty, ct);
    }

    /// <summary>Lấy danh sách lớp tồn kho (tracked) theo ID để kiểm tra và đảo tồn khi hủy phiếu.</summary>
    public Task<List<BranchStock>> GetBranchStocksByIdsAsync(
        IReadOnlyCollection<Guid> stockIds,
        CancellationToken ct = default)
    {
        if (stockIds.Count == 0) return Task.FromResult(new List<BranchStock>());

        return _db.BranchStocks
            .Where(s => stockIds.Contains(s.Id) && !s.IsDeleted)
            .ToListAsync(ct);
    }

    /// <summary>Lấy các dòng tồn kho hiện có (tracked) theo chi nhánh và danh sách sản phẩm để cộng dồn đúng lô HSD / UID.</summary>
    public Task<List<BranchStock>> GetBranchStocksByBranchAndProductsAsync(
        Guid branchId,
        IReadOnlyCollection<Guid> productIds,
        CancellationToken ct = default)
    {
        if (productIds.Count == 0) return Task.FromResult(new List<BranchStock>());

        return _db.BranchStocks
            .Where(s => s.BranchId == branchId && productIds.Contains(s.ProductId) && !s.IsDeleted)
            .ToListAsync(ct);
    }

    /// <summary>Thêm mới các lớp tồn kho theo lô khi hoàn thành phiếu nhập.</summary>
    public async Task AddBranchStocksAsync(IEnumerable<BranchStock> stocks, CancellationToken ct = default)
        => await _db.BranchStocks.AddRangeAsync(stocks, ct);

    /// <summary>Tính tổng công nợ hiện tại của NCC tại chi nhánh (Sum(Amount * Direction)).</summary>
    public async Task<decimal> GetSupplierCurrentDebtAsync(Guid supplierId, Guid branchId, CancellationToken ct = default)
        => await _db.SupplierDebtHistories
            .AsNoTracking()
            .Where(h => h.SupplierId == supplierId && h.BranchId == branchId && !h.IsDeleted)
            .SumAsync(h => (decimal?)(h.Amount * h.Direction), ct) ?? 0m;

    /// <summary>Ghi các bút toán công nợ NCC vào SupplierDebtHistories.</summary>
    public async Task AddDebtHistoriesAsync(IEnumerable<SupplierDebtHistory> entries, CancellationToken ct = default)
        => await _db.SupplierDebtHistories.AddRangeAsync(entries, ct);

    /// <summary>
    /// Kiểm tra các lớp tồn kho BranchStock đã từng phát sinh giao dịch bán POS, chuyển kho hoặc kiểm kê hay chưa
    /// (Case C04, C05, C06 — chặn hủy phiếu nhập gốc ngay cả khi tồn quay lại ban đầu do trả hàng POS / kiểm kê bù).
    /// </summary>
    public async Task<bool> HasAnyStockUsageHistoryAsync(
        IReadOnlyCollection<Guid> branchStockIds,
        CancellationToken ct = default)
    {
        if (branchStockIds.Count == 0)
            return false;

        // BR-TRF-11: Only block GRN cancel when stock was actually dispatched (InTransit or Completed), not Pending/Cancelled.
        var usedInTransfers = await _db.TransferDetails
            .AsNoTracking()
            .AnyAsync(td => !td.IsDeleted
                         && branchStockIds.Contains(td.SourceBranchStockId)
                         && td.Transfer != null
                         && !td.Transfer.IsDeleted
                         && (td.Transfer.Status == MT_GRMS.Domain.Enums.TransferStatus.InTransit
                             || td.Transfer.Status == MT_GRMS.Domain.Enums.TransferStatus.Completed), ct);
        if (usedInTransfers)
            return true;

        var usedInStocktakes = await _db.StocktakeDetails
            .AsNoTracking()
            .AnyAsync(sd => !sd.IsDeleted
                         && sd.BranchStockId.HasValue
                         && branchStockIds.Contains(sd.BranchStockId.Value), ct);
        if (usedInStocktakes)
            return true;

        var usedInOrderDirectBatch = await _db.OrderDetails
            .AsNoTracking()
            .Join(_db.Orders.AsNoTracking().Where(o => !o.IsDeleted && o.Status != "Draft"),
                od => od.OrderId,
                o => o.Id,
                (od, o) => od)
            .AnyAsync(od => !od.IsDeleted
                         && od.BatchId.HasValue
                         && branchStockIds.Contains(od.BatchId.Value), ct);
        if (usedInOrderDirectBatch)
            return true;

        // Kiểm tra thêm trường hợp 1 dòng hóa đơn phân bổ qua nhiều lô (lưu trong StockAllocationsJson)
        var stockIdStrings = branchStockIds.Select(id => id.ToString()).ToList();
        var ordersWithAllocations = _db.OrderDetails
            .AsNoTracking()
            .Join(_db.Orders.AsNoTracking().Where(o => !o.IsDeleted && o.Status != "Draft"),
                od => od.OrderId,
                o => o.Id,
                (od, o) => od)
            .Where(od => !od.IsDeleted && od.StockAllocationsJson != null && od.StockAllocationsJson != "");

        foreach (var stockIdStr in stockIdStrings)
        {
            if (await ordersWithAllocations.AnyAsync(od => od.StockAllocationsJson!.Contains(stockIdStr), ct))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Kiểm tra đã phát sinh hóa đơn bán hàng (POS) hoặc phiếu sản xuất/đóng khay cho các sản phẩm thuộc phiếu nhập
    /// tại chi nhánh sau thời điểm nhập hay chưa (Case C11 / C04 — bảo toàn lịch sử giá vốn bình quân).
    /// </summary>
    public async Task<bool> HasSalesOrProductionAfterReceiptAsync(
        Guid branchId,
        IReadOnlyCollection<Guid> productIds,
        DateTime receiptCreatedAtUtc,
        CancellationToken ct = default)
    {
        if (productIds.Count == 0)
            return false;

        var hasSalesAfter = await _db.Orders
            .AsNoTracking()
            .Where(o => !o.IsDeleted
                     && o.BranchId == branchId
                     && o.Status != "Cancelled"
                     && o.Status != "CANCELLED"
                     && o.Status != "Draft"
                     && o.CreatedAt >= receiptCreatedAtUtc)
            .AnyAsync(o => o.Details.Any(d => !d.IsDeleted && productIds.Contains(d.ProductId)), ct);
        if (hasSalesAfter)
            return true;

        var hasProductionAfter = await _db.ProductionOrders
            .AsNoTracking()
            .Where(p => !p.IsDeleted
                     && p.BranchId == branchId
                     && p.Status != "Cancelled"
                     && p.Status != "CANCELLED"
                     && p.CreatedAt >= receiptCreatedAtUtc)
            .AnyAsync(p => p.Components.Any(c => !c.IsDeleted && productIds.Contains(c.ComponentProductId)), ct);

        return hasProductionAfter;
    }

    /// <summary>
    /// Lấy tập các BranchStockId vẫn còn được tham chiếu bởi phiếu nhập COMPLETED khác (Case C03),
    /// nhằm không xóa mềm nhầm lớp tồn dùng chung khi hủy một phiếu nhập.
    /// </summary>
    public async Task<HashSet<Guid>> GetStockIdsReferencedByOtherCompletedReceiptsAsync(
        Guid excludeReceiptId,
        IReadOnlyCollection<Guid> branchStockIds,
        CancellationToken ct = default)
    {
        if (branchStockIds.Count == 0)
            return new HashSet<Guid>();

        var sharedIds = await _db.GoodsReceiptDetails
            .AsNoTracking()
            .Where(d => !d.IsDeleted
                     && d.GoodsReceiptId != excludeReceiptId
                     && d.BranchStockId.HasValue
                     && branchStockIds.Contains(d.BranchStockId.Value)
                     && d.GoodsReceipt != null
                     && !d.GoodsReceipt.IsDeleted
                     && d.GoodsReceipt.Status == "COMPLETED")
            .Select(d => d.BranchStockId!.Value)
            .Distinct()
            .ToListAsync(ct);

        return sharedIds.ToHashSet();
    }
}
