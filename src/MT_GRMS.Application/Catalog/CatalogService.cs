using System.Text.RegularExpressions;
using MT_GRMS.Application.Catalog.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Catalog;

public class CatalogService : ICatalogService
{
    private static readonly Regex ProductCodeRegex = new(@"^[A-Z0-9_-]{1,50}$", RegexOptions.Compiled);
    private const decimal MaxAllowedPrice = 1_000_000_000m;
    private readonly IProductRepository _productRepository;
    private readonly ICategoryRepository _categoryRepository;
    private readonly IProductPriceHistoryRepository? _priceHistoryRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext _tenantContext;
    private readonly ICloudinaryService? _cloudinaryService;

    public CatalogService(
        IProductRepository productRepository,
        ICategoryRepository categoryRepository,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext)
        : this(productRepository, categoryRepository, null, unitOfWork, tenantContext, null)
    {
    }

    public CatalogService(
        IProductRepository productRepository,
        ICategoryRepository categoryRepository,
        IProductPriceHistoryRepository? priceHistoryRepository,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext,
        ICloudinaryService? cloudinaryService = null)
    {
        _productRepository = productRepository;
        _categoryRepository = categoryRepository;
        _priceHistoryRepository = priceHistoryRepository;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
        _cloudinaryService = cloudinaryService;
    }

    private static ProductResponse MapToResponse(
        Product p,
        bool canViewCostPrice = true,
        bool hasOrders = false,
        BranchProduct? branchOverride = null)
    {
        var imageUrls = p.ImageUrls != null && p.ImageUrls.Any() ? p.ImageUrls : new List<string>();
        var avatar = imageUrls.FirstOrDefault();

        var activeUnits = p.Units?.Where(u => !u.IsDeleted).ToList() ?? new List<ProductUnit>();
        var purchaseUnitEntity = activeUnits.FirstOrDefault(u => u.IsPurchaseUnit);
        var baseUnitEntity = activeUnits.FirstOrDefault(u => u.IsBaseUnit);
        var isBaseUnitPurchaseUnit = purchaseUnitEntity != null
            ? purchaseUnitEntity.IsBaseUnit
            : (baseUnitEntity?.IsPurchaseUnit ?? !activeUnits.Any(u => !u.IsBaseUnit && u.IsPurchaseUnit));
        var purchaseUnitName = purchaseUnitEntity?.UnitName ?? p.BaseUnit;

        var effectiveSellingPrice = branchOverride?.SellingPriceOverride ?? p.SellingPrice;
        var effectiveProcessedPrice = branchOverride?.ProcessedSellingPricePerKg ?? p.ProcessedSellingPricePerKg;
        var effectiveStatus = !string.IsNullOrWhiteSpace(branchOverride?.Status) ? branchOverride!.Status : p.Status.ToString();

        var unitPrices = new List<ProductUnitResponse>
        {
            new()
            {
                Id = baseUnitEntity?.Id ?? Guid.Empty,
                ProductId = p.Id,
                UnitName = p.BaseUnit,
                ConversionRate = 1.00m,
                Price = effectiveSellingPrice,
                Barcode = p.Barcode,
                IsBaseUnit = true,
                IsPurchaseUnit = isBaseUnitPurchaseUnit,
                CreatedAt = p.CreatedAt,
                UpdatedAt = p.UpdatedAt
            }
        };

        if (activeUnits.Count > 0)
        {
            unitPrices.AddRange(activeUnits
                .Where(u => !u.IsBaseUnit)
                .OrderBy(u => u.ConversionRate)
                .ThenBy(u => u.UnitName)
                .Select(u => new ProductUnitResponse
            {
                Id = u.Id,
                ProductId = u.ProductId,
                UnitName = u.UnitName,
                ConversionRate = u.ConversionRate,
                Price = u.Price,
                Barcode = u.Barcode,
                IsBaseUnit = false,
                IsPurchaseUnit = u.IsPurchaseUnit,
                CreatedAt = u.CreatedAt,
                UpdatedAt = u.UpdatedAt
            }));
        }

        var comboComponents = (p.Components ?? Enumerable.Empty<ProductComponent>())
            .Where(c => !c.IsDeleted)
            .OrderBy(c => c.SortOrder)
            .ThenBy(c => c.CreatedAt)
            .Select(c => new ComboComponentDto(
                c.Id.ToString(),
                c.ComponentProductId,
                c.ComponentProduct?.ProductCode ?? string.Empty,
                c.ComponentProduct?.Name ?? string.Empty,
                c.ComponentProduct?.BaseUnit ?? "Cái",
                c.Quantity,
                c.ComponentProduct?.CostPrice ?? 0m,
                c.ComponentProduct?.SellingPrice ?? 0m))
            .ToList();

        return new ProductResponse(
            p.Id,
            p.ProductCode,
            p.Barcode,
            p.Name,
            p.CategoryId,
            p.Category?.Name ?? "Chưa phân loại",
            p.BaseUnit,
            effectiveSellingPrice,
            canViewCostPrice ? p.CostPrice : null,
            p.MinStock,
            p.MaxStock,
            p.VatRate,
            p.ProductType,
            effectiveStatus,
            avatar,
            p.Description,
            p.InternalNote,
            p.HasBatches,
            p.IsFavorite,
            p.CreatedAt,
            p.UpdatedAt,
            imageUrls,
            hasOrders,
            p.TaxCategory ?? "STANDARD_1PCT",
            p.EligibleForVatReduction,
            isBaseUnitPurchaseUnit,
            purchaseUnitName,
            unitPrices,
            p.AllowRepack,
            p.SellRawByWeight,
            effectiveProcessedPrice,
            p.NearExpiryThresholdDays,
            p.IsRawMaterial,
            comboComponents
        );
    }

    public async Task<PagedResult<ProductResponse>> GetProductsPagedAsync(ProductQueryFilter filter, CancellationToken cancellationToken = default)
    {
        var (items, totalCount) = await _productRepository.GetPagedListAsync(filter, cancellationToken);
        var canSeeCost = CanViewCostPrice();
        var itemIds = items.Select(x => x.Id).ToList();
        var productIdsWithOrders = await _productRepository.GetProductIdsWithOrdersAsync(itemIds, cancellationToken) ?? new HashSet<Guid>();
        var branchProductMap = filter.BranchId.HasValue && filter.BranchId.Value != Guid.Empty
            ? (await _productRepository.GetBranchProductMapAsync(filter.BranchId.Value, itemIds, cancellationToken)) ?? new Dictionary<Guid, BranchProduct>()
            : new Dictionary<Guid, BranchProduct>();

        var dtos = items.Select(p =>
        {
            branchProductMap.TryGetValue(p.Id, out var branchOverride);
            return MapToResponse(p, canSeeCost, productIdsWithOrders.Contains(p.Id), branchOverride);
        }).ToList();

        return new PagedResult<ProductResponse>
        {
            Items = dtos,
            Page = Math.Max(1, filter.PageIndex),
            PageSize = Math.Clamp(filter.PageSize, 1, 100),
            TotalItems = totalCount
        };
    }

    public async Task<ProductResponse?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var product = await _productRepository.GetByIdWithCategoryAsync(id, cancellationToken);
        if (product == null) return null;

        var hasOrders = await _productRepository.HasOrdersAsync(id, cancellationToken);
        return MapToResponse(product, CanViewCostPrice(), hasOrders);
    }

    public async Task<ProductResponse> CreateProductAsync(ProductCreateRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ArgumentException("Tên sản phẩm không được để trống.");
        }

        var trimmedName = request.Name.Trim();
        if (trimmedName.Length > 200)
        {
            throw new ArgumentException("Tên sản phẩm không được vượt quá 200 ký tự.");
        }

        if (string.IsNullOrWhiteSpace(request.BaseUnit))
        {
            throw new ArgumentException("Tên đơn vị cơ bản không được để trống.");
        }

        var trimmedBaseUnit = request.BaseUnit.Trim();
        if (trimmedBaseUnit.Length > 30)
        {
            throw new ArgumentException("Tên đơn vị cơ bản không được vượt quá 30 ký tự.");
        }

        if (request.IsRawMaterial)
        {
            if (request.SellingPrice < 0 || request.SellingPrice > MaxAllowedPrice)
            {
                throw new ArgumentException("Giá bán không được nhỏ hơn 0 hoặc vượt quá 1.000.000.000 đ.");
            }
        }
        else if (request.SellingPrice <= 0 || request.SellingPrice > MaxAllowedPrice)
        {
            throw new ArgumentException("Giá bán phải lớn hơn 0 và không vượt quá 1.000.000.000 đ.");
        }

        if (request.VatRate < 0 || request.VatRate > 100)
        {
            throw new ArgumentException("Thuế suất VAT phải nằm trong khoảng 0% đến 100%.");
        }

        if (request.NearExpiryThresholdDays.HasValue && (request.NearExpiryThresholdDays.Value < 1 || request.NearExpiryThresholdDays.Value > 3650))
        {
            throw new ArgumentException("Số ngày cảnh báo cận hạn phải nằm trong khoảng từ 1 đến 3650 ngày.");
        }

        if (request.AllowRepack && request.ProcessedSellingPricePerKg.HasValue &&
            (request.ProcessedSellingPricePerKg.Value <= 0 || request.ProcessedSellingPricePerKg.Value > MaxAllowedPrice))
        {
            throw new ArgumentException("Giá khi đóng khay (đ/kg) phải lớn hơn 0 và không vượt quá 1.000.000.000 đ.");
        }

        if (!string.IsNullOrWhiteSpace(request.Status) && !Enum.TryParse<ProductStatus>(request.Status.Trim(), true, out _))
        {
            throw new ArgumentException("Trạng thái sản phẩm không hợp lệ (chỉ chấp nhận Active, Inactive, Discontinued).");
        }

        if (request.CostPrice.HasValue && (request.CostPrice.Value < 0 || request.CostPrice.Value > MaxAllowedPrice))
        {
            throw new ArgumentException("Giá vốn không được nhỏ hơn 0 hoặc vượt quá 1.000.000.000 đ.");
        }

        if (request.MinStock < 0 || request.MaxStock < request.MinStock)
        {
            throw new ArgumentException("Định mức tồn kho không hợp lệ (Tồn tối đa phải lớn hơn hoặc bằng tồn tối thiểu).");
        }

        var trimmedDescription = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        if (trimmedDescription != null && trimmedDescription.Length > 1000)
        {
            throw new ArgumentException("Mô tả sản phẩm không được vượt quá 1000 ký tự.");
        }

        var trimmedInternalNote = string.IsNullOrWhiteSpace(request.InternalNote) ? null : request.InternalNote.Trim();
        if (trimmedInternalNote != null && trimmedInternalNote.Length > 500)
        {
            throw new ArgumentException("Ghi chú nội bộ không được vượt quá 500 ký tự.");
        }

        if (request.CategoryId == Guid.Empty)
        {
            throw new ArgumentException("Vui lòng chọn nhóm hàng hợp lệ.");
        }

        var category = await _categoryRepository.GetByIdAsync(request.CategoryId, cancellationToken);
        if (category == null)
        {
            throw new BusinessException("CATEGORY_NOT_FOUND", "Nhóm hàng không tồn tại trong hệ thống.");
        }

        string code;
        if (string.IsNullOrWhiteSpace(request.ProductCode))
        {
            var maxCode = await _productRepository.GetMaxSequentialCodeAsync("SP", 8, cancellationToken);
            var nextNumber = 1;
            if (!string.IsNullOrWhiteSpace(maxCode) && maxCode.Length == 8 && int.TryParse(maxCode[2..], out var currentMax))
            {
                nextNumber = currentMax + 1;
            }

            code = $"SP{nextNumber:D6}";
            while (await _productRepository.ExistsByCodeAsync(code, null, cancellationToken))
            {
                nextNumber++;
                code = $"SP{nextNumber:D6}";
            }
        }
        else
        {
            code = request.ProductCode.Trim().ToUpper();
            if (code.Length > 50 || !ProductCodeRegex.IsMatch(code))
            {
                throw new ArgumentException("Mã hàng không được vượt quá 50 ký tự và chỉ gồm chữ cái không dấu, số, gạch ngang/dưới.");
            }
            if (await _productRepository.ExistsByCodeAsync(code, null, cancellationToken))
            {
                throw new BusinessException("PRODUCT_CODE_EXISTS", $"Mã sản phẩm '{code}' đã tồn tại trong hệ thống.");
            }
        }

        string? barcode = string.IsNullOrWhiteSpace(request.Barcode) ? null : request.Barcode.Trim();
        if (!string.IsNullOrWhiteSpace(barcode))
        {
            if (barcode.Length > 50 || barcode.Any(char.IsWhiteSpace))
            {
                throw new ArgumentException("Mã vạch không hợp lệ (tối đa 50 ký tự, không chứa khoảng trắng).");
            }
            if (await _productRepository.ExistsByBarcodeAsync(barcode, null, cancellationToken))
            {
                throw new BusinessException("PRODUCT_BARCODE_EXISTS", $"Mã vạch '{barcode}' đã được sử dụng bởi sản phẩm khác.");
            }
        }

        var imageUrls = BuildOrderedImageList(request.ImageUrl, request.ImageUrls);

        if (imageUrls.Any(u => !CloudinaryDataUrlHelper.IsDataImageUrl(u) && u.Length > 500))
        {
            throw new ArgumentException("Đường dẫn ảnh hàng hóa không được vượt quá 500 ký tự.");
        }

        imageUrls = await CloudinaryDataUrlHelper.ResolveImageUrlsAsync(
            _cloudinaryService,
            imageUrls,
            "mtgrms/products",
            $"product-{code}",
            cancellationToken);

        var productStatus = !string.IsNullOrWhiteSpace(request.Status) && Enum.TryParse<ProductStatus>(request.Status, true, out var parsedStatus)
            ? parsedStatus
            : ProductStatus.Active;

        var hasComponents = request.ComboComponents != null && request.ComboComponents.Count > 0;
        var resolvedProductType = !string.IsNullOrWhiteSpace(request.ProductType)
            ? request.ProductType.Trim().ToUpperInvariant()
            : (hasComponents ? "MANUFACTURED" : "STANDARD");

        var (components, computedBomCost) = await BuildBomComponentsAsync(
            Guid.NewGuid(),
            request.ComboComponents,
            cancellationToken);

        var product = new Product
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            Name = trimmedName,
            CategoryId = request.CategoryId,
            Category = category,
            ProductCode = code,
            Barcode = barcode,
            BaseUnit = trimmedBaseUnit,
            CostPrice = hasComponents && (!request.CostPrice.HasValue || request.CostPrice.Value <= 0)
                ? computedBomCost
                : request.CostPrice,
            SellingPrice = request.SellingPrice,
            MinStock = request.MinStock,
            MaxStock = request.MaxStock,
            VatRate = request.VatRate,
            ProductType = resolvedProductType,
            Status = productStatus,
            ImageUrls = imageUrls,
            Description = trimmedDescription,
            InternalNote = trimmedInternalNote,
            HasBatches = request.HasBatches || request.AllowRepack,
            NearExpiryThresholdDays = NormalizeNearExpiryDays(request.NearExpiryThresholdDays),
            AllowRepack = request.AllowRepack,
            IsRawMaterial = request.IsRawMaterial,
            SellRawByWeight = request.SellRawByWeight,
            ProcessedSellingPricePerKg = ResolveProcessedPrice(request.AllowRepack, request.ProcessedSellingPricePerKg, request.SellingPrice),
            IsFavorite = request.IsFavorite,
            IsActive = true,
            TaxCategory = string.IsNullOrWhiteSpace(request.TaxCategory) ? "STANDARD_1PCT" : request.TaxCategory.Trim().ToUpperInvariant(),
            EligibleForVatReduction = request.EligibleForVatReduction
        };

        foreach (var comp in components)
        {
            comp.ParentProductId = product.Id;
            product.Components.Add(comp);
        }

        product.Units.Add(new ProductUnit(
            product.Id,
            product.BaseUnit,
            1.00m,
            product.SellingPrice,
            null,
            isBaseUnit: true,
            isPurchaseUnit: request.IsBaseUnitPurchaseUnit)
        {
            TenantId = _tenantContext.CurrentTenantId
        });

        await _productRepository.AddAsync(product, cancellationToken);
        await _productRepository.EnsureBranchProductsForActiveBranchesAsync(product, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var reloaded = await _productRepository.GetByIdWithCategoryAsync(product.Id, cancellationToken);
        return MapToResponse(reloaded ?? product, CanViewCostPrice());
    }

    public async Task<ProductResponse> UpdateProductAsync(Guid id, ProductUpdateRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ArgumentException("Tên sản phẩm không được để trống.");
        }

        var trimmedName = request.Name.Trim();
        if (trimmedName.Length > 200)
        {
            throw new ArgumentException("Tên sản phẩm không được vượt quá 200 ký tự.");
        }

        if (string.IsNullOrWhiteSpace(request.BaseUnit))
        {
            throw new ArgumentException("Tên đơn vị cơ bản không được để trống.");
        }

        if (request.BaseUnit.Trim().Length > 30)
        {
            throw new ArgumentException("Tên đơn vị cơ bản không được vượt quá 30 ký tự.");
        }

        if (request.IsRawMaterial)
        {
            if (request.SellingPrice < 0 || request.SellingPrice > MaxAllowedPrice)
            {
                throw new ArgumentException("Giá bán không được nhỏ hơn 0 hoặc vượt quá 1.000.000.000 đ.");
            }
        }
        else if (request.SellingPrice <= 0 || request.SellingPrice > MaxAllowedPrice)
        {
            throw new ArgumentException("Giá bán phải lớn hơn 0 và không vượt quá 1.000.000.000 đ.");
        }

        if (request.VatRate < 0 || request.VatRate > 100)
        {
            throw new ArgumentException("Thuế suất VAT phải nằm trong khoảng 0% đến 100%.");
        }

        if (request.NearExpiryThresholdDays.HasValue && (request.NearExpiryThresholdDays.Value < 1 || request.NearExpiryThresholdDays.Value > 3650))
        {
            throw new ArgumentException("Số ngày cảnh báo cận hạn phải nằm trong khoảng từ 1 đến 3650 ngày.");
        }

        if (request.AllowRepack && request.ProcessedSellingPricePerKg.HasValue &&
            (request.ProcessedSellingPricePerKg.Value <= 0 || request.ProcessedSellingPricePerKg.Value > MaxAllowedPrice))
        {
            throw new ArgumentException("Giá khi đóng khay (đ/kg) phải lớn hơn 0 và không vượt quá 1.000.000.000 đ.");
        }

        if (!string.IsNullOrWhiteSpace(request.Status) && !Enum.TryParse<ProductStatus>(request.Status.Trim(), true, out _))
        {
            throw new ArgumentException("Trạng thái sản phẩm không hợp lệ (chỉ chấp nhận Active, Inactive, Discontinued).");
        }

        if (request.CostPrice.HasValue && (request.CostPrice.Value < 0 || request.CostPrice.Value > MaxAllowedPrice))
        {
            throw new ArgumentException("Giá vốn không được nhỏ hơn 0 hoặc vượt quá 1.000.000.000 đ.");
        }

        if (request.MinStock < 0 || request.MaxStock < request.MinStock)
        {
            throw new ArgumentException("Định mức tồn kho không hợp lệ (Tồn tối đa phải lớn hơn hoặc bằng tồn tối thiểu).");
        }

        var trimmedDescription = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        if (trimmedDescription != null && trimmedDescription.Length > 1000)
        {
            throw new ArgumentException("Mô tả sản phẩm không được vượt quá 1000 ký tự.");
        }

        var trimmedInternalNote = string.IsNullOrWhiteSpace(request.InternalNote) ? null : request.InternalNote.Trim();
        if (trimmedInternalNote != null && trimmedInternalNote.Length > 500)
        {
            throw new ArgumentException("Ghi chú nội bộ không được vượt quá 500 ký tự.");
        }

        var product = await _productRepository.GetByIdWithCategoryAsync(id, cancellationToken);
        if (product == null)
        {
            throw new NotFoundException("Sản phẩm", id);
        }

        if (request.CategoryId == Guid.Empty)
        {
            throw new ArgumentException("Vui lòng chọn nhóm hàng hợp lệ.");
        }

        var category = await _categoryRepository.GetByIdAsync(request.CategoryId, cancellationToken);
        if (category == null)
        {
            throw new BusinessException("CATEGORY_NOT_FOUND", "Nhóm hàng không tồn tại trong hệ thống.");
        }

        if (!string.IsNullOrWhiteSpace(request.Barcode) && request.Barcode.Trim() != product.Barcode)
        {
            var trimmedBarcode = request.Barcode.Trim();
            if (trimmedBarcode.Length > 50 || trimmedBarcode.Any(char.IsWhiteSpace))
            {
                throw new ArgumentException("Mã vạch không hợp lệ (tối đa 50 ký tự, không chứa khoảng trắng).");
            }
            if (await _productRepository.ExistsByBarcodeAsync(trimmedBarcode, id, cancellationToken))
            {
                throw new BusinessException("PRODUCT_BARCODE_EXISTS", $"Mã vạch '{trimmedBarcode}' đã được sử dụng bởi sản phẩm khác.");
            }
            product.Barcode = trimmedBarcode;
        }
        else if (string.IsNullOrWhiteSpace(request.Barcode))
        {
            product.Barcode = null;
        }

        var oldPrice = product.SellingPrice;
        var newPrice = request.SellingPrice;
        if (oldPrice != newPrice)
        {
            var costSnapshot = request.CostPrice ?? product.CostPrice;
            var isBelowCost = costSnapshot.HasValue && newPrice < costSnapshot.Value;
            var history = new ProductPriceHistory
            {
                Id = Guid.NewGuid(),
                TenantId = _tenantContext.CurrentTenantId,
                ProductId = product.Id,
                ProductUnitId = product.Units.FirstOrDefault(u => u.IsBaseUnit && !u.IsDeleted)?.Id,
                BranchId = null,
                PriceScope = "MASTER",
                PriceType = "SELLING_PRICE",
                OldPrice = oldPrice,
                NewPrice = newPrice,
                CostPriceSnapshot = costSnapshot,
                IsBelowCost = isBelowCost,
                ManagerApprovedBy = null,
                ManagerApprovalReason = null,
                ChangedByUserId = !string.IsNullOrWhiteSpace(_tenantContext.CurrentRawUserId)
                    ? _tenantContext.CurrentRawUserId
                    : (_tenantContext.CurrentUserId != Guid.Empty ? _tenantContext.CurrentUserId.ToString() : "SYSTEM"),
                ChangedByUserName = !string.IsNullOrWhiteSpace(_tenantContext.CurrentUserName)
                    ? _tenantContext.CurrentUserName
                    : (!string.IsNullOrEmpty(_tenantContext.CurrentRole) ? _tenantContext.CurrentRole : "Quản lý"),
                Reason = isBelowCost ? "Điều chỉnh giá bán (Dưới giá vốn)" : "Điều chỉnh giá bán",
                CreatedAt = DateTime.UtcNow
            };
            if (_priceHistoryRepository != null)
            {
                await _priceHistoryRepository.AddAsync(history, cancellationToken);
            }
        }

        product.Name = trimmedName;
        product.CategoryId = request.CategoryId;
        product.Category = category;
        product.BaseUnit = string.IsNullOrWhiteSpace(request.BaseUnit) ? product.BaseUnit : request.BaseUnit.Trim();
        var nextMinStock = request.MinStock ?? product.MinStock;
        var nextMaxStock = request.MaxStock ?? product.MaxStock;
        if (nextMinStock < 0 || nextMaxStock < nextMinStock)
        {
            throw new ArgumentException("Định mức tồn kho không hợp lệ (Tồn tối đa phải lớn hơn hoặc bằng tồn tối thiểu).");
        }

        product.CostPrice = request.CostPrice;
        product.SellingPrice = request.SellingPrice;
        product.MinStock = nextMinStock;
        product.MaxStock = nextMaxStock;
        product.VatRate = request.VatRate;
        if (!string.IsNullOrWhiteSpace(request.Status) && Enum.TryParse<ProductStatus>(request.Status, true, out var updatedStatus))
        {
            product.Status = updatedStatus;
        }
        product.Description = trimmedDescription;
        product.InternalNote = trimmedInternalNote;
        product.HasBatches = request.HasBatches || request.AllowRepack;
        product.NearExpiryThresholdDays = NormalizeNearExpiryDays(request.NearExpiryThresholdDays);
        product.AllowRepack = request.AllowRepack;
        product.IsRawMaterial = request.IsRawMaterial;
        product.SellRawByWeight = request.SellRawByWeight;
        product.ProcessedSellingPricePerKg = ResolveProcessedPrice(request.AllowRepack, request.ProcessedSellingPricePerKg, request.SellingPrice);
        product.IsFavorite = request.IsFavorite;
        product.TaxCategory = request.TaxCategory ?? product.TaxCategory ?? "STANDARD_1PCT";
        product.EligibleForVatReduction = request.EligibleForVatReduction;
        product.UpdatedAt = DateTime.UtcNow;

        if (!string.IsNullOrWhiteSpace(request.ProductType))
        {
            product.ProductType = request.ProductType.Trim().ToUpperInvariant();
        }
        else if (request.ComboComponents != null && request.ComboComponents.Count > 0)
        {
            product.ProductType = "MANUFACTURED";
        }

        if (request.ComboComponents != null)
        {
            var (components, computedBomCost) = await BuildBomComponentsAsync(product.Id, request.ComboComponents, cancellationToken);
            await _productRepository.ReplaceProductComponentsAsync(product, components, cancellationToken);
            if (components.Count > 0 && (!request.CostPrice.HasValue || request.CostPrice.Value <= 0))
            {
                product.CostPrice = computedBomCost;
            }
        }

        if (product.Units != null && product.Units.Any())
        {
            var baseUnitEntity = product.Units.FirstOrDefault(u => !u.IsDeleted && u.IsBaseUnit);
            if (baseUnitEntity != null)
            {
                baseUnitEntity.UnitName = product.BaseUnit;
                baseUnitEntity.Price = product.SellingPrice;
                baseUnitEntity.ConversionRate = 1.00m;
                if (request.IsBaseUnitPurchaseUnit.HasValue)
                {
                    baseUnitEntity.IsPurchaseUnit = request.IsBaseUnitPurchaseUnit.Value;
                    if (request.IsBaseUnitPurchaseUnit.Value)
                    {
                        foreach (var otherUnit in product.Units.Where(u => !u.IsDeleted && u.Id != baseUnitEntity.Id && u.IsPurchaseUnit))
                        {
                            otherUnit.IsPurchaseUnit = false;
                        }
                    }
                }
            }
            else if (request.IsBaseUnitPurchaseUnit.HasValue)
            {
                product.Units.Add(new ProductUnit(
                    product.Id,
                    product.BaseUnit,
                    1.00m,
                    product.SellingPrice,
                    null,
                    isBaseUnit: true,
                    isPurchaseUnit: request.IsBaseUnitPurchaseUnit.Value)
                {
                    TenantId = _tenantContext.CurrentTenantId
                });
                if (request.IsBaseUnitPurchaseUnit.Value)
                {
                    foreach (var otherUnit in product.Units.Where(u => !u.IsDeleted && !u.IsBaseUnit && u.IsPurchaseUnit))
                    {
                        otherUnit.IsPurchaseUnit = false;
                    }
                }
            }
        }
        else if (request.IsBaseUnitPurchaseUnit.HasValue && product.Units != null)
        {
            product.Units.Add(new ProductUnit(
                product.Id,
                product.BaseUnit,
                1.00m,
                product.SellingPrice,
                null,
                isBaseUnit: true,
                isPurchaseUnit: request.IsBaseUnitPurchaseUnit.Value)
            {
                TenantId = _tenantContext.CurrentTenantId
            });
        }

        if (request.ImageUrls != null)
        {
            var orderedInputs = BuildOrderedImageList(request.ImageUrl, request.ImageUrls);
            if (orderedInputs.Any(u => !CloudinaryDataUrlHelper.IsDataImageUrl(u) && u.Length > 500))
            {
                throw new ArgumentException("Đường dẫn ảnh hàng hóa không được vượt quá 500 ký tự.");
            }
            product.ImageUrls = await CloudinaryDataUrlHelper.ResolveImageUrlsAsync(
                _cloudinaryService,
                orderedInputs,
                "mtgrms/products",
                $"product-{product.ProductCode}",
                cancellationToken);
        }
        else if (request.ImageUrl != null)
        {
            if (string.IsNullOrWhiteSpace(request.ImageUrl))
            {
                product.ImageUrls = new List<string>();
            }
            else
            {
                var trimmedPrimary = request.ImageUrl.Trim();
                if (!CloudinaryDataUrlHelper.IsDataImageUrl(trimmedPrimary) && trimmedPrimary.Length > 500)
                {
                    throw new ArgumentException("Đường dẫn ảnh hàng hóa không được vượt quá 500 ký tự.");
                }
                var resolvedUrl = await CloudinaryDataUrlHelper.ResolveImageUrlAsync(
                    _cloudinaryService,
                    trimmedPrimary,
                    "mtgrms/products",
                    $"product-{product.ProductCode}",
                    cancellationToken);
                if (!string.IsNullOrWhiteSpace(resolvedUrl))
                {
                    product.ImageUrls = BuildOrderedImageList(resolvedUrl, product.ImageUrls);
                }
            }
        }

        _productRepository.Update(product);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var reloaded = await _productRepository.GetByIdWithCategoryAsync(product.Id, cancellationToken);
        return MapToResponse(reloaded ?? product, CanViewCostPrice());
    }

    private static List<string> BuildOrderedImageList(string? primaryImageUrl, IEnumerable<string>? imageUrls)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (!string.IsNullOrWhiteSpace(primaryImageUrl))
        {
            var trimmedPrimary = primaryImageUrl.Trim();
            if (seen.Add(trimmedPrimary))
            {
                result.Add(trimmedPrimary);
            }
        }

        if (imageUrls != null)
        {
            foreach (var raw in imageUrls)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var trimmed = raw.Trim();
                if (seen.Add(trimmed))
                {
                    result.Add(trimmed);
                }
            }
        }

        return result;
    }

    public async Task DeleteProductAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var product = await _productRepository.GetByIdAsync(id, cancellationToken);
        if (product == null)
        {
            throw new NotFoundException("Sản phẩm", id);
        }

        if (await _productRepository.HasOrdersAsync(id, cancellationToken))
        {
            throw new BusinessException("PRODUCT_HAS_ORDERS", "Sản phẩm đã có đơn hàng (Order) phát sinh, không thể xóa mà chỉ được phép chuyển sang trạng thái Ngừng kinh doanh.");
        }

        await _productRepository.DeleteWithUnitsAsync(product, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    public async Task<ProductResponse?> GetByBarcodeAsync(string barcode, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(barcode)) return null;
        var trimmed = barcode.Trim();
        var list = await _productRepository.FindAsync(p => p.Barcode == trimmed || p.ProductCode == trimmed, cancellationToken);
        var p = list.FirstOrDefault();
        if (p == null) return null;

        return MapToResponse(p, CanViewCostPrice());
    }

    public async Task<IReadOnlyList<ProductResponse>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var (items, _) = await _productRepository.GetPagedListAsync(new ProductQueryFilter { PageSize = 1000 }, cancellationToken);
        var canSeeCost = CanViewCostPrice();
        var itemIds = items.Select(x => x.Id).ToList();
        var productIdsWithOrders = await _productRepository.GetProductIdsWithOrdersAsync(itemIds, cancellationToken);
        return items.Select(p => MapToResponse(p, canSeeCost, productIdsWithOrders.Contains(p.Id))).ToList();
    }

    public async Task<PagedResult<ProductPriceHistoryDto>> GetPriceHistoryAsync(Guid productId, ProductPriceHistoryQuery query, CancellationToken cancellationToken = default)
    {
        if (productId == Guid.Empty)
            throw new ArgumentException("Mã sản phẩm không hợp lệ.", nameof(productId));
        ArgumentNullException.ThrowIfNull(query);

        query.Page = Math.Max(1, query.Page);
        query.PageSize = Math.Clamp(query.PageSize, 1, 100);
        query.SearchTerm = string.IsNullOrWhiteSpace(query.SearchTerm) ? null : query.SearchTerm.Trim();
        if (query.SearchTerm?.Length > 100)
            throw new ArgumentException("Từ khóa tìm kiếm không được vượt quá 100 ký tự.", nameof(query.SearchTerm));

        query.PriceScope = string.IsNullOrWhiteSpace(query.PriceScope)
            ? null
            : query.PriceScope.Trim().ToUpperInvariant();
        if (query.PriceScope is not null and not "MASTER" and not "BRANCH")
            throw new ArgumentException("Phạm vi giá chỉ nhận MASTER hoặc BRANCH.", nameof(query.PriceScope));
        if (query.BranchId == Guid.Empty)
            query.BranchId = null;
        if (query.ProductUnitId == Guid.Empty)
            query.ProductUnitId = null;
        if (query.FromDate.HasValue && query.ToDate.HasValue && query.FromDate > query.ToDate)
            throw new ArgumentException("Ngày bắt đầu không được sau ngày kết thúc.");

        if (_priceHistoryRepository == null)
            return new PagedResult<ProductPriceHistoryDto> { Page = query.Page, PageSize = query.PageSize };

        var (items, totalCount) = await _priceHistoryRepository.GetPagedByProductIdAsync(productId, query, cancellationToken);
        var dtos = items.Select(h => new ProductPriceHistoryDto(
            h.Id,
            h.ProductId,
            h.BranchId,
            h.Branch?.Name,
            h.ProductUnitId,
            h.ProductUnit?.UnitName,
            h.PriceScope,
            h.PriceType,
            h.OldPrice,
            h.NewPrice,
            h.CostPriceSnapshot,
            h.IsBelowCost,
            h.ManagerApprovedBy,
            h.ManagerApprovalReason,
            h.ChangedByUserId,
            h.ChangedByUserName,
            h.Reason,
            DateTime.SpecifyKind(h.CreatedAt, DateTimeKind.Utc)
        )).ToList();

        return new PagedResult<ProductPriceHistoryDto>
        {
            Items = dtos,
            Page = query.Page,
            PageSize = query.PageSize,
            TotalItems = totalCount
        };
    }

    private bool CanViewCostPrice()
    {
        var role = _tenantContext.CurrentRole;
        return role is "SUPER_ADMIN" or "STORE_OWNER" or "BRANCH_MANAGER" or "StoreOwner" or "Manager";
    }

    /// <summary>
    /// AllowRepack tắt → null. Bật mà không gửi / ≤ 0 → mặc định = RAW (SellingPrice).
    /// </summary>
    private static decimal? ResolveProcessedPrice(bool allowRepack, decimal? processed, decimal sellingPrice)
    {
        if (!allowRepack)
        {
            return null;
        }

        if (processed is > 0)
        {
            return processed;
        }

        return sellingPrice > 0 ? sellingPrice : null;
    }

    private async Task<(List<ProductComponent> Components, decimal TotalCost)> BuildBomComponentsAsync(
        Guid parentProductId,
        List<ComboComponentDto>? rawComponents,
        CancellationToken cancellationToken)
    {
        if (rawComponents == null || rawComponents.Count == 0)
        {
            return (new List<ProductComponent>(), 0m);
        }

        var merged = rawComponents
            .Where(c => c.ProductId != Guid.Empty && c.Quantity > 0 && c.ProductId != parentProductId)
            .GroupBy(c => c.ProductId)
            .Select((g, idx) => new
            {
                ProductId = g.Key,
                Quantity = g.Sum(x => x.Quantity),
                FallbackCost = g.First().CostPrice ?? 0m,
                SortOrder = idx
            })
            .ToList();

        if (merged.Count == 0)
        {
            return (new List<ProductComponent>(), 0m);
        }

        var compIds = merged.Select(m => m.ProductId).ToList();
        var compProducts = (await _productRepository.GetProductsByIdsAsync(compIds, cancellationToken))
                           ?? new Dictionary<Guid, Product>();

        var result = new List<ProductComponent>();
        decimal totalCost = 0m;

        foreach (var item in merged)
        {
            compProducts.TryGetValue(item.ProductId, out var compProduct);
            var unitCost = compProduct?.CostPrice ?? item.FallbackCost;
            totalCost += Math.Round(unitCost * item.Quantity, 2);

            result.Add(new ProductComponent
            {
                Id = Guid.NewGuid(),
                TenantId = _tenantContext.CurrentTenantId,
                ParentProductId = parentProductId,
                ComponentProductId = item.ProductId,
                Quantity = item.Quantity,
                SortOrder = item.SortOrder,
                CreatedAt = DateTime.UtcNow
            });
        }

        return (result, Math.Round(totalCost, 2));
    }

    private static int? NormalizeNearExpiryDays(int? days)
        => days is > 0 ? days : null;
}
