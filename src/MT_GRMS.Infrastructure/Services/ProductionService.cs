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
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Services;

public class ProductionService : IProductionService
{
    private readonly AppDbContext _context;
    private readonly ITenantContext _tenantContext;

    public ProductionService(AppDbContext context, ITenantContext tenantContext)
    {
        _context = context;
        _tenantContext = tenantContext;
    }

    public async Task<PagedResult<ProductionOrderDto>> GetPagedAsync(
        ProductionOrderFilter filter,
        CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.CurrentTenantId ?? string.Empty;
        var effectiveBranchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, filter.BranchId);

        var query = _context.ProductionOrders
            .AsNoTracking()
            .Include(po => po.Product)
            .Include(po => po.Branch)
            .Include(po => po.Components)
            .Where(po => po.TenantId == tenantId && !po.IsDeleted);

        if (effectiveBranchId.HasValue && effectiveBranchId.Value != Guid.Empty)
        {
            query = query.Where(po => po.BranchId == effectiveBranchId.Value);
        }

        if (!string.IsNullOrWhiteSpace(filter.SearchTerm))
        {
            var term = filter.SearchTerm.Trim().ToLower();
            query = query.Where(po =>
                po.Code.ToLower().Contains(term) ||
                (po.Product != null && (
                    po.Product.Name.ToLower().Contains(term) ||
                    po.Product.ProductCode.ToLower().Contains(term))) ||
                (po.Branch != null && po.Branch.Name.ToLower().Contains(term)));
        }

        var pageIndex = Math.Max(1, filter.PageIndex);
        var pageSize = Math.Clamp(filter.PageSize, 1, 100);
        var totalItems = await query.CountAsync(cancellationToken);

        var orders = await query
            .OrderByDescending(po => po.CreatedAt)
            .Skip((pageIndex - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<ProductionOrderDto>
        {
            Items = orders.Select(MapToDto).ToList(),
            Page = pageIndex,
            PageSize = pageSize,
            TotalItems = totalItems
        };
    }

    public async Task<ProductionOrderDto> CreateAsync(
        CreateProductionOrderRequest request,
        CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.CurrentTenantId ?? string.Empty;
        if (request.ProductId == Guid.Empty)
        {
            throw new BusinessException("PRODUCT_REQUIRED", "Vui lòng chọn thành phẩm cần sản xuất.");
        }

        if (request.Quantity <= 0)
        {
            throw new BusinessException("INVALID_QUANTITY", "Số lượng sản xuất phải lớn hơn 0.");
        }

        var branchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, request.BranchId)
                       ?? request.BranchId;
        if (branchId == Guid.Empty)
        {
            throw new BusinessException("BRANCH_REQUIRED", "Vui lòng chọn chi nhánh thực hiện sản xuất.");
        }

        var branch = await _context.Branches
            .FirstOrDefaultAsync(b => b.Id == branchId && b.TenantId == tenantId && !b.IsDeleted, cancellationToken);
        if (branch == null)
        {
            throw new NotFoundException("Chi nhánh", branchId);
        }

        var product = await _context.Products
            .Include(p => p.Components)
                .ThenInclude(c => c.ComponentProduct)
            .FirstOrDefaultAsync(p => p.Id == request.ProductId && p.TenantId == tenantId && !p.IsDeleted, cancellationToken);
        if (product == null)
        {
            throw new NotFoundException("Thành phẩm", request.ProductId);
        }

        var requestedComponents = request.Components?
            .Where(c => c.ProductId != Guid.Empty && c.PerUnitQty > 0)
            .GroupBy(c => c.ProductId)
            .Select(g => new
            {
                ProductId = g.Key,
                PerUnitQty = g.Sum(x => x.PerUnitQty),
                FallbackCode = g.First().ProductCode,
                FallbackName = g.First().ProductName,
                FallbackUnit = g.First().BaseUnit,
                FallbackCost = g.First().CostPrice
            })
            .ToList();

        if (requestedComponents == null || requestedComponents.Count == 0)
        {
            requestedComponents = product.Components
                .Where(c => !c.IsDeleted && c.Quantity > 0)
                .Select(c => new
                {
                    ProductId = c.ComponentProductId,
                    PerUnitQty = c.Quantity,
                    FallbackCode = c.ComponentProduct?.ProductCode,
                    FallbackName = c.ComponentProduct?.Name,
                    FallbackUnit = c.ComponentProduct?.BaseUnit,
                    FallbackCost = c.ComponentProduct?.CostPrice
                })
                .ToList();
        }

        if (requestedComponents.Count == 0)
        {
            throw new BusinessException("BOM_REQUIRED", $"Thành phẩm '{product.Name}' chưa có định mức nguyên liệu.");
        }

        if (requestedComponents.Any(c => c.ProductId == product.Id))
        {
            throw new BusinessException("INVALID_BOM_CYCLE", "Thành phẩm không thể tự làm nguyên liệu của chính mình.");
        }

        var compIds = requestedComponents.Select(c => c.ProductId).Distinct().ToList();
        var compProducts = await _context.Products
            .Where(p => compIds.Contains(p.Id) && p.TenantId == tenantId && !p.IsDeleted)
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        foreach (var compId in compIds)
        {
            if (!compProducts.ContainsKey(compId))
            {
                throw new NotFoundException("Nguyên liệu", compId);
            }
        }

        var useTransaction = _context.Database.IsRelational();
        await using var transaction = useTransaction
            ? await _context.Database.BeginTransactionAsync(cancellationToken)
            : null;

        var now = DateTime.UtcNow;
        var todayUtc = now.Date;
        var allProductIds = compIds.Append(product.Id).Distinct().ToList();

        var stocks = await _context.BranchStocks
            .Where(bs => bs.TenantId == tenantId && bs.BranchId == branchId && allProductIds.Contains(bs.ProductId) && !bs.IsDeleted)
            .ToListAsync(cancellationToken);

        var orderComponents = new List<ProductionOrderComponent>();
        decimal totalCost = 0m;

        foreach (var comp in requestedComponents)
        {
            var compProd = compProducts[comp.ProductId];
            var requiredQty = Math.Round(comp.PerUnitQty * request.Quantity, 3);

            var sellableLots = stocks
                .Where(bs => bs.ProductId == comp.ProductId
                             && !string.Equals(bs.Status, "Locked", StringComparison.OrdinalIgnoreCase)
                             && (!bs.ExpiryDate.HasValue || bs.ExpiryDate.Value.Date >= todayUtc)
                             && (bs.QuantityOnHand - bs.QuantityReserved - bs.QuantityQuarantined) > 0)
                .OrderBy(bs => bs.ExpiryDate.HasValue ? 0 : 1)
                .ThenBy(bs => bs.ExpiryDate)
                .ThenBy(bs => bs.CreatedAt)
                .ToList();

            var stockBefore = sellableLots.Sum(bs => Math.Max(0, bs.QuantityOnHand - bs.QuantityReserved - bs.QuantityQuarantined));
            if (stockBefore + 0.0001m < requiredQty)
            {
                throw new BusinessException(
                    "INSUFFICIENT_COMPONENT_STOCK",
                    $"Nguyên liệu '{compProd.Name}' tại {branch.Name} chỉ còn {stockBefore:0.###} {compProd.BaseUnit}, cần {requiredQty:0.###}.");
            }

            var remaining = requiredQty;
            decimal deductedCost = 0m;

            foreach (var lot in sellableLots)
            {
                if (remaining <= 0) break;
                var avail = Math.Max(0, lot.QuantityOnHand - lot.QuantityReserved - lot.QuantityQuarantined);
                var take = Math.Min(avail, remaining);
                if (take <= 0) continue;

                var lotCost = lot.LandedCostPerUnit > 0
                    ? lot.LandedCostPerUnit
                    : (compProd.CostPrice ?? comp.FallbackCost ?? 0m);

                lot.QuantityOnHand -= take;
                lot.UpdatedAt = now;
                remaining -= take;
                deductedCost += take * lotCost;
            }

            var unitCostSnapshot = requiredQty > 0
                ? Math.Round(deductedCost / requiredQty, 4)
                : (compProd.CostPrice ?? comp.FallbackCost ?? 0m);
            totalCost += Math.Round(deductedCost, 2);

            orderComponents.Add(new ProductionOrderComponent
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ComponentProductId = compProd.Id,
                ProductCodeSnapshot = compProd.ProductCode,
                ProductNameSnapshot = compProd.Name,
                BaseUnitSnapshot = compProd.BaseUnit,
                PerUnitQty = comp.PerUnitQty,
                RequiredQty = requiredQty,
                StockBefore = Math.Round(stockBefore, 3),
                StockAfter = Math.Round(Math.Max(0, stockBefore - requiredQty), 3),
                UnitCostSnapshot = unitCostSnapshot,
                CreatedAt = now
            });
        }

        var producedStocks = stocks.Where(bs => bs.ProductId == product.Id).ToList();
        var productStockBefore = producedStocks.Sum(bs => Math.Max(0, bs.QuantityOnHand));
        var productStockAfter = Math.Round(productStockBefore + request.Quantity, 3);
        var producedUnitCost = request.Quantity > 0 ? Math.Round(totalCost / request.Quantity, 4) : 0m;

        var targetStock = producedStocks
            .OrderBy(bs => string.IsNullOrWhiteSpace(bs.BatchCode) ? 0 : 1)
            .ThenBy(bs => bs.CreatedAt)
            .FirstOrDefault();

        if (targetStock != null)
        {
            var prevQty = Math.Max(0, targetStock.QuantityOnHand);
            var nextQty = prevQty + request.Quantity;
            targetStock.LandedCostPerUnit = nextQty > 0
                ? Math.Round(((prevQty * targetStock.LandedCostPerUnit) + totalCost) / nextQty, 4)
                : producedUnitCost;
            targetStock.QuantityOnHand = nextQty;
            targetStock.UpdatedAt = now;
        }
        else
        {
            await _context.BranchStocks.AddAsync(new BranchStock
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                BranchId = branch.Id,
                ProductId = product.Id,
                QuantityOnHand = request.Quantity,
                QuantityReserved = 0,
                LandedCostPerUnit = producedUnitCost,
                Status = "Active",
                CreatedAt = now
            }, cancellationToken);
        }

        if (producedUnitCost > 0)
        {
            product.CostPrice = Math.Round(producedUnitCost, 2);
            product.UpdatedAt = now;
        }

        var branchProductExists = await _context.BranchProducts
            .AnyAsync(bp => bp.TenantId == tenantId && bp.BranchId == branch.Id && bp.ProductId == product.Id && !bp.IsDeleted, cancellationToken);
        if (!branchProductExists)
        {
            await _context.BranchProducts.AddAsync(new BranchProduct
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                BranchId = branch.Id,
                ProductId = product.Id,
                Status = "Active",
                CreatedAt = now
            }, cancellationToken);
        }

        var datePart = BusinessDateResolver.ToLocal(now).ToString("yyyyMMdd");
        var prefix = $"SX-{datePart}-";
        var countToday = await _context.ProductionOrders
            .CountAsync(po => po.TenantId == tenantId && po.Code.StartsWith(prefix), cancellationToken);

        var createdBy = !string.IsNullOrWhiteSpace(_tenantContext.CurrentUserName)
            ? _tenantContext.CurrentUserName!
            : "Chủ cửa hàng";

        var productionOrder = new ProductionOrder
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Code = $"{prefix}{(countToday + 1):D3}",
            ProductId = product.Id,
            BranchId = branch.Id,
            Quantity = Math.Round(request.Quantity, 3),
            ProductStockBefore = Math.Round(productStockBefore, 3),
            ProductStockAfter = productStockAfter,
            TotalCost = Math.Round(totalCost, 2),
            Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
            Status = "Completed",
            CreatedByName = createdBy,
            Product = product,
            Branch = branch,
            CreatedAt = now
        };

        foreach (var comp in orderComponents)
        {
            comp.ProductionOrderId = productionOrder.Id;
            productionOrder.Components.Add(comp);
        }

        await _context.ProductionOrders.AddAsync(productionOrder, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);

        if (transaction != null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return MapToDto(productionOrder);
    }

    private static ProductionOrderDto MapToDto(ProductionOrder po)
    {
        return new ProductionOrderDto
        {
            Id = po.Id,
            Code = po.Code,
            ProductId = po.ProductId,
            ProductCode = po.Product?.ProductCode ?? string.Empty,
            ProductName = po.Product?.Name ?? string.Empty,
            BaseUnit = po.Product?.BaseUnit ?? "Cái",
            BranchId = po.BranchId,
            BranchName = po.Branch?.Name ?? string.Empty,
            Quantity = po.Quantity,
            ProductStockBefore = po.ProductStockBefore,
            ProductStockAfter = po.ProductStockAfter,
            TotalCost = po.TotalCost,
            Note = po.Note,
            Status = po.Status,
            CreatedBy = po.CreatedByName,
            CreatedAt = po.CreatedAt,
            Components = po.Components
                .Where(c => !c.IsDeleted)
                .Select(c => new ProductionComponentUsageDto
                {
                    ProductId = c.ComponentProductId,
                    ProductCode = c.ProductCodeSnapshot,
                    ProductName = c.ProductNameSnapshot,
                    BaseUnit = c.BaseUnitSnapshot,
                    PerUnitQty = c.PerUnitQty,
                    RequiredQty = c.RequiredQty,
                    StockBefore = c.StockBefore,
                    StockAfter = c.StockAfter,
                    CostPrice = c.UnitCostSnapshot
                })
                .ToList()
        };
    }
}
