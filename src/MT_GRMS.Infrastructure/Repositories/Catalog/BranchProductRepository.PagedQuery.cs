using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Batches;
using MT_GRMS.Application.Inventory;
using MT_GRMS.Application.Branches.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.Catalog;

namespace MT_GRMS.Infrastructure.Repositories;

public partial class BranchProductRepository
{
    public Task<(IReadOnlyList<BranchProductDto> Items, int TotalCount)> GetPagedBranchProductsAsync(
        Guid branchId,
        string? searchTerm,
        string? category,
        string? status,
        string? stockAlertFilter,
        int pageIndex,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var filter = new BranchProductQueryFilter
        {
            SearchTerm = searchTerm,
            Category = category,
            Status = status,
            StockAlertFilter = stockAlertFilter
        };
        return GetPagedBranchProductsAsync(branchId, filter, pageIndex, pageSize, cancellationToken);
    }

    public async Task<(IReadOnlyList<BranchProductDto> Items, int TotalCount)> GetPagedBranchProductsAsync(
        Guid branchId,
        BranchProductQueryFilter filter,
        int pageIndex,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var (query, supplierCodeTerms, supplierNameTerms) = await BuildFilteredBranchProductQueryAsync(
            branchId, filter, cancellationToken);

        var projected = query.Select(bp => new
        {
            bp.Id,
            bp.BranchId,
            BranchCode = bp.Branch!.BranchCode,
            BranchName = bp.Branch.Name,
            bp.ProductId,
            ProductName = bp.Product!.Name,
            ProductCode = bp.Product.ProductCode,
            Barcode = bp.Product.Barcode,
            CategoryName = bp.Product.Category != null ? bp.Product.Category.Name : "Khác",
            Unit = bp.Product.BaseUnit,
            MasterRetailPrice = bp.Product.SellingPrice,
            CostPrice = bp.Product.CostPrice ?? 0m,
            MinStock = bp.Product.MinStock,
            RetailPrice = bp.SellingPriceOverride ?? bp.Product.SellingPrice,
            ProductStatus = bp.Status,
            ShelfLocation = bp.ShelfLocation,
            AssignedDate = bp.CreatedAt
        });

        // Stock alert cần QuantityOnHand từ BranchStocks; lọc NCC theo lịch sử nhập / lô tồn.
        var stockAlert = filter.StockAlertFilter;
        var needsStockFilter = !string.IsNullOrWhiteSpace(stockAlert)
            && !string.Equals(stockAlert, "all", StringComparison.OrdinalIgnoreCase);
        var needsSupplierPostFilter = supplierCodeTerms.Count > 0 || supplierNameTerms.Count > 0;

        List<Guid> filteredIds;
        int totalCount;
        if (needsStockFilter || needsSupplierPostFilter)
        {
            var allRows = await projected.ToListAsync(cancellationToken);
            var ids = allRows.Select(x => x.ProductId).Distinct().ToList();
            var branchIds = allRows.Select(x => x.BranchId).Distinct().ToList();

            Dictionary<(Guid, Guid), decimal>? qtyLookup = null;
            if (needsStockFilter)
            {
                var todayForFilter = BranchStockAvailability.StoreToday;
                var qtyRows = await _context.BranchStocks
                    .AsNoTracking()
                    .Where(bs => branchIds.Contains(bs.BranchId) && ids.Contains(bs.ProductId) && !bs.IsDeleted)
                    .ToListAsync(cancellationToken);
                qtyLookup = qtyRows
                    .GroupBy(bs => (bs.BranchId, bs.ProductId))
                    .ToDictionary(
                        g => g.Key,
                        g => g.Sum(bs => BranchStockAvailability.GetSellableAvailable(bs, todayForFilter)));
            }

            HashSet<(Guid BranchId, Guid ProductId)>? supplierMatchedKeys = null;
            if (needsSupplierPostFilter && allRows.Count > 0)
            {
                var matchingSupIds = await _context.Suppliers
                    .AsNoTracking()
                    .Where(s => !s.IsDeleted)
                    .Select(s => new { s.Id, s.Code, s.Name })
                    .ToListAsync(cancellationToken);
                var matchedSupIdSet = matchingSupIds
                    .Where(s =>
                        (supplierCodeTerms.Count == 0 || supplierCodeTerms.Any(t => s.Code.ToLower().Contains(t))) &&
                        (supplierNameTerms.Count == 0 || supplierNameTerms.Any(t => s.Name.ToLower().Contains(t))))
                    .Select(s => s.Id)
                    .ToHashSet();

                var fromStocks = await _context.BranchStocks
                    .AsNoTracking()
                    .Where(bs => !bs.IsDeleted && bs.SupplierId.HasValue && matchedSupIdSet.Contains(bs.SupplierId.Value)
                                 && branchIds.Contains(bs.BranchId) && ids.Contains(bs.ProductId))
                    .Select(bs => new { bs.BranchId, bs.ProductId })
                    .ToListAsync(cancellationToken);
                var fromReceipts = await _context.GoodsReceiptDetails
                    .AsNoTracking()
                    .Where(l => !l.IsDeleted && l.GoodsReceipt != null && !l.GoodsReceipt.IsDeleted
                                && matchedSupIdSet.Contains(l.GoodsReceipt.SupplierId)
                                && branchIds.Contains(l.GoodsReceipt.BranchId) && ids.Contains(l.ProductId))
                    .Select(l => new { l.GoodsReceipt!.BranchId, l.ProductId })
                    .ToListAsync(cancellationToken);

                supplierMatchedKeys = fromStocks
                    .Select(x => (x.BranchId, x.ProductId))
                    .Concat(fromReceipts.Select(x => (x.BranchId, x.ProductId)))
                    .ToHashSet();
            }

            var filtered = allRows.Where(x =>
            {
                if (needsSupplierPostFilter && !supplierMatchedKeys!.Contains((x.BranchId, x.ProductId)))
                {
                    return false;
                }

                if (needsStockFilter)
                {
                    qtyLookup!.TryGetValue((x.BranchId, x.ProductId), out var qty);
                    if (string.Equals(stockAlert, "OUT_OF_STOCK", StringComparison.OrdinalIgnoreCase))
                        return qty == 0;
                    if (string.Equals(stockAlert, "LOW", StringComparison.OrdinalIgnoreCase))
                        return qty > 0 && qty <= x.MinStock;
                    if (string.Equals(stockAlert, "NORMAL", StringComparison.OrdinalIgnoreCase))
                        return qty > x.MinStock;
                }

                return true;
            }).ToList();

            totalCount = filtered.Count;
            filteredIds = filtered
                .OrderBy(x => x.BranchCode)
                .ThenBy(x => x.ProductCode)
                .Skip((Math.Max(1, pageIndex) - 1) * Math.Clamp(pageSize, 1, 1000))
                .Take(Math.Clamp(pageSize, 1, 1000))
                .Select(x => x.Id)
                .ToList();
        }
        else
        {
            totalCount = await projected.CountAsync(cancellationToken);
            var safePageIndex = Math.Max(1, pageIndex);
            var safePageSize = Math.Clamp(pageSize, 1, 1000);
            filteredIds = await projected
                .OrderBy(x => x.BranchCode)
                .ThenBy(x => x.ProductCode)
                .Skip((safePageIndex - 1) * safePageSize)
                .Take(safePageSize)
                .Select(x => x.Id)
                .ToListAsync(cancellationToken);
        }

        if (filteredIds.Count == 0)
        {
            return (Array.Empty<BranchProductDto>(), totalCount);
        }

        var pagedData = await projected
            .Where(x => filteredIds.Contains(x.Id))
            .ToListAsync(cancellationToken);
        pagedData = pagedData.OrderBy(x => filteredIds.IndexOf(x.Id)).ToList();

        var pagedProductIds = pagedData.Select(x => x.ProductId).Distinct().ToList();
        var pagedBranchIds = pagedData.Select(x => x.BranchId).Distinct().ToList();

        var today = BranchStockAvailability.StoreToday;
        var utcNow = DateTime.UtcNow;
        var stockRows = await _context.BranchStocks
            .AsNoTracking()
            .Where(bs => pagedBranchIds.Contains(bs.BranchId)
                && pagedProductIds.Contains(bs.ProductId)
                && !bs.IsDeleted)
            .ToListAsync(cancellationToken);
        var stockLookup = stockRows
            .GroupBy(bs => (bs.BranchId, bs.ProductId))
            .ToDictionary(
                g => g.Key,
                g => g.Sum(bs => BranchStockAvailability.GetSellableAvailable(bs, today)));

        var autoFefoDiscountLookup = stockRows
            .GroupBy(bs => (bs.BranchId, bs.ProductId))
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var firstSellable = g
                        .Where(bs => BranchStockAvailability.GetSellableAvailable(bs, today) > 0m)
                        .OrderBy(bs => bs.ExpiryDate ?? DateTime.MaxValue)
                        .ThenBy(bs => bs.ManufactureDate ?? DateTime.MaxValue)
                        .ThenBy(bs => bs.CreatedAt)
                        .FirstOrDefault();
                    return firstSellable != null && FefoDiscountWindow.IsEffective(firstSellable, utcNow)
                        ? firstSellable.FefoDiscountPercent
                        : 0m;
                });

        // WAC theo ĐVT cơ sở: Σ(QOH × LandedCost) / Σ(QOH) — giống Inventory AvgCost.
        var avgCostLookup = stockRows
            .GroupBy(bs => (bs.BranchId, bs.ProductId))
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var physicalQty = g.Sum(bs => bs.QuantityOnHand);
                    if (physicalQty <= 0m) return 0m;
                    return Math.Round(g.Sum(bs => bs.QuantityOnHand * bs.LandedCostPerUnit) / physicalQty, 2);
                });

        // Giá nhập gần nhất (theo ĐVT cơ sở) từ phiếu nhập COMPLETED gần nhất
        var recentReceiptLines = await _context.GoodsReceiptDetails
            .AsNoTracking()
            .Where(l => !l.IsDeleted
                        && l.GoodsReceipt != null
                        && !l.GoodsReceipt.IsDeleted
                        && l.GoodsReceipt.Status == "COMPLETED"
                        && pagedBranchIds.Contains(l.GoodsReceipt.BranchId)
                        && pagedProductIds.Contains(l.ProductId))
            .OrderByDescending(l => l.GoodsReceipt!.ConfirmedAtUtc ?? l.GoodsReceipt.ReceivedAtUtc)
            .ThenByDescending(l => l.CreatedAt)
            .Select(l => new
            {
                l.GoodsReceipt!.BranchId,
                l.ProductId,
                l.GoodsReceipt.SupplierId,
                SupplierCode = l.GoodsReceipt.Supplier != null ? l.GoodsReceipt.Supplier.Code : string.Empty,
                SupplierName = l.GoodsReceipt.Supplier != null ? l.GoodsReceipt.Supplier.Name : string.Empty,
                BaseImportCost = l.ConversionRate > 0m
                    ? Math.Round(l.PurchaseUnitCost / l.ConversionRate, 2)
                    : l.PurchaseUnitCost
            })
            .ToListAsync(cancellationToken);

        var latestImportLookup = recentReceiptLines
            .GroupBy(l => (l.BranchId, l.ProductId))
            .ToDictionary(g => g.Key, g => g.First());

        var productExtras = await _context.Products
            .AsNoTracking()
            .Include(p => p.Units)
            .Where(p => pagedProductIds.Contains(p.Id))
            .Select(p => new
            {
                p.Id,
                p.ImageUrl,
                p.BaseUnit,
                p.SellingPrice,
                Units = p.Units.Select(u => new
                {
                    u.Id,
                    u.UnitName,
                    u.ConversionRate,
                    u.Price,
                    u.IsBaseUnit,
                    u.IsPurchaseUnit
                }).ToList()
            })
            .ToListAsync(cancellationToken);
        var productExtraLookup = productExtras.ToDictionary(p => p.Id);

        var pagedBranchProductIds = pagedData.Select(x => x.Id).ToList();
        var unitOverrideRows = await _context.BranchProductUnitPrices
            .AsNoTracking()
            .Where(u => pagedBranchProductIds.Contains(u.BranchProductId) && !u.IsDeleted)
            .Select(u => new { u.BranchProductId, u.ProductUnitId, u.SellingPriceOverride })
            .ToListAsync(cancellationToken);
        var unitOverrideLookup = unitOverrideRows
            .GroupBy(u => u.BranchProductId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyDictionary<Guid, decimal>)g.ToDictionary(x => x.ProductUnitId, x => x.SellingPriceOverride));

        var dtos = new List<BranchProductDto>();
        foreach (var x in pagedData)
        {
            productExtraLookup.TryGetValue(x.ProductId, out var extra);
            stockLookup.TryGetValue((x.BranchId, x.ProductId), out var currentStock);
            unitOverrideLookup.TryGetValue(x.Id, out var unitOverrides);
            var unitPrices = BuildUnitPrices(
                extra?.Units.Select(u => (u.Id, u.UnitName, u.ConversionRate, u.Price, u.IsBaseUnit)),
                x.Unit,
                x.RetailPrice,
                unitOverrides);
            var catalogPurchaseUnitName = extra?.Units.FirstOrDefault(u => u.IsPurchaseUnit)?.UnitName;

            var stockUnitName = string.IsNullOrWhiteSpace(extra?.BaseUnit)
                ? (string.IsNullOrWhiteSpace(x.Unit) ? "Cái" : x.Unit.Trim())
                : extra!.BaseUnit.Trim();

            var (inboundUnit, purchaseToStockRate) = ResolveInboundUnitAndRate(
                deliveryUoM: null,
                purchaseUnitName: catalogPurchaseUnitName,
                baseUnitName: stockUnitName,
                units: extra?.Units.Select(u => (u.UnitName, u.ConversionRate, u.IsPurchaseUnit)));

            latestImportLookup.TryGetValue((x.BranchId, x.ProductId), out var latestImport);
            var latestImportCost = latestImport is { BaseImportCost: > 0m }
                ? latestImport.BaseImportCost
                : x.CostPrice;

            avgCostLookup.TryGetValue((x.BranchId, x.ProductId), out var stockAvgCost);
            var averageCost = stockAvgCost > 0m ? stockAvgCost : latestImportCost;

            dtos.Add(new BranchProductDto
            {
                Id = x.Id,
                BranchId = x.BranchId,
                BranchCode = x.BranchCode,
                BranchName = x.BranchName,
                ProductId = x.ProductId,
                Name = x.ProductName,
                Sku = x.ProductCode,
                Barcode = x.Barcode ?? string.Empty,
                Category = x.CategoryName,
                Unit = inboundUnit,
                StockUnit = stockUnitName,
                PurchaseToStockRate = purchaseToStockRate,
                ImageUrl = extra?.ImageUrl,
                RetailPrice = x.RetailPrice,
                CostPrice = latestImportCost,
                AverageCost = averageCost,
                CurrentStock = currentStock,
                MinStockLevel = x.MinStock,
                SupplierId = latestImport?.SupplierId,
                PrimarySupplierCode = latestImport?.SupplierCode ?? string.Empty,
                PrimarySupplierName = latestImport?.SupplierName ?? string.Empty,
                HasActiveSupplierSource = true,
                LostSupplierSource = false,
                MinOrderQuantity = 0,
                Status = x.ProductStatus,
                ShelfLocation = x.ShelfLocation,
                AssignedDate = x.AssignedDate,
                UnitPrices = unitPrices,
                AutoFefoDiscountPercent = autoFefoDiscountLookup.GetValueOrDefault((x.BranchId, x.ProductId))
            });
        }

        return (dtos, totalCount);
    }


    private async Task<(IQueryable<BranchProduct> Query, List<string> SupplierCodeTerms, List<string> SupplierNameTerms)> BuildFilteredBranchProductQueryAsync(
        Guid branchId,
        BranchProductQueryFilter filter,
        CancellationToken cancellationToken)
    {
        var query = _context.BranchProducts
            .Include(bp => bp.Product)!.ThenInclude(p => p!.Category)
            .Include(bp => bp.Branch)
            .AsNoTracking()
            .Where(bp => bp.Product != null && bp.Branch != null);

        if (branchId != Guid.Empty)
        {
            query = query.Where(bp => bp.BranchId == branchId);
        }

        if (!string.IsNullOrWhiteSpace(filter.SearchTerm))
        {
            var kw = filter.SearchTerm.Trim().ToLower();

            var matchingSupplierIds = await _context.Suppliers
                .AsNoTracking()
                .Where(s => !s.IsDeleted && (s.Code.ToLower().Contains(kw) || s.Name.ToLower().Contains(kw)))
                .Select(s => s.Id)
                .ToListAsync(cancellationToken);

            var matchingProductIdsFromSP = await GetProductIdsForSuppliersAsync(matchingSupplierIds, cancellationToken);

            query = query.Where(bp =>
                (bp.Product != null && bp.Product.Name.ToLower().Contains(kw)) ||
                (bp.Product != null && bp.Product.ProductCode.ToLower().Contains(kw)) ||
                (bp.Product != null && bp.Product.Barcode != null && bp.Product.Barcode.ToLower().Contains(kw)) ||
                (bp.Branch != null && bp.Branch.BranchCode.ToLower().Contains(kw)) ||
                (bp.Branch != null && bp.Branch.Name.ToLower().Contains(kw)) ||
                matchingProductIdsFromSP.Contains(bp.ProductId));
        }

        var skuTerms = CleanTerms(filter.Skus);
        if (skuTerms.Count > 0)
        {
            query = WhereAnyContains(query, bp => bp.Product!.ProductCode, skuTerms, true);
        }

        var nameTerms = CleanTerms(filter.Names);
        if (nameTerms.Count > 0)
        {
            query = WhereAnyContains(query, bp => bp.Product!.Name, nameTerms, true);
        }

        var branchCodeTerms = CleanTerms(filter.BranchCodes);
        if (branchCodeTerms.Count > 0)
        {
            query = WhereAnyContains(query, bp => bp.Branch!.BranchCode, branchCodeTerms, true);
        }
        else if (!string.IsNullOrWhiteSpace(filter.BranchCode) && !string.Equals(filter.BranchCode, "all", StringComparison.OrdinalIgnoreCase))
        {
            var code = filter.BranchCode.Trim().ToLower();
            query = query.Where(bp => bp.Branch != null && bp.Branch.BranchCode.ToLower().Contains(code));
        }

        var branchNameTerms = CleanTerms(filter.BranchNames);
        if (branchNameTerms.Count > 0)
        {
            query = WhereAnyContains(query, bp => bp.Branch!.Name, branchNameTerms, true);
        }

        var supplierCodeTerms = CleanTerms(filter.SupplierCodes);
        if (supplierCodeTerms.Count > 0)
        {
            var matchedSupplierIds = await _context.Suppliers
                .AsNoTracking()
                .Where(s => !s.IsDeleted)
                .Select(s => new { s.Id, s.Code })
                .ToListAsync(cancellationToken);

            var ids = matchedSupplierIds
                .Where(s => supplierCodeTerms.Any(term => !string.IsNullOrEmpty(s.Code) && s.Code.ToLower().Contains(term)))
                .Select(s => s.Id)
                .ToList();
            var productIds = await GetProductIdsForSuppliersAsync(ids, cancellationToken);
            query = productIds.Count == 0
                ? query.Where(_ => false)
                : query.Where(bp => productIds.Contains(bp.ProductId));
        }

        var supplierNameTerms = CleanTerms(filter.SupplierNames);
        if (supplierNameTerms.Count > 0)
        {
            var matchedSupplierIds = await _context.Suppliers
                .AsNoTracking()
                .Where(s => !s.IsDeleted)
                .Select(s => new { s.Id, s.Name })
                .ToListAsync(cancellationToken);

            var ids = matchedSupplierIds
                .Where(s => supplierNameTerms.Any(term => !string.IsNullOrEmpty(s.Name) && s.Name.ToLower().Contains(term)))
                .Select(s => s.Id)
                .ToList();
            var productIds = await GetProductIdsForSuppliersAsync(ids, cancellationToken);
            query = productIds.Count == 0
                ? query.Where(_ => false)
                : query.Where(bp => productIds.Contains(bp.ProductId));
        }

        if (!string.IsNullOrWhiteSpace(filter.Category) && !string.Equals(filter.Category, "all", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(bp => bp.Product != null && bp.Product.Category != null && bp.Product.Category.Name == filter.Category);
        }

        if (!string.IsNullOrWhiteSpace(filter.Status) && !string.Equals(filter.Status, "all", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(bp => bp.Status == filter.Status);
        }

        return (query, supplierCodeTerms, supplierNameTerms);
    }
}