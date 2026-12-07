using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Productions;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

/// <summary>
/// Triển khai <see cref="IProductionRepository"/> bằng EF Core (<see cref="AppDbContext"/>).
/// </summary>
public class ProductionRepository : IProductionRepository
{
    private readonly AppDbContext _context;

    public ProductionRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<PagedResult<ProductionOrder>> GetPagedOrdersAsync(
        string tenantId,
        Guid? branchId,
        string? searchTerm,
        int pageIndex,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        IQueryable<ProductionOrder> query = _context.ProductionOrders
            .AsNoTracking()
            .Include(po => po.Product)
            .Include(po => po.Branch)
            .Include(po => po.Components)
            .Where(po => po.TenantId == tenantId && !po.IsDeleted);

        if (branchId.HasValue && branchId.Value != Guid.Empty)
        {
            query = query.Where(po => po.BranchId == branchId.Value);
        }

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            string term = searchTerm.Trim().ToLower();
            query = query.Where(po =>
                po.Code.ToLower().Contains(term) ||
                (po.Product != null && (
                    po.Product.Name.ToLower().Contains(term) ||
                    po.Product.ProductCode.ToLower().Contains(term))) ||
                (po.Branch != null && po.Branch.Name.ToLower().Contains(term)));
        }

        int totalItems = await query.CountAsync(cancellationToken);
        List<ProductionOrder> items = await query
            .OrderByDescending(po => po.CreatedAt)
            .Skip((pageIndex - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<ProductionOrder>
        {
            Items = items,
            Page = pageIndex,
            PageSize = pageSize,
            TotalItems = totalItems
        };
    }

    public async Task<ProductionOrder?> GetOrderByIdAsync(
        string tenantId,
        Guid id,
        Guid? effectiveBranchId,
        CancellationToken cancellationToken = default)
    {
        IQueryable<ProductionOrder> query = _context.ProductionOrders
            .Include(po => po.Product)
            .Include(po => po.Branch)
            .Include(po => po.Components)
            .Where(po => po.Id == id && po.TenantId == tenantId && !po.IsDeleted);

        if (effectiveBranchId.HasValue && effectiveBranchId.Value != Guid.Empty)
        {
            query = query.Where(po => po.BranchId == effectiveBranchId.Value);
        }

        return await query.FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<Branch?> GetBranchByIdAsync(
        string tenantId,
        Guid branchId,
        CancellationToken cancellationToken = default)
    {
        return await _context.Branches
            .FirstOrDefaultAsync(b => b.Id == branchId && b.TenantId == tenantId && !b.IsDeleted, cancellationToken);
    }

    public async Task<Product?> GetProductWithComponentsAsync(
        string tenantId,
        Guid productId,
        CancellationToken cancellationToken = default)
    {
        return await _context.Products
            .Include(p => p.Components)
                .ThenInclude(c => c.ComponentProduct)
            .FirstOrDefaultAsync(p => p.Id == productId && p.TenantId == tenantId && !p.IsDeleted, cancellationToken);
    }

    public async Task<Dictionary<Guid, Product>> GetProductsByIdsAsync(
        string tenantId,
        List<Guid> productIds,
        CancellationToken cancellationToken = default)
    {
        return await _context.Products
            .Where(p => productIds.Contains(p.Id) && p.TenantId == tenantId && !p.IsDeleted)
            .ToDictionaryAsync(p => p.Id, cancellationToken);
    }

    public async Task<List<BranchStock>> GetBranchStocksAsync(
        string tenantId,
        Guid branchId,
        List<Guid> productIds,
        CancellationToken cancellationToken = default)
    {
        return await _context.BranchStocks
            .Where(bs => bs.TenantId == tenantId && bs.BranchId == branchId && productIds.Contains(bs.ProductId) && !bs.IsDeleted)
            .ToListAsync(cancellationToken);
    }

    public async Task AddBranchStockAsync(
        BranchStock stock,
        CancellationToken cancellationToken = default)
    {
        await _context.BranchStocks.AddAsync(stock, cancellationToken);
    }

    public async Task<List<string>> GetOrderCodesByPrefixAsync(
        string tenantId,
        string codePrefix,
        CancellationToken cancellationToken = default)
    {
        return await _context.ProductionOrders
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(po => po.TenantId == tenantId && po.Code.StartsWith(codePrefix))
            .Select(po => po.Code)
            .ToListAsync(cancellationToken);
    }

    public async Task AddOrderAsync(
        ProductionOrder order,
        CancellationToken cancellationToken = default)
    {
        await _context.ProductionOrders.AddAsync(order, cancellationToken);
    }
}
