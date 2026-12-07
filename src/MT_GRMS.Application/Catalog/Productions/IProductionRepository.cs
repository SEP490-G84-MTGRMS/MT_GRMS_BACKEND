using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Application.Productions;

/// <summary>
/// Repository truy xuất và lưu trữ dữ liệu cho chức năng quản lý phiếu sản xuất.
/// </summary>
public interface IProductionRepository
{
    Task<PagedResult<ProductionOrder>> GetPagedOrdersAsync(
        string tenantId,
        Guid? branchId,
        string? searchTerm,
        int pageIndex,
        int pageSize,
        CancellationToken cancellationToken = default);

    Task<ProductionOrder?> GetOrderByIdAsync(
        string tenantId,
        Guid id,
        Guid? effectiveBranchId,
        CancellationToken cancellationToken = default);

    Task<Branch?> GetBranchByIdAsync(
        string tenantId,
        Guid branchId,
        CancellationToken cancellationToken = default);

    Task<Product?> GetProductWithComponentsAsync(
        string tenantId,
        Guid productId,
        CancellationToken cancellationToken = default);

    Task<Dictionary<Guid, Product>> GetProductsByIdsAsync(
        string tenantId,
        List<Guid> productIds,
        CancellationToken cancellationToken = default);

    Task<List<BranchStock>> GetBranchStocksAsync(
        string tenantId,
        Guid branchId,
        List<Guid> productIds,
        CancellationToken cancellationToken = default);

    Task AddBranchStockAsync(
        BranchStock stock,
        CancellationToken cancellationToken = default);

    Task<List<string>> GetOrderCodesByPrefixAsync(
        string tenantId,
        string codePrefix,
        CancellationToken cancellationToken = default);

    Task AddOrderAsync(
        ProductionOrder order,
        CancellationToken cancellationToken = default);
}
