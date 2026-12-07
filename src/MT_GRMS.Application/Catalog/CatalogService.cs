using System.Text.RegularExpressions;
using MT_GRMS.Application.Catalog.Dtos;
using MT_GRMS.Application.Catalog.Validators;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Application.Inventory;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Catalog;

public class CatalogService : ICatalogService
{
    private static readonly Regex ProductCodeRegex = new(@"^[A-Z0-9_-]{1,50}$", RegexOptions.Compiled);
    private static readonly ProductCreateRequestValidator CreateValidator = new();
    private const decimal MaxAllowedPrice = 1_000_000_000m;
    private readonly IProductRepository _productRepository;
    private readonly ICategoryRepository _categoryRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext _tenantContext;
    private readonly ICloudinaryService? _cloudinaryService;

    public CatalogService(
        IProductRepository productRepository,
        ICategoryRepository categoryRepository,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext,
        ICloudinaryService? cloudinaryService = null)
    {
        _productRepository = productRepository;
        _categoryRepository = categoryRepository;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
        _cloudinaryService = cloudinaryService;
    }

    private static ProductResponse MapToResponse(
        Product p,
        bool canViewCostPrice = true,
        bool hasOrders = false)
    {
        var imageUrls = p.ImageUrls is { Count: > 0 } ? p.ImageUrls : new List<string>();
        var avatar = imageUrls.FirstOrDefault();

        var activeUnits = p.Units?.Where(u => !u.IsDeleted).ToList() ?? new List<ProductUnit>();
        var purchaseUnitEntity = activeUnits.FirstOrDefault(u => u.IsPurchaseUnit);
        var baseUnitEntity = activeUnits.FirstOrDefault(u => u.IsBaseUnit);
        var isBaseUnitPurchaseUnit = purchaseUnitEntity != null
            ? purchaseUnitEntity.IsBaseUnit
            : (baseUnitEntity?.IsPurchaseUnit ?? !activeUnits.Any(u => !u.IsBaseUnit && u.IsPurchaseUnit));
        var purchaseUnitName = purchaseUnitEntity?.UnitName ?? p.BaseUnit;

        var effectiveSellingPrice = p.GetBaseSellingPrice();
        var effectiveStatus = p.Status.ToString();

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
                c.ComponentProduct?.GetBaseSellingPrice() ?? 0m))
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
            p.SellRawByWeight,
            p.NearExpiryThresholdDays,
            p.IsRawMaterial,
            comboComponents,
            p.BranchId
        );
    }

    private static StaffProductResponse MapToStaffResponse(Product p)
    {
        var imageUrls = p.ImageUrls is { Count: > 0 } ? p.ImageUrls : new List<string>();
        var avatar = imageUrls.FirstOrDefault();

        var activeUnits = p.Units?.Where(u => !u.IsDeleted).ToList() ?? new List<ProductUnit>();
        var purchaseUnitEntity = activeUnits.FirstOrDefault(u => u.IsPurchaseUnit);
        var baseUnitEntity = activeUnits.FirstOrDefault(u => u.IsBaseUnit);
        var isBaseUnitPurchaseUnit = purchaseUnitEntity != null
            ? purchaseUnitEntity.IsBaseUnit
            : (baseUnitEntity?.IsPurchaseUnit ?? !activeUnits.Any(u => !u.IsBaseUnit && u.IsPurchaseUnit));
        var purchaseUnitName = purchaseUnitEntity?.UnitName ?? p.BaseUnit;

        var effectiveSellingPrice = p.GetBaseSellingPrice();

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

        return new StaffProductResponse(
            p.Id,
            p.ProductCode,
            p.Barcode,
            p.Name,
            p.CategoryId,
            p.Category?.Name ?? "Chưa phân loại",
            p.BaseUnit,
            effectiveSellingPrice,
            p.MinStock,
            p.MaxStock,
            p.VatRate,
            p.ProductType,
            p.Status.ToString(),
            avatar,
            p.Description,
            p.HasBatches,
            p.IsFavorite,
            p.CreatedAt,
            p.UpdatedAt,
            imageUrls,
            p.TaxCategory ?? "STANDARD_1PCT",
            p.EligibleForVatReduction,
            isBaseUnitPurchaseUnit,
            purchaseUnitName,
            unitPrices,
            p.SellRawByWeight,
            p.NearExpiryThresholdDays,
            p.IsRawMaterial,
            p.BranchId
        );
    }

    public async Task<PagedResult<ProductResponse>> GetProductsPagedAsync(ProductQueryFilter filter, CancellationToken cancellationToken = default)
    {
        var (items, totalCount) = await _productRepository.GetPagedListAsync(filter, cancellationToken);
        var itemIds = items.Select(x => x.Id).ToList();
        var productIdsWithOrders = await _productRepository.GetProductIdsWithOrdersAsync(itemIds, cancellationToken) ?? new HashSet<Guid>();

        var dtos = items.Select(p => MapToResponse(p, canViewCostPrice: true, productIdsWithOrders.Contains(p.Id))).ToList();

        return new PagedResult<ProductResponse>
        {
            Items = dtos,
            Page = Math.Max(1, filter.PageIndex),
            PageSize = Math.Clamp(filter.PageSize, 1, 100),
            TotalItems = totalCount
        };
    }

    public async Task<PagedResult<StaffProductResponse>> GetStaffProductsPagedAsync(ProductQueryFilter filter, CancellationToken cancellationToken = default)
    {
        var (items, totalCount) = await _productRepository.GetPagedListAsync(filter, cancellationToken);
        var dtos = items.Select(MapToStaffResponse).ToList();

        return new PagedResult<StaffProductResponse>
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
        // 1. Validate dữ liệu đầu vào qua FluentValidation (ProductCreateRequestValidator)
        var validation = CreateValidator.Validate(request);
        if (!validation.IsValid)
            throw new ArgumentException(validation.Errors[0].ErrorMessage);

        var trimmedName = request.Name.Trim();
        var trimmedBaseUnit = request.BaseUnit.Trim();
        var trimmedDescription = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        var trimmedInternalNote = string.IsNullOrWhiteSpace(request.InternalNote) ? null : request.InternalNote.Trim();
        var productStatus = !string.IsNullOrWhiteSpace(request.Status) && Enum.TryParse<ProductStatus>(request.Status.Trim(), true, out var parsedStatus)
            ? parsedStatus
            : ProductStatus.Active;

        // 2. Kiểm tra nhóm hàng tồn tại
        var category = await _categoryRepository.GetByIdAsync(request.CategoryId, cancellationToken);
        if (category == null)
            throw new BusinessException("CATEGORY_NOT_FOUND", "Nhóm hàng không tồn tại trong hệ thống.");

        // 3. Tự sinh hoặc kiểm tra trùng Mã hàng (SKU) và Mã vạch (Barcode)
        var code = await ResolveProductCodeAsync(request.ProductCode, cancellationToken);
        var barcode = await ValidateAndNormalizeBarcodeAsync(request.Barcode, cancellationToken);

        // 4. Chuẩn hóa & upload danh sách ảnh sản phẩm lên Cloudinary (nếu là data URL)
        var imageUrls = BuildOrderedImageList(request.ImageUrl, request.ImageUrls);
        if (imageUrls.Any(u => !CloudinaryDataUrlHelper.IsDataImageUrl(u) && u.Length > 500))
            throw new ArgumentException("Đường dẫn ảnh hàng hóa không được vượt quá 500 ký tự.");

        imageUrls = await CloudinaryDataUrlHelper.ResolveImageUrlsAsync(
            _cloudinaryService,
            imageUrls,
            "mtgrms/products",
            $"product-{code}",
            cancellationToken);

        // 5. Xác định loại hàng (STANDARD / MANUFACTURED) và tính định mức nguyên liệu (BOM) nếu có
        var hasComponents = request.ComboComponents != null && request.ComboComponents.Count > 0;
        var resolvedProductType = !string.IsNullOrWhiteSpace(request.ProductType)
            ? request.ProductType.Trim().ToUpperInvariant()
            : (hasComponents ? "MANUFACTURED" : "STANDARD");

        var (components, computedBomCost) = await BuildBomComponentsAsync(
            Guid.NewGuid(),
            request.ComboComponents,
            cancellationToken);

        // 6. Khởi tạo entity Product, gắn thành phần BOM và các đơn vị tính (cơ bản + quy đổi)
        var product = new Product
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = request.BranchId ?? _tenantContext.CurrentBranchId ?? Guid.Empty,
            Name = trimmedName,
            CategoryId = request.CategoryId,
            Category = category,
            ProductCode = code,
            Barcode = barcode,
            BaseUnit = trimmedBaseUnit,
            CostPrice = hasComponents && (!request.CostPrice.HasValue || request.CostPrice.Value <= 0)
                ? computedBomCost
                : request.CostPrice,
            MinStock = request.MinStock,
            MaxStock = request.MaxStock,
            VatRate = request.VatRate,
            ProductType = resolvedProductType,
            Status = productStatus,
            ImageUrls = imageUrls,
            Description = trimmedDescription,
            InternalNote = trimmedInternalNote,
            HasBatches = request.HasBatches,
            NearExpiryThresholdDays = NormalizeNearExpiryDays(request.NearExpiryThresholdDays),
            IsRawMaterial = request.IsRawMaterial,
            SellRawByWeight = request.SellRawByWeight,
            IsFavorite = request.IsFavorite,
            TaxCategory = string.IsNullOrWhiteSpace(request.TaxCategory) ? "STANDARD_1PCT" : request.TaxCategory.Trim().ToUpperInvariant(),
            EligibleForVatReduction = request.EligibleForVatReduction
        };

        foreach (var comp in components)
        {
            comp.ParentProductId = product.Id;
            product.Components.Add(comp);
        }

        await AttachProductUnitsAsync(product, request, cancellationToken);

        // 6b. Khởi tạo tồn kho ban đầu vào BranchStocks nếu người dùng nhập > 0 (hỗ trợ nhiều lô HSD)
        if (product.HasBatches)
        {
            var rawLots = new List<(DateTime? ExpiryDate, decimal Quantity)>();
            if (request.InitialLots is { Count: > 0 })
            {
                foreach (var lot in request.InitialLots)
                {
                    if (lot.Quantity < 0m)
                        throw new ArgumentException("Tồn kho ban đầu không được âm.");
                    if (lot.Quantity > 0m)
                        rawLots.Add((lot.ExpiryDate, lot.Quantity));
                }
            }
            else if (request.InitialStock.HasValue)
            {
                if (request.InitialStock.Value < 0m)
                    throw new ArgumentException("Tồn kho ban đầu không được âm.");
                if (request.InitialStock.Value > 0m)
                {
                    if (!request.InitialExpiryDate.HasValue)
                        throw new ArgumentException("Vui lòng chọn hạn sử dụng cho tồn kho ban đầu của sản phẩm quản lý theo lô.");
                    rawLots.Add((request.InitialExpiryDate, request.InitialStock.Value));
                }
            }

            if (rawLots.Count > 0 && product.BranchId != Guid.Empty)
            {
                var mergedByExpiry = rawLots
                    .GroupBy(x => x.ExpiryDate!.Value.Date)
                    .Select(g => new { ExpiryDate = g.Key, Quantity = g.Sum(x => x.Quantity) });

                foreach (var lot in mergedByExpiry)
                {
                    var stockId = Uuid7.NewGuid();
                    var (normalizedExpiry, batchCode) = BranchStockAvailability.ResolveLotIdentity(
                        true,
                        lot.ExpiryDate,
                        stockId);

                    var initialBranchStock = new BranchStock
                    {
                        Id = stockId,
                        TenantId = _tenantContext.CurrentTenantId,
                        BranchId = product.BranchId,
                        ProductId = product.Id,
                        BatchCode = batchCode,
                        ExpiryDate = normalizedExpiry,
                        QuantityOnHand = lot.Quantity,
                        CreatedBy = _tenantContext.CurrentUserId == Guid.Empty ? null : _tenantContext.CurrentUserId,
                        CreatedAt = DateTime.UtcNow
                    };
                    await _productRepository.AddInitialBranchStockAsync(initialBranchStock, cancellationToken);
                }
            }
        }
        else if (request.InitialStock.HasValue)
        {
            if (request.InitialStock.Value < 0m)
                throw new ArgumentException("Tồn kho ban đầu không được âm.");

            if (request.InitialStock.Value > 0m && product.BranchId != Guid.Empty)
            {
                var stockId = Uuid7.NewGuid();
                var (normalizedExpiry, batchCode) = BranchStockAvailability.ResolveLotIdentity(
                    false,
                    null,
                    stockId);

                var initialBranchStock = new BranchStock
                {
                    Id = stockId,
                    TenantId = _tenantContext.CurrentTenantId,
                    BranchId = product.BranchId,
                    ProductId = product.Id,
                    BatchCode = batchCode,
                    ExpiryDate = normalizedExpiry,
                    QuantityOnHand = request.InitialStock.Value,
                    CreatedBy = _tenantContext.CurrentUserId == Guid.Empty ? null : _tenantContext.CurrentUserId,
                    CreatedAt = DateTime.UtcNow
                };
                await _productRepository.AddInitialBranchStockAsync(initialBranchStock, cancellationToken);
            }
        }

        // 7. Lưu vào DB, nạp lại đầy đủ navigation (Category, Units, Components) và trả DTO
        await _productRepository.AddAsync(product, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var reloaded = await _productRepository.GetByIdWithCategoryAsync(product.Id, cancellationToken);
        return MapToResponse(reloaded ?? product, CanViewCostPrice());
    }

    private async Task<string> ResolveProductCodeAsync(string? requestedCode, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(requestedCode))
        {
            var maxCode = await _productRepository.GetMaxSequentialCodeAsync("SP", 8, cancellationToken);
            var nextNumber = 1;
            if (!string.IsNullOrWhiteSpace(maxCode) && maxCode.Length == 8 && int.TryParse(maxCode[2..], out var currentMax))
                nextNumber = currentMax + 1;

            var code = $"SP{nextNumber:D6}";
            while (await _productRepository.ExistsByCodeAsync(code, null, cancellationToken))
            {
                nextNumber++;
                code = $"SP{nextNumber:D6}";
            }
            return code;
        }

        var normalized = requestedCode.Trim().ToUpper();
        if (normalized.Length > 50 || !ProductCodeRegex.IsMatch(normalized))
            throw new ArgumentException("Mã hàng không được vượt quá 50 ký tự và chỉ gồm chữ cái không dấu, số, gạch ngang/dưới.");

        if (await _productRepository.ExistsByCodeAsync(normalized, null, cancellationToken))
            throw new BusinessException("PRODUCT_CODE_EXISTS", $"Mã sản phẩm '{normalized}' đã tồn tại trong hệ thống.");

        return normalized;
    }

    private async Task<string?> ValidateAndNormalizeBarcodeAsync(string? requestedBarcode, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(requestedBarcode))
            return null;

        var barcode = requestedBarcode.Trim();
        if (barcode.Length > 50 || barcode.Any(char.IsWhiteSpace))
            throw new ArgumentException("Mã vạch không hợp lệ (tối đa 50 ký tự, không chứa khoảng trắng).");

        if (await _productRepository.ExistsByBarcodeAsync(barcode, null, cancellationToken))
            throw new BusinessException("PRODUCT_BARCODE_EXISTS", $"Mã vạch '{barcode}' đã được sử dụng bởi sản phẩm khác.");

        return barcode;
    }

    private async Task AttachProductUnitsAsync(Product product, ProductCreateRequest request, CancellationToken cancellationToken)
    {
        var conversionUnits = (request.Units ?? [])
            .Where(u => !string.IsNullOrWhiteSpace(u.UnitName))
            .ToList();
        var baseIsPurchaseUnit = !conversionUnits.Any(u => u.IsPurchaseUnit) && request.IsBaseUnitPurchaseUnit;

        product.Units.Add(new ProductUnit(
            product.Id,
            product.BaseUnit,
            1.00m,
            request.SellingPrice,
            null,
            isBaseUnit: true,
            isPurchaseUnit: baseIsPurchaseUnit)
        {
            TenantId = _tenantContext.CurrentTenantId
        });

        if (conversionUnits.Count == 0)
            return;

        var seenUnitNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { product.BaseUnit };
        var seenBarcodes = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(product.Barcode))
            seenBarcodes.Add(product.Barcode);

        var assignedPurchaseUnit = baseIsPurchaseUnit;
        foreach (var u in conversionUnits)
        {
            var uName = u.UnitName.Trim();
            if (uName.Length > 30)
                throw new ArgumentException($"Tên đơn vị tính '{uName}' không được vượt quá 30 ký tự.");

            var lowerName = uName.ToLowerInvariant();
            if (lowerName is "khay" or "tray" or "hộp khay" or "hop khay")
                throw new ArgumentException("Không sử dụng đơn vị quy đổi \"Khay/Tray\".");

            if (!seenUnitNames.Add(uName))
                throw new ArgumentException($"Đơn vị tính '{uName}' bị trùng lặp.");

            if (u.ConversionRate <= 0 || u.ConversionRate > 100_000m)
                throw new ArgumentException($"Tỷ lệ quy đổi của '{uName}' phải lớn hơn 0 và không vượt quá 100.000.");

            if (u.Price <= 0 || u.Price > MaxAllowedPrice)
                throw new ArgumentException($"Giá bán của đơn vị '{uName}' phải lớn hơn 0 và không vượt quá 1.000.000.000 đ.");

            var uBarcode = string.IsNullOrWhiteSpace(u.Barcode) ? null : u.Barcode.Trim();
            if (!string.IsNullOrWhiteSpace(uBarcode))
            {
                if (uBarcode.Length > 50 || uBarcode.Any(char.IsWhiteSpace))
                    throw new ArgumentException($"Mã vạch đơn vị '{uName}' không hợp lệ (tối đa 50 ký tự, không chứa khoảng trắng).");

                if (!seenBarcodes.Add(uBarcode) || await _productRepository.ExistsByBarcodeAsync(uBarcode, null, cancellationToken))
                    throw new BusinessException("PRODUCT_BARCODE_EXISTS", $"Mã vạch '{uBarcode}' đã tồn tại trong hệ thống.");
            }

            var isPurchase = !assignedPurchaseUnit && u.IsPurchaseUnit;
            if (isPurchase)
                assignedPurchaseUnit = true;

            product.Units.Add(new ProductUnit(
                product.Id,
                uName,
                u.ConversionRate,
                u.Price,
                uBarcode,
                isBaseUnit: false,
                isPurchaseUnit: isPurchase)
            {
                TenantId = _tenantContext.CurrentTenantId
            });
        }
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
        product.MinStock = nextMinStock;
        product.MaxStock = nextMaxStock;
        product.VatRate = request.VatRate;
        if (!string.IsNullOrWhiteSpace(request.Status) && Enum.TryParse<ProductStatus>(request.Status, true, out var updatedStatus))
        {
            product.Status = updatedStatus;
        }
        product.Description = trimmedDescription;
        product.InternalNote = trimmedInternalNote;
        product.HasBatches = request.HasBatches;
        product.NearExpiryThresholdDays = NormalizeNearExpiryDays(request.NearExpiryThresholdDays);
        product.IsRawMaterial = request.IsRawMaterial;
        product.SellRawByWeight = request.SellRawByWeight;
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

        if (product.Units != null)
        {
            var baseUnitEntity = product.Units.FirstOrDefault(u => !u.IsDeleted && u.IsBaseUnit);
            if (baseUnitEntity != null)
            {
                baseUnitEntity.UnitName = product.BaseUnit;
                baseUnitEntity.Price = request.SellingPrice;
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
            else
            {
                var isPurchase = request.IsBaseUnitPurchaseUnit ?? !product.Units.Any(u => !u.IsDeleted && u.IsPurchaseUnit);
                product.Units.Add(new ProductUnit(
                    product.Id,
                    product.BaseUnit,
                    1.00m,
                    request.SellingPrice,
                    null,
                    isBaseUnit: true,
                    isPurchaseUnit: isPurchase)
                {
                    TenantId = _tenantContext.CurrentTenantId
                });
                if (isPurchase)
                {
                    foreach (var otherUnit in product.Units.Where(u => !u.IsDeleted && !u.IsBaseUnit && u.IsPurchaseUnit))
                    {
                        otherUnit.IsPurchaseUnit = false;
                    }
                }
            }

            // Đồng bộ danh sách đơn vị quy đổi trong 1 transaction khi request.Units được truyền lên
            if (request.Units != null)
            {
                var requestedUnits = request.Units
                    .Where(u => !string.IsNullOrWhiteSpace(u.UnitName))
                    .ToList();

                var keepIds = requestedUnits
                    .Where(u => u.Id.HasValue && u.Id.Value != Guid.Empty)
                    .Select(u => u.Id!.Value)
                    .ToHashSet();

                // 1. Soft-delete các đơn vị quy đổi không còn trong danh sách
                foreach (var existing in product.Units.Where(u => !u.IsDeleted && !u.IsBaseUnit && !keepIds.Contains(u.Id)))
                {
                    existing.IsDeleted = true;
                    existing.UpdatedAt = DateTime.UtcNow;
                }

                // 2. Validate & cập nhật hoặc thêm mới từng đơn vị quy đổi
                var seenUnitNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { product.BaseUnit };
                var seenBarcodes = new HashSet<string>(StringComparer.Ordinal);
                if (!string.IsNullOrWhiteSpace(product.Barcode))
                {
                    seenBarcodes.Add(product.Barcode);
                }

                foreach (var u in requestedUnits)
                {
                    var uName = u.UnitName.Trim();
                    if (uName.Length > 30)
                    {
                        throw new ArgumentException($"Tên đơn vị tính '{uName}' không được vượt quá 30 ký tự.");
                    }
                    if (!seenUnitNames.Add(uName))
                    {
                        throw new ArgumentException($"Đơn vị tính '{uName}' bị trùng lặp.");
                    }
                    if (u.ConversionRate <= 0 || u.ConversionRate > 100_000m)
                    {
                        throw new ArgumentException($"Tỷ lệ quy đổi của '{uName}' phải lớn hơn 0 và không vượt quá 100.000.");
                    }
                    if (u.Price <= 0 || u.Price > MaxAllowedPrice)
                    {
                        throw new ArgumentException($"Giá bán của đơn vị '{uName}' phải lớn hơn 0 và không vượt quá 1.000.000.000 đ.");
                    }

                    var uBarcode = string.IsNullOrWhiteSpace(u.Barcode) ? null : u.Barcode.Trim();
                    if (!string.IsNullOrWhiteSpace(uBarcode))
                    {
                        if (uBarcode.Length > 50 || uBarcode.Any(char.IsWhiteSpace))
                        {
                            throw new ArgumentException($"Mã vạch đơn vị '{uName}' không hợp lệ.");
                        }
                        if (!seenBarcodes.Add(uBarcode) || await _productRepository.ExistsByBarcodeAsync(uBarcode, product.Id, cancellationToken))
                        {
                            throw new BusinessException("PRODUCT_BARCODE_EXISTS", $"Mã vạch '{uBarcode}' đã tồn tại trong hệ thống.");
                        }
                    }

                    var existingUnit = u.Id.HasValue
                        ? product.Units.FirstOrDefault(x => !x.IsDeleted && !x.IsBaseUnit && x.Id == u.Id.Value)
                        : null;

                    if (existingUnit != null)
                    {
                        existingUnit.UnitName = uName;
                        existingUnit.ConversionRate = u.ConversionRate;
                        existingUnit.Price = u.Price;
                        existingUnit.Barcode = uBarcode;
                        existingUnit.IsPurchaseUnit = u.IsPurchaseUnit;
                        existingUnit.UpdatedAt = DateTime.UtcNow;
                    }
                    else
                    {
                        product.Units.Add(new ProductUnit(
                            product.Id,
                            uName,
                            u.ConversionRate,
                            u.Price,
                            uBarcode,
                            isBaseUnit: false,
                            isPurchaseUnit: u.IsPurchaseUnit)
                        {
                            TenantId = _tenantContext.CurrentTenantId
                        });
                    }
                }
            }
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

    public async Task<int> BulkUpdateStatusAsync(IReadOnlyList<Guid> productIds, string status, CancellationToken cancellationToken = default)
    {
        if (productIds == null || productIds.Count == 0)
        {
            return 0;
        }

        var normalizedStatus = string.Equals(status?.Trim(), "Discontinued", StringComparison.OrdinalIgnoreCase)
            ? nameof(ProductStatus.Inactive)
            : status?.Trim();

        if (!Enum.TryParse<ProductStatus>(normalizedStatus, true, out var targetStatus))
        {
            throw new ArgumentException("Trạng thái sản phẩm không hợp lệ (chỉ chấp nhận Active, Inactive, Discontinued).");
        }

        var distinctIds = productIds.Distinct().ToList();
        var updatedCount = 0;

        foreach (var id in distinctIds)
        {
            var product = await _productRepository.GetByIdAsync(id, cancellationToken);
            if (product == null) continue;
            product.Status = targetStatus;
            product.UpdatedAt = DateTime.UtcNow;
            _productRepository.Update(product);
            updatedCount++;
        }

        if (updatedCount > 0)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return updatedCount;
    }

    public async Task<int> BulkDeleteProductsAsync(IReadOnlyList<Guid> productIds, CancellationToken cancellationToken = default)
    {
        if (productIds == null || productIds.Count == 0)
        {
            return 0;
        }

        var distinctIds = productIds.Distinct().ToList();
        var idsWithOrders = await _productRepository.GetProductIdsWithOrdersAsync(distinctIds, cancellationToken);
        var deletedCount = 0;

        foreach (var id in distinctIds)
        {
            if (idsWithOrders.Contains(id)) continue;
            var product = await _productRepository.GetByIdAsync(id, cancellationToken);
            if (product == null) continue;
            await _productRepository.DeleteWithUnitsAsync(product, cancellationToken);
            deletedCount++;
        }

        if (deletedCount > 0)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return deletedCount;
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

    private bool CanViewCostPrice()
    {
        var role = _tenantContext.CurrentRole;
        return role is "SUPER_ADMIN" or "STORE_OWNER" or "BRANCH_MANAGER" or "StoreOwner" or "Manager";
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
            if (!compProducts.TryGetValue(item.ProductId, out var compProduct) || compProduct.IsDeleted)
            {
                throw new BusinessException(
                    "COMPONENT_PRODUCT_NOT_FOUND",
                    "Hàng thành phần không tồn tại hoặc đã bị xóa.");
            }

            if (compProduct.Status != ProductStatus.Active)
            {
                throw new BusinessException(
                    "COMPONENT_PRODUCT_INACTIVE",
                    $"Hàng thành phần \"{compProduct.Name}\" đang ngừng kinh doanh, không thể thêm làm thành phần sản xuất.");
            }

            if (!compProduct.IsRawMaterial)
            {
                throw new BusinessException(
                    "COMPONENT_PRODUCT_NOT_RAW_MATERIAL",
                    $"Hàng thành phần \"{compProduct.Name}\" không phải là hàng nguyên liệu sản xuất.");
            }

            var unitCost = compProduct.CostPrice ?? item.FallbackCost;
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
