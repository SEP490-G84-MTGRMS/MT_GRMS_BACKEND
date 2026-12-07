using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Inventory;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Productions;

/// <summary>
/// Service tầng Application triển khai nghiệp vụ quản lý phiếu sản xuất:
/// - Lấy danh sách phân trang theo chi nhánh & từ khóa.
/// - Tạo phiếu sản xuất: tăng tồn kho thành phẩm cha và giảm tồn kho nguyên liệu con (FEFO).
/// - Cập nhật phiếu sản xuất: chỉ cho phép sửa ngày tạo (<c>CreatedAt</c>) và ghi chú (<c>Note</c>).
/// - Xóa mềm phiếu sản xuất: đánh dấu <c>IsDeleted = true</c>, trừ lại tồn kho thành phẩm cha và hoàn trả tồn kho nguyên liệu con.
/// </summary>
public class ProductionService : IProductionService
{
    private readonly IProductionRepository _productionRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext _tenantContext;

    public ProductionService(
        IProductionRepository productionRepository,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext)
    {
        _productionRepository = productionRepository;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
    }

    /// <summary>Lấy danh sách phiếu sản xuất chưa bị xóa mềm, có lọc theo chi nhánh, từ khóa và phân trang.</summary>
    public async Task<PagedResult<ProductionOrderDto>> GetPagedAsync(
        ProductionOrderFilter filter,
        CancellationToken cancellationToken = default)
    {
        string tenantId = _tenantContext.CurrentTenantId ?? string.Empty;
        Guid? effectiveBranchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, filter.BranchId);

        int pageIndex = Math.Max(1, filter.PageIndex);
        int pageSize = Math.Clamp(filter.PageSize, 1, 100);

        PagedResult<ProductionOrder> pagedOrders = await _productionRepository.GetPagedOrdersAsync(
            tenantId,
            effectiveBranchId,
            filter.SearchTerm,
            pageIndex,
            pageSize,
            cancellationToken);

        return new PagedResult<ProductionOrderDto>
        {
            Items = pagedOrders.Items.Select(MapToDto).ToList(),
            Page = pagedOrders.Page,
            PageSize = pagedOrders.PageSize,
            TotalItems = pagedOrders.TotalItems
        };
    }

    /// <summary>Tạo phiếu sản xuất mới: trừ tồn kho nguyên liệu con (FEFO), cộng tồn kho thành phẩm cha và cập nhật giá vốn bình quân.</summary>
    public async Task<ProductionOrderDto> CreateAsync(
        CreateProductionOrderRequest request,
        CancellationToken cancellationToken = default)
    {
        string tenantId = _tenantContext.CurrentTenantId ?? string.Empty;
        if (request.ProductId == Guid.Empty)
        {
            throw new BusinessException("PRODUCT_REQUIRED", "Vui lòng chọn thành phẩm cần sản xuất.");
        }

        if (request.Quantity <= 0m)
        {
            throw new BusinessException("INVALID_QUANTITY", "Số lượng sản xuất phải lớn hơn 0.");
        }

        Guid branchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, request.BranchId)
                        ?? request.BranchId;
        if (branchId == Guid.Empty)
        {
            throw new BusinessException("BRANCH_REQUIRED", "Vui lòng chọn chi nhánh thực hiện sản xuất.");
        }

        Branch? branch = await _productionRepository.GetBranchByIdAsync(tenantId, branchId, cancellationToken);
        if (branch == null)
        {
            throw new NotFoundException("Chi nhánh", branchId);
        }

        Product? product = await _productionRepository.GetProductWithComponentsAsync(tenantId, request.ProductId, cancellationToken);
        if (product == null)
        {
            throw new NotFoundException("Thành phẩm", request.ProductId);
        }

        if (product.Status != ProductStatus.Active)
        {
            throw new BusinessException("PRODUCT_INACTIVE", $"Thành phẩm '{product.Name}' đang ngừng kinh doanh, không thể tạo phiếu sản xuất.");
        }

        List<ResolvedComponentRequest> requestedComponents = ResolveRequestedComponents(request, product);
        if (requestedComponents.Count == 0)
        {
            throw new BusinessException("BOM_REQUIRED", $"Thành phẩm '{product.Name}' chưa có định mức nguyên liệu.");
        }

        if (requestedComponents.Any(c => c.ProductId == product.Id))
        {
            throw new BusinessException("INVALID_BOM_CYCLE", "Thành phẩm không thể tự làm nguyên liệu của chính mình.");
        }

        List<Guid> compIds = requestedComponents.Select(c => c.ProductId).Distinct().ToList();
        Dictionary<Guid, Product> compProducts = await _productionRepository.GetProductsByIdsAsync(tenantId, compIds, cancellationToken);

        foreach (Guid compId in compIds)
        {
            if (!compProducts.TryGetValue(compId, out Product? compProduct))
            {
                throw new NotFoundException("Nguyên liệu", compId);
            }

            if (compProduct.Status != ProductStatus.Active)
            {
                throw new BusinessException("COMPONENT_PRODUCT_INACTIVE", $"Nguyên liệu '{compProduct.Name}' đang ngừng kinh doanh, không thể sử dụng để sản xuất.");
            }
        }

        return await _unitOfWork.ExecuteInTransactionAsync(
            ct => ExecuteCreateCoreAsync(tenantId, branch, product, requestedComponents, compProducts, request, ct),
            cancellationToken);
    }

    /// <summary>Cập nhật phiếu sản xuất: chỉ cho phép thay đổi ngày tạo (<c>CreatedAt</c>) và ghi chú (<c>Note</c>).</summary>
    public async Task<ProductionOrderDto> UpdateAsync(
        Guid id,
        UpdateProductionOrderRequest request,
        CancellationToken cancellationToken = default)
    {
        if (id == Guid.Empty)
        {
            throw new BusinessException("INVALID_ID", "Mã phiếu sản xuất không hợp lệ.");
        }

        string tenantId = _tenantContext.CurrentTenantId ?? string.Empty;
        Guid? effectiveBranchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, null);

        ProductionOrder? order = await _productionRepository.GetOrderByIdAsync(tenantId, id, effectiveBranchId, cancellationToken);
        if (order == null)
        {
            throw new NotFoundException("Phiếu sản xuất", id);
        }

        if (request.CreatedAt.HasValue)
        {
            DateTime requestedDate = request.CreatedAt.Value;
            order.CreatedAt = requestedDate.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(requestedDate, DateTimeKind.Utc)
                : requestedDate.ToUniversalTime();
        }

        order.Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        order.UpdatedAt = DateTime.UtcNow;

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return MapToDto(order);
    }

    /// <summary>
    /// Xóa mềm phiếu sản xuất: đánh dấu <c>IsDeleted = true</c>, trừ lại tồn kho thành phẩm cha
    /// và hoàn trả tồn kho nguyên liệu con trong cùng 1 transaction.
    /// </summary>
    public async Task SoftDeleteAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        if (id == Guid.Empty)
        {
            throw new BusinessException("INVALID_ID", "Mã phiếu sản xuất không hợp lệ.");
        }

        string tenantId = _tenantContext.CurrentTenantId ?? string.Empty;
        Guid? effectiveBranchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, null);

        await _unitOfWork.ExecuteInTransactionAsync(async innerCt =>
        {
            ProductionOrder? order = await _productionRepository.GetOrderByIdAsync(tenantId, id, effectiveBranchId, innerCt);
            if (order == null)
            {
                throw new NotFoundException("Phiếu sản xuất", id);
            }

            DateTime nowUtc = DateTime.UtcNow;
            List<ProductionOrderDetail> activeDetails = order.Components.Where(c => !c.IsDeleted).ToList();
            List<Guid> allProductIds = activeDetails
                .Select(c => c.ComponentProductId)
                .Append(order.ProductId)
                .Distinct()
                .ToList();

            List<BranchStock> stocks = await _productionRepository.GetBranchStocksAsync(
                tenantId, order.BranchId, allProductIds, innerCt);

            // 1. Trừ lại tồn kho thành phẩm cha đã sản xuất
            List<BranchStock> parentStocks = stocks
                .Where(bs => bs.ProductId == order.ProductId && bs.QuantityOnHand > 0m)
                .OrderBy(bs => bs.ExpiryDate.HasValue ? 1 : 0)
                .ThenBy(bs => bs.CreatedAt)
                .ToList();

            decimal parentOnHand = parentStocks.Sum(bs => bs.QuantityOnHand);
            if (parentOnHand + 0.0001m < order.Quantity)
            {
                string parentUnit = order.Product?.BaseUnit ?? "đơn vị";
                throw new BusinessException(
                    "INSUFFICIENT_PARENT_STOCK_TO_DELETE",
                    $"Không thể xóa phiếu {order.Code} vì tồn kho thành phẩm hiện chỉ còn {parentOnHand:0.###} {parentUnit}, nhỏ hơn số lượng đã sản xuất ({order.Quantity:0.###}).");
            }

            decimal remainingToDeduct = order.Quantity;
            foreach (BranchStock parentLot in parentStocks)
            {
                if (remainingToDeduct <= 0m) break;
                decimal deduct = Math.Min(parentLot.QuantityOnHand, remainingToDeduct);
                if (deduct <= 0m) continue;

                parentLot.QuantityOnHand = Math.Round(Math.Max(0m, parentLot.QuantityOnHand - deduct), 3);
                parentLot.UpdatedAt = nowUtc;
                remainingToDeduct -= deduct;
            }

            // 2. Hoàn trả tồn kho nguyên liệu con đã trừ khi sản xuất
            foreach (ProductionOrderDetail detail in activeDetails)
            {
                if (detail.RequiredQty > 0m)
                {
                    BranchStock? targetComponentLot = stocks
                        .Where(bs => bs.ProductId == detail.ComponentProductId)
                        .OrderBy(bs => bs.ExpiryDate.HasValue ? 0 : 1)
                        .ThenBy(bs => bs.ExpiryDate)
                        .ThenBy(bs => bs.CreatedAt)
                        .FirstOrDefault();

                    if (targetComponentLot != null)
                    {
                        targetComponentLot.QuantityOnHand = Math.Round(targetComponentLot.QuantityOnHand + detail.RequiredQty, 3);
                        targetComponentLot.UpdatedAt = nowUtc;
                    }
                    else
                    {
                        Guid newStockId = Uuid7.NewGuid();
                        ValueTuple<DateTime?, string> lotIdentity = BranchStockAvailability.ResolveLotIdentity(false, null, newStockId);
                        BranchStock restoredStock = new BranchStock
                        {
                            Id = newStockId,
                            TenantId = tenantId,
                            BranchId = order.BranchId,
                            ProductId = detail.ComponentProductId,
                            BatchCode = lotIdentity.Item2,
                            ExpiryDate = null,
                            QuantityOnHand = Math.Round(detail.RequiredQty, 3),
                            CreatedAt = nowUtc
                        };
                        await _productionRepository.AddBranchStockAsync(restoredStock, innerCt);
                        stocks.Add(restoredStock);
                    }
                }

                detail.IsDeleted = true;
                detail.UpdatedAt = nowUtc;
            }

            // 3. Đánh dấu xóa mềm phiếu sản xuất
            order.IsDeleted = true;
            order.Status = "Cancelled";
            order.UpdatedAt = nowUtc;

            await _unitOfWork.SaveChangesAsync(innerCt);
            return true;
        }, cancellationToken);
    }

    private async Task<ProductionOrderDto> ExecuteCreateCoreAsync(
        string tenantId,
        Branch branch,
        Product product,
        List<ResolvedComponentRequest> requestedComponents,
        Dictionary<Guid, Product> compProducts,
        CreateProductionOrderRequest request,
        CancellationToken cancellationToken)
    {
        DateTime now = DateTime.UtcNow;
        DateTime storeToday = BranchStockAvailability.StoreToday;
        List<Guid> allProductIds = requestedComponents.Select(c => c.ProductId).Append(product.Id).Distinct().ToList();

        List<BranchStock> stocks = await _productionRepository.GetBranchStocksAsync(tenantId, branch.Id, allProductIds, cancellationToken);
        List<ProductionOrderDetail> orderComponents = new List<ProductionOrderDetail>();
        decimal totalCost = 0m;

        // 1. Giảm tồn kho nguyên liệu con (FEFO: ưu tiên lô sắp hết hạn trước)
        foreach (ResolvedComponentRequest comp in requestedComponents)
        {
            Product compProd = compProducts[comp.ProductId];
            decimal requiredQty = Math.Round(comp.PerUnitQty * request.Quantity, 3);

            List<BranchStock> sellableLots = stocks
                .Where(bs => bs.ProductId == comp.ProductId
                             && BranchStockAvailability.GetSellableAvailable(bs, storeToday) > 0m)
                .OrderBy(bs => bs.ExpiryDate.HasValue ? 0 : 1)
                .ThenBy(bs => bs.ExpiryDate)
                .ThenBy(bs => bs.CreatedAt)
                .ToList();

            decimal stockBefore = sellableLots.Sum(bs => BranchStockAvailability.GetSellableAvailable(bs, storeToday));
            if (stockBefore + 0.0001m < requiredQty)
            {
                throw new BusinessException(
                    "INSUFFICIENT_COMPONENT_STOCK",
                    $"Nguyên liệu '{compProd.Name}' tại {branch.Name} chỉ còn {stockBefore:0.###} {compProd.BaseUnit}, cần {requiredQty:0.###}.");
            }

            decimal remaining = requiredQty;
            decimal compUnitCost = compProd.CostPrice ?? comp.FallbackCost ?? 0m;
            decimal deductedCost = 0m;

            foreach (BranchStock lot in sellableLots)
            {
                if (remaining <= 0m) break;
                decimal avail = BranchStockAvailability.GetSellableAvailable(lot, storeToday);
                decimal take = Math.Min(avail, remaining);
                if (take <= 0m) continue;

                lot.QuantityOnHand -= take;
                lot.UpdatedAt = now;
                remaining -= take;
                deductedCost += take * compUnitCost;
            }

            decimal unitCostSnapshot = requiredQty > 0m
                ? Math.Round(deductedCost / requiredQty, 4)
                : compUnitCost;
            totalCost += Math.Round(deductedCost, 2);

            orderComponents.Add(new ProductionOrderDetail
            {
                Id = Uuid7.NewGuid(),
                TenantId = tenantId,
                ComponentProductId = compProd.Id,
                ProductCodeSnapshot = compProd.ProductCode,
                ProductNameSnapshot = compProd.Name,
                BaseUnitSnapshot = compProd.BaseUnit,
                PerUnitQty = comp.PerUnitQty,
                RequiredQty = requiredQty,
                StockBefore = Math.Round(stockBefore, 3),
                StockAfter = Math.Round(Math.Max(0m, stockBefore - requiredQty), 3),
                UnitCostSnapshot = unitCostSnapshot,
                CreatedAt = now
            });
        }

        // 2. Tăng tồn kho sản phẩm thành phẩm (cha)
        List<BranchStock> producedStocks = stocks.Where(bs => bs.ProductId == product.Id).ToList();
        decimal productStockBefore = producedStocks.Sum(bs => Math.Max(0m, bs.QuantityOnHand));
        decimal productStockAfter = Math.Round(productStockBefore + request.Quantity, 3);
        decimal producedUnitCost = request.Quantity > 0m ? Math.Round(totalCost / request.Quantity, 4) : 0m;

        BranchStock? targetStock = producedStocks
            .Where(bs => !bs.ExpiryDate.HasValue)
            .OrderBy(bs => bs.CreatedAt)
            .FirstOrDefault();

        if (targetStock != null)
        {
            ValueTuple<DateTime?, string> lotIdentity = BranchStockAvailability.ResolveLotIdentity(false, null, targetStock.Id);
            targetStock.BatchCode = lotIdentity.Item2;
            targetStock.QuantityOnHand = Math.Max(0m, targetStock.QuantityOnHand) + request.Quantity;
            targetStock.UpdatedAt = now;
        }
        else
        {
            Guid newStockId = Uuid7.NewGuid();
            ValueTuple<DateTime?, string> lotIdentity = BranchStockAvailability.ResolveLotIdentity(false, null, newStockId);
            await _productionRepository.AddBranchStockAsync(new BranchStock
            {
                Id = newStockId,
                TenantId = tenantId,
                BranchId = branch.Id,
                ProductId = product.Id,
                BatchCode = lotIdentity.Item2,
                ExpiryDate = null,
                QuantityOnHand = request.Quantity,
                CreatedAt = now
            }, cancellationToken);
        }

        // 3. Cập nhật giá vốn bình quân gia quyền cho thành phẩm
        if (producedUnitCost > 0m)
        {
            decimal prevCost = product.CostPrice ?? 0m;
            if (productStockBefore > 0m && prevCost > 0m && productStockAfter > 0m)
            {
                product.CostPrice = Math.Round(((productStockBefore * prevCost) + totalCost) / productStockAfter, 2, MidpointRounding.AwayFromZero);
            }
            else
            {
                product.CostPrice = Math.Round(producedUnitCost, 2, MidpointRounding.AwayFromZero);
            }
            product.UpdatedAt = now;
        }

        if (product.BranchId == Guid.Empty)
        {
            product.BranchId = branch.Id;
        }
        if (product.Status != ProductStatus.Active)
        {
            product.Status = ProductStatus.Active;
            product.UpdatedAt = now;
        }

        // 4. Sinh mã phiếu SX-yyyyMMdd-NNN theo số thứ tự lớn nhất hiện có (gồm cả phiếu đã xóa mềm để tránh trùng unique index)
        string datePart = BusinessDateResolver.ToLocal(now).ToString("yyyyMMdd");
        string prefix = $"SX-{datePart}-";
        List<string> existingCodes = await _productionRepository.GetOrderCodesByPrefixAsync(tenantId, prefix, cancellationToken);
        int maxSequence = 0;
        foreach (string existingCode in existingCodes)
        {
            if (existingCode.Length > prefix.Length
                && int.TryParse(existingCode.AsSpan(prefix.Length), out int seq)
                && seq > maxSequence)
            {
                maxSequence = seq;
            }
        }

        string createdByName = !string.IsNullOrWhiteSpace(_tenantContext.CurrentUserName)
            ? _tenantContext.CurrentUserName!
            : "Chủ cửa hàng";

        ProductionOrder productionOrder = new ProductionOrder
        {
            Id = Uuid7.NewGuid(),
            TenantId = tenantId,
            Code = $"{prefix}{(maxSequence + 1):D3}",
            ProductId = product.Id,
            BranchId = branch.Id,
            Quantity = Math.Round(request.Quantity, 3),
            ProductStockBefore = Math.Round(productStockBefore, 3),
            ProductStockAfter = productStockAfter,
            TotalCost = Math.Round(totalCost, 2),
            Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
            Status = "Completed",
            CreatedByName = createdByName,
            CreatedBy = _tenantContext.CurrentUserId == Guid.Empty ? null : _tenantContext.CurrentUserId,
            Product = product,
            Branch = branch,
            CreatedAt = now
        };

        foreach (ProductionOrderDetail comp in orderComponents)
        {
            comp.ProductionOrderId = productionOrder.Id;
            productionOrder.Components.Add(comp);
        }

        await _productionRepository.AddOrderAsync(productionOrder, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToDto(productionOrder);
    }

    private static List<ResolvedComponentRequest> ResolveRequestedComponents(
        CreateProductionOrderRequest request,
        Product product)
    {
        List<ResolvedComponentRequest> fromRequest = (request.Components ?? new List<CreateProductionComponentItem>())
            .Where(c => c.ProductId != Guid.Empty && c.PerUnitQty > 0m)
            .GroupBy(c => c.ProductId)
            .Select(g => new ResolvedComponentRequest(
                ProductId: g.Key,
                PerUnitQty: g.Sum(x => x.PerUnitQty),
                FallbackCost: g.First().CostPrice))
            .ToList();

        if (fromRequest.Count > 0)
        {
            return fromRequest;
        }

        return product.Components
            .Where(c => !c.IsDeleted && c.Quantity > 0m)
            .Select(c => new ResolvedComponentRequest(
                ProductId: c.ComponentProductId,
                PerUnitQty: c.Quantity,
                FallbackCost: c.ComponentProduct?.CostPrice))
            .ToList();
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

    private sealed record ResolvedComponentRequest(
        Guid ProductId,
        decimal PerUnitQty,
        decimal? FallbackCost);
}
