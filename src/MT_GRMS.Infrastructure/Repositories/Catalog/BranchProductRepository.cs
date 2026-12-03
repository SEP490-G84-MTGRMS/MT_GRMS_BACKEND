using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Batches;
using MT_GRMS.Application.Branches;
using MT_GRMS.Application.Branches.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Inventory;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public class BranchProductRepository : IBranchProductRepository
{
    private readonly AppDbContext _context;
    private readonly ITenantContext _tenantContext;

    public BranchProductRepository(AppDbContext context, ITenantContext tenantContext)
    {
        _context = context;
        _tenantContext = tenantContext;
    }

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
            AssignedDate = bp.CreatedAt,
            BranchProcessedSellingPricePerKg = bp.ProcessedSellingPricePerKg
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
                p.AllowRepack,
                p.ProcessedSellingPricePerKg,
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
                AllowRepack = extra?.AllowRepack ?? false,
                ProcessedSellingPricePerKg = x.BranchProcessedSellingPricePerKg ?? extra?.ProcessedSellingPricePerKg,
                AutoFefoDiscountPercent = autoFefoDiscountLookup.GetValueOrDefault((x.BranchId, x.ProductId))
            });
        }

        return (dtos, totalCount);
    }

    /// <summary>
    /// Đơn vị nhập (cùng logic màn NCC): DeliveryUoM → đơn vị IsPurchaseUnit → BaseUnit.
    /// </summary>
    private static string ResolveInboundUnit(
        string? deliveryUoM,
        string? purchaseUnitName,
        string? baseUnitName)
    {
        return ResolveInboundUnitAndRate(deliveryUoM, purchaseUnitName, baseUnitName, null).Name;
    }

    /// <summary>
    /// ĐVT nhập + hệ số quy đổi 1 ĐVT nhập = N ĐVT tồn (giống BatchRepository).
    /// </summary>
    private static (string Name, decimal Rate) ResolveInboundUnitAndRate(
        string? deliveryUoM,
        string? purchaseUnitName,
        string? baseUnitName,
        IEnumerable<(string UnitName, decimal ConversionRate, bool IsPurchaseUnit)>? units)
    {
        var stockUnit = string.IsNullOrWhiteSpace(baseUnitName) ? "Cái" : baseUnitName.Trim();
        var unitList = units?.ToList() ?? [];
        var purchase = unitList.FirstOrDefault(u => u.IsPurchaseUnit);

        string inboundName;
        if (!string.IsNullOrWhiteSpace(deliveryUoM))
            inboundName = deliveryUoM.Trim();
        else if (!string.IsNullOrWhiteSpace(purchase.UnitName))
            inboundName = purchase.UnitName.Trim();
        else if (!string.IsNullOrWhiteSpace(purchaseUnitName))
            inboundName = purchaseUnitName.Trim();
        else
            inboundName = stockUnit;

        var matched = unitList.FirstOrDefault(u =>
            string.Equals((u.UnitName ?? string.Empty).Trim(), inboundName, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(matched.UnitName) && matched.ConversionRate > 0)
            return (inboundName, matched.ConversionRate);
        if (!string.IsNullOrWhiteSpace(purchase.UnitName) && purchase.ConversionRate > 0)
            return (inboundName, purchase.ConversionRate);
        return (inboundName, 1m);
    }

    /// <summary>
    /// Giá ĐVT hiệu lực = override CN ?? giá Master ProductUnits.
    /// </summary>
    private static List<BranchProductUnitPriceDto> BuildUnitPrices(
        IEnumerable<(Guid Id, string UnitName, decimal ConversionRate, decimal Price, bool IsBaseUnit)>? units,
        string baseUnitName,
        decimal fallbackBasePrice,
        IReadOnlyDictionary<Guid, decimal>? overridesByUnitId = null)
    {
        var list = units?.ToList() ?? [];
        overridesByUnitId ??= new Dictionary<Guid, decimal>();

        if (list.Count == 0)
        {
            return
            [
                new BranchProductUnitPriceDto
                {
                    UnitName = string.IsNullOrWhiteSpace(baseUnitName) ? "Cái" : baseUnitName,
                    ConversionRate = 1m,
                    Price = fallbackBasePrice,
                    IsBaseUnit = true
                }
            ];
        }

        return list
            .OrderByDescending(u => u.IsBaseUnit)
            .ThenBy(u => u.ConversionRate)
            .Select(u =>
            {
                var rate = u.ConversionRate <= 0 ? 1m : u.ConversionRate;
                var price = overridesByUnitId.TryGetValue(u.Id, out var ov) ? ov : u.Price;
                if (price <= 0 && fallbackBasePrice > 0)
                {
                    price = Math.Round(fallbackBasePrice * rate, 0);
                }

                return new BranchProductUnitPriceDto
                {
                    UnitId = u.Id,
                    UnitName = u.UnitName,
                    ConversionRate = rate,
                    Price = price,
                    IsBaseUnit = u.IsBaseUnit || rate == 1m
                };
            })
            .ToList();
    }

    private async Task<List<Guid>> GetProductIdsForSuppliersAsync(
        List<Guid> supplierIds,
        CancellationToken cancellationToken)
    {
        if (supplierIds.Count == 0)
        {
            return new List<Guid>();
        }

        var fromStocks = await _context.BranchStocks
            .AsNoTracking()
            .Where(bs => !bs.IsDeleted && bs.SupplierId.HasValue && supplierIds.Contains(bs.SupplierId.Value))
            .Select(bs => bs.ProductId)
            .ToListAsync(cancellationToken);

        var fromReceipts = await _context.GoodsReceiptDetails
            .AsNoTracking()
            .Where(l => !l.IsDeleted && l.GoodsReceipt != null && !l.GoodsReceipt.IsDeleted && supplierIds.Contains(l.GoodsReceipt.SupplierId))
            .Select(l => l.ProductId)
            .ToListAsync(cancellationToken);

        return fromStocks.Concat(fromReceipts).Distinct().ToList();
    }

    private static List<string> CleanTerms(IReadOnlyList<string>? values)
    {
        if (values == null || values.Count == 0) return [];
        return values
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim().ToLower())
            .Distinct()
            .ToList();
    }

    private static IQueryable<T> WhereAnyContains<T>(
        IQueryable<T> query,
        Expression<Func<T, string>> selector,
        IReadOnlyList<string> terms,
        bool ignoreCase)
    {
        if (terms.Count == 0) return query;

        var parameter = selector.Parameters[0];
        Expression source = selector.Body;
        if (ignoreCase)
        {
            source = Expression.Call(source, nameof(string.ToLower), Type.EmptyTypes);
        }

        Expression? body = null;
        foreach (var term in terms)
        {
            var contains = Expression.Call(
                source,
                nameof(string.Contains),
                Type.EmptyTypes,
                Expression.Constant(term));
            body = body is null ? contains : Expression.OrElse(body, contains);
        }

        var predicate = Expression.Lambda<Func<T, bool>>(body!, parameter);
        return query.Where(predicate);
    }

    public async Task<IReadOnlyList<BranchSummaryDto>> GetBranchSummariesAsync(
        CancellationToken cancellationToken = default)
    {
        var branches = await _context.Branches
            .AsNoTracking()
            .Where(b => !b.IsDeleted)
            .ToListAsync(cancellationToken);

        var catalog = await _context.BranchProducts
            .AsNoTracking()
            .Where(bp => bp.Product != null)
            .Select(bp => new { bp.BranchId, bp.ProductId })
            .ToListAsync(cancellationToken);

        var stocks = await _context.BranchStocks
            .Include(bs => bs.Product)
            .AsNoTracking()
            .Where(bs => bs.Product != null)
            .ToListAsync(cancellationToken);

        var result = new List<BranchSummaryDto>();

        foreach (var b in branches)
        {
            var productIds = catalog.Where(c => c.BranchId == b.Id).Select(c => c.ProductId).Distinct().ToList();
            var branchStocks = stocks.Where(s => s.BranchId == b.Id).ToList();
            var totalStock = branchStocks.Sum(s => s.QuantityOnHand);
            var lowStockCount = productIds.Count(pid =>
            {
                var qty = branchStocks.Where(s => s.ProductId == pid).Sum(s => s.QuantityOnHand);
                var min = branchStocks.FirstOrDefault(s => s.ProductId == pid)?.Product?.MinStock ?? 0m;
                return qty <= min;
            });

            result.Add(new BranchSummaryDto
            {
                Id = b.Id,
                Code = b.Code,
                Name = b.Name,
                Address = b.Address ?? string.Empty,
                ManagerName = b.ManagerName ?? string.Empty,
                Phone = b.Phone ?? string.Empty,
                TotalProducts = productIds.Count,
                TotalStock = totalStock,
                LowStockCount = lowStockCount
            });
        }

        return result;
    }

    public async Task<BranchProduct?> GetBranchProductAsync(
        Guid branchId,
        Guid productId,
        CancellationToken cancellationToken = default)
    {
        return await _context.BranchProducts
            .Include(bp => bp.Product)!.ThenInclude(p => p!.Category)
            .Include(bp => bp.Product)!.ThenInclude(p => p!.Units)
            .Include(bp => bp.Branch)
            .Include(bp => bp.UnitPriceOverrides)
            .AsSplitQuery()
            .FirstOrDefaultAsync(bp => bp.BranchId == branchId && bp.ProductId == productId, cancellationToken);
    }

    public async Task AddBranchProductAsync(
        BranchProduct branchProduct,
        CancellationToken cancellationToken = default)
    {
        await _context.BranchProducts.AddAsync(branchProduct, cancellationToken);
    }

    public void RemoveBranchProduct(BranchProduct branchProduct)
    {
        branchProduct.IsDeleted = true;
        branchProduct.UpdatedAt = DateTime.UtcNow;
    }

    public async Task<IReadOnlyList<BranchStock>> GetBranchStocksByProductAsync(
        Guid branchId,
        Guid productId,
        CancellationToken cancellationToken = default)
    {
        return await _context.BranchStocks
            .Include(bs => bs.Product)
            .Include(bs => bs.Branch)
            .Include(bs => bs.Supplier)
            .Where(bs => bs.BranchId == branchId && bs.ProductId == productId)
            .ToListAsync(cancellationToken);
    }

    public async Task SyncBranchStockCatalogAsync(
        Guid branchId,
        Guid productId,
        decimal retailPrice,
        string status,
        string? shelfLocation,
        CancellationToken cancellationToken = default)
    {
        // Catalog metadata is independent from stock quantities. Updating it in bulk avoids
        // using BranchStock.RowVersion loaded earlier in the request and therefore does not
        // overwrite, or spuriously conflict with, a concurrent sale/receipt stock movement.
        await _context.BranchStocks
            .Where(bs => bs.BranchId == branchId && bs.ProductId == productId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(bs => bs.RetailPrice, retailPrice)
                .SetProperty(bs => bs.Status, status)
                .SetProperty(bs => bs.ShelfLocation, shelfLocation)
                .SetProperty(bs => bs.UpdatedAt, DateTime.UtcNow),
                cancellationToken);
    }

    public async Task AddUnitPriceOverrideAsync(BranchProductUnitPrice unitPrice, CancellationToken cancellationToken = default)
    {
        await _context.BranchProductUnitPrices.AddAsync(unitPrice, cancellationToken);
    }

    public async Task AddBranchStockAsync(
        BranchStock branchStock,
        CancellationToken cancellationToken = default)
    {
        await _context.BranchStocks.AddAsync(branchStock, cancellationToken);
    }

    public void RemoveBranchStocks(
        IEnumerable<BranchStock> branchStocks)
    {
        foreach (var bs in branchStocks)
        {
            bs.IsDeleted = true;
            bs.UpdatedAt = DateTime.UtcNow;
        }
    }

    public async Task<decimal?> GetLatestImportCostAsync(
        Guid branchId,
        Guid productId,
        CancellationToken cancellationToken = default)
    {
        var line = await _context.GoodsReceiptDetails
            .AsNoTracking()
            .Where(l => !l.IsDeleted
                        && l.ProductId == productId
                        && l.GoodsReceipt != null
                        && !l.GoodsReceipt.IsDeleted
                        && l.GoodsReceipt.Status == "COMPLETED"
                        && l.GoodsReceipt.BranchId == branchId)
            .OrderByDescending(l => l.GoodsReceipt!.ConfirmedAtUtc ?? l.GoodsReceipt.ReceivedAtUtc)
            .ThenByDescending(l => l.CreatedAt)
            .Select(l => new { l.PurchaseUnitCost, l.ConversionRate })
            .FirstOrDefaultAsync(cancellationToken);

        if (line == null) return null;
        return line.ConversionRate > 0m
            ? Math.Round(line.PurchaseUnitCost / line.ConversionRate, 2)
            : line.PurchaseUnitCost;
    }

    public async Task<IReadOnlyList<AssignableBranchProductDto>> GetAssignableProductsForBranchAsync(
        Guid branchId,
        CancellationToken cancellationToken = default)
    {
        var assignedProductIds = (await _context.BranchProducts
            .AsNoTracking()
            .Where(bp => bp.BranchId == branchId && !bp.IsDeleted)
            .Select(bp => bp.ProductId)
            .ToListAsync(cancellationToken)).ToHashSet();

        var products = await _context.Products
            .AsNoTracking()
            .Include(p => p.Category)
            .Include(p => p.Units)
            .Where(p => !p.IsDeleted && p.Status == ProductStatus.Active)
            .OrderBy(p => p.Name)
            .ToListAsync(cancellationToken);

        return products.Select(p =>
        {
            var selling = p.SellingPrice;
            var unitPrices = BuildUnitPrices(
                p.Units.Where(u => !u.IsDeleted).Select(u => (u.Id, u.UnitName, u.ConversionRate, u.Price, u.IsBaseUnit)),
                p.BaseUnit ?? "Cái",
                selling);

            return new AssignableBranchProductDto
            {
                ProductId = p.Id,
                Sku = p.ProductCode,
                Barcode = p.Barcode ?? string.Empty,
                Name = p.Name,
                CategoryName = p.Category?.Name ?? "Khác",
                BaseUoM = p.BaseUnit ?? "Cái",
                ImageUrl = p.ImageUrl,
                CostPrice = p.CostPrice ?? 0m,
                SellingPrice = selling,
                Moq = 1,
                IsAlreadyAssigned = assignedProductIds.Contains(p.Id),
                UnitPrices = unitPrices
            };
        }).ToList();
    }

    public async Task<Product?> GetProductByIdAsync(
        Guid productId,
        CancellationToken cancellationToken = default)
    {
        return await _context.Products
            .Include(p => p.Category)
            .Include(p => p.Units)
            .FirstOrDefaultAsync(p => p.Id == productId, cancellationToken);
    }

    public async Task<Branch?> GetBranchByIdAsync(
        Guid branchId,
        CancellationToken cancellationToken = default)
    {
        return await _context.Branches
            .FirstOrDefaultAsync(b => b.Id == branchId, cancellationToken);
    }
}
