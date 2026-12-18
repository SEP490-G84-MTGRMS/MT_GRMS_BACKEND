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

    /// <summary>
    /// Xây dựng danh sách đơn vị tính (đơn vị cơ bản + các đơn vị quy đổi) và xác định đơn vị nhập hàng mặc định.
    /// </summary>
    private static (List<ProductUnitResponse> UnitPrices, bool IsBaseUnitPurchaseUnit, string PurchaseUnitName) BuildUnitPriceList(Product p)
    {
        var activeUnits = new List<ProductUnit>();
        if (p.Units != null)
        {
            foreach (var u in p.Units)
            {
                if (!u.IsDeleted)
                {
                    activeUnits.Add(u);
                }
            }
        }

        var baseUnitEntity = activeUnits.FirstOrDefault(u => u.IsBaseUnit);
        var purchaseUnitEntity = activeUnits.FirstOrDefault(u => u.IsPurchaseUnit);

        bool isBaseUnitPurchaseUnit;
        if (purchaseUnitEntity != null)
        {
            isBaseUnitPurchaseUnit = purchaseUnitEntity.IsBaseUnit;
        }
        else if (baseUnitEntity != null)
        {
            isBaseUnitPurchaseUnit = baseUnitEntity.IsPurchaseUnit;
        }
        else
        {
            var hasOtherPurchaseUnit = activeUnits.Any(u => !u.IsBaseUnit && u.IsPurchaseUnit);
            isBaseUnitPurchaseUnit = !hasOtherPurchaseUnit;
        }

        var purchaseUnitName = purchaseUnitEntity != null ? purchaseUnitEntity.UnitName : p.BaseUnit;
        var effectiveSellingPrice = p.GetBaseSellingPrice();

        var unitPrices = new List<ProductUnitResponse>
        {
            new()
            {
                Id = baseUnitEntity != null ? baseUnitEntity.Id : Guid.Empty,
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

        var conversionUnits = activeUnits
            .Where(u => !u.IsBaseUnit)
            .OrderBy(u => u.ConversionRate)
            .ThenBy(u => u.UnitName);

        foreach (var u in conversionUnits)
        {
            unitPrices.Add(new ProductUnitResponse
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
            });
        }

        return (unitPrices, isBaseUnitPurchaseUnit, purchaseUnitName);
    }

    /// <summary>
    /// Chuyển thực thể Product sang DTO đầy đủ (ProductResponse), có ẩn/hiện giá vốn theo quyền.
    /// </summary>
    private static ProductResponse MapToResponse(
        Product p,
        bool canViewCostPrice = true,
        bool hasOrders = false)
    {
        var imageUrls = p.ImageUrls != null && p.ImageUrls.Count > 0
            ? p.ImageUrls
            : new List<string>();
        var avatar = imageUrls.FirstOrDefault();

        var (unitPrices, isBaseUnitPurchaseUnit, purchaseUnitName) = BuildUnitPriceList(p);

        var comboComponents = new List<ComboComponentDto>();
        if (p.Components != null)
        {
            var activeComponents = p.Components
                .Where(c => !c.IsDeleted)
                .OrderBy(c => c.SortOrder)
                .ThenBy(c => c.CreatedAt);

            foreach (var c in activeComponents)
            {
                var compCode = c.ComponentProduct != null ? c.ComponentProduct.ProductCode : string.Empty;
                var compName = c.ComponentProduct != null ? c.ComponentProduct.Name : string.Empty;
                var compUnit = c.ComponentProduct != null ? c.ComponentProduct.BaseUnit : "Cái";
                var compCost = c.ComponentProduct?.CostPrice ?? 0m;
                var compSellPrice = c.ComponentProduct != null ? c.ComponentProduct.GetBaseSellingPrice() : 0m;

                comboComponents.Add(new ComboComponentDto(
                    c.Id.ToString(),
                    c.ComponentProductId,
                    compCode,
                    compName,
                    compUnit,
                    c.Quantity,
                    compCost,
                    compSellPrice));
            }
        }

        var categoryName = p.Category != null ? p.Category.Name : "Chưa phân loại";
        var taxCategory = !string.IsNullOrWhiteSpace(p.TaxCategory) ? p.TaxCategory : "STANDARD_1PCT";
        decimal? costPrice = canViewCostPrice ? p.CostPrice : null;

        return new ProductResponse(
            p.Id,
            p.ProductCode,
            p.Barcode,
            p.Name,
            p.CategoryId,
            categoryName,
            p.BaseUnit,
            p.GetBaseSellingPrice(),
            costPrice,
            p.MinStock,
            p.MaxStock,
            p.VatRate,
            p.ProductType,
            p.Status.ToString(),
            avatar,
            p.Description,
            p.InternalNote,
            p.HasBatches,
            p.IsFavorite,
            p.CreatedAt,
            p.UpdatedAt,
            imageUrls,
            hasOrders,
            taxCategory,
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

    /// <summary>
    /// Chuyển thực thể Product sang DTO dành cho nhân viên (không trả giá vốn và ghi chú nội bộ).
    /// </summary>
    private static StaffProductResponse MapToStaffResponse(Product p)
    {
        var imageUrls = p.ImageUrls != null && p.ImageUrls.Count > 0
            ? p.ImageUrls
            : new List<string>();
        var avatar = imageUrls.FirstOrDefault();

        var (unitPrices, isBaseUnitPurchaseUnit, purchaseUnitName) = BuildUnitPriceList(p);
        var categoryName = p.Category != null ? p.Category.Name : "Chưa phân loại";
        var taxCategory = !string.IsNullOrWhiteSpace(p.TaxCategory) ? p.TaxCategory : "STANDARD_1PCT";

        return new StaffProductResponse(
            p.Id,
            p.ProductCode,
            p.Barcode,
            p.Name,
            p.CategoryId,
            categoryName,
            p.BaseUnit,
            p.GetBaseSellingPrice(),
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
            taxCategory,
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

    /// <summary>
    /// Lấy danh sách sản phẩm phân trang cho Chủ cửa hàng / Quản lý (có giá vốn và cờ sản phẩm đã phát sinh đơn hàng).
    /// </summary>
    public async Task<PagedResult<ProductResponse>> GetProductsPagedAsync(ProductQueryFilter filter, CancellationToken cancellationToken = default)
    {
        var (items, totalCount) = await _productRepository.GetPagedListAsync(filter, cancellationToken);

        var itemIds = items.Select(x => x.Id).ToList();
        var productIdsWithOrders = await _productRepository.GetProductIdsWithOrdersAsync(itemIds, cancellationToken);
        if (productIdsWithOrders == null)
        {
            productIdsWithOrders = new HashSet<Guid>();
        }

        var dtos = new List<ProductResponse>(items.Count);
        foreach (var product in items)
        {
            var hasOrders = productIdsWithOrders.Contains(product.Id);
            dtos.Add(MapToResponse(product, canViewCostPrice: true, hasOrders));
        }

        return new PagedResult<ProductResponse>
        {
            Items = dtos,
            Page = Math.Max(1, filter.PageIndex),
            PageSize = Math.Clamp(filter.PageSize, 1, 100),
            TotalItems = totalCount
        };
    }

    /// <summary>
    /// Lấy danh sách sản phẩm phân trang cho Nhân viên (ẩn giá vốn và ghi chú nội bộ).
    /// </summary>
    public async Task<PagedResult<StaffProductResponse>> GetStaffProductsPagedAsync(ProductQueryFilter filter, CancellationToken cancellationToken = default)
    {
        var (items, totalCount) = await _productRepository.GetPagedListAsync(filter, cancellationToken);

        var dtos = new List<StaffProductResponse>(items.Count);
        foreach (var product in items)
        {
            dtos.Add(MapToStaffResponse(product));
        }

        return new PagedResult<StaffProductResponse>
        {
            Items = dtos,
            Page = Math.Max(1, filter.PageIndex),
            PageSize = Math.Clamp(filter.PageSize, 1, 100),
            TotalItems = totalCount
        };
    }

    /// <summary>
    /// Lấy chi tiết một sản phẩm theo ID (trả null nếu không tìm thấy).
    /// </summary>
    public async Task<ProductResponse?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var product = await _productRepository.GetByIdWithCategoryAsync(id, cancellationToken);
        if (product == null)
        {
            return null;
        }

        var hasOrders = await _productRepository.HasOrdersAsync(id, cancellationToken);
        return MapToResponse(product, CanViewCostPrice(), hasOrders);
    }

    /// <summary>
    /// Tạo mới sản phẩm (validate, kiểm tra nhóm hàng, sinh/kiểm tra SKU & Barcode, upload ảnh, BOM, đơn vị quy đổi và tồn kho ban đầu).
    /// </summary>
    public async Task<ProductResponse> CreateProductAsync(ProductCreateRequest request, CancellationToken cancellationToken = default)
    {
        // Bước 1: Kiểm tra dữ liệu đầu vào
        var validation = CreateValidator.Validate(request);
        if (!validation.IsValid)
        {
            throw new ArgumentException(validation.Errors[0].ErrorMessage);
        }

        var trimmedName = request.Name.Trim();
        var trimmedBaseUnit = request.BaseUnit.Trim();

        string? trimmedDescription = null;
        if (!string.IsNullOrWhiteSpace(request.Description))
        {
            trimmedDescription = request.Description.Trim();
        }

        string? trimmedInternalNote = null;
        if (!string.IsNullOrWhiteSpace(request.InternalNote))
        {
            trimmedInternalNote = request.InternalNote.Trim();
        }

        var productStatus = ProductStatus.Active;
        if (!string.IsNullOrWhiteSpace(request.Status) && Enum.TryParse<ProductStatus>(request.Status.Trim(), true, out var parsedStatus))
        {
            productStatus = parsedStatus;
        }

        // Bước 2: Kiểm tra nhóm hàng tồn tại
        var category = await _categoryRepository.GetByIdAsync(request.CategoryId, cancellationToken);
        if (category == null)
        {
            throw new BusinessException("CATEGORY_NOT_FOUND", "Nhóm hàng không tồn tại trong hệ thống.");
        }

        // Bước 2b: Xác định chi nhánh sở hữu sản phẩm trước khi kiểm tra trùng Mã hàng / Mã vạch
        Guid resolvedBranchId = Guid.Empty;
        if (request.BranchId.HasValue && request.BranchId.Value != Guid.Empty)
        {
            resolvedBranchId = request.BranchId.Value;
        }
        else if (_tenantContext.CurrentBranchId.HasValue && _tenantContext.CurrentBranchId.Value != Guid.Empty)
        {
            resolvedBranchId = _tenantContext.CurrentBranchId.Value;
        }
        Guid? branchScopeId = resolvedBranchId != Guid.Empty ? resolvedBranchId : null;

        // Bước 3: Tự sinh hoặc kiểm tra trùng Mã hàng (SKU) và Mã vạch (Barcode) theo chi nhánh
        var code = await ResolveProductCodeAsync(request.ProductCode, branchScopeId, cancellationToken);
        var barcode = await ValidateAndNormalizeBarcodeAsync(request.Barcode, branchScopeId, cancellationToken);

        // Bước 4: Chuẩn hóa danh sách ảnh và upload lên Cloudinary (nếu có ảnh data URL)
        var imageUrls = BuildOrderedImageList(request.ImageUrl, request.ImageUrls);
        foreach (var url in imageUrls)
        {
            if (!CloudinaryDataUrlHelper.IsDataImageUrl(url) && url.Length > 500)
            {
                throw new ArgumentException("Đường dẫn ảnh hàng hóa không được vượt quá 500 ký tự.");
            }
        }

        imageUrls = await CloudinaryDataUrlHelper.ResolveImageUrlsAsync(
            _cloudinaryService,
            imageUrls,
            "mtgrms/products",
            $"product-{code}",
            cancellationToken);

        // Bước 5: Xác định loại hàng (STANDARD / MANUFACTURED) và tính định mức nguyên liệu (BOM) nếu có
        var hasComponents = request.ComboComponents != null && request.ComboComponents.Count > 0;

        string resolvedProductType;
        if (!string.IsNullOrWhiteSpace(request.ProductType))
        {
            resolvedProductType = request.ProductType.Trim().ToUpperInvariant();
        }
        else if (hasComponents)
        {
            resolvedProductType = "MANUFACTURED";
        }
        else
        {
            resolvedProductType = "STANDARD";
        }

        var (components, computedBomCost) = await BuildBomComponentsAsync(
            Guid.NewGuid(),
            request.ComboComponents,
            cancellationToken);

        decimal? resolvedCostPrice = request.CostPrice;
        if (hasComponents && (!request.CostPrice.HasValue || request.CostPrice.Value <= 0))
        {
            resolvedCostPrice = computedBomCost;
        }

        var taxCategory = "STANDARD_1PCT";
        if (!string.IsNullOrWhiteSpace(request.TaxCategory))
        {
            taxCategory = request.TaxCategory.Trim().ToUpperInvariant();
        }

        // Bước 6: Khởi tạo thực thể Product, gắn thành phần BOM và các đơn vị tính
        var product = new Product
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = resolvedBranchId,
            Name = trimmedName,
            CategoryId = request.CategoryId,
            Category = category,
            ProductCode = code,
            Barcode = barcode,
            BaseUnit = trimmedBaseUnit,
            CostPrice = resolvedCostPrice,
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
            TaxCategory = taxCategory,
            EligibleForVatReduction = request.EligibleForVatReduction
        };

        foreach (var comp in components)
        {
            comp.ParentProductId = product.Id;
            product.Components.Add(comp);
        }

        await AttachProductUnitsAsync(product, request, cancellationToken);

        // Bước 7: Khởi tạo tồn kho ban đầu vào BranchStocks (nếu có)
        await CreateInitialBranchStocksAsync(product, request, cancellationToken);

        // Bước 8: Lưu vào DB, nạp lại đầy đủ thông tin và trả về DTO
        await _productRepository.AddAsync(product, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var reloaded = await _productRepository.GetByIdWithCategoryAsync(product.Id, cancellationToken);
        return MapToResponse(reloaded ?? product, CanViewCostPrice());
    }

    /// <summary>
    /// Khởi tạo tồn kho ban đầu vào bảng BranchStocks (hỗ trợ cả hàng quản lý theo lô HSD và hàng không theo lô).
    /// </summary>
    private async Task CreateInitialBranchStocksAsync(Product product, ProductCreateRequest request, CancellationToken cancellationToken)
    {
        if (product.HasBatches)
        {
            var rawLots = new List<(DateTime ExpiryDate, decimal Quantity)>();
            var todayVn = Inventory.BranchStockAvailability.StoreToday;

            if (request.InitialLots != null && request.InitialLots.Count > 0)
            {
                var seenExpiryDates = new HashSet<DateTime>();
                foreach (var lot in request.InitialLots)
                {
                    if (lot.Quantity < 0m)
                    {
                        throw new ArgumentException("Tồn kho ban đầu không được âm.");
                    }

                    var expiryDateOnly = lot.ExpiryDate.Date;
                    if (expiryDateOnly < todayVn)
                    {
                        throw new ArgumentException("Hạn sử dụng không được nhỏ hơn ngày hiện tại.");
                    }

                    if (!seenExpiryDates.Add(expiryDateOnly))
                    {
                        throw new ArgumentException("Không được chọn trùng hạn sử dụng giữa các lô.");
                    }

                    if (lot.Quantity > 0m)
                    {
                        rawLots.Add((expiryDateOnly, lot.Quantity));
                    }
                }
            }
            else if (request.InitialStock.HasValue)
            {
                if (request.InitialStock.Value < 0m)
                {
                    throw new ArgumentException("Tồn kho ban đầu không được âm.");
                }

                if (request.InitialStock.Value > 0m)
                {
                    if (!request.InitialExpiryDate.HasValue)
                    {
                        throw new ArgumentException("Vui lòng chọn hạn sử dụng cho tồn kho ban đầu của sản phẩm quản lý theo lô.");
                    }

                    var expiryDateOnly = request.InitialExpiryDate.Value.Date;
                    if (expiryDateOnly < todayVn)
                    {
                        throw new ArgumentException("Hạn sử dụng không được nhỏ hơn ngày hiện tại.");
                    }

                    rawLots.Add((expiryDateOnly, request.InitialStock.Value));
                }
            }

            if (rawLots.Count == 0 || product.BranchId == Guid.Empty)
            {
                return;
            }

            foreach (var lot in rawLots)
            {
                await AddInitialBranchStockRecordAsync(product, hasBatches: true, lot.ExpiryDate, lot.Quantity, cancellationToken);
            }
        }
        else
        {
            if (!request.InitialStock.HasValue)
            {
                return;
            }

            if (request.InitialStock.Value < 0m)
            {
                throw new ArgumentException("Tồn kho ban đầu không được âm.");
            }

            if (request.InitialStock.Value > 0m && product.BranchId != Guid.Empty)
            {
                await AddInitialBranchStockRecordAsync(product, hasBatches: false, expiryDate: null, request.InitialStock.Value, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Tạo và thêm 1 bản ghi tồn kho ban đầu (BranchStock) cho sản phẩm.
    /// </summary>
    private async Task AddInitialBranchStockRecordAsync(
        Product product,
        bool hasBatches,
        DateTime? expiryDate,
        decimal quantity,
        CancellationToken cancellationToken)
    {
        var stockId = Uuid7.NewGuid();
        var (normalizedExpiry, batchCode) = BranchStockAvailability.ResolveLotIdentity(hasBatches, expiryDate, stockId);

        Guid? createdBy = null;
        if (_tenantContext.CurrentUserId != Guid.Empty)
        {
            createdBy = _tenantContext.CurrentUserId;
        }

        var initialBranchStock = new BranchStock
        {
            Id = stockId,
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = product.BranchId,
            ProductId = product.Id,
            BatchCode = batchCode,
            ExpiryDate = normalizedExpiry,
            QuantityOnHand = quantity,
            CreatedBy = createdBy,
            CreatedAt = DateTime.UtcNow
        };

        await _productRepository.AddInitialBranchStockAsync(initialBranchStock, cancellationToken);
    }

    /// <summary>
    /// Tự sinh mã SKU dạng SP000001 nếu người dùng để trống (tăng dần toàn Tenant để tránh trùng khi điều chuyển kho),
    /// hoặc chuẩn hóa và kiểm tra trùng mã SKU đã nhập trong phạm vi cùng chi nhánh.
    /// </summary>
    private async Task<string> ResolveProductCodeAsync(string? requestedCode, Guid? branchId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(requestedCode))
        {
            var maxCode = await _productRepository.GetMaxSequentialCodeAsync("SP", 8, cancellationToken);
            var nextNumber = 1;
            if (!string.IsNullOrWhiteSpace(maxCode) && maxCode.Length == 8 && int.TryParse(maxCode[2..], out var currentMax))
            {
                nextNumber = currentMax + 1;
            }

            var code = $"SP{nextNumber:D6}";
            while (await _productRepository.ExistsByCodeAsync(code, null, null, cancellationToken))
            {
                nextNumber++;
                code = $"SP{nextNumber:D6}";
            }

            return code;
        }

        var normalized = requestedCode.Trim().ToUpper();
        if (normalized.Length > 50 || !ProductCodeRegex.IsMatch(normalized))
        {
            throw new ArgumentException("Mã hàng không được vượt quá 50 ký tự và chỉ gồm chữ cái không dấu, số, gạch ngang/dưới.");
        }

        if (await _productRepository.ExistsByCodeAsync(normalized, null, branchId, cancellationToken))
        {
            throw new BusinessException("PRODUCT_CODE_EXISTS", $"Mã sản phẩm '{normalized}' đã tồn tại tại chi nhánh này.");
        }

        return normalized;
    }

    /// <summary>
    /// Chuẩn hóa mã vạch (Barcode) và kiểm tra định dạng / trùng lặp trong phạm vi cùng chi nhánh.
    /// </summary>
    private async Task<string?> ValidateAndNormalizeBarcodeAsync(string? requestedBarcode, Guid? branchId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(requestedBarcode))
        {
            return null;
        }

        var barcode = requestedBarcode.Trim();
        if (barcode.Length > 50 || barcode.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException("Mã vạch không hợp lệ (tối đa 50 ký tự, không chứa khoảng trắng).");
        }

        var barcodeExists = await _productRepository.ExistsByBarcodeAsync(barcode, null, branchId, cancellationToken)
            || await _productRepository.ExistsByUnitBarcodeAsync(barcode, null, branchId, cancellationToken);
        if (barcodeExists)
        {
            throw new BusinessException("PRODUCT_BARCODE_EXISTS", $"Mã vạch '{barcode}' đã được sử dụng bởi sản phẩm khác tại chi nhánh này.");
        }

        return barcode;
    }

    /// <summary>
    /// Gắn đơn vị cơ bản và kiểm tra + gắn các đơn vị quy đổi (nếu có) vào sản phẩm mới tạo.
    /// </summary>
    private async Task AttachProductUnitsAsync(Product product, ProductCreateRequest request, CancellationToken cancellationToken)
    {
        var conversionUnits = new List<ProductUnitCreateItem>();
        if (request.Units != null)
        {
            foreach (var u in request.Units)
            {
                if (!string.IsNullOrWhiteSpace(u.UnitName))
                {
                    conversionUnits.Add(u);
                }
            }
        }

        var hasConversionPurchaseUnit = conversionUnits.Any(u => u.IsPurchaseUnit);
        var baseIsPurchaseUnit = !hasConversionPurchaseUnit && request.IsBaseUnitPurchaseUnit;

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
        {
            return;
        }

        var seenUnitNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { product.BaseUnit };
        var seenBarcodes = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(product.Barcode))
        {
            seenBarcodes.Add(product.Barcode);
        }

        var assignedPurchaseUnit = baseIsPurchaseUnit;
        foreach (var u in conversionUnits)
        {
            var uName = u.UnitName.Trim();
            if (uName.Length > 30)
            {
                throw new ArgumentException($"Tên đơn vị tính '{uName}' không được vượt quá 30 ký tự.");
            }

            var lowerName = uName.ToLowerInvariant();
            if (lowerName == "khay" || lowerName == "tray" || lowerName == "hộp khay" || lowerName == "hop khay")
            {
                throw new ArgumentException("Không sử dụng đơn vị quy đổi \"Khay/Tray\".");
            }

            if (!seenUnitNames.Add(uName))
            {
                throw new ArgumentException($"Đơn vị tính '{uName}' bị trùng lặp.");
            }

            if (u.ConversionRate <= 0 || u.ConversionRate > 100_000m)
            {
                throw new ArgumentException($"Tỷ lệ quy đổi của '{uName}' phải lớn hơn 0 và không vượt quá 100.000.");
            }

            if (u.Price < 0 || u.Price > MaxAllowedPrice)
            {
                throw new ArgumentException($"Giá bán của đơn vị '{uName}' phải từ 0 đến 1.000.000.000 đ.");
            }

            string? uBarcode = null;
            if (!string.IsNullOrWhiteSpace(u.Barcode))
            {
                uBarcode = u.Barcode.Trim();
                if (uBarcode.Length > 50 || uBarcode.Any(char.IsWhiteSpace))
                {
                    throw new ArgumentException($"Mã vạch đơn vị '{uName}' không hợp lệ (tối đa 50 ký tự, không chứa khoảng trắng).");
                }

                var branchScopeId = product.BranchId != Guid.Empty ? (Guid?)product.BranchId : null;
                if (!seenBarcodes.Add(uBarcode)
                    || await _productRepository.ExistsByBarcodeAsync(uBarcode, null, branchScopeId, cancellationToken)
                    || await _productRepository.ExistsByUnitBarcodeAsync(uBarcode, null, branchScopeId, cancellationToken))
                {
                    throw new BusinessException("PRODUCT_BARCODE_EXISTS", $"Mã vạch '{uBarcode}' đã tồn tại tại chi nhánh này.");
                }
            }

            var isPurchase = false;
            if (!assignedPurchaseUnit && u.IsPurchaseUnit)
            {
                isPurchase = true;
                assignedPurchaseUnit = true;
            }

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

        if (request.SellingPrice < 0 || request.SellingPrice > MaxAllowedPrice)
        {
            throw new ArgumentException("Giá bán không được nhỏ hơn 0 hoặc vượt quá 1.000.000.000 đ.");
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

        var branchScopeId = product.BranchId != Guid.Empty ? (Guid?)product.BranchId : null;
        if (!string.IsNullOrWhiteSpace(request.Barcode) && request.Barcode.Trim() != product.Barcode)
        {
            var trimmedBarcode = request.Barcode.Trim();
            if (trimmedBarcode.Length > 50 || trimmedBarcode.Any(char.IsWhiteSpace))
            {
                throw new ArgumentException("Mã vạch không hợp lệ (tối đa 50 ký tự, không chứa khoảng trắng).");
            }
            var barcodeExists = await _productRepository.ExistsByBarcodeAsync(trimmedBarcode, id, branchScopeId, cancellationToken)
                || await _productRepository.ExistsByUnitBarcodeAsync(trimmedBarcode, id, branchScopeId, cancellationToken);
            if (barcodeExists)
            {
                throw new BusinessException("PRODUCT_BARCODE_EXISTS", $"Mã vạch '{trimmedBarcode}' đã được sử dụng bởi sản phẩm khác tại chi nhánh này.");
            }
            product.Barcode = trimmedBarcode;
        }
        else if (string.IsNullOrWhiteSpace(request.Barcode))
        {
            product.Barcode = null;
        }

        var nextBaseUnit = string.IsNullOrWhiteSpace(request.BaseUnit) ? product.BaseUnit : request.BaseUnit.Trim();
        var isChangingBatchMode = product.HasBatches != request.HasBatches;
        var isChangingBaseUnit = !string.Equals(product.BaseUnit, nextBaseUnit, StringComparison.OrdinalIgnoreCase);
        if (isChangingBatchMode || isChangingBaseUnit)
        {
            var onHandStock = await _productRepository.GetTotalOnHandStockAsync(product.Id, cancellationToken);
            if (onHandStock > 0m)
            {
                if (isChangingBatchMode)
                {
                    throw new BusinessException(
                        "PRODUCT_HAS_STOCK_BATCH_MODE_LOCKED",
                        "Không thể chuyển đổi chế độ quản lý theo lô/HSD khi sản phẩm đang còn tồn kho.");
                }

                throw new BusinessException(
                    "PRODUCT_HAS_STOCK_BASE_UNIT_LOCKED",
                    "Không thể thay đổi đơn vị cơ bản khi sản phẩm đang còn tồn kho.");
            }
        }

        product.Name = trimmedName;
        product.CategoryId = request.CategoryId;
        product.Category = category;
        product.BaseUnit = nextBaseUnit;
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
                    if (u.Price < 0 || u.Price > MaxAllowedPrice)
                    {
                        throw new ArgumentException($"Giá bán của đơn vị '{uName}' phải từ 0 đến 1.000.000.000 đ.");
                    }

                    var uBarcode = string.IsNullOrWhiteSpace(u.Barcode) ? null : u.Barcode.Trim();
                    if (!string.IsNullOrWhiteSpace(uBarcode))
                    {
                        if (uBarcode.Length > 50 || uBarcode.Any(char.IsWhiteSpace))
                        {
                            throw new ArgumentException($"Mã vạch đơn vị '{uName}' không hợp lệ.");
                        }
                        if (!seenBarcodes.Add(uBarcode)
                            || await _productRepository.ExistsByBarcodeAsync(uBarcode, product.Id, branchScopeId, cancellationToken)
                            || await _productRepository.ExistsByUnitBarcodeAsync(uBarcode, product.Id, branchScopeId, cancellationToken))
                        {
                            throw new BusinessException("PRODUCT_BARCODE_EXISTS", $"Mã vạch '{uBarcode}' đã tồn tại tại chi nhánh này.");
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

    /// <summary>
    /// Tìm sản phẩm theo mã vạch (Barcode) hoặc mã hàng (ProductCode) phục vụ quét mã POS.
    /// </summary>
    public Task<ProductResponse?> GetByBarcodeAsync(string barcode, CancellationToken cancellationToken = default)
        => GetByBarcodeAsync(barcode, null, cancellationToken);

    public async Task<ProductResponse?> GetByBarcodeAsync(string barcode, Guid? branchId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(barcode))
        {
            return null;
        }

        var trimmed = barcode.Trim();
        var list = await _productRepository.FindAsync(p => p.Barcode == trimmed || p.ProductCode == trimmed, cancellationToken);

        Product? product;
        if (branchId.HasValue && branchId.Value != Guid.Empty)
        {
            product = list.FirstOrDefault(p => p.BranchId == branchId.Value);
        }
        else if (_tenantContext.CurrentBranchId.HasValue && _tenantContext.CurrentBranchId.Value != Guid.Empty)
        {
            product = list.FirstOrDefault(p => p.BranchId == _tenantContext.CurrentBranchId.Value)
                ?? list.FirstOrDefault();
        }
        else
        {
            product = list.FirstOrDefault();
        }

        if (product == null)
        {
            return null;
        }

        return MapToResponse(product, CanViewCostPrice());
    }

    /// <summary>
    /// Lấy tối đa 1.000 sản phẩm của cửa hàng (dùng cho dropdown / danh sách tổng hợp).
    /// </summary>
    public async Task<IReadOnlyList<ProductResponse>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var (items, _) = await _productRepository.GetPagedListAsync(new ProductQueryFilter { PageSize = 1000 }, cancellationToken);
        var canSeeCost = CanViewCostPrice();
        var itemIds = items.Select(x => x.Id).ToList();
        var productIdsWithOrders = await _productRepository.GetProductIdsWithOrdersAsync(itemIds, cancellationToken);
        if (productIdsWithOrders == null)
        {
            productIdsWithOrders = new HashSet<Guid>();
        }

        var result = new List<ProductResponse>(items.Count);
        foreach (var product in items)
        {
            var hasOrders = productIdsWithOrders.Contains(product.Id);
            result.Add(MapToResponse(product, canSeeCost, hasOrders));
        }

        return result;
    }

    /// <summary>
    /// Kiểm tra vai trò hiện tại có được phép xem giá vốn sản phẩm không.
    /// </summary>
    private bool CanViewCostPrice()
    {
        var role = _tenantContext.CurrentRole;
        if (role == "SUPER_ADMIN" || role == "STORE_OWNER" || role == "BRANCH_MANAGER" || role == "StoreOwner" || role == "Manager")
        {
            return true;
        }

        return false;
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
