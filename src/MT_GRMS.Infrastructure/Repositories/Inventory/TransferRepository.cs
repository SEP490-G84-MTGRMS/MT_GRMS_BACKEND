using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Transfers;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

/// <summary>EF Core repository for minimal 2-table Transfers with PostgreSQL FOR UPDATE row locking.</summary>
public sealed class TransferRepository(AppDbContext context) : ITransferRepository
{
    /// <inheritdoc />
    public async Task<(IReadOnlyList<Transfer> Items, int TotalItems)> GetPagedAsync(
        string tenantId,
        Guid? restrictToBranchId,
        TransferFilterParams filter,
        CancellationToken ct = default)
    {
        var query = BuildFilteredQuery(tenantId, restrictToBranchId, filter);
        var totalItems = await query.CountAsync(ct);
        var page = Math.Max(filter.Page, 1);
        var pageSize = Math.Clamp(filter.PageSize, 1, 100);

        var items = await query
            .OrderByDescending(x => x.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return (items, totalItems);
    }

    /// <inheritdoc />
    public Task<Transfer?> GetByIdWithDetailsNoTrackingAsync(string tenantId, Guid id, CancellationToken ct = default)
        => context.Transfers
            .AsNoTracking()
            .Include(t => t.Details.Where(d => !d.IsDeleted))
            .FirstOrDefaultAsync(t => t.TenantId == tenantId && t.Id == id && !t.IsDeleted, ct);

    /// <inheritdoc />
    public async Task<Transfer?> GetTransferForUpdateAsync(string tenantId, Guid id, CancellationToken ct = default)
    {
        Transfer? locked;
        if (context.Database.IsNpgsql())
        {
            locked = await context.Transfers
                .FromSqlInterpolated($@"
                    SELECT * FROM ""Transfers""
                    WHERE ""TransferID"" = {id}
                      AND ""TenantId"" = {tenantId}
                      AND NOT ""IsDeleted""
                    FOR UPDATE")
                .FirstOrDefaultAsync(ct);
        }
        else
        {
            locked = await context.Transfers
                .FirstOrDefaultAsync(t => t.Id == id && t.TenantId == tenantId && !t.IsDeleted, ct);
        }

        if (locked == null)
        {
            return null;
        }

        await context.Entry(locked)
            .Collection(t => t.Details)
            .Query()
            .Where(d => !d.IsDeleted)
            .LoadAsync(ct);

        return locked;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<BranchStock>> GetBranchStocksByIdsForUpdateOrderedAsync(
        string tenantId,
        IReadOnlyCollection<Guid> branchStockIds,
        CancellationToken ct = default)
    {
        if (branchStockIds.Count == 0)
        {
            return [];
        }

        var idArray = branchStockIds.Distinct().ToArray();
        if (context.Database.IsNpgsql())
        {
            return await context.BranchStocks
                .FromSqlInterpolated($@"
                    SELECT * FROM ""BranchStocks""
                    WHERE ""TenantId"" = {tenantId}
                      AND ""Id"" = ANY({idArray})
                      AND NOT ""IsDeleted""
                    ORDER BY ""BranchId"" ASC, ""ProductId"" ASC, ""ExpiryDate"" ASC NULLS LAST, ""CreatedAt"" ASC, ""Id"" ASC
                    FOR UPDATE")
                .ToListAsync(ct);
        }

        return await context.BranchStocks
            .Where(s => s.TenantId == tenantId && idArray.Contains(s.Id) && !s.IsDeleted)
            .OrderBy(s => s.BranchId)
            .ThenBy(s => s.ProductId)
            .ThenBy(s => s.ExpiryDate ?? DateTime.MaxValue)
            .ThenBy(s => s.CreatedAt)
            .ThenBy(s => s.Id)
            .ToListAsync(ct);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<BranchStock>> GetBranchStocksForUpdateAsync(
        string tenantId,
        Guid branchId,
        Guid productId,
        CancellationToken ct = default)
    {
        if (context.Database.IsNpgsql())
        {
            return await context.BranchStocks
                .FromSqlInterpolated($@"
                    SELECT * FROM ""BranchStocks""
                    WHERE ""TenantId"" = {tenantId}
                      AND ""BranchId"" = {branchId}
                      AND ""ProductId"" = {productId}
                      AND NOT ""IsDeleted""
                    ORDER BY ""ExpiryDate"" ASC NULLS LAST, ""CreatedAt"" ASC, ""Id"" ASC
                    FOR UPDATE")
                .ToListAsync(ct);
        }

        return await context.BranchStocks
            .Where(s => s.TenantId == tenantId && s.BranchId == branchId && s.ProductId == productId && !s.IsDeleted)
            .OrderBy(s => s.ExpiryDate ?? DateTime.MaxValue)
            .ThenBy(s => s.CreatedAt)
            .ThenBy(s => s.Id)
            .ToListAsync(ct);
    }

    /// <inheritdoc />
    public async Task<Product?> GetProductForUpdateAsync(string tenantId, Guid productId, CancellationToken ct = default)
    {
        if (context.Database.IsNpgsql())
        {
            return await context.Products
                .FromSqlInterpolated($@"
                    SELECT * FROM ""Products""
                    WHERE ""ProductID"" = {productId}
                      AND ""TenantID"" = {tenantId}
                      AND NOT ""IsDeleted""
                    FOR UPDATE")
                .FirstOrDefaultAsync(ct);
        }

        return await context.Products
            .FirstOrDefaultAsync(p => p.Id == productId && p.TenantId == tenantId && !p.IsDeleted, ct);
    }

    /// <inheritdoc />
    public async Task<Dictionary<Guid, Product>> GetProductsWithUnitsNoTrackingAsync(
        string tenantId,
        IReadOnlyCollection<Guid> productIds,
        CancellationToken ct = default)
    {
        if (productIds.Count == 0)
        {
            return new Dictionary<Guid, Product>();
        }

        var idList = productIds.Distinct().ToList();
        return await context.Products
            .AsNoTracking()
            .Include(p => p.Units.Where(u => !u.IsDeleted))
            .Where(p => p.TenantId == tenantId && idList.Contains(p.Id) && !p.IsDeleted)
            .ToDictionaryAsync(p => p.Id, ct);
    }

    /// <inheritdoc />
    public async Task<Product?> FindDestinationProductAsync(
        string tenantId,
        Guid toBranchId,
        string? barcode,
        string productCode,
        CancellationToken ct = default)
    {
        var baseQuery = context.Products
            .AsNoTracking()
            .Where(p => p.TenantId == tenantId && p.BranchId == toBranchId && !p.IsDeleted);

        if (!string.IsNullOrWhiteSpace(barcode))
        {
            var normalizedBarcode = barcode.Trim().ToLowerInvariant();
            var byBarcode = await baseQuery
                .FirstOrDefaultAsync(
                    p => p.Barcode != null && p.Barcode.ToLower() == normalizedBarcode,
                    ct);
            if (byBarcode != null)
            {
                return byBarcode;
            }
        }

        var normalizedCode = productCode.Trim().ToLowerInvariant();
        return await baseQuery
            .FirstOrDefaultAsync(p => p.ProductCode.ToLower() == normalizedCode, ct);
    }

    /// <inheritdoc />
    public async Task<decimal> GetTotalStockQuantityByProductAsync(
        string tenantId,
        Guid branchId,
        Guid productId,
        CancellationToken ct = default)
        => await context.BranchStocks
            .AsNoTracking()
            .Where(s => s.TenantId == tenantId && s.BranchId == branchId && s.ProductId == productId && !s.IsDeleted)
            .SumAsync(s => (decimal?)s.QuantityOnHand, ct) ?? 0m;

    /// <inheritdoc />
    public async Task<IReadOnlyList<BranchStock>> GetSellableStocksWithProductAsync(
        string tenantId,
        Guid branchId,
        CancellationToken ct = default)
        => await context.BranchStocks
            .AsNoTracking()
            .Include(s => s.Product)
            .Where(s =>
                s.TenantId == tenantId
                && s.BranchId == branchId
                && !s.IsDeleted
                && s.QuantityOnHand > 0m
                && s.Product != null
                && !s.Product.IsDeleted
                && s.Product.BranchId == branchId
                && s.Product.Status == ProductStatus.Active)
            .OrderBy(s => s.ExpiryDate ?? DateTime.MaxValue)
            .ThenBy(s => s.CreatedAt)
            .ToListAsync(ct);

    /// <inheritdoc />
    public async Task<Dictionary<Guid, BranchStock>> GetStocksWithProductsForProjectionAsync(
        string tenantId,
        IReadOnlyCollection<Guid> branchStockIds,
        CancellationToken ct = default)
    {
        if (branchStockIds.Count == 0)
        {
            return new Dictionary<Guid, BranchStock>();
        }

        var idList = branchStockIds.Distinct().ToList();
        return await context.BranchStocks
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(s => s.Product)
            .Where(s => s.TenantId == tenantId && idList.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, ct);
    }

    /// <inheritdoc />
    public Task<int> CountByCodePrefixAsync(string tenantId, string prefix, CancellationToken ct = default)
        => context.Transfers
            .IgnoreQueryFilters()
            .CountAsync(t => t.TenantId == tenantId && t.TransferCode.StartsWith(prefix), ct);

    /// <inheritdoc />
    public async Task AddProductAsync(Product product, CancellationToken ct = default)
        => await context.Products.AddAsync(product, ct);

    private IQueryable<Transfer> BuildFilteredQuery(
        string tenantId,
        Guid? restrictToBranchId,
        TransferFilterParams filter)
    {
        var query = context.Transfers
            .AsNoTracking()
            .Include(t => t.Details.Where(d => !d.IsDeleted))
            .Where(x => !x.IsDeleted && x.TenantId == tenantId)
            .AsQueryable();

        if (restrictToBranchId.HasValue)
        {
            var branchId = restrictToBranchId.Value;
            query = query.Where(x => x.FromBranchId == branchId || x.ToBranchId == branchId);
        }

        if (filter.FromBranchId.HasValue)
        {
            query = query.Where(x => x.FromBranchId == filter.FromBranchId.Value);
        }

        if (filter.ToBranchId.HasValue)
        {
            query = query.Where(x => x.ToBranchId == filter.ToBranchId.Value);
        }

        var statuses = filter.Statuses is { Count: > 0 }
            ? filter.Statuses
            : filter.Status.HasValue
                ? [filter.Status.Value]
                : null;
        if (statuses is not null)
        {
            query = query.Where(x => statuses.Contains(x.Status));
        }

        query = ApplyDateAndSearchFilters(query, filter);
        return ApplyReceiveStatusFilter(query, filter.ReceiveStatus);
    }

    private IQueryable<Transfer> ApplyDateAndSearchFilters(IQueryable<Transfer> query, TransferFilterParams filter)
    {
        var receiveDate = string.Equals(filter.DateField, "receive", StringComparison.OrdinalIgnoreCase);
        var vnOffset = TimeSpan.FromHours(7);
        if (filter.FromDate.HasValue)
        {
            var rawFrom = filter.FromDate.Value;
            var fromDate = rawFrom.Kind switch
            {
                DateTimeKind.Utc => rawFrom,
                DateTimeKind.Local => rawFrom.ToUniversalTime(),
                _ => new DateTimeOffset(rawFrom, vnOffset).UtcDateTime
            };
            query = receiveDate
                ? query.Where(x => x.CompletedAt >= fromDate)
                : query.Where(x => (x.DispatchedAt ?? x.CreatedAt) >= fromDate);
        }

        if (filter.ToDate.HasValue)
        {
            var rawTo = filter.ToDate.Value;
            DateTime toExclusive;
            if (rawTo.Kind == DateTimeKind.Unspecified)
            {
                toExclusive = rawTo.TimeOfDay == TimeSpan.Zero
                    ? new DateTimeOffset(rawTo.Date.AddDays(1), vnOffset).UtcDateTime
                    : new DateTimeOffset(rawTo, vnOffset).UtcDateTime.AddTicks(10);
            }
            else
            {
                var utcVal = rawTo.Kind == DateTimeKind.Utc ? rawTo : rawTo.ToUniversalTime();
                var vnVal = utcVal + vnOffset;
                toExclusive = (vnVal.TimeOfDay == TimeSpan.Zero || rawTo.TimeOfDay == TimeSpan.Zero)
                    ? utcVal.AddDays(1)
                    : utcVal.AddTicks(10);
            }
            query = receiveDate
                ? query.Where(x => x.CompletedAt < toExclusive)
                : query.Where(x => (x.DispatchedAt ?? x.CreatedAt) < toExclusive);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var q = filter.Search.Trim();
            if (context.Database.IsNpgsql())
            {
                var pattern = $"%{q}%";
                query = query.Where(x =>
                    EF.Functions.ILike(x.TransferCode, pattern) ||
                    (x.Note != null && EF.Functions.ILike(x.Note, pattern)));
            }
            else
            {
                var lower = q.ToLower();
                query = query.Where(x =>
                    x.TransferCode.ToLower().Contains(lower) ||
                    (x.Note != null && x.Note.ToLower().Contains(lower)));
            }
        }

        return query;
    }

    public async Task<Dictionary<Guid, string>?> GetBranchNamesByIdsAsync(
        string tenantId,
        IReadOnlyCollection<Guid> branchIds,
        CancellationToken ct = default)
    {
        if (branchIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        return await context.Branches
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(b => b.TenantId == tenantId && branchIds.Contains(b.Id))
            .ToDictionaryAsync(b => b.Id, b => b.Name, ct);
    }

    private static IQueryable<Transfer> ApplyReceiveStatusFilter(IQueryable<Transfer> query, string? receiveStatus)
    {
        if (string.Equals(receiveStatus, "match", StringComparison.OrdinalIgnoreCase))
        {
            return query.Where(x =>
                x.Status == TransferStatus.Completed &&
                x.Details.All(d => d.IsDeleted || d.ReceivedQuantity == d.SentQuantity));
        }

        if (string.Equals(receiveStatus, "mismatch", StringComparison.OrdinalIgnoreCase))
        {
            return query.Where(x =>
                x.Status == TransferStatus.Completed &&
                x.Details.Any(d => !d.IsDeleted && d.ReceivedQuantity < d.SentQuantity));
        }

        return query;
    }
}
