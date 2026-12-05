using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Batches;
using MT_GRMS.Application.Batches.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Inventory;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public class BatchRepository : IBatchRepository
{
    private readonly AppDbContext _appContext;

    public BatchRepository(AppDbContext context)
    {
        _appContext = context;
    }

    public Task<BranchStock?> GetBranchStockForUpdateAsync(string tenantId, Guid id, CancellationToken cancellationToken = default)
        => _appContext.BranchStocks.Include(x => x.Product).FirstOrDefaultAsync(
            x => x.Id == id && x.TenantId == tenantId && !x.IsDeleted,
            cancellationToken);

    public async Task<BatchPagedResultDto> GetPagedBatchesAsync(
        string tenantId,
        BatchFilterQuery query,
        CancellationToken cancellationToken = default)
    {
        var now = BusinessDateResolver.ToLocal(DateTime.UtcNow).Date;

        // Nguồn tồn theo lô thực tế: BranchStocks (GRN complete ghi vào đây). Chỉ hiện lô còn tồn.
        var stocksQuery = _appContext.BranchStocks.AsNoTracking()
            .Where(bs => bs.TenantId == tenantId && !bs.IsDeleted && bs.QuantityOnHand > 0);

        if (query.BranchId.HasValue && query.BranchId.Value != Guid.Empty)
        {
            stocksQuery = stocksQuery.Where(bs => bs.BranchId == query.BranchId.Value);
        }

        var stocks = await stocksQuery.ToListAsync(cancellationToken);

        var productIds = stocks.Select(s => s.ProductId).Distinct().ToList();
        var branchIds = stocks.Select(s => s.BranchId).Distinct().ToList();

        var products = await _appContext.Products.AsNoTracking()
            .Include(p => p.Category)
            .Include(p => p.Units)
            .Where(p => productIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        var branches = await _appContext.Branches.AsNoTracking()
            .Where(b => branchIds.Contains(b.Id))
            .ToDictionaryAsync(b => b.Id, cancellationToken);

        var stockIds = stocks.Select(s => s.Id).ToList();

        var grnByStockId = await _appContext.GoodsReceiptDetails.AsNoTracking()
            .Where(l => l.BranchStockId != null && stockIds.Contains(l.BranchStockId.Value) && !l.IsDeleted)
            .Select(l => new
            {
                StockId = l.BranchStockId!.Value,
                GrnId = l.GoodsReceiptId,
                GrnCode = l.GoodsReceipt!.Code,
                SupplierId = (Guid?)l.GoodsReceipt!.SupplierId,
                l.ManufactureDate,
                AcceptedQty = l.AcceptedQty,
                l.UnitName,
                l.ConversionRate
            })
            .ToListAsync(cancellationToken);

        var supplierIds = grnByStockId
            .Where(x => x.SupplierId.HasValue)
            .Select(x => x.SupplierId!.Value)
            .Distinct()
            .ToList();

        var suppliers = supplierIds.Count == 0
            ? new Dictionary<Guid, Domain.Entities.Supplier.Supplier>()
            : await _appContext.Suppliers.AsNoTracking()
                .Where(s => supplierIds.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id, cancellationToken);

        var grnLookup = grnByStockId
            .GroupBy(x => x.StockId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.GrnCode).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)));

        var grnIdLookup = grnByStockId
            .GroupBy(x => x.StockId)
            .ToDictionary(g => g.Key, g => g.Select(x => (Guid?)x.GrnId).FirstOrDefault());

        var grnSupplierLookup = grnByStockId
            .GroupBy(x => x.StockId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.SupplierId).FirstOrDefault(s => s.HasValue));

        var grnMfgLookup = grnByStockId
            .GroupBy(x => x.StockId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.ManufactureDate).FirstOrDefault(d => d.HasValue));

        var grnUnitLookup = grnByStockId
            .GroupBy(x => x.StockId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.UnitName).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u)));

        var initialQtyLookup = grnByStockId
            .GroupBy(x => x.StockId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.AcceptedQty * (x.ConversionRate > 0 ? x.ConversionRate : 1m)));

        var allItems = new List<BatchListItemDto>();

        var batchManagedStocks = stocks
            .Where(bs => products.TryGetValue(bs.ProductId, out var p) && p.HasBatches);

        foreach (var stock in batchManagedStocks)
        {
            var grnCode = grnLookup.TryGetValue(stock.Id, out var code) ? code : null;
            var grnId = grnIdLookup.TryGetValue(stock.Id, out var gid) ? gid : (Guid?)null;
            var grnSupplierId = grnSupplierLookup.TryGetValue(stock.Id, out var sid) ? sid : (Guid?)null;
            var grnMfgDate = grnMfgLookup.TryGetValue(stock.Id, out var mfg) ? mfg : (DateTime?)null;
            var grnUnit = grnUnitLookup.TryGetValue(stock.Id, out var u) ? u : null;
            var initQty = initialQtyLookup.TryGetValue(stock.Id, out var iq) ? iq : stock.QuantityOnHand;

            allItems.Add(MapBranchStockToListItem(
                stock,
                products,
                branches,
                suppliers,
                now,
                grnCode,
                isBatchManaged: true,
                originalGrnId: grnId,
                initialQtyOverride: initQty,
                inboundUnitOverride: grnUnit,
                supplierIdOverride: grnSupplierId,
                mfgDateOverride: grnMfgDate));
        }

        // Nhóm 2 (Product.HasBatches == false): Gom nhóm (GroupBy) theo (BranchId, ProductId) thành 1 bản ghi duy nhất cho mỗi cửa hàng
        var nonBatchManagedGroups = stocks
            .Where(bs => !products.TryGetValue(bs.ProductId, out var p) || !p.HasBatches)
            .GroupBy(bs => new { bs.BranchId, bs.ProductId });

        foreach (var group in nonBatchManagedGroups)
        {
            var representative = group
                .OrderByDescending(x => x.UpdatedAt ?? x.CreatedAt)
                .First();
            var totalQty = group.Sum(x => x.QuantityOnHand);
            var grnCode = group
                .Select(x => grnLookup.TryGetValue(x.Id, out var code) ? code : null)
                .FirstOrDefault(c => !string.IsNullOrWhiteSpace(c));
            var grnId = group
                .Select(x => grnIdLookup.TryGetValue(x.Id, out var gid) ? gid : null)
                .FirstOrDefault(g => g.HasValue);
            var grnUnit = group
                .Select(x => grnUnitLookup.TryGetValue(x.Id, out var u) ? u : null)
                .FirstOrDefault(u => !string.IsNullOrWhiteSpace(u));
            var nonBatchSupplierId = group
                .Select(x => grnSupplierLookup.TryGetValue(x.Id, out var sid) ? sid : null)
                .FirstOrDefault(s => s.HasValue);
            var initQty = group.Sum(x =>
                initialQtyLookup.TryGetValue(x.Id, out var iq)
                    ? iq
                    : x.QuantityOnHand);

            var mergedNonBatchStock = new BranchStock
            {
                Id = representative.Id,
                TenantId = representative.TenantId,
                BranchId = representative.BranchId,
                ProductId = representative.ProductId,
                BatchCode = representative.BatchCode,
                ExpiryDate = null,
                QuantityOnHand = totalQty,
                CreatedAt = representative.CreatedAt,
                UpdatedAt = representative.UpdatedAt
            };

            allItems.Add(MapBranchStockToListItem(
                mergedNonBatchStock,
                products,
                branches,
                suppliers,
                now,
                grnCode,
                isBatchManaged: false,
                originalGrnId: grnId,
                initialQtyOverride: initQty,
                inboundUnitOverride: grnUnit,
                supplierIdOverride: nonBatchSupplierId));
        }

        var kpiSummary = new BatchKpiSummaryDto(
            TotalBatches: allItems.Count,
            ExpiredCount: allItems.Count(x => x.Status == "Expired"),
            CriticalCount: allItems.Count(x => x.Status == "Critical"),
            WarningCount: allItems.Count(x => x.Status == "Warning"),
            NormalCount: allItems.Count(x => x.Status == "Normal"),
            ExpiredValue: allItems.Where(x => x.Status == "Expired").Sum(x => x.TotalValuation)
        );

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var tokens = query.Keyword
                .Trim()
                .ToLower()
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            allItems = allItems.Where(x =>
            {
                var batchCode = x.BatchCode.ToLower();
                var sku = x.Sku.ToLower();
                var productName = x.ProductName.ToLower();
                var supplierName = x.SupplierName.ToLower();
                var grnNo = (x.OriginalGrnNo ?? string.Empty).ToLower();
                return tokens.All(tok =>
                    batchCode.Contains(tok) ||
                    sku.Contains(tok) ||
                    productName.Contains(tok) ||
                    supplierName.Contains(tok) ||
                    grnNo.Contains(tok));
            }).ToList();
        }

        if (!string.IsNullOrWhiteSpace(query.Status) && !query.Status.Equals("ALL", StringComparison.OrdinalIgnoreCase))
        {
            allItems = allItems.Where(x => x.Status.Equals(query.Status, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        // Gom cùng SKU, trong mỗi SKU sắp theo HSD (FEFO / DaysLeft)
        allItems = allItems
            .OrderBy(x => x.Sku, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.DaysLeft)
            .ToList();

        var totalCount = allItems.Count;
        var pageIndex = query.PageIndex < 1 ? 1 : query.PageIndex;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize;
        var pagedItems = allItems
            .Skip((pageIndex - 1) * pageSize)
            .Take(pageSize)
            .ToList();

        return new BatchPagedResultDto(
            Items: pagedItems,
            TotalCount: totalCount,
            PageIndex: pageIndex,
            PageSize: pageSize,
            KpiSummary: kpiSummary
        );
    }

    public async Task<BatchListItemDto?> GetBatchByIdAsync(
        string tenantId,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var now = BusinessDateResolver.ToLocal(DateTime.UtcNow).Date;

        // Live ledger duy nhất: BranchStocks. Không fallback Batches/StockOnHands (legacy).
        var branchStock = await _appContext.BranchStocks.AsNoTracking()
            .FirstOrDefaultAsync(
                bs => bs.Id == id && !bs.IsDeleted && (string.IsNullOrEmpty(tenantId) || bs.TenantId == tenantId),
                cancellationToken);

        if (branchStock != null)
        {
            var product = await _appContext.Products.AsNoTracking()
                .Include(p => p.Category)
                .Include(p => p.Units)
                .FirstOrDefaultAsync(p => p.Id == branchStock.ProductId, cancellationToken);

            var branch = await _appContext.Branches.AsNoTracking()
                .FirstOrDefaultAsync(b => b.Id == branchStock.BranchId, cancellationToken);

            var grnInfo = await _appContext.GoodsReceiptDetails.AsNoTracking()
                .Where(l => l.BranchStockId == branchStock.Id && !l.IsDeleted)
                .Select(l => new
                {
                    l.GoodsReceiptId,
                    Code = l.GoodsReceipt!.Code,
                    SupplierId = (Guid?)l.GoodsReceipt!.SupplierId,
                    l.ManufactureDate,
                    l.AcceptedQty,
                    l.UnitName,
                    l.ConversionRate
                })
                .FirstOrDefaultAsync(cancellationToken);

            Domain.Entities.Supplier.Supplier? supplier = null;
            if (grnInfo?.SupplierId.HasValue == true)
            {
                supplier = await _appContext.Suppliers.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Id == grnInfo.SupplierId.Value, cancellationToken);
            }

            var products = product != null
                ? new Dictionary<Guid, Domain.Entities.Catalog.Product> { [product.Id] = product }
                : new Dictionary<Guid, Domain.Entities.Catalog.Product>();
            var branches = branch != null
                ? new Dictionary<Guid, Domain.Entities.SaaS.Branch> { [branch.Id] = branch }
                : new Dictionary<Guid, Domain.Entities.SaaS.Branch>();
            var suppliers = supplier != null
                ? new Dictionary<Guid, Domain.Entities.Supplier.Supplier> { [supplier.Id] = supplier }
                : new Dictionary<Guid, Domain.Entities.Supplier.Supplier>();

            var isBatchManaged = product?.HasBatches == true;
            if (!isBatchManaged)
            {
                var totalQty = await _appContext.BranchStocks.AsNoTracking()
                    .Where(bs => !bs.IsDeleted && bs.BranchId == branchStock.BranchId && bs.ProductId == branchStock.ProductId && bs.QuantityOnHand > 0)
                    .SumAsync(bs => bs.QuantityOnHand, cancellationToken);
                branchStock.QuantityOnHand = totalQty;
                branchStock.ExpiryDate = null;
            }

            return MapBranchStockToListItem(
                branchStock,
                products,
                branches,
                suppliers,
                now,
                grnInfo?.Code,
                isBatchManaged,
                originalGrnId: grnInfo?.GoodsReceiptId,
                initialQtyOverride: grnInfo != null ? Math.Round(grnInfo.AcceptedQty * (grnInfo.ConversionRate > 0 ? grnInfo.ConversionRate : 1m), 3) : null,
                inboundUnitOverride: grnInfo?.UnitName,
                supplierIdOverride: grnInfo?.SupplierId,
                mfgDateOverride: grnInfo?.ManufactureDate);
        }

        return null;
    }

    public async Task<IReadOnlyList<ExpiryAlertDto>> GetNearExpiryBatchesAsync(
        string tenantId,
        int daysThreshold,
        Guid? branchId,
        CancellationToken cancellationToken = default)
    {
        var now = BusinessDateResolver.ToLocal(DateTime.UtcNow).Date;
        // Fallback khi Product.NearExpiryThresholdDays null; vẫn quét rộng rồi lọc theo từng SP.
        var scanDays = daysThreshold > 0 ? daysThreshold : 30;
        var scanDate = now.AddDays(Math.Max(scanDays, 365));

        var query = _appContext.BranchStocks.AsNoTracking()
            .Where(bs => bs.TenantId == tenantId
                && !bs.IsDeleted
                && bs.QuantityOnHand > 0
                && bs.ExpiryDate.HasValue
                && bs.ExpiryDate.Value.Date <= scanDate);

        if (branchId.HasValue && branchId.Value != Guid.Empty)
        {
            query = query.Where(bs => bs.BranchId == branchId.Value);
        }

        var stocks = await query.ToListAsync(cancellationToken);
        var productIds = stocks.Select(s => s.ProductId).Distinct().ToList();

        var products = await _appContext.Products.AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        return stocks
            .Select(bs =>
            {
                products.TryGetValue(bs.ProductId, out var product);
                var expiry = bs.ExpiryDate!.Value;
                var daysRemaining = (expiry.Date - now).Days;
                var productThreshold = ResolveNearExpiryThresholdDays(
                    product?.NearExpiryThresholdDays,
                    daysThreshold);

                return new
                {
                    Dto = new ExpiryAlertDto(
                        BatchId: bs.Id,
                        BatchCode: string.IsNullOrWhiteSpace(bs.BatchCode) ? "—" : bs.BatchCode,
                        ProductName: product?.Name ?? "Sản phẩm",
                        ExpiryDate: expiry,
                        DaysRemaining: daysRemaining,
                        RemainingQuantity: bs.QuantityOnHand
                    ),
                    Threshold = productThreshold
                };
            })
            .Where(x => x.Dto.DaysRemaining <= x.Threshold)
            .Select(x => x.Dto)
            .OrderBy(x => x.DaysRemaining)
            .ToList();
    }

    /// <summary>
    /// Ngưỡng cận hạn theo SP (NearExpiryThresholdDays); null/≤0 → fallback (mặc định 30).
    /// </summary>
    private static int ResolveNearExpiryThresholdDays(int? productDays, int fallback = 30)
    {
        if (productDays is > 0) return productDays.Value;
        return fallback > 0 ? fallback : 30;
    }

    /// <summary>
    /// Expired &lt; 0 (theo lịch VN UTC+7, daysLeft == 0 vẫn bán hết ngày HSD — BAT-05);
    /// trong cửa sổ cận hạn: ≤min(3,threshold)=Critical, còn lại=Warning; ngoài cửa sổ=Normal.
    /// </summary>
    private static string ResolveStatus(int daysLeft, int nearExpiryThresholdDays)
    {
        var threshold = ResolveNearExpiryThresholdDays(nearExpiryThresholdDays);
        if (daysLeft < 0) return "Expired";
        if (daysLeft > threshold) return "Normal";
        var criticalCap = Math.Min(3, threshold);
        if (daysLeft <= criticalCap) return "Critical";
        return "Warning";
    }

    private static BatchListItemDto MapBranchStockToListItem(
        BranchStock bs,
        IReadOnlyDictionary<Guid, Domain.Entities.Catalog.Product> products,
        IReadOnlyDictionary<Guid, Domain.Entities.SaaS.Branch> branches,
        IReadOnlyDictionary<Guid, Domain.Entities.Supplier.Supplier> suppliers,
        DateTime now,
        string? originalGrnNo = null,
        bool? isBatchManaged = null,
        Guid? originalGrnId = null,
        decimal? initialQtyOverride = null,
        string? inboundUnitOverride = null,
        Guid? supplierIdOverride = null,
        DateTime? mfgDateOverride = null)
    {
        products.TryGetValue(bs.ProductId, out var product);
        branches.TryGetValue(bs.BranchId, out var branch);

        bool hasBatches = isBatchManaged ?? (product?.HasBatches == true);
        var isWeight = product != null && WeightProductHelper.IsWeightProduct(product);

        string supplierName = "—";
        if (supplierIdOverride.HasValue && suppliers.TryGetValue(supplierIdOverride.Value, out var supplier))
        {
            supplierName = supplier.Name;
        }

        var mfgDate = hasBatches && mfgDateOverride.HasValue
            ? mfgDateOverride.Value
            : DateTime.MinValue;
        var expiryDate = hasBatches && bs.ExpiryDate.HasValue
            ? bs.ExpiryDate.Value
            : DateTime.MaxValue.Date;
        var daysLeft = hasBatches && bs.ExpiryDate.HasValue
            ? (bs.ExpiryDate.Value.Date - now).Days
            : 9999;
        var nearExpiryDays = ResolveNearExpiryThresholdDays(product?.NearExpiryThresholdDays);
        var status = hasBatches ? ResolveStatus(daysLeft, nearExpiryDays) : "Normal";
        var qty = bs.QuantityOnHand;
        var availableQty = isWeight
            ? BranchStockAvailability.GetRawSellableKg(bs, 0m, now)
            : ((hasBatches && bs.ExpiryDate.HasValue && bs.ExpiryDate.Value.Date < now)
                ? 0m
                : Math.Max(0, qty));
        var initialQty = initialQtyOverride.HasValue && initialQtyOverride.Value > 0 ? initialQtyOverride.Value : qty;
        var costPrice = product?.CostPrice ?? 0m;
        var totalValuation = qty * costPrice;
        var batchCode = !hasBatches
            ? (string.IsNullOrWhiteSpace(bs.BatchCode) ? bs.Id.ToString("N") : bs.BatchCode)
            : (string.IsNullOrWhiteSpace(bs.BatchCode) ? "—" : bs.BatchCode);

        var stockUnit = string.IsNullOrWhiteSpace(product?.BaseUnit) ? "Cái" : product!.BaseUnit.Trim();
        var (purchaseUnit, purchaseToStockRate) = InboundUnitResolver.Resolve(inboundUnitOverride, product);

        return new BatchListItemDto(
            Id: bs.Id,
            BatchCode: batchCode,
            ProductId: bs.ProductId,
            Sku: product?.ProductCode ?? string.Empty,
            ProductName: product?.Name ?? "Sản phẩm",
            CategoryName: product?.Category?.Name ?? "Chung",
            BranchId: bs.BranchId,
            BranchName: branch?.Name ?? "Chi nhánh",
            SupplierId: supplierIdOverride,
            SupplierName: supplierName,
            MfgDate: mfgDate,
            ExpiryDate: expiryDate,
            DaysLeft: daysLeft,
            QtyInitial: initialQty,
            QtyCurrent: qty,
            Unit: purchaseUnit,
            StockUnit: stockUnit,
            PurchaseToStockRate: purchaseToStockRate,
            CostPrice: costPrice,
            TotalValuation: totalValuation,
            Status: status,
            ZoneArea: null,
            ShelfLocation: null,
            OriginalGrnNo: originalGrnNo,
            QtyReserved: 0m,
            QtyQuarantined: 0m,
            QtyAvailable: availableQty,
            OriginalGrnId: originalGrnId,
            FefoDiscountPercent: bs.FefoDiscountPercent,
            IsFefoDiscountActive: bs.IsFefoDiscountActive,
            IsWeightProduct: isWeight,
            RawSellableQty: availableQty,
            FefoDiscountStartAtUtc: bs.FefoDiscountStartAtUtc,
            FefoDiscountEndAtUtc: bs.FefoDiscountEndAtUtc,
            FefoDiscountStatus: FefoDiscountWindow.ResolveStatus(bs, DateTime.UtcNow)
        );
    }
}
