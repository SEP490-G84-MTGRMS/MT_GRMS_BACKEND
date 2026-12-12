using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Inventory.Dtos;

namespace MT_GRMS.Application.Inventory;

/// <summary>
/// Service xử lý nghiệp vụ quản lý tồn kho chi nhánh
/// </summary>
public class InventoryService : IInventoryService
{
    private readonly IInventoryRepository _repository;
    private readonly ITenantContext _tenantContext;

    public InventoryService(
        IInventoryRepository repository,
        ITenantContext tenantContext)
    {
        _repository = repository;
        _tenantContext = tenantContext;
    }

    public async Task<InventoryPagedResultDto> GetPagedStockSummaryAsync(
        InventoryFilterQuery query,
        CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.CurrentTenantId ?? string.Empty;
        var effectiveBranchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, query.BranchId);
        var scopedQuery = query with { BranchId = effectiveBranchId };
        var result = await _repository.GetPagedStockSummaryAsync(tenantId, scopedQuery, cancellationToken);

        if (!BranchScopeGuard.IsBranchScopedEmployee(_tenantContext))
        {
            return result;
        }

        var redactedItems = result.Items
            .Select(item => item with { AvgCost = 0m, TotalValue = 0m })
            .ToList();

        return result with
        {
            Items = redactedItems,
            KpiSummary = result.KpiSummary with { TotalValue = 0m }
        };
    }

    public async Task<IReadOnlyList<InventoryBatchSummaryDto>> GetProductBatchesAsync(
        Guid branchId,
        Guid productId,
        CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.CurrentTenantId ?? string.Empty;
        var effectiveBranchId = BranchScopeGuard.ResolveRequiredBranchId(_tenantContext, branchId);
        return await _repository.GetProductBatchesAsync(tenantId, effectiveBranchId, productId, cancellationToken);
    }
}

