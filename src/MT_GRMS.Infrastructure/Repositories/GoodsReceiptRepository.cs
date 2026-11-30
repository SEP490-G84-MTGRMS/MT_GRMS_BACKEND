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
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public class GoodsReceiptRepository : IGoodsReceiptRepository
{
    private readonly AppDbContext _context;
    private readonly ITenantContext _tenantContext;

    public GoodsReceiptRepository(AppDbContext context, ITenantContext tenantContext)
    {
        _context = context;
        _tenantContext = tenantContext;
    }

    public async Task<PagedResult<GoodsReceiptDto>> GetPagedAsync(
        string tenantId,
        GoodsReceiptFilterQuery query,
        CancellationToken cancellationToken = default)
    {
        var dbQuery = _context.GoodsReceipts
            .Include(gr => gr.Supplier)
            .Include(gr => gr.Branch)
            .Include(gr => gr.PurchaseOrder)
            .Include(gr => gr.ReceiverUser)
            .Include(gr => gr.ConfirmedByUser)
            .Include(gr => gr.RejectedByUser)
            .Include(gr => gr.Lines)
                .ThenInclude(l => l.Product!)
                    .ThenInclude(p => p.Units)
            .Include(gr => gr.Lines)
                .ThenInclude(l => l.PurchaseOrderDetail)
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

        if (!string.IsNullOrWhiteSpace(query.Status) && query.Status != "ALL")
        {
            dbQuery = dbQuery.Where(gr => gr.Status.ToUpper() == query.Status.ToUpper());
        }

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim().ToLower();
            dbQuery = dbQuery.Where(gr =>
                gr.Code.ToLower().Contains(kw) ||
                (gr.InvoiceNo != null && gr.InvoiceNo.ToLower().Contains(kw)) ||
                (gr.PurchaseOrder != null && gr.PurchaseOrder.Code.ToLower().Contains(kw)) ||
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
            var localToday = MT_GRMS.Application.Common.BusinessDateResolver.ToLocal(DateTime.UtcNow).Date;
            var startUtc = MT_GRMS.Application.Common.BusinessDateResolver.ToUtc(localToday);
            var endUtc = MT_GRMS.Application.Common.BusinessDateResolver.ToUtc(localToday.AddDays(1));
            dbQuery = dbQuery.Where(gr => gr.ReceivedAtUtc >= startUtc && gr.ReceivedAtUtc < endUtc);
        }

        if (query.HasMismatch == true)
        {
            dbQuery = dbQuery.Where(gr =>
                gr.Lines.Any(l => l.AcceptedQty != l.OrderedQty || l.RejectedQty > 0));
        }

        var totalItems = await dbQuery.CountAsync(cancellationToken);

        var pagedReceipts = await dbQuery
            .OrderByDescending(gr => gr.ReceivedAtUtc)
            .Skip((query.PageIndex - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        var dtos = pagedReceipts.Select(gr => new GoodsReceiptDto
        {
            Id = gr.Id,
            Code = gr.Code,
            PurchaseOrderId = gr.PurchaseOrderId,
            PurchaseOrderCode = gr.PurchaseOrder?.Code,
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
            TotalOrderedQty = gr.Lines.GroupBy(l => l.PurchaseOrderDetailId ?? l.ProductId).Sum(g => g.Max(l => l.OrderedQty)),
            TotalReceivedQty = gr.Lines.Sum(l => l.DeliveredQty),
            TotalAcceptedQty = gr.Lines.Sum(l => l.AcceptedQty),
            TotalRejectedQty = gr.Lines.Sum(l => l.RejectedQty),
            HasMismatch = gr.Lines.GroupBy(l => l.PurchaseOrderDetailId ?? l.ProductId).Any(g => g.Sum(l => l.AcceptedQty) != g.Max(l => l.OrderedQty) || g.Sum(l => l.RejectedQty) > 0),
            Note = gr.Note,
            Lines = gr.Lines.Select(l => new GoodsReceiptLineDto
            {
                Id = l.Id,
                ProductId = l.ProductId,
                ProductCode = l.Product?.ProductCode ?? string.Empty,
                ProductName = l.Product?.Name ?? string.Empty,
                Unit = ResolveInboundUnit(
                    l.PurchaseOrderDetail?.DeliveryUoM,
                    l.PurchaseOrderDetail?.PurchaseUnitNameSnapshot,
                    l.Product),
                HasBatches = l.Product?.HasBatches ?? false,
                PurchaseOrderDetailId = l.PurchaseOrderDetailId,
                OrderedQty = l.OrderedQty,
                DeliveredQty = l.DeliveredQty,
                AcceptedQty = l.AcceptedQty,
                RejectedQty = l.RejectedQty,
                UnitPrice = l.UnitPrice,
                LineAmount = l.LineAmount,
                BatchCode = l.BatchCode,
                ManufactureDate = l.ManufactureDate,
                ExpiryDate = l.ExpiryDate,
                DiscountAllocated = l.DiscountAllocated,
                VatAllocated = l.VatAllocated,
                PurchaseUnitCost = l.PurchaseUnitCost,
                QualityStatus = l.QualityStatus,
                RejectionReason = l.RejectionReason,
                Note = l.Note
            }).ToList()
        }).ToList();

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
            .Include(gr => gr.PurchaseOrder)
            .Include(gr => gr.ReceiverUser)
            .Include(gr => gr.ConfirmedByUser)
            .Include(gr => gr.RejectedByUser)
            .Include(gr => gr.Lines)
                .ThenInclude(l => l.Product!)
                    .ThenInclude(p => p.Units)
            .Include(gr => gr.Lines)
                .ThenInclude(l => l.PurchaseOrderDetail)
            .FirstOrDefaultAsync(gr => gr.Id == id && gr.TenantId == tenantId && !gr.IsDeleted, cancellationToken);
    }

    private static string? ResolveUserDisplayName(MT_GRMS.Domain.Entities.Identity.User? user)
    {
        if (user == null) return null;
        if (!string.IsNullOrWhiteSpace(user.FullName)) return user.FullName.Trim();
        if (!string.IsNullOrWhiteSpace(user.UserName)) return user.UserName.Trim();
        return string.IsNullOrWhiteSpace(user.Email) ? null : user.Email.Trim();
    }

    public async Task<GoodsReceipt> AddAsync(GoodsReceipt goodsReceipt, CancellationToken cancellationToken = default)
    {
        await _context.GoodsReceipts.AddAsync(goodsReceipt, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);
        return goodsReceipt;
    }

    public async Task UpdateAsync(GoodsReceipt goodsReceipt, CancellationToken cancellationToken = default)
    {
        _context.GoodsReceipts.Update(goodsReceipt);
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

    public async Task<List<PurchaseOrder>> GetEligiblePurchaseOrdersAsync(
        string tenantId,
        Guid? branchId,
        CancellationToken cancellationToken = default)
    {
        // Chỉ loại PO đang có phiếu nhập NHÁP (DRAFT), hoặc PO thường (không phải PARTIALLY_RECEIVED) đã có GRN COMPLETED.
        var poIdsWithDraftReceipt = await _context.GoodsReceipts
            .Where(gr => gr.TenantId == tenantId && !gr.IsDeleted &&
                         gr.Status == "DRAFT" &&
                         gr.PurchaseOrderId != null)
            .Select(gr => gr.PurchaseOrderId!.Value)
            .ToListAsync(cancellationToken);

        var poIdsWithCompletedReceipt = await _context.GoodsReceipts
            .Where(gr => gr.TenantId == tenantId && !gr.IsDeleted &&
                         gr.Status == "COMPLETED" &&
                         gr.PurchaseOrderId != null)
            .Select(gr => gr.PurchaseOrderId!.Value)
            .ToListAsync(cancellationToken);

        // PO đủ điều kiện nhận hàng: gồm PENDING_APPROVAL ("Chờ nhập" ngay sau khi chốt ma trận),
        // APPROVED, DISPATCHED, SENT, CONFIRMED, FINALIZED và PARTIALLY_RECEIVED (nhận tiếp đợt sau).
        var query = _context.PurchaseOrders
            .Include(po => po.Supplier)
            .Include(po => po.Branch)
            .Where(po => po.TenantId == tenantId && !po.IsDeleted &&
                         (po.Status == "PENDING_APPROVAL" || po.Status == "SENT" || po.Status == "CONFIRMED" ||
                          po.Status == "DISPATCHED" || po.Status == "APPROVED" || po.Status == "FINALIZED" ||
                          po.Status == "PARTIALLY_RECEIVED") &&
                         !poIdsWithDraftReceipt.Contains(po.Id) &&
                         (po.Status == "PARTIALLY_RECEIVED" || !poIdsWithCompletedReceipt.Contains(po.Id)))
            .AsNoTracking();

        if (branchId.HasValue && branchId.Value != Guid.Empty)
        {
            query = query.Where(po => po.BranchId == branchId.Value);
        }

        return await query.OrderByDescending(po => po.OrderedAtUtc ?? po.CreatedAt).ToListAsync(cancellationToken);
    }

    public async Task<PurchaseOrder?> GetPurchaseOrderWithDetailsAsync(
        string tenantId,
        Guid poId,
        CancellationToken cancellationToken = default)
    {
        return await _context.PurchaseOrders
            .Include(po => po.Supplier)
            .Include(po => po.Branch)
            .Include(po => po.Details)
                .ThenInclude(d => d.Product!)
                    .ThenInclude(p => p.Units)
            .FirstOrDefaultAsync(po => po.Id == poId && po.TenantId == tenantId && !po.IsDeleted, cancellationToken);
    }

    public async Task<PurchaseOrder?> GetPurchaseOrderByCodeWithDetailsAsync(
        string tenantId,
        string poCode,
        CancellationToken cancellationToken = default)
    {
        var normalized = poCode.Trim().ToLower();
        return await _context.PurchaseOrders
            .Include(po => po.Supplier)
            .Include(po => po.Branch)
            .Include(po => po.Details)
                .ThenInclude(d => d.Product!)
                    .ThenInclude(p => p.Units)
            .FirstOrDefaultAsync(po => po.Code.ToLower() == normalized && po.TenantId == tenantId && !po.IsDeleted, cancellationToken);
    }

    public async Task<GoodsReceipt?> GetActiveReceiptByPoIdAsync(
        string tenantId,
        Guid poId,
        CancellationToken cancellationToken = default)
    {
        // Ưu tiên DRAFT (chặn tạo mới); COMPLETED dùng cho PO mua thường (1 GRN).
        return await _context.GoodsReceipts
            .Where(gr =>
                gr.TenantId == tenantId &&
                gr.PurchaseOrderId == poId &&
                !gr.IsDeleted &&
                (gr.Status == "DRAFT" || gr.Status == "COMPLETED"))
            .OrderBy(gr => gr.Status == "DRAFT" ? 0 : 1)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public Task<BranchStock?> GetBranchStockByIdAsync(string tenantId, Guid branchId, Guid productId, Guid branchStockId, CancellationToken cancellationToken = default)
        => _context.BranchStocks.FirstOrDefaultAsync(bs => bs.Id == branchStockId && bs.TenantId == tenantId
            && bs.BranchId == branchId && bs.ProductId == productId && !bs.IsDeleted, cancellationToken);

    public Task<decimal> GetActivePackageWeightAsync(string tenantId, Guid branchStockId, CancellationToken cancellationToken = default)
        => _context.Packages.Where(p => p.TenantId == tenantId && p.BranchStockId == branchStockId && !p.IsDeleted
            && (p.Status == "AVAILABLE" || p.Status == "QUARANTINED"))
            .SumAsync(p => p.NetWeight, cancellationToken);

    public async Task<BranchStock?> GetBranchStockAsync(
        string tenantId,
        Guid branchId,
        Guid productId,
        string? batchCode,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(batchCode))
        {
            var localNonBatch = _context.BranchStocks.Local.FirstOrDefault(bs =>
                bs.TenantId == tenantId &&
                bs.BranchId == branchId &&
                bs.ProductId == productId &&
                !bs.IsDeleted);
            if (localNonBatch != null) return localNonBatch;

            return await _context.BranchStocks
                .Where(bs =>
                    bs.TenantId == tenantId &&
                    bs.BranchId == branchId &&
                    bs.ProductId == productId &&
                    !bs.IsDeleted)
                .OrderBy(bs => bs.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);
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

    public async Task<IReadOnlyDictionary<Guid, Product>> GetProductsByIdsAsync(
        IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken = default)
    {
        if (productIds == null || productIds.Count == 0)
        {
            return new Dictionary<Guid, Product>();
        }

        return await _context.Products
            .AsNoTracking()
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

    public async Task AddSupplierLedgerAsync(SupplierAPLedger ledger, CancellationToken cancellationToken = default)
    {
        await _context.SupplierAPLedgers.AddAsync(ledger, cancellationToken);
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

    private static string ResolveInboundUnit(string? deliveryUoM, string? purchaseUnitSnapshot, Product? product)
    {
        if (!string.IsNullOrWhiteSpace(deliveryUoM))
        {
            return deliveryUoM.Trim();
        }

        if (!string.IsNullOrWhiteSpace(purchaseUnitSnapshot))
        {
            return purchaseUnitSnapshot.Trim();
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
