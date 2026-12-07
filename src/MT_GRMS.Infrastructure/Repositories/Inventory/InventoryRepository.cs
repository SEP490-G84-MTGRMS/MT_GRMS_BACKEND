using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Batches;
using MT_GRMS.Application.Inventory;
using MT_GRMS.Application.Inventory.Dtos;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

/// <summary>
/// Đọc tồn từ BranchStocks (sổ live). Không dùng StockOnHands legacy.
/// </summary>
public class InventoryRepository : IInventoryRepository
{
    private readonly AppDbContext _appContext;

    public InventoryRepository(AppDbContext context)
    {
        _appContext = context;
    }

    public async Task<InventoryPagedResultDto> GetPagedStockSummaryAsync(
        string tenantId,
        InventoryFilterQuery query,
        CancellationToken cancellationToken = default)
    {
        var now = BranchStockAvailability.StoreToday;

        var branchQuery = _appContext.Branches.AsNoTracking()
            .Where(b => b.TenantId == tenantId && !b.IsDeleted);

        if (query.BranchId.HasValue && query.BranchId.Value != Guid.Empty)
        {
            branchQuery = branchQuery.Where(b => b.Id == query.BranchId.Value);
        }

        var branches = await branchQuery.Select(b => new { b.Id, b.BranchCode, b.Name }).ToListAsync(cancellationToken);
        var branchIds = branches.Select(b => b.Id).ToList();

        // Lấy tồn kho trực tiếp từ bảng BranchStocks (đúng với dữ liệu lưu trữ thực tế theo chi nhánh & lô).
        var branchStocks = branchIds.Count == 0
            ? new List<BranchStock>()
            : await _appContext.BranchStocks.AsNoTracking()
                .Where(bs =>
                    bs.TenantId == tenantId
                    && !bs.IsDeleted
                    && branchIds.Contains(bs.BranchId))
                .ToListAsync(cancellationToken);

        var stockPairs = branchStocks
            .Select(bs => new { bs.BranchId, bs.ProductId })
            .Distinct()
            .ToList();

        var productIds = stockPairs.Select(x => x.ProductId).Distinct().ToList();

        var productsQuery = _appContext.Products.AsNoTracking()
            .Include(p => p.Category)
            .Include(p => p.Units)
            .Where(p => p.TenantId == tenantId && !p.IsDeleted && productIds.Contains(p.Id));

        if (!string.IsNullOrWhiteSpace(query.Category) && !query.Category.Equals("ALL", StringComparison.OrdinalIgnoreCase))
        {
            productsQuery = productsQuery.Where(p => p.Category != null && p.Category.Name == query.Category);
        }

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim().ToLower();
            productsQuery = productsQuery.Where(p =>
                p.ProductCode.ToLower().Contains(kw) ||
                (p.Barcode != null && p.Barcode.ToLower().Contains(kw)) ||
                p.Name.ToLower().Contains(kw));
        }

        var products = productIds.Count == 0
            ? new List<Domain.Entities.Catalog.Product>()
            : await productsQuery.ToListAsync(cancellationToken);
        var productById = products.ToDictionary(p => p.Id);

        var allItems = new List<InventoryStockItemDto>();
        var branchById = branches.ToDictionary(b => b.Id);
        var stocksByPair = branchStocks.ToLookup(s => (s.BranchId, s.ProductId));

        foreach (var pair in stockPairs)
        {
            if (!productById.TryGetValue(pair.ProductId, out var product))
                continue;
            if (!branchById.TryGetValue(pair.BranchId, out var branch))
                continue;

            var stocks = stocksByPair[(branch.Id, product.Id)].ToList();
            var activeStocks = stocks.Where(s => s.QuantityOnHand > 0m).ToList();

            var physicalQty = stocks.Sum(s => s.QuantityOnHand);
            var expiredQty = stocks
                .Where(s => s.ExpiryDate.HasValue && s.ExpiryDate.Value.Date < now)
                .Sum(s => s.QuantityOnHand);
            var availableQty = stocks.Sum(s => BranchStockAvailability.GetSellableAvailable(s, now, 0m));

            var minStock = product.MinStock > 0 ? product.MinStock : 10;
            // Giá vốn lấy thống nhất từ Product.CostPrice (bình quân gia quyền)
            var weightedCost = product.CostPrice ?? 0m;
            var totalValue = physicalQty * weightedCost;

            var batchDtos = activeStocks
                .OrderBy(s => s.ExpiryDate ?? DateTime.MaxValue)
                .ThenBy(s => s.CreatedAt)
                .Select(s => MapBranchStockToBatchSummary(s, now, 0m))
                .ToList();

            string status;
            if (availableQty <= 0) status = "OUT_OF_STOCK";
            else if (availableQty <= minStock) status = "LOW_STOCK";
            else if (batchDtos.Any(b => b.DaysLeft.HasValue && b.DaysLeft.Value <= 30 && b.QuantityOnHand > 0)) status = "NEAR_EXPIRY";
            else status = "OK";

            var stockUnit = string.IsNullOrWhiteSpace(product.BaseUnit) ? "Cái" : product.BaseUnit.Trim();

            allItems.Add(new InventoryStockItemDto(
                ProductId: product.Id,
                Sku: product.ProductCode,
                Barcode: product.Barcode ?? string.Empty,
                ProductName: product.Name,
                CategoryName: product.Category?.Name ?? "Chung",
                BranchId: branch.Id,
                BranchName: branch.Name,
                Unit: stockUnit,
                PhysicalQty: physicalQty,
                AvailableQty: availableQty,
                PendingReturnQty: 0m,
                ExpiredQty: expiredQty,
                DamagedQty: 0m,
                QuarantinedQty: 0m,
                ReservedQty: 0m,
                OnOrderQty: 0m,
                MinStock: minStock,
                AvgCost: Math.Round(weightedCost, 2),
                TotalValue: Math.Round(totalValue, 2),
                Status: status,
                BatchCount: activeStocks.Count,
                Batches: batchDtos,
                BranchCode: branch.BranchCode ?? string.Empty,
                LocationShelf: string.Empty
            ));
        }

        if (!string.IsNullOrWhiteSpace(query.LocationShelf) && !query.LocationShelf.Equals("ALL", StringComparison.OrdinalIgnoreCase))
        {
            var loc = query.LocationShelf.Trim();
            allItems = allItems.Where(x => x.LocationShelf.Contains(loc, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        // Lọc đa chip chuẩn Golden Standard (INV-03: OR trong cùng field, AND giữa các field)
        var skuTokens = query.Skus?.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
        if (skuTokens is { Count: > 0 })
        {
            allItems = allItems.Where(x => skuTokens.Any(t =>
                x.Sku.Contains(t, StringComparison.OrdinalIgnoreCase)
                || x.Barcode.Contains(t, StringComparison.OrdinalIgnoreCase))).ToList();
        }

        var nameTokens = query.Names?.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
        if (nameTokens is { Count: > 0 })
        {
            allItems = allItems.Where(x => nameTokens.Any(t =>
                x.ProductName.Contains(t, StringComparison.OrdinalIgnoreCase))).ToList();
        }

        var branchCodeTokens = query.BranchCodes?.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
        if (branchCodeTokens is { Count: > 0 })
        {
            allItems = allItems.Where(x => branchCodeTokens.Any(t =>
                x.BranchCode.Contains(t, StringComparison.OrdinalIgnoreCase))).ToList();
        }

        var branchNameTokens = query.BranchNames?.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
        if (branchNameTokens is { Count: > 0 })
        {
            allItems = allItems.Where(x => branchNameTokens.Any(t =>
                x.BranchName.Contains(t, StringComparison.OrdinalIgnoreCase))).ToList();
        }

        var kpis = new InventoryKpiSummaryDto(
            TotalSkus: allItems.Select(x => x.ProductId).Distinct().Count(),
            TotalValue: allItems.Sum(x => x.TotalValue),
            LowStockCount: allItems.Count(x => x.Status == "LOW_STOCK"),
            OutOfStockCount: allItems.Count(x => x.Status == "OUT_OF_STOCK"),
            ExpiryWarningCount: allItems.Count(x =>
                x.ExpiredQty > 0 ||
                x.Batches.Any(b => b.DaysLeft.HasValue && b.DaysLeft.Value <= 30 && b.QuantityOnHand > 0)),
            TotalOnOrder: allItems.Sum(x => x.OnOrderQty)
        );

        if (!string.IsNullOrWhiteSpace(query.Status) && !query.Status.Equals("ALL", StringComparison.OrdinalIgnoreCase))
        {
            allItems = allItems.Where(x => x.Status.Equals(query.Status, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        // Giữ toàn bộ sản phẩm theo chi nhánh, kể cả chưa có tồn (PhysicalQty = 0).
        allItems = allItems
            .OrderBy(x => x.BranchName)
            .ThenBy(x => x.ProductName)
            .ToList();

        var totalItems = allItems.Count;
        var pagedItems = allItems
            .Skip((query.PageIndex - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToList();

        return new InventoryPagedResultDto(
            Items: pagedItems,
            TotalCount: totalItems,
            PageIndex: query.PageIndex,
            PageSize: query.PageSize,
            KpiSummary: kpis
        );
    }

    public async Task<IReadOnlyList<InventoryBatchSummaryDto>> GetProductBatchesAsync(
        string tenantId,
        Guid branchId,
        Guid productId,
        CancellationToken cancellationToken = default)
    {
        var now = BranchStockAvailability.StoreToday;
        var nearExpiryThreshold = await _appContext.Products.AsNoTracking()
            .Where(p => p.TenantId == tenantId && p.Id == productId && !p.IsDeleted)
            .Select(p => p.NearExpiryThresholdDays)
            .FirstOrDefaultAsync(cancellationToken) ?? 30;

        // Chỉ lấy các lô còn tồn (QuantityOnHand > 0) trực tiếp từ BranchStocks.
        var batchStocks = await _appContext.BranchStocks.AsNoTracking()
            .Where(stock =>
                stock.TenantId == tenantId &&
                stock.BranchId == branchId &&
                stock.ProductId == productId &&
                !stock.IsDeleted &&
                stock.QuantityOnHand > 0m)
            .OrderBy(stock => stock.ExpiryDate ?? DateTime.MaxValue)
            .ThenBy(stock => stock.CreatedAt)
            .ToListAsync(cancellationToken);

        return batchStocks.Select(stock => MapBranchStockToBatchSummary(stock, now, 0m, nearExpiryThreshold)).ToList();
    }

    private static InventoryBatchSummaryDto MapBranchStockToBatchSummary(
        BranchStock stock,
        DateTime now,
        decimal packageWeight,
        int nearExpiryThreshold = 30)
    {
        var days = stock.ExpiryDate.HasValue
            ? (stock.ExpiryDate.Value.Date - now).Days
            : (int?)null;
        var warningDays = Math.Max(1, nearExpiryThreshold);
        var criticalDays = Math.Min(3, warningDays);
        var status = days switch
        {
            < 0 => "Expired",
            var d when d <= criticalDays => "Critical",
            var d when d <= warningDays => "Warning",
            null => "NoExpiry",
            _ => "Normal"
        };
        var availableQty = BranchStockAvailability.GetSellableAvailable(stock, now, packageWeight);
        var isFefoEffective = status != "Expired" && FefoDiscountWindow.IsEffective(stock, DateTime.UtcNow);

        return new InventoryBatchSummaryDto(
            stock.Id,
            string.IsNullOrWhiteSpace(stock.BatchCode) ? "—" : stock.BatchCode,
            null,
            stock.ExpiryDate,
            days,
            stock.QuantityOnHand,
            0m,
            availableQty,
            status,
            isFefoEffective ? stock.FefoDiscountPercent : 0m,
            isFefoEffective
        );
    }
}
