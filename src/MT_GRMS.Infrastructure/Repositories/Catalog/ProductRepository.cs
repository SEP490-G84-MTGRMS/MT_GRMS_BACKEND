using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Catalog;
using MT_GRMS.Application.Catalog.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public class ProductRepository : GenericRepository<Product>, IProductRepository
{
    private readonly ITenantContext? _tenantContext;

    public ProductRepository(AppDbContext context, ITenantContext? tenantContext = null) : base(context)
    {
        _tenantContext = tenantContext;
    }

    public async Task<(IReadOnlyList<Product> Items, int TotalCount)> GetPagedListAsync(
        ProductQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        var query = _dbSet
            .AsNoTracking()
            .Include(p => p.Category)
            .Include(p => p.Units)
            .Include(p => p.Components)
                .ThenInclude(c => c.ComponentProduct)
            .Where(p => !p.IsDeleted);

        query = ApplyFilters(query, filter);

        var totalCount = await query.CountAsync(cancellationToken);

        var pageIndex = Math.Max(1, filter.PageIndex);
        var pageSize = Math.Clamp(filter.PageSize, 1, 100);

        var items = await ApplySorting(query, filter.SortBy, filter.SortDir)
            .ThenBy(p => p.Name)
            .Skip((pageIndex - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    private static IQueryable<Product> ApplyFilters(IQueryable<Product> query, ProductQueryFilter filter)
    {
        // 1. Lọc theo chi nhánh
        if (filter.BranchId.HasValue && filter.BranchId.Value != Guid.Empty)
        {
            var branchId = filter.BranchId.Value;
            query = query.Where(p => p.BranchId == branchId);
        }

        // 2. Tìm kiếm nhanh theo Tên / Mã hàng / Mã vạch (cả ĐVT quy đổi)
        if (!string.IsNullOrWhiteSpace(filter.SearchTerm))
        {
            var term = filter.SearchTerm.Trim().ToLower();
            query = query.Where(p =>
                p.Name.ToLower().Contains(term) ||
                p.ProductCode.ToLower().Contains(term) ||
                (p.Barcode != null && p.Barcode.ToLower().Contains(term)) ||
                p.Units.Any(u => !u.IsDeleted && u.Barcode != null && u.Barcode.ToLower().Contains(term)));
        }

        // 3. Lọc theo danh sách chip (SKU, Tên, Barcode)
        var skuTerms = CleanTerms(filter.Skus);
        if (skuTerms.Count > 0)
            query = WhereAnyContains(query, p => p.ProductCode, skuTerms);

        var nameTerms = CleanTerms(filter.Names);
        if (nameTerms.Count > 0)
            query = WhereAnyContains(query, p => p.Name, nameTerms);

        var barcodeTerms = CleanTerms(filter.Barcodes);
        if (barcodeTerms.Count > 0)
            query = WhereAnyBarcodeContains(query, barcodeTerms);

        // 4. Lọc theo nhóm hàng
        var categoryIds = filter.CategoryIds?.Where(id => id != Guid.Empty).ToList();
        if (categoryIds is { Count: > 0 })
            query = query.Where(p => categoryIds.Contains(p.CategoryId));
        else if (filter.CategoryId.HasValue)
            query = query.Where(p => p.CategoryId == filter.CategoryId.Value);

        // 5. Lọc theo trạng thái
        if (!string.IsNullOrWhiteSpace(filter.Status))
        {
            var rawStatus = filter.Status.Trim();
            if (rawStatus.Equals("Discontinued", StringComparison.OrdinalIgnoreCase))
                rawStatus = nameof(ProductStatus.Inactive);

            if (Enum.TryParse<ProductStatus>(rawStatus, true, out var prodStatus))
                query = query.Where(p => p.Status == prodStatus);
        }

        return query;
    }

    private static IOrderedQueryable<Product> ApplySorting(IQueryable<Product> query, string? sortBy, string? sortDir)
    {
        var isDesc = string.Equals(sortDir, "desc", StringComparison.OrdinalIgnoreCase);

        return sortBy?.Trim().ToLowerInvariant() switch
        {
            "name" => OrderByDirection(query, p => p.Name, isDesc),
            "costprice" => OrderByDirection(query, p => p.CostPrice ?? 0m, isDesc),
            "sellingprice" => OrderByDirection(query, p => p.Units
                .Where(u => !u.IsDeleted && u.IsBaseUnit)
                .Select(u => u.Price)
                .FirstOrDefault(), isDesc),
            "status" => OrderByDirection(query, p => p.Status, isDesc),
            _ => OrderByDirection(query, p => p.ProductCode, isDesc),
        };
    }

    private static IOrderedQueryable<Product> OrderByDirection<TKey>(
        IQueryable<Product> query,
        Expression<Func<Product, TKey>> keySelector,
        bool isDesc)
        => isDesc ? query.OrderByDescending(keySelector) : query.OrderBy(keySelector);

    public async Task<Product?> GetByIdWithCategoryAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _dbSet
            .Include(p => p.Category)
            .Include(p => p.Units)
            .Include(p => p.Components)
                .ThenInclude(c => c.ComponentProduct)
            .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, cancellationToken);
    }

    public async Task<bool> ExistsByCodeAsync(string code, Guid? excludeId = null, Guid? branchId = null, CancellationToken cancellationToken = default)
    {
        var normalizedCode = code.Trim().ToUpper();
        var scopedBranchId = branchId.HasValue && branchId.Value != Guid.Empty ? branchId : null;
        return await _dbSet.AnyAsync(p =>
            !p.IsDeleted &&
            (!scopedBranchId.HasValue || p.BranchId == scopedBranchId.Value) &&
            p.ProductCode.ToUpper() == normalizedCode &&
            (!excludeId.HasValue || p.Id != excludeId.Value),
            cancellationToken);
    }

    public async Task<bool> ExistsByBarcodeAsync(string barcode, Guid? excludeId = null, Guid? branchId = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(barcode))
        {
            return false;
        }

        var normalizedBarcode = barcode.Trim();
        var scopedBranchId = branchId.HasValue && branchId.Value != Guid.Empty ? branchId : null;
        return await _dbSet.AnyAsync(p =>
            !p.IsDeleted &&
            (!scopedBranchId.HasValue || p.BranchId == scopedBranchId.Value) &&
            p.Barcode == normalizedBarcode &&
            (!excludeId.HasValue || p.Id != excludeId.Value),
            cancellationToken);
    }

    public async Task<bool> ExistsByUnitBarcodeAsync(string barcode, Guid? excludeProductId = null, Guid? branchId = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(barcode))
        {
            return false;
        }

        var normalizedBarcode = barcode.Trim();
        var scopedBranchId = branchId.HasValue && branchId.Value != Guid.Empty ? branchId : null;
        return await _context.ProductUnits.AnyAsync(u =>
            !u.IsDeleted &&
            u.Barcode == normalizedBarcode &&
            u.Product != null &&
            !u.Product.IsDeleted &&
            (!scopedBranchId.HasValue || u.Product.BranchId == scopedBranchId.Value) &&
            (!excludeProductId.HasValue || u.ProductId != excludeProductId.Value),
            cancellationToken);
    }

    public async Task<string?> GetMaxSequentialCodeAsync(string prefix, int totalLength, CancellationToken cancellationToken = default)
    {
        var normalizedPrefix = prefix.Trim().ToUpper();
        var tenantId = _tenantContext?.CurrentTenantId;
        var query = _dbSet
            .IgnoreQueryFilters()
            .Where(p => p.ProductCode.StartsWith(normalizedPrefix) &&
                        p.ProductCode.Length == totalLength);
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            query = query.Where(p => p.TenantId == tenantId);
        }
        return await query
            .OrderByDescending(p => p.ProductCode)
            .Select(p => p.ProductCode)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> HasOrdersAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        return await _context.OrderDetails.AnyAsync(od => od.ProductId == productId, cancellationToken);
    }

    public async Task<HashSet<Guid>> GetProductIdsWithOrdersAsync(IEnumerable<Guid> productIds, CancellationToken cancellationToken = default)
    {
        var idList = productIds.Distinct().ToList();
        if (!idList.Any()) return new HashSet<Guid>();

        var orderedIds = await _context.OrderDetails
            .Where(od => idList.Contains(od.ProductId))
            .Select(od => od.ProductId)
            .Distinct()
            .ToListAsync(cancellationToken);

        return orderedIds.ToHashSet();
    }

    public async Task DeleteWithUnitsAsync(Product product, CancellationToken cancellationToken = default)
    {
        product.IsDeleted = true;
        product.UpdatedAt = DateTime.UtcNow;
        _dbSet.Update(product);

        var units = await _context.ProductUnits
            .Where(u => u.ProductId == product.Id && !u.IsDeleted)
            .ToListAsync(cancellationToken);

        foreach (var unit in units)
        {
            unit.IsDeleted = true;
            unit.UpdatedAt = DateTime.UtcNow;
            _context.ProductUnits.Update(unit);
        }
    }

    public async Task<Dictionary<Guid, Product>> GetProductsByIdsAsync(
        IEnumerable<Guid> productIds,
        CancellationToken cancellationToken = default)
    {
        var ids = productIds.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, Product>();

        return await _dbSet
            .AsNoTracking()
            .Where(p => ids.Contains(p.Id) && !p.IsDeleted)
            .ToDictionaryAsync(p => p.Id, cancellationToken);
    }

    public async Task ReplaceProductComponentsAsync(
        Product product,
        IReadOnlyList<ProductComponent> newComponents,
        CancellationToken cancellationToken = default)
    {
        var existing = await _context.ProductComponents
            .Where(pc => pc.ParentProductId == product.Id)
            .ToListAsync(cancellationToken);

        if (existing.Count > 0)
        {
            _context.ProductComponents.RemoveRange(existing);
        }

        if (newComponents.Count > 0)
        {
            await _context.ProductComponents.AddRangeAsync(newComponents, cancellationToken);
        }

        product.Components = newComponents.ToList();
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

    private static IQueryable<Product> WhereAnyContains(
        IQueryable<Product> query,
        Expression<Func<Product, string>> selector,
        IReadOnlyList<string> terms)
    {
        if (terms.Count == 0) return query;
        var parameter = selector.Parameters[0];
        var source = Expression.Call(selector.Body, nameof(string.ToLower), Type.EmptyTypes);
        Expression? body = null;
        foreach (var term in terms)
        {
            var contains = Expression.Call(source, nameof(string.Contains), Type.EmptyTypes, Expression.Constant(term));
            body = body is null ? contains : Expression.OrElse(body, contains);
        }
        return query.Where(Expression.Lambda<Func<Product, bool>>(body!, parameter));
    }

    private static IQueryable<Product> WhereAnyBarcodeContains(
        IQueryable<Product> query,
        IReadOnlyList<string> terms)
    {
        if (terms.Count == 0) return query;
        var p = Expression.Parameter(typeof(Product), "p");
        var barcodeProp = Expression.Property(p, nameof(Product.Barcode));
        var notNull = Expression.NotEqual(barcodeProp, Expression.Constant(null, typeof(string)));
        var lowerBarcode = Expression.Call(barcodeProp, nameof(string.ToLower), Type.EmptyTypes);
        Expression? body = null;
        foreach (var term in terms)
        {
            var mainMatch = Expression.AndAlso(
                notNull,
                Expression.Call(lowerBarcode, nameof(string.Contains), Type.EmptyTypes, Expression.Constant(term)));

            // p.Units.Any(u => !u.IsDeleted && u.Barcode != null && u.Barcode.ToLower().Contains(term))
            Expression<Func<Product, bool>> unitExpr = prod =>
                prod.Units.Any(u => !u.IsDeleted && u.Barcode != null && u.Barcode.ToLower().Contains(term));
            var invoked = new ParameterReplacer(unitExpr.Parameters[0], p).Visit(unitExpr.Body)!;
            var either = Expression.OrElse(mainMatch, invoked);
            body = body is null ? either : Expression.OrElse(body, either);
        }
        return query.Where(Expression.Lambda<Func<Product, bool>>(body!, p));
    }

    public async Task AddInitialBranchStockAsync(BranchStock stock, CancellationToken cancellationToken = default)
    {
        await _context.BranchStocks.AddAsync(stock, cancellationToken);
    }

    public async Task<decimal> GetTotalOnHandStockAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        return await _context.BranchStocks
            .Where(bs => bs.ProductId == productId && !bs.IsDeleted && bs.QuantityOnHand > 0m)
            .SumAsync(bs => bs.QuantityOnHand, cancellationToken);
    }

    private sealed class ParameterReplacer(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
