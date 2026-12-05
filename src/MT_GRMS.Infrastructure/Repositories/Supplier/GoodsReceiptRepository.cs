using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.GoodsReceipts;
using MT_GRMS.Application.GoodsReceipts.Dtos;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public class GoodsReceiptRepository : IGoodsReceiptRepository
{
    private readonly AppDbContext _context;

    public GoodsReceiptRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<decimal> GetSupplierDebtAsync(string tenantId, Guid supplierId, CancellationToken cancellationToken = default)
    {
        return await _context.SupplierDebtHistories
            .Where(l => l.TenantId == tenantId && l.SupplierId == supplierId && l.Supplier != null
                && ((l.BranchId != null && l.BranchId == l.Supplier.BranchId)
                || (l.BranchId == null && l.GoodsReceipt != null && l.GoodsReceipt.BranchId == l.Supplier.BranchId)))
            .SumAsync(l => (decimal?)(l.Amount * l.Direction), cancellationToken) ?? 0m;
    }

    public async Task<PagedResult<GoodsReceiptDto>> GetPagedAsync(
        string tenantId,
        GoodsReceiptFilterQuery query,
        CancellationToken cancellationToken = default)
    {
        var dbQuery = _context.GoodsReceipts
            .Include(gr => gr.Supplier)
            .Include(gr => gr.Branch)
            .Include(gr => gr.ReceiverUser)
            .Include(gr => gr.ConfirmedByUser)
            .Include(gr => gr.RejectedByUser)
            .Include(gr => gr.Lines)
                .ThenInclude(l => l.Product!)
                    .ThenInclude(p => p.Units)
            .Where(gr => gr.TenantId == tenantId && !gr.IsDeleted)
            .AsNoTracking();

        if (query.BranchId.HasValue && query.BranchId.Value != Guid.Empty)
        {
            dbQuery = dbQuery.Where(gr => gr.BranchId == query.BranchId.Value);
        }

        if (query.SupplierId.HasValue && query.SupplierId.Value != Guid.Empty)
        {
            dbQuery = dbQuery.Where(gr => gr.SupplierId == query.SupplierId.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.Status) && !string.Equals(query.Status, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            var normalizedStatus = query.Status.Trim().ToUpperInvariant();
            dbQuery = dbQuery.Where(gr => gr.Status.ToUpper() == normalizedStatus);
        }

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim().ToLower();
            dbQuery = dbQuery.Where(gr =>
                gr.Code.ToLower().Contains(kw) ||
                (gr.InvoiceNo != null && gr.InvoiceNo.ToLower().Contains(kw)) ||
                (gr.Supplier != null && gr.Supplier.Name.ToLower().Contains(kw)));
        }

        if (query.FromDate.HasValue)
        {
            dbQuery = dbQuery.Where(gr => gr.ReceivedAtUtc >= query.FromDate.Value);
        }

        if (query.ToDate.HasValue)
        {
            var endExclusive = query.ToDate.Value.Date.AddDays(1);
            dbQuery = dbQuery.Where(gr => gr.ReceivedAtUtc < endExclusive);
        }

        if (query.IsTodayDelivery == true)
        {
            var localToday = BusinessDateResolver.ToLocal(DateTime.UtcNow).Date;
            var startUtc = BusinessDateResolver.ToUtc(localToday);
            var endUtc = BusinessDateResolver.ToUtc(localToday.AddDays(1));
            dbQuery = dbQuery.Where(gr => gr.ReceivedAtUtc >= startUtc && gr.ReceivedAtUtc < endUtc);
        }

        var totalItems = await dbQuery.CountAsync(cancellationToken);

        var pagedReceipts = await dbQuery
            .OrderByDescending(gr => gr.ReceivedAtUtc)
            .Skip((query.PageIndex - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        var dtos = pagedReceipts.Select(MapToDto).ToList();

        return new PagedResult<GoodsReceiptDto>
        {
            Items = dtos,
            TotalItems = totalItems,
            Page = query.PageIndex,
            PageSize = query.PageSize
        };
    }

    public async Task<GoodsReceipt?> GetByIdAsync(string tenantId, Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.GoodsReceipts
            .Include(gr => gr.Supplier)
            .Include(gr => gr.Branch)
            .Include(gr => gr.ReceiverUser)
            .Include(gr => gr.ConfirmedByUser)
            .Include(gr => gr.RejectedByUser)
            .Include(gr => gr.Lines)
                .ThenInclude(l => l.Product!)
                    .ThenInclude(p => p.Units)
            .FirstOrDefaultAsync(gr => gr.Id == id && gr.TenantId == tenantId && !gr.IsDeleted, cancellationToken);
    }

    public async Task<GoodsReceipt> AddAsync(GoodsReceipt goodsReceipt, CancellationToken cancellationToken = default)
    {
        await _context.GoodsReceipts.AddAsync(goodsReceipt, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);
        return goodsReceipt;
    }

    public async Task UpdateAsync(GoodsReceipt goodsReceipt, CancellationToken cancellationToken = default)
    {
        if (_context.Entry(goodsReceipt).State == EntityState.Detached)
        {
            _context.GoodsReceipts.Update(goodsReceipt);
        }
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task<string> GenerateCodeAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        var today = DateTime.UtcNow.ToString("yyyyMMdd");
        var prefix = $"GRN-{today}-";
        var countToday = await _context.GoodsReceipts
            .Where(gr => gr.TenantId == tenantId && gr.Code.StartsWith(prefix))
            .CountAsync(cancellationToken);

        return $"{prefix}{(countToday + 1):D3}";
    }

    public Task<Branch?> GetBranchByIdAsync(string tenantId, Guid branchId, CancellationToken cancellationToken = default)
        => _context.Branches.FirstOrDefaultAsync(
            b => b.Id == branchId && b.TenantId == tenantId && !b.IsDeleted,
            cancellationToken);

    public Task<BranchStock?> GetBranchStockByIdAsync(string tenantId, Guid branchId, Guid productId, Guid branchStockId, CancellationToken cancellationToken = default)
        => _context.BranchStocks.FirstOrDefaultAsync(bs => bs.Id == branchStockId && bs.TenantId == tenantId
            && bs.BranchId == branchId && bs.ProductId == productId && !bs.IsDeleted, cancellationToken);

    public Task<decimal> GetActivePackageWeightAsync(string tenantId, Guid branchStockId, CancellationToken cancellationToken = default)
        => Task.FromResult(0m);

    public async Task<BranchStock?> GetBranchStockByExpiryAsync(
        string tenantId,
        Guid branchId,
        Guid productId,
        DateTime? expiryDate,
        CancellationToken cancellationToken = default)
    {
        if (!expiryDate.HasValue)
        {
            var localNonBatch = _context.BranchStocks.Local.FirstOrDefault(bs =>
                bs.TenantId == tenantId &&
                bs.BranchId == branchId &&
                bs.ProductId == productId &&
                !bs.ExpiryDate.HasValue &&
                !bs.IsDeleted);
            if (localNonBatch != null) return localNonBatch;

            return await _context.BranchStocks
                .Where(bs =>
                    bs.TenantId == tenantId &&
                    bs.BranchId == branchId &&
                    bs.ProductId == productId &&
                    bs.ExpiryDate == null &&
                    !bs.IsDeleted)
                .OrderBy(bs => bs.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);
        }

        var targetDate = DateTime.SpecifyKind(expiryDate.Value.Date, DateTimeKind.Unspecified);
        var nextDate = targetDate.AddDays(1);
        var localBatch = _context.BranchStocks.Local.FirstOrDefault(bs =>
            bs.TenantId == tenantId &&
            bs.BranchId == branchId &&
            bs.ProductId == productId &&
            bs.ExpiryDate.HasValue &&
            bs.ExpiryDate.Value.Date == targetDate &&
            !bs.IsDeleted);
        if (localBatch != null) return localBatch;

        return await _context.BranchStocks
            .FirstOrDefaultAsync(bs =>
                bs.TenantId == tenantId &&
                bs.BranchId == branchId &&
                bs.ProductId == productId &&
                bs.ExpiryDate >= targetDate &&
                bs.ExpiryDate < nextDate &&
                !bs.IsDeleted, cancellationToken);
    }

    public async Task<BranchStock?> GetBranchStockAsync(
        string tenantId,
        Guid branchId,
        Guid productId,
        string? batchCode,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(batchCode))
        {
            return await GetBranchStockByExpiryAsync(tenantId, branchId, productId, null, cancellationToken);
        }

        var normalizedBatch = batchCode.Trim();
        var localBatch = _context.BranchStocks.Local.FirstOrDefault(bs =>
            bs.TenantId == tenantId &&
            bs.BranchId == branchId &&
            bs.ProductId == productId &&
            string.Equals(bs.BatchCode?.Trim(), normalizedBatch, StringComparison.OrdinalIgnoreCase) &&
            !bs.IsDeleted);
        if (localBatch != null) return localBatch;

        return await _context.BranchStocks
            .FirstOrDefaultAsync(bs =>
                bs.TenantId == tenantId &&
                bs.BranchId == branchId &&
                bs.ProductId == productId &&
                bs.BatchCode == normalizedBatch &&
                !bs.IsDeleted, cancellationToken);
    }

    public async Task AddBranchStockAsync(BranchStock stock, CancellationToken cancellationToken = default)
    {
        await _context.BranchStocks.AddAsync(stock, cancellationToken);
    }

    public Task EnsureActiveBranchProductAsync(
        string tenantId,
        Guid branchId,
        Product product,
        CancellationToken cancellationToken = default)
    {
        if (product.BranchId == Guid.Empty)
        {
            product.BranchId = branchId;
        }

        if (product.Status != Domain.Enums.ProductStatus.Active)
        {
            product.Status = Domain.Enums.ProductStatus.Active;
            product.UpdatedAt = DateTime.UtcNow;
        }

        return Task.CompletedTask;
    }

    public async Task<IReadOnlyDictionary<Guid, Product>> GetProductsByIdsAsync(
        IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken = default)
    {
        if (productIds == null || productIds.Count == 0)
        {
            return new Dictionary<Guid, Product>();
        }

        return await _context.Products
            .Include(p => p.Units)
            .Where(p => productIds.Contains(p.Id) && !p.IsDeleted)
            .ToDictionaryAsync(p => p.Id, cancellationToken);
    }

    public async Task<Product?> GetProductByIdAsync(string tenantId, Guid productId, CancellationToken cancellationToken = default)
    {
        return await _context.Products
            .Include(p => p.Units)
            .FirstOrDefaultAsync(p => p.Id == productId && p.TenantId == tenantId && !p.IsDeleted, cancellationToken);
    }

    public async Task<decimal> GetTotalProductStockAsync(string tenantId, Guid productId, CancellationToken cancellationToken = default)
    {
        return await _context.BranchStocks
            .Where(bs => bs.TenantId == tenantId && bs.ProductId == productId && !bs.IsDeleted)
            .SumAsync(bs => bs.QuantityOnHand, cancellationToken);
    }

    public async Task<Supplier?> GetSupplierByIdAsync(string tenantId, Guid supplierId, CancellationToken cancellationToken = default)
    {
        return await _context.Suppliers
            .FirstOrDefaultAsync(s => s.Id == supplierId && s.TenantId == tenantId && !s.IsDeleted, cancellationToken);
    }

    public async Task AddSupplierLedgerAsync(SupplierDebtHistory ledger, CancellationToken cancellationToken = default)
    {
        await _context.SupplierDebtHistories.AddAsync(ledger, cancellationToken);
    }

    public async Task<bool> UserExistsAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return false;
        }

        return await _context.Users
            .IgnoreQueryFilters()
            .AnyAsync(u => u.Id == userId, cancellationToken);
    }

    private static GoodsReceiptDto MapToDto(GoodsReceipt gr)
    {
        return new GoodsReceiptDto
        {
            Id = gr.Id,
            Code = gr.Code,
            SupplierId = gr.SupplierId,
            SupplierCode = gr.Supplier?.Code ?? string.Empty,
            SupplierName = gr.Supplier?.Name ?? string.Empty,
            BranchId = gr.BranchId,
            BranchCode = gr.Branch?.BranchCode ?? string.Empty,
            BranchName = gr.Branch?.Name ?? string.Empty,
            Status = gr.Status,
            ReceivedAtUtc = gr.ReceivedAtUtc,
            InvoiceNo = gr.InvoiceNo,
            ReceiverUserId = gr.ReceiverUserId,
            ReceiverName = ResolveUserDisplayName(gr.ReceiverUser),
            ConfirmedByUserId = gr.ConfirmedByUserId,
            ConfirmedByName = ResolveUserDisplayName(gr.ConfirmedByUser),
            ConfirmedAtUtc = gr.ConfirmedAtUtc,
            CancelledByUserId = gr.RejectedByUserId,
            CancelledByName = ResolveUserDisplayName(gr.RejectedByUser),
            CancelledAtUtc = gr.RejectedAtUtc,
            CancellationReason = gr.RejectionReason,
            SubTotal = gr.SubTotal,
            DiscountAmount = gr.DiscountAmount,
            VatPercent = gr.VatPercent,
            VatAmount = gr.VatAmount,
            GrandTotal = gr.GrandTotal,
            PaymentMethod = gr.PaymentMethod,
            PaymentDueDate = gr.PaymentDueDate,
            TotalItems = gr.Lines.Count,
            TotalReceivedQty = gr.Lines.Sum(l => l.DeliveredQty),
            TotalAcceptedQty = gr.Lines.Sum(l => l.AcceptedQty),
            Note = gr.Note,
            Lines = gr.Lines.Select(l => new GoodsReceiptLineDto
            {
                Id = l.Id,
                ProductId = l.ProductId,
                ProductCode = l.Product?.ProductCode ?? string.Empty,
                ProductName = l.Product?.Name ?? string.Empty,
                UnitId = l.UnitId,
                Unit = ResolveInboundUnit(l.UnitName, l.Product),
                UnitName = ResolveInboundUnit(l.UnitName, l.Product),
                ConversionRate = l.ConversionRate > 0 ? l.ConversionRate : 1m,
                HasBatches = l.Product?.HasBatches ?? false,
                DeliveredQty = l.DeliveredQty,
                AcceptedQty = l.AcceptedQty,
                UnitPrice = l.UnitPrice,
                LineAmount = l.LineAmount,
                BatchCode = l.BatchCode,
                ManufactureDate = l.ManufactureDate,
                ExpiryDate = l.ExpiryDate,
                DiscountAllocated = l.DiscountAllocated,
                VatAllocated = l.VatAllocated,
                PurchaseUnitCost = l.PurchaseUnitCost,
                QualityStatus = l.QualityStatus,
                Note = l.Note
            }).ToList()
        };
    }

    private static string? ResolveUserDisplayName(MT_GRMS.Domain.Entities.Identity.User? user)
    {
        if (user == null) return null;
        if (!string.IsNullOrWhiteSpace(user.FullName)) return user.FullName.Trim();
        if (!string.IsNullOrWhiteSpace(user.UserName)) return user.UserName.Trim();
        return string.IsNullOrWhiteSpace(user.Email) ? null : user.Email.Trim();
    }

    private static string ResolveInboundUnit(string? unitName, Product? product)
    {
        if (!string.IsNullOrWhiteSpace(unitName))
        {
            return unitName.Trim();
        }

        if (product?.Units != null)
        {
            var active = product.Units.Where(u => !u.IsDeleted).ToList();
            var purchase = active.FirstOrDefault(u => u.IsPurchaseUnit)
                           ?? active.FirstOrDefault(u => u.IsBaseUnit);
            if (purchase != null && !string.IsNullOrWhiteSpace(purchase.UnitName))
            {
                return purchase.UnitName.Trim();
            }
        }

        return string.IsNullOrWhiteSpace(product?.BaseUnit) ? "Cái" : product!.BaseUnit.Trim();
    }
}
