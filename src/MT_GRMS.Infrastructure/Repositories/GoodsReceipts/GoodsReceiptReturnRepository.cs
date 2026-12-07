using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.GoodsReceipts;
using MT_GRMS.Application.GoodsReceipts.Dtos;
using MT_GRMS.Domain.Entities.GoodsReceipts;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

/// <summary>Repository EF Core truy vấn và lưu trữ dữ liệu phiếu trả hàng nhập cho Nhà cung cấp.</summary>
public class GoodsReceiptReturnRepository : IGoodsReceiptReturnRepository
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public GoodsReceiptReturnRepository(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    /// <summary>Lấy chi tiết phiếu trả hàng nhập kèm phiếu nhập gốc, chi nhánh, NCC và các dòng hàng chưa xóa mềm.</summary>
    public Task<GoodsReceiptReturn?> GetByIdWithDetailsAsync(Guid id, CancellationToken ct = default)
        => _db.GoodsReceiptReturns
            .AsNoTracking()
            .Include(r => r.GoodsReceipt)
            .Include(r => r.Branch)
            .Include(r => r.Supplier)
            .Include(r => r.Lines.Where(l => !l.IsDeleted))
                .ThenInclude(l => l.Product)
            .FirstOrDefaultAsync(r => r.Id == id && !r.IsDeleted, ct);

    /// <summary>Lấy danh sách phiếu trả hàng nhập có phân trang và lọc theo phiếu nhập gốc / chi nhánh / NCC / ngày / từ khóa.</summary>
    public async Task<(IReadOnlyList<GoodsReceiptReturn> Items, int TotalCount)> GetPagedAsync(
        GoodsReceiptReturnQueryFilter filter,
        Guid? effectiveBranchId,
        CancellationToken ct = default)
    {
        var query = _db.GoodsReceiptReturns
            .AsNoTracking()
            .Include(r => r.GoodsReceipt)
            .Include(r => r.Branch)
            .Include(r => r.Supplier)
            .Include(r => r.Lines.Where(l => !l.IsDeleted))
                .ThenInclude(l => l.Product)
            .Where(r => !r.IsDeleted);

        if (filter.GoodsReceiptId.HasValue)
            query = query.Where(r => r.GoodsReceiptId == filter.GoodsReceiptId.Value);

        if (effectiveBranchId.HasValue)
            query = query.Where(r => r.BranchId == effectiveBranchId.Value);

        if (filter.SupplierId.HasValue)
            query = query.Where(r => r.SupplierId == filter.SupplierId.Value);

        if (filter.FromDate.HasValue)
            query = query.Where(r => r.CreatedAt >= filter.FromDate.Value);

        if (filter.ToDate.HasValue)
            query = query.Where(r => r.CreatedAt <= filter.ToDate.Value);

        if (!string.IsNullOrWhiteSpace(filter.Keyword))
        {
            var kw = filter.Keyword.Trim().ToLower();
            query = query.Where(r =>
                r.Code.ToLower().Contains(kw) ||
                (r.GoodsReceipt != null && r.GoodsReceipt.Code.ToLower().Contains(kw)) ||
                (r.Supplier != null && r.Supplier.Name.ToLower().Contains(kw)) ||
                (r.Note != null && r.Note.ToLower().Contains(kw)));
        }

        var total = await query.CountAsync(ct);
        var pageIndex = Math.Max(1, filter.PageIndex);
        var pageSize = Math.Clamp(filter.PageSize, 1, 100);

        var items = await query
            .OrderByDescending(r => r.CreatedAt)
            .Skip((pageIndex - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return (items, total);
    }

    /// <summary>
    /// Tính tổng số lượng đã trả quy đổi về đơn vị cơ sở (SUM ReturnQty * ConversionRate)
    /// từ các phiếu trả COMPLETED theo từng dòng nhập gốc (Case R01-R03, R09).
    /// </summary>
    public async Task<Dictionary<Guid, decimal>> GetReturnedBaseQtyByDetailIdsAsync(
        IReadOnlyCollection<Guid> detailIds,
        CancellationToken ct = default)
        => (await GetReturnedTotalsByDetailIdsAsync(detailIds, ct))
            .ToDictionary(kv => kv.Key, kv => kv.Value.BaseQty);

    /// <summary>
    /// Tính tổng SL cơ sở và tổng thành tiền đã trả (LineAmount) từ các phiếu trả COMPLETED
    /// trong 1 truy vấn duy nhất (phục vụ kiểm soát trần số lượng &amp; bù sai số làm tròn lần trả cuối).
    /// </summary>
    public async Task<Dictionary<Guid, (decimal BaseQty, decimal Amount)>> GetReturnedTotalsByDetailIdsAsync(
        IReadOnlyCollection<Guid> detailIds,
        CancellationToken ct = default)
    {
        if (detailIds.Count == 0)
            return new Dictionary<Guid, (decimal BaseQty, decimal Amount)>();

        return await _db.GoodsReceiptReturnDetails
            .AsNoTracking()
            .Where(d => d.GoodsReceiptDetailId.HasValue
                     && detailIds.Contains(d.GoodsReceiptDetailId.Value)
                     && !d.IsDeleted
                     && d.GoodsReceiptReturn != null
                     && !d.GoodsReceiptReturn.IsDeleted
                     && d.GoodsReceiptReturn.Status == "COMPLETED")
            .GroupBy(d => d.GoodsReceiptDetailId!.Value)
            .Select(g => new
            {
                DetailId = g.Key,
                BaseQty = g.Sum(x => x.ReturnQty * x.ConversionRate),
                Amount = g.Sum(x => x.LineAmount)
            })
            .ToDictionaryAsync(x => x.DetailId, x => (x.BaseQty, x.Amount), ct);
    }

    /// <summary>Kiểm tra phiếu nhập gốc đã phát sinh ít nhất 1 phiếu trả hàng COMPLETED hay chưa.</summary>
    public Task<bool> HasCompletedReturnsForReceiptAsync(Guid goodsReceiptId, CancellationToken ct = default)
        => _db.GoodsReceiptReturns
            .AsNoTracking()
            .AnyAsync(r => r.GoodsReceiptId == goodsReceiptId
                        && !r.IsDeleted
                        && r.Status == "COMPLETED", ct);

    /// <summary>
    /// Đếm số phiếu trả hàng đã tồn tại trong cùng Tenant (kể cả đã xóa mềm) theo tiền tố mã
    /// để tránh đụng Unique Index (TenantId, Code) và không bị nhiễu từ Tenant khác (Case T07).
    /// </summary>
    public Task<int> CountByCodePrefixAsync(string prefix, CancellationToken ct = default)
    {
        var tenantId = _tenantContext.CurrentTenantId;
        var query = _db.GoodsReceiptReturns.IgnoreQueryFilters();

        if (!string.IsNullOrWhiteSpace(tenantId))
            query = query.Where(r => r.TenantId == tenantId);

        return query.CountAsync(r => r.Code.StartsWith(prefix), ct);
    }

    /// <summary>Thêm mới bản ghi phiếu trả hàng nhập vào DbContext.</summary>
    public async Task AddAsync(GoodsReceiptReturn entity, CancellationToken ct = default)
        => await _db.GoodsReceiptReturns.AddAsync(entity, ct);

    /// <summary>
    /// Tính hạn mức trả hàng theo từng BranchStockId cho một NCC tại chi nhánh:
    /// - Tổng SL đã nhập (COMPLETED) từ đúng NCC đó vào từng BranchStockId + giá nhập gần nhất.
    /// - Tổng SL đã trả (COMPLETED) cho đúng NCC đó từ từng BranchStockId.
    /// </summary>
    public async Task<Dictionary<Guid, SupplierStockAllowance>> GetSupplierStockAllowancesAsync(
        Guid branchId,
        Guid supplierId,
        IReadOnlyCollection<Guid> branchStockIds,
        CancellationToken ct = default)
    {
        if (branchStockIds.Count == 0)
            return new Dictionary<Guid, SupplierStockAllowance>();

        var importedRows = await _db.GoodsReceiptDetails
            .AsNoTracking()
            .Where(d => !d.IsDeleted
                     && d.BranchStockId.HasValue
                     && branchStockIds.Contains(d.BranchStockId.Value)
                     && d.GoodsReceipt != null
                     && !d.GoodsReceipt.IsDeleted
                     && d.GoodsReceipt.Status == "COMPLETED"
                     && d.GoodsReceipt.BranchId == branchId
                     && d.GoodsReceipt.SupplierId == supplierId)
            .Select(d => new
            {
                StockId = d.BranchStockId!.Value,
                BaseQty = d.ReceivedQty * d.ConversionRate,
                d.PurchaseUnitCost,
                ReceiptCreatedAt = d.GoodsReceipt!.CreatedAt,
                d.CreatedAt
            })
            .ToListAsync(ct);

        if (importedRows.Count == 0)
            return new Dictionary<Guid, SupplierStockAllowance>();

        var returnedRows = await _db.GoodsReceiptReturnDetails
            .AsNoTracking()
            .Where(d => !d.IsDeleted
                     && d.BranchStockId.HasValue
                     && branchStockIds.Contains(d.BranchStockId.Value)
                     && d.GoodsReceiptReturn != null
                     && !d.GoodsReceiptReturn.IsDeleted
                     && d.GoodsReceiptReturn.Status == "COMPLETED"
                     && d.GoodsReceiptReturn.BranchId == branchId
                     && d.GoodsReceiptReturn.SupplierId == supplierId)
            .Select(d => new
            {
                StockId = d.BranchStockId!.Value,
                BaseQty = d.ReturnQty * d.ConversionRate
            })
            .ToListAsync(ct);

        var returnedByStock = returnedRows
            .GroupBy(x => x.StockId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.BaseQty));

        return importedRows
            .GroupBy(x => x.StockId)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var latest = g
                        .OrderByDescending(x => x.ReceiptCreatedAt)
                        .ThenByDescending(x => x.CreatedAt)
                        .First();
                    var importedBase = g.Sum(x => x.BaseQty);
                    var returnedBase = returnedByStock.GetValueOrDefault(g.Key, 0m);
                    return new SupplierStockAllowance(importedBase, returnedBase, latest.PurchaseUnitCost);
                });
    }

    /// <summary>
    /// Lấy danh sách các lô tồn kho còn khả dụng đã từng được nhập (COMPLETED) từ đúng NCC tại chi nhánh,
    /// kèm trần tối đa được phép trả = min(QuantityOnHand, Tổng nhập từ NCC - Tổng đã trả cho NCC).
    /// </summary>
    public async Task<IReadOnlyList<SupplierReturnableStockDto>> GetSupplierReturnableStocksAsync(
        Guid branchId,
        Guid supplierId,
        CancellationToken ct = default)
    {
        var importedRows = await _db.GoodsReceiptDetails
            .AsNoTracking()
            .Where(d => !d.IsDeleted
                     && d.BranchStockId.HasValue
                     && d.GoodsReceipt != null
                     && !d.GoodsReceipt.IsDeleted
                     && d.GoodsReceipt.Status == "COMPLETED"
                     && d.GoodsReceipt.BranchId == branchId
                     && d.GoodsReceipt.SupplierId == supplierId)
            .Select(d => new
            {
                StockId = d.BranchStockId!.Value,
                BaseQty = d.ReceivedQty * d.ConversionRate,
                d.PurchaseUnitCost,
                ReceiptCreatedAt = d.GoodsReceipt!.CreatedAt,
                d.CreatedAt
            })
            .ToListAsync(ct);

        if (importedRows.Count == 0)
            return Array.Empty<SupplierReturnableStockDto>();

        var importSummaryByStock = importedRows
            .GroupBy(x => x.StockId)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var latest = g
                        .OrderByDescending(x => x.ReceiptCreatedAt)
                        .ThenByDescending(x => x.CreatedAt)
                        .First();
                    return (ImportedBaseQty: g.Sum(x => x.BaseQty), LatestPurchaseUnitCost: latest.PurchaseUnitCost);
                });

        var candidateStockIds = importSummaryByStock.Keys.ToList();

        var activeStocks = await _db.BranchStocks
            .AsNoTracking()
            .Include(s => s.Product)
                .ThenInclude(p => p!.Units.Where(u => !u.IsDeleted))
            .Where(s => !s.IsDeleted
                     && s.BranchId == branchId
                     && s.QuantityOnHand > 0m
                     && candidateStockIds.Contains(s.Id)
                     && s.Product != null
                     && !s.Product.IsDeleted)
            .ToListAsync(ct);

        if (activeStocks.Count == 0)
            return Array.Empty<SupplierReturnableStockDto>();

        var activeStockIds = activeStocks.Select(s => s.Id).ToList();
        var returnedRows = await _db.GoodsReceiptReturnDetails
            .AsNoTracking()
            .Where(d => !d.IsDeleted
                     && d.BranchStockId.HasValue
                     && activeStockIds.Contains(d.BranchStockId.Value)
                     && d.GoodsReceiptReturn != null
                     && !d.GoodsReceiptReturn.IsDeleted
                     && d.GoodsReceiptReturn.Status == "COMPLETED"
                     && d.GoodsReceiptReturn.BranchId == branchId
                     && d.GoodsReceiptReturn.SupplierId == supplierId)
            .Select(d => new
            {
                StockId = d.BranchStockId!.Value,
                BaseQty = d.ReturnQty * d.ConversionRate
            })
            .ToListAsync(ct);

        var returnedByStock = returnedRows
            .GroupBy(x => x.StockId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.BaseQty));

        var result = new List<SupplierReturnableStockDto>(activeStocks.Count);
        foreach (var stock in activeStocks)
        {
            var product = stock.Product!;
            var (importedBase, latestPurchaseCost) = importSummaryByStock[stock.Id];
            var returnedBase = returnedByStock.GetValueOrDefault(stock.Id, 0m);
            var remainingSupplierBase = Math.Max(0m, importedBase - returnedBase);
            var maxReturnableBase = Math.Min(Math.Max(0m, stock.QuantityOnHand), remainingSupplierBase);
            if (maxReturnableBase <= 0.0005m)
                continue;

            var baseUnitName = string.IsNullOrWhiteSpace(product.BaseUnit) ? "Cái" : product.BaseUnit.Trim();
            var units = new List<GoodsReceiptProductUnitOptionDto>
            {
                new(null, baseUnitName, 1m, true)
            };
            var seenUnits = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { baseUnitName };
            foreach (var u in (product.Units ?? Array.Empty<Domain.Entities.Catalog.ProductUnit>())
                .Where(u => !u.IsDeleted && !string.IsNullOrWhiteSpace(u.UnitName))
                .OrderBy(u => u.ConversionRate))
            {
                var uName = u.UnitName.Trim();
                if (!seenUnits.Add(uName)) continue;
                var rate = u.ConversionRate > 0m ? u.ConversionRate : 1m;
                units.Add(new GoodsReceiptProductUnitOptionDto(u.Id, uName, rate, false));
            }

            result.Add(new SupplierReturnableStockDto
            {
                BranchStockId = stock.Id,
                ProductId = product.Id,
                ProductCode = product.ProductCode ?? string.Empty,
                ProductName = product.Name ?? string.Empty,
                Barcode = product.Barcode,
                BaseUnit = baseUnitName,
                HasBatches = product.HasBatches,
                SellRawByWeight = product.SellRawByWeight,
                NearExpiryThresholdDays = product.NearExpiryThresholdDays,
                BatchCode = stock.BatchCode ?? string.Empty,
                ExpiryDate = stock.ExpiryDate,
                QuantityOnHand = stock.QuantityOnHand,
                ImportedFromSupplierBaseQty = importedBase,
                ReturnedToSupplierBaseQty = returnedBase,
                MaxReturnableBaseQty = maxReturnableBase,
                LatestPurchaseUnitCost = latestPurchaseCost,
                CostPrice = product.CostPrice ?? 0m,
                AvailableUnits = units
            });
        }

        return result
            .OrderBy(x => x.ProductName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.ExpiryDate ?? DateTime.MaxValue)
            .ThenBy(x => x.BatchCode, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
