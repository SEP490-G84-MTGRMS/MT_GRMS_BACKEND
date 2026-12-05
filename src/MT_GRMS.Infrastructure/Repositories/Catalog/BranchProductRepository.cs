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

public partial class BranchProductRepository : IBranchProductRepository
{
    private readonly AppDbContext _context;
    private readonly ITenantContext _tenantContext;

    public BranchProductRepository(AppDbContext context, ITenantContext tenantContext)
    {
        _context = context;
        _tenantContext = tenantContext;
    }

    /// <summary>
    /// Đơn vị nhập (cùng logic màn NCC): DeliveryUoM → đơn vị IsPurchaseUnit → BaseUnit.
    /// </summary>
    private static string ResolveInboundUnit(
        string? deliveryUoM,
        string? purchaseUnitName,
        string? baseUnitName)
        => InboundUnitResolver.Resolve(deliveryUoM, purchaseUnitName, baseUnitName, null).UnitName;

    private static (string Name, decimal Rate) ResolveInboundUnitAndRate(
        string? deliveryUoM,
        string? purchaseUnitName,
        string? baseUnitName,
        IEnumerable<(string UnitName, decimal ConversionRate, bool IsPurchaseUnit)>? units)
        => InboundUnitResolver.Resolve(deliveryUoM, purchaseUnitName, baseUnitName, units);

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
