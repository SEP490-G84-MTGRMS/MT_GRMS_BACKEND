using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Branches.Dtos;
using MT_GRMS.Application.Branches.Validators;
using MT_GRMS.Application.Catalog;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Inventory;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Branches;

public class BranchProductService : IBranchProductService
{
    private readonly IBranchProductRepository _repository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext _tenantContext;

    public BranchProductService(
        IBranchProductRepository repository,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext)
    {
        _repository = repository;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
    }

    public async Task<PagedResult<BranchProductDto>> GetBranchProductsAsync(
        Guid branchId,
        BranchProductQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        var effectiveBranchId = BranchScopeGuard.ResolveEffectiveBranchId(
            _tenantContext,
            branchId == Guid.Empty ? null : branchId) ?? Guid.Empty;

        if (effectiveBranchId != Guid.Empty)
        {
            var branch = await _repository.GetBranchByIdAsync(effectiveBranchId, cancellationToken);
            if (branch == null || branch.IsDeleted)
            {
                throw new NotFoundException("Chi nhánh", effectiveBranchId);
            }
        }

        var pageIndex = Math.Max(1, filter.PageIndex);
        var pageSize = Math.Clamp(filter.PageSize, 1, 1000);

        var (items, totalCount) = await _repository.GetPagedBranchProductsAsync(
            effectiveBranchId,
            filter,
            pageIndex,
            pageSize,
            cancellationToken);

        return new PagedResult<BranchProductDto>
        {
            Items = items,
            Page = pageIndex,
            PageSize = pageSize,
            TotalItems = totalCount
        };
    }

    public async Task<IReadOnlyList<BranchSummaryDto>> GetBranchSummariesAsync(
        CancellationToken cancellationToken = default)
    {
        var summaries = await _repository.GetBranchSummariesAsync(cancellationToken);
        if (BranchScopeGuard.IsBranchScopedEmployee(_tenantContext))
        {
            var assigned = BranchScopeGuard.ResolveRequiredBranchId(_tenantContext, Guid.Empty);
            return summaries.Where(s => s.Id == assigned).ToList();
        }
        return summaries;
    }

    public async Task<IReadOnlyList<AssignableBranchProductDto>> GetAssignableProductsAsync(
        Guid branchId,
        CancellationToken cancellationToken = default)
    {
        BranchScopeGuard.EnsureCanAccessBranch(_tenantContext, branchId);

        var branch = await _repository.GetBranchByIdAsync(branchId, cancellationToken);
        if (branch == null || branch.IsDeleted)
        {
            throw new NotFoundException("Chi nhánh", branchId);
        }

        return await _repository.GetAssignableProductsForBranchAsync(branchId, cancellationToken);
    }

    public async Task<IReadOnlyList<BranchProductDto>> AssignProductsAsync(
        Guid branchId,
        AssignBranchProductsCommand command,
        CancellationToken cancellationToken = default)
    {
        var validator = new AssignBranchProductsValidator();
        var validationResult = await validator.ValidateAsync(command, cancellationToken);
        if (!validationResult.IsValid)
        {
            throw new BusinessException("VALIDATION_ERROR", validationResult.Errors.First().ErrorMessage);
        }

        var branch = await _repository.GetBranchByIdAsync(branchId, cancellationToken);
        if (branch == null || branch.IsDeleted)
        {
            throw new NotFoundException("Chi nhánh", branchId);
        }

        var requestedProductIds = (command.Items is { Count: > 0 }
            ? command.Items.Where(i => i != null && i.ProductId != Guid.Empty).Select(i => i.ProductId)
            : (command.ProductIds ?? new List<Guid>()).Where(id => id != Guid.Empty))
            .Distinct()
            .ToList();

        var assignedList = new List<BranchProductDto>();

        foreach (var productId in requestedProductIds)
        {
            var existing = await _repository.GetBranchProductAsync(branchId, productId, cancellationToken);
            if (existing != null)
            {
                continue;
            }

            var product = await _repository.GetProductByIdAsync(productId, cancellationToken);
            if (product == null || product.IsDeleted)
            {
                continue;
            }

            if (product.Status != ProductStatus.Active)
            {
                throw new BusinessException(
                    "PRODUCT_INACTIVE",
                    $"Không thể gán sản phẩm '{product.Name}' đang ngưng kinh doanh vào chi nhánh.");
            }

            var effectiveRetail = command.DefaultRetailPrice is > 0
                ? command.DefaultRetailPrice.Value
                : product.GetBaseSellingPrice();
            var latestCost = await _repository.GetLatestImportCostAsync(branchId, productId, cancellationToken)
                ?? (product.CostPrice ?? 0m);
            var shelfLocation = command.ShelfLocation ?? "Kệ hàng";

            Product targetProduct;
            if (product.BranchId == Guid.Empty)
            {
                product.BranchId = branchId;
                var baseUnit = product.Units?.FirstOrDefault(u => !u.IsDeleted && u.IsBaseUnit);
                if (baseUnit != null)
                {
                    baseUnit.Price = effectiveRetail;
                    baseUnit.UpdatedAt = DateTime.UtcNow;
                }
                else
                {
                    product.Units?.Add(new ProductUnit
                    {
                        TenantId = _tenantContext.CurrentTenantId,
                        ProductId = product.Id,
                        UnitName = product.BaseUnit,
                        ConversionRate = 1.00m,
                        Price = effectiveRetail,
                        IsBaseUnit = true,
                        IsPurchaseUnit = true
                    });
                }
                product.UpdatedAt = DateTime.UtcNow;
                targetProduct = product;
            }
            else
            {
                targetProduct = new Product
                {
                    Id = Guid.NewGuid(),
                    TenantId = _tenantContext.CurrentTenantId,
                    BranchId = branchId,
                    CategoryId = product.CategoryId,
                    ProductCode = product.ProductCode,
                    Barcode = product.Barcode,
                    Name = product.Name,
                    BaseUnit = product.BaseUnit,
                    CostPrice = product.CostPrice,
                    MinStock = product.MinStock,
                    MaxStock = product.MaxStock,
                    VatRate = product.VatRate,
                    TaxCategory = product.TaxCategory,
                    ProductType = product.ProductType,
                    Status = ProductStatus.Active,
                    ImageUrls = product.ImageUrls?.ToList() ?? new List<string>(),
                    Description = product.Description,
                    InternalNote = product.InternalNote,
                    HasBatches = product.HasBatches,
                    NearExpiryThresholdDays = product.NearExpiryThresholdDays,
                    IsFavorite = product.IsFavorite,
                    IsRawMaterial = product.IsRawMaterial,
                    SellRawByWeight = product.SellRawByWeight,
                    EligibleForVatReduction = product.EligibleForVatReduction
                };
                foreach (var u in (product.Units ?? []).Where(u => !u.IsDeleted))
                {
                    targetProduct.Units.Add(new ProductUnit
                    {
                        TenantId = _tenantContext.CurrentTenantId,
                        ProductId = targetProduct.Id,
                        UnitName = u.UnitName,
                        ConversionRate = u.ConversionRate,
                        Price = u.IsBaseUnit ? effectiveRetail : u.Price,
                        Barcode = u.Barcode,
                        IsBaseUnit = u.IsBaseUnit,
                        IsPurchaseUnit = u.IsPurchaseUnit
                    });
                }
                await _repository.AddProductAsync(targetProduct, cancellationToken);
            }

            var existingStocks = await _repository.GetBranchStocksByProductAsync(branchId, targetProduct.Id, cancellationToken);
            if (!existingStocks.Any())
            {
                await _repository.AddBranchStockAsync(new BranchStock
                {
                    TenantId = _tenantContext.CurrentTenantId,
                    BranchId = branchId,
                    ProductId = targetProduct.Id,
                    QuantityOnHand = 0.000m,
                    QuantityReserved = 0.000m,
                    LandedCostPerUnit = latestCost,
                    RetailPrice = effectiveRetail,
                    Status = "Active",
                    ShelfLocation = shelfLocation,
                    ZoneArea = "Khu vực trưng bày"
                }, cancellationToken);
            }

            assignedList.Add(new BranchProductDto
            {
                Id = targetProduct.Id,
                BranchId = branch.Id,
                BranchCode = branch.BranchCode,
                BranchName = branch.Name,
                ProductId = targetProduct.Id,
                Name = targetProduct.Name,
                Sku = targetProduct.ProductCode,
                Barcode = targetProduct.Barcode ?? string.Empty,
                Category = product.Category?.Name ?? "Khác",
                Unit = targetProduct.BaseUnit,
                StockUnit = targetProduct.BaseUnit,
                PurchaseToStockRate = 1m,
                RetailPrice = effectiveRetail,
                CostPrice = latestCost,
                AverageCost = latestCost,
                CurrentStock = 0,
                MinStockLevel = targetProduct.MinStock,
                HasActiveSupplierSource = true,
                LostSupplierSource = false,
                MinOrderQuantity = 0,
                Status = targetProduct.Status.ToString(),
                ShelfLocation = shelfLocation,
                AssignedDate = DateTime.UtcNow
            });
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return assignedList;
    }

    public async Task<BranchProductDto> UpdateProductAsync(
        Guid branchId,
        Guid productId,
        UpdateBranchProductCommand command,
        CancellationToken cancellationToken = default)
    {
        var validator = new UpdateBranchProductValidator();
        var validationResult = await validator.ValidateAsync(command, cancellationToken);
        if (!validationResult.IsValid)
        {
            throw new BusinessException("VALIDATION_ERROR", validationResult.Errors.First().ErrorMessage);
        }

        var branch = await _repository.GetBranchByIdAsync(branchId, cancellationToken);
        if (branch == null || branch.IsDeleted)
        {
            throw new NotFoundException("Chi nhánh", branchId);
        }

        var product = await _repository.GetBranchProductAsync(branchId, productId, cancellationToken);
        if (product == null || product.IsDeleted)
        {
            throw new NotFoundException("Sản phẩm", productId);
        }

        ApplyUnitPriceUpdates(product, command.UnitPrices);

        if (!string.IsNullOrWhiteSpace(command.Name))
        {
            var trimmedName = command.Name.Trim();
            if (trimmedName.Length > 200)
            {
                throw new BusinessException("VALIDATION_ERROR", "Tên sản phẩm không được vượt quá 200 ký tự.");
            }
            if (!string.Equals(product.Name, trimmedName, StringComparison.Ordinal))
            {
                product.Name = trimmedName;
            }
        }

        var retailToPersist = ResolveBranchRetailPrice(command, product.GetBaseSellingPrice());
        if (retailToPersist > 0)
        {
            var baseUnit = product.Units?.FirstOrDefault(u => !u.IsDeleted && u.IsBaseUnit);
            if (baseUnit != null)
            {
                baseUnit.Price = retailToPersist;
                baseUnit.UpdatedAt = DateTime.UtcNow;
            }
            else
            {
                product.Units?.Add(new ProductUnit
                {
                    TenantId = _tenantContext.CurrentTenantId,
                    ProductId = product.Id,
                    UnitName = product.BaseUnit,
                    ConversionRate = 1.00m,
                    Price = retailToPersist,
                    IsBaseUnit = true,
                    IsPurchaseUnit = true
                });
            }
        }

        if (!string.IsNullOrWhiteSpace(command.Status))
        {
            product.Status = string.Equals(command.Status, "Active", StringComparison.OrdinalIgnoreCase)
                ? ProductStatus.Active
                : ProductStatus.Inactive;
        }

        product.UpdatedAt = DateTime.UtcNow;
        var shelfLocation = string.IsNullOrWhiteSpace(command.ShelfLocation) ? null : command.ShelfLocation.Trim();

        var stocks = await _repository.GetBranchStocksByProductAsync(branchId, productId, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        await _repository.SyncBranchStockCatalogAsync(
            branchId,
            productId,
            product.GetBaseSellingPrice(),
            product.Status.ToString(),
            shelfLocation,
            cancellationToken);

        return await BuildDtoAsync(branch, product, shelfLocation, stocks, cancellationToken);
    }

    public async Task<BranchProductDto> ToggleStatusAsync(
        Guid branchId,
        Guid productId,
        string status,
        CancellationToken cancellationToken = default)
    {
        var branch = await _repository.GetBranchByIdAsync(branchId, cancellationToken);
        if (branch == null || branch.IsDeleted)
        {
            throw new NotFoundException("Chi nhánh", branchId);
        }

        var product = await _repository.GetBranchProductAsync(branchId, productId, cancellationToken);
        if (product == null || product.IsDeleted)
        {
            throw new NotFoundException("Sản phẩm", productId);
        }

        if (string.IsNullOrWhiteSpace(status)
            || (!string.Equals(status.Trim(), "Active", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(status.Trim(), "Inactive", StringComparison.OrdinalIgnoreCase)))
        {
            throw new BusinessException("VALIDATION_ERROR", "Trạng thái kinh doanh chỉ có thể là 'Active' hoặc 'Inactive'.");
        }

        var normalizedStatus = string.Equals(status.Trim(), "Active", StringComparison.OrdinalIgnoreCase) ? "Active" : "Inactive";
        product.Status = normalizedStatus == "Active" ? ProductStatus.Active : ProductStatus.Inactive;
        product.UpdatedAt = DateTime.UtcNow;

        var stocks = await _repository.GetBranchStocksByProductAsync(branchId, productId, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        await _repository.SyncBranchStockCatalogAsync(
            branchId,
            productId,
            product.GetBaseSellingPrice(),
            normalizedStatus,
            stocks.FirstOrDefault()?.ShelfLocation,
            cancellationToken);

        return await BuildDtoAsync(branch, product, stocks.FirstOrDefault()?.ShelfLocation, stocks, cancellationToken);
    }

    public async Task RemoveProductAsync(
        Guid branchId,
        Guid productId,
        CancellationToken cancellationToken = default)
    {
        var branch = await _repository.GetBranchByIdAsync(branchId, cancellationToken);
        if (branch == null || branch.IsDeleted)
        {
            throw new NotFoundException("Chi nhánh", branchId);
        }

        var product = await _repository.GetBranchProductAsync(branchId, productId, cancellationToken);
        var stocks = await _repository.GetBranchStocksByProductAsync(branchId, productId, cancellationToken);

        if (product == null && !stocks.Any())
        {
            return;
        }

        var productName = product?.Name ?? productId.ToString();
        var baseUnit = product?.BaseUnit ?? "Cái";

        var totalCurrentStock = stocks.Sum(s => s.QuantityOnHand);
        if (totalCurrentStock > 0)
        {
            throw new BusinessException(
                "CANNOT_REMOVE_PRODUCT_WITH_STOCK",
                $"Không thể gỡ sản phẩm '{productName}' khỏi chi nhánh '{branch.Name}' khi tồn kho thực tế vẫn còn ({totalCurrentStock} {baseUnit}). Vui lòng điều chuyển hoặc xuất kho hết trước.");
        }

        var totalReserved = stocks.Sum(s => s.QuantityReserved);
        if (totalReserved > 0)
        {
            throw new BusinessException(
                "CANNOT_REMOVE_PRODUCT_WITH_RESERVED_STOCK",
                $"Không thể gỡ sản phẩm '{productName}' khỏi chi nhánh '{branch.Name}' khi đang có {totalReserved} {baseUnit} tạm giữ trong các đơn hàng chờ xuất.");
        }

        if (product != null)
        {
            _repository.RemoveProduct(product);
        }

        if (stocks.Any())
        {
            _repository.RemoveBranchStocks(stocks);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    private async Task<BranchProductDto> BuildDtoAsync(
        Domain.Entities.SaaS.Branch branch,
        Product product,
        string? shelfLocation,
        IReadOnlyList<BranchStock> stocks,
        CancellationToken cancellationToken)
    {
        var uniqueLotSupplierIds = stocks
            .Where(s => s.SupplierId.HasValue)
            .Select(s => s.SupplierId!.Value)
            .Distinct()
            .ToList();
        Guid? displaySupplierId = uniqueLotSupplierIds.Count == 1 ? uniqueLotSupplierIds[0] : null;

        var latestImportCost = await _repository.GetLatestImportCostAsync(branch.Id, product.Id, cancellationToken)
            ?? (product.CostPrice ?? 0m);

        var effectiveRetail = product.GetBaseSellingPrice();
        var stockUnit = string.IsNullOrWhiteSpace(product.BaseUnit) ? "Cái" : product.BaseUnit.Trim();
        var purchaseUnit = product.Units?.FirstOrDefault(u => !u.IsDeleted && u.IsPurchaseUnit);
        var purchaseUnitName = purchaseUnit?.UnitName?.Trim() ?? stockUnit;
        var purchaseRate = purchaseUnit != null && purchaseUnit.ConversionRate > 0m ? purchaseUnit.ConversionRate : 1m;
        var sellable = stocks.Sum(s => BranchStockAvailability.GetSellableAvailable(s));
        var physicalQty = stocks.Sum(s => s.QuantityOnHand);
        var stockAvgCost = physicalQty > 0m
            ? Math.Round(stocks.Sum(s => s.QuantityOnHand * s.LandedCostPerUnit) / physicalQty, 2)
            : 0m;
        var averageCost = stockAvgCost > 0m ? stockAvgCost : latestImportCost;

        return new BranchProductDto
        {
            Id = product.Id,
            BranchId = branch.Id,
            BranchCode = branch.BranchCode,
            BranchName = branch.Name,
            ProductId = product.Id,
            Name = product.Name,
            Sku = product.ProductCode,
            Barcode = product.Barcode ?? string.Empty,
            Category = product.Category?.Name ?? "Khác",
            Unit = purchaseUnitName,
            StockUnit = stockUnit,
            PurchaseToStockRate = purchaseRate,
            RetailPrice = effectiveRetail,
            CostPrice = latestImportCost,
            AverageCost = averageCost,
            CurrentStock = sellable,
            MinStockLevel = product.MinStock,
            SupplierId = displaySupplierId,
            HasActiveSupplierSource = true,
            LostSupplierSource = false,
            PrimarySupplierCode = stocks.FirstOrDefault()?.Supplier?.Code ?? string.Empty,
            PrimarySupplierName = stocks.FirstOrDefault()?.Supplier?.Name ?? string.Empty,
            MinOrderQuantity = 0,
            Status = product.Status.ToString(),
            ShelfLocation = shelfLocation,
            AssignedDate = product.CreatedAt
        };
    }

    private static void ApplyUnitPriceUpdates(
        Product product,
        List<BranchProductUnitPriceDto>? unitPrices)
    {
        if (unitPrices is not { Count: > 0 })
        {
            return;
        }

        var unitById = (product.Units ?? [])
            .Where(u => !u.IsDeleted)
            .ToDictionary(u => u.Id, u => u);

        foreach (var row in unitPrices)
        {
            if (row.Price <= 0 || row.Price > 1_000_000_000m)
            {
                throw new BusinessException(
                    "VALIDATION_ERROR",
                    $"Giá bán theo đơn vị '{row.UnitName}' phải lớn hơn 0 và không vượt quá 1.000.000.000 VNĐ.");
            }

            if (!row.UnitId.HasValue || row.UnitId.Value == Guid.Empty)
            {
                continue;
            }

            if (unitById.TryGetValue(row.UnitId.Value, out var unit))
            {
                unit.Price = row.Price;
                unit.UpdatedAt = DateTime.UtcNow;
            }
        }
    }

    /// <summary>
    /// Giá ĐVT cơ sở: ưu tiên dòng base trong UnitPrices, không thì RetailPrice.
    /// </summary>
    private static decimal ResolveBranchRetailPrice(UpdateBranchProductCommand command, decimal masterSellingPrice)
    {
        if (command.UnitPrices is { Count: > 0 })
        {
            var baseRow = command.UnitPrices.FirstOrDefault(u => u.IsBaseUnit)
                ?? command.UnitPrices.OrderBy(u => u.ConversionRate <= 0 ? 1m : u.ConversionRate).First();
            if (baseRow.Price > 0)
            {
                return baseRow.Price;
            }
        }

        if (command.RetailPrice > 0)
        {
            return command.RetailPrice;
        }

        return masterSellingPrice > 0 ? masterSellingPrice : 0m;
    }
}
