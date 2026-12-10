using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;

namespace MT_GRMS.Application.Transfers;

/// <summary>Repository providing PostgreSQL FOR UPDATE row locking, WAC queries, and batch projections for transfers.</summary>
public interface ITransferRepository
{
    /// <summary>Queries transfers with pagination and branch/status/date/discrepancy filters (AsNoTracking).</summary>
    Task<(IReadOnlyList<Transfer> Items, int TotalItems)> GetPagedAsync(
        string tenantId,
        Guid? restrictToBranchId,
        TransferFilterParams filter,
        CancellationToken ct = default);

    /// <summary>Loads a transfer (AsNoTracking) with its non-deleted details for read projection.</summary>
    Task<Transfer?> GetByIdWithDetailsNoTrackingAsync(string tenantId, Guid id, CancellationToken ct = default);

    /// <summary>Acquires a row-level FOR UPDATE lock on the transfer header and loads its active details.</summary>
    Task<Transfer?> GetTransferForUpdateAsync(string tenantId, Guid id, CancellationToken ct = default);

    /// <summary>Acquires FOR UPDATE locks on a batch of BranchStocks in deterministic POS-aligned order to prevent deadlocks.</summary>
    Task<IReadOnlyList<BranchStock>> GetBranchStocksByIdsForUpdateOrderedAsync(
        string tenantId,
        IReadOnlyCollection<Guid> branchStockIds,
        CancellationToken ct = default);

    /// <summary>Acquires FOR UPDATE locks on all active lots for a (BranchId, ProductId) in POS FEFO order.</summary>
    Task<IReadOnlyList<BranchStock>> GetBranchStocksForUpdateAsync(
        string tenantId,
        Guid branchId,
        Guid productId,
        CancellationToken ct = default);

    /// <summary>Acquires a row-level FOR UPDATE lock on a Product before updating its weighted average CostPrice.</summary>
    Task<Product?> GetProductForUpdateAsync(string tenantId, Guid productId, CancellationToken ct = default);

    /// <summary>Loads products with active ProductUnits (AsNoTracking) to avoid polluting ChangeTracker before FOR UPDATE.</summary>
    Task<Dictionary<Guid, Product>> GetProductsWithUnitsNoTrackingAsync(
        string tenantId,
        IReadOnlyCollection<Guid> productIds,
        CancellationToken ct = default);

    /// <summary>Finds an active destination branch product matching Barcode (priority) or ProductCode within the tenant.</summary>
    Task<Product?> FindDestinationProductAsync(
        string tenantId,
        Guid toBranchId,
        string? barcode,
        string productCode,
        CancellationToken ct = default);

    /// <summary>Computes current total QuantityOnHand for a product at a branch (used as Q_old in WAC calculation).</summary>
    Task<decimal> GetTotalStockQuantityByProductAsync(
        string tenantId,
        Guid branchId,
        Guid productId,
        CancellationToken ct = default);

    /// <summary>Loads sellable BranchStocks with Product metadata (AsNoTracking) for transfer creation picker.</summary>
    Task<IReadOnlyList<BranchStock>> GetSellableStocksWithProductAsync(
        string tenantId,
        Guid branchId,
        CancellationToken ct = default);

    /// <summary>Loads BranchStocks and Products by IDs (ignoring IsDeleted filter on historical rows, scoped strictly by TenantId).</summary>
    Task<Dictionary<Guid, BranchStock>> GetStocksWithProductsForProjectionAsync(
        string tenantId,
        IReadOnlyCollection<Guid> branchStockIds,
        CancellationToken ct = default);

    /// <summary>Counts existing transfers (including soft-deleted) sharing a code prefix to generate sequential codes.</summary>
    Task<int> CountByCodePrefixAsync(string tenantId, string prefix, CancellationToken ct = default);

    /// <summary>Loads branch names by IDs (including soft-deleted historical branches, scoped strictly by TenantId).</summary>
    Task<Dictionary<Guid, string>?> GetBranchNamesByIdsAsync(
        string tenantId,
        IReadOnlyCollection<Guid> branchIds,
        CancellationToken ct = default) => Task.FromResult<Dictionary<Guid, string>?>(null);

    /// <summary>Adds a newly cloned destination Product (and its ProductUnits) to the DbContext.</summary>
    Task AddProductAsync(Product product, CancellationToken ct = default);
}
