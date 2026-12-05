using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.GoodsReceipts.Dtos;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Supplier;

namespace MT_GRMS.Application.GoodsReceipts;

public interface IGoodsReceiptRepository
{
    Task<PagedResult<GoodsReceiptDto>> GetPagedAsync(string tenantId, GoodsReceiptFilterQuery query, CancellationToken cancellationToken = default);
    Task<GoodsReceipt?> GetByIdAsync(string tenantId, Guid id, CancellationToken cancellationToken = default);
    Task<GoodsReceipt> AddAsync(GoodsReceipt goodsReceipt, CancellationToken cancellationToken = default);
    Task UpdateAsync(GoodsReceipt goodsReceipt, CancellationToken cancellationToken = default);
    Task<string> GenerateCodeAsync(string tenantId, CancellationToken cancellationToken = default);
    Task<Branch?> GetBranchByIdAsync(string tenantId, Guid branchId, CancellationToken cancellationToken = default);
    Task<BranchStock?> GetBranchStockAsync(string tenantId, Guid branchId, Guid productId, string? batchCode, CancellationToken cancellationToken = default);
    Task<BranchStock?> GetBranchStockByExpiryAsync(string tenantId, Guid branchId, Guid productId, DateTime? expiryDate, CancellationToken cancellationToken = default)
        => GetBranchStockAsync(tenantId, branchId, productId, expiryDate.HasValue ? expiryDate.Value.Date.ToString("yyyyMMdd") : null, cancellationToken);
    async Task<BranchStock?> GetBranchStockByIdAsync(string tenantId, Guid branchId, Guid productId, Guid branchStockId, CancellationToken cancellationToken = default)
    {
        var stock = await GetBranchStockAsync(tenantId, branchId, productId, null, cancellationToken);
        return stock?.Id == branchStockId ? stock : null;
    }
    Task<decimal> GetActivePackageWeightAsync(string tenantId, Guid branchStockId, CancellationToken cancellationToken = default)
        => Task.FromResult(0m);
    Task AddBranchStockAsync(BranchStock stock, CancellationToken cancellationToken = default);
    Task EnsureActiveBranchProductAsync(string tenantId, Guid branchId, Product product, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<Guid, Product>> GetProductsByIdsAsync(
        IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken = default);
    Task<Product?> GetProductByIdAsync(string tenantId, Guid productId, CancellationToken cancellationToken = default);
    Task<decimal> GetTotalProductStockAsync(string tenantId, Guid productId, CancellationToken cancellationToken = default);
    Task<Supplier?> GetSupplierByIdAsync(string tenantId, Guid supplierId, CancellationToken cancellationToken = default);
    Task<decimal> GetSupplierDebtAsync(string tenantId, Guid supplierId, CancellationToken cancellationToken = default);
    Task AddSupplierLedgerAsync(SupplierDebtHistory ledger, CancellationToken cancellationToken = default);
    Task<bool> UserExistsAsync(string userId, CancellationToken cancellationToken = default);
}
