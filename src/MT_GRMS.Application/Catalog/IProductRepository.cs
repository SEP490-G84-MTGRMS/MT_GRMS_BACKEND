using MT_GRMS.Application.Catalog.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;

namespace MT_GRMS.Application.Catalog;

public interface IProductRepository : IRepository<Product>
{
    Task<(IReadOnlyList<Product> Items, int TotalCount)> GetPagedListAsync(
        ProductQueryFilter filter,
        CancellationToken cancellationToken = default);

    Task<Product?> GetByIdWithCategoryAsync(Guid id, CancellationToken cancellationToken = default);
    Task<bool> ExistsByCodeAsync(string code, Guid? excludeId = null, Guid? branchId = null, CancellationToken cancellationToken = default);
    Task<bool> ExistsByBarcodeAsync(string barcode, Guid? excludeId = null, Guid? branchId = null, CancellationToken cancellationToken = default);
    Task<bool> ExistsByUnitBarcodeAsync(string barcode, Guid? excludeProductId = null, Guid? branchId = null, CancellationToken cancellationToken = default) => Task.FromResult(false);
    Task<string?> GetMaxSequentialCodeAsync(string prefix, int totalLength, CancellationToken cancellationToken = default);
    Task<bool> HasOrdersAsync(Guid productId, CancellationToken cancellationToken = default);
    Task<HashSet<Guid>> GetProductIdsWithOrdersAsync(IEnumerable<Guid> productIds, CancellationToken cancellationToken = default);
    Task DeleteWithUnitsAsync(Product product, CancellationToken cancellationToken = default);
    Task<Dictionary<Guid, Product>> GetProductsByIdsAsync(IEnumerable<Guid> productIds, CancellationToken cancellationToken = default);
    Task ReplaceProductComponentsAsync(Product product, IReadOnlyList<ProductComponent> newComponents, CancellationToken cancellationToken = default);
    Task AddInitialBranchStockAsync(BranchStock stock, CancellationToken cancellationToken = default) => Task.CompletedTask;
    Task<decimal> GetTotalOnHandStockAsync(Guid productId, CancellationToken cancellationToken = default) => Task.FromResult(0m);
}
