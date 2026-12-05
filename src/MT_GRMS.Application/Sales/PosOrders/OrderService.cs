using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using MT_GRMS.Application.Batches;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Inventory;
using MT_GRMS.Application.PosOrders.Dtos;
using MT_GRMS.Application.Stocktakes;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.PosOrders;

public class OrderService : IOrderService
{
    private readonly IOrderRepository _orderRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IThermalPrintService _thermalPrintService;
    private readonly ICashbookService? _cashbookService;
    private readonly IValidator<OrderCreateRequest>? _validator;
    private readonly PosShifts.IShiftRepository? _shiftRepository;
    private readonly PosShifts.IShiftService? _shiftService;
    private readonly Promotions.IPromotionRepository? _promotionRepository;
    private readonly ITenantContext? _tenantContext;
    private readonly Notifications.NotificationOutbox? _notificationOutbox;
    private readonly IStocktakeRepository? _stocktakeRepository;
    private readonly Tax.TaxPolicy _taxPolicy;

    public OrderService(
        IOrderRepository orderRepository,
        IUnitOfWork unitOfWork,
        IThermalPrintService thermalPrintService,
        ICashbookService? cashbookService = null,
        IValidator<OrderCreateRequest>? validator = null,
        PosShifts.IShiftRepository? shiftRepository = null,
        Promotions.IPromotionRepository? promotionRepository = null,
        ITenantContext? tenantContext = null,
        PosShifts.IShiftService? shiftService = null,
        Tax.ITaxPeriodLockGuard? taxPeriodLockGuard = null,
        Notifications.INotificationService? notificationService = null,
        Notifications.NotificationOutbox? notificationOutbox = null,
        IStocktakeRepository? stocktakeRepository = null,
        IConfiguration? configuration = null)
    {
        _orderRepository = orderRepository;
        _unitOfWork = unitOfWork;
        _thermalPrintService = thermalPrintService;
        _cashbookService = cashbookService;
        _validator = validator;
        _shiftRepository = shiftRepository;
        _promotionRepository = promotionRepository;
        _tenantContext = tenantContext;
        _shiftService = shiftService;
        _ = taxPeriodLockGuard;
        _ = notificationService;
        _notificationOutbox = notificationOutbox;
        _stocktakeRepository = stocktakeRepository;
        _taxPolicy = Tax.TaxPolicy.Load(configuration);
    }

    /// <summary>
    /// Resolves the effective retail VAT rate at point of sale, automatically restoring 1.0% when
    /// Resolution 204/2025/QH15 (0.8% reduced VAT) expires on 2027-01-01 00:00:00 VN time.
    /// </summary>
    public static decimal ResolveEffectiveProductVatRate(decimal productVatRate, DateTime saleUtc, Tax.TaxPolicy? policy = null)
    {
        var baseRate = productVatRate > 0 ? productVatRate : 0.01m;
        var activePolicy = policy ?? Tax.TaxPolicy.Default;
        if (baseRate == 0.008m && !activePolicy.IsVatReductionActive(saleUtc))
        {
            return 0.01m;
        }
        return baseRate;
    }

    /// <summary>Chạy thao tác ghi trong transaction Serializable (fallback an toàn khi unit test mock IUnitOfWork).</summary>
    private async Task<T> RunInTransactionIfSupportedAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken,
        System.Data.IsolationLevel isolationLevel = System.Data.IsolationLevel.Serializable)
    {
        var executed = false;
        var result = await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            executed = true;
            return await action(ct);
        }, cancellationToken, isolationLevel);

        if (executed)
        {
            return result;
        }

        return await action(cancellationToken);
    }

    /// <summary>Xác định chi nhánh hợp lệ cho thao tác POS theo vai trò người dùng hiện tại.</summary>
    private Guid ResolvePosBranchId(Guid? requestedBranchId)
    {
        var rawBranchId = requestedBranchId ?? Guid.Empty;
        Guid resolved;
        if (_tenantContext != null)
        {
            resolved = BranchScopeGuard.ResolveRequiredBranchId(_tenantContext, rawBranchId);
        }
        else
        {
            resolved = rawBranchId;
        }

        if (resolved == Guid.Empty)
        {
            throw new BusinessException("BRANCH_REQUIRED", "Vui lòng chọn chi nhánh để bán hàng.");
        }

        return resolved;
    }

    /// <summary>Lấy danh mục sản phẩm đang bán tại quầy POS trực tiếp từ Products, ProductUnits và BranchStocks.</summary>
    public async Task<PagedResult<PosProductDto>> GetPosProductsAsync(
        PosProductQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        var branchId = ResolvePosBranchId(filter.BranchId);
        var branch = await _orderRepository.GetBranchByIdAsync(branchId, cancellationToken);
        if (branch == null)
        {
            throw new NotFoundException($"Chi nhánh với ID '{branchId}' không tồn tại.");
        }

        var pageIndex = filter.PageIndex < 1 ? 1 : filter.PageIndex;
        var pageSize = filter.PageSize < 1 ? 1 : filter.PageSize;
        if (pageSize > 500)
        {
            pageSize = 500;
        }

        var (products, stocks, totalCount) = await _orderRepository.GetPosProductsPagedAsync(
            branchId,
            filter.SearchTerm,
            pageIndex,
            pageSize,
            cancellationToken);

        var stocksByProduct = stocks
            .GroupBy(s => s.ProductId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<BranchStock>)g.ToList());

        var today = BranchStockAvailability.StoreToday;
        var utcNow = DateTime.UtcNow;
        var items = new List<PosProductDto>(products.Count);

        foreach (var product in products)
        {
            IReadOnlyList<BranchStock> productStocks;
            if (!stocksByProduct.TryGetValue(product.Id, out productStocks!))
            {
                productStocks = Array.Empty<BranchStock>();
            }

            items.Add(MapPosProductDto(product, productStocks, today, utcNow, matchedUnitId: null));
        }

        return new PagedResult<PosProductDto>
        {
            Items = items,
            Page = pageIndex,
            PageSize = pageSize,
            TotalItems = totalCount
        };
    }

    /// <summary>Tra cứu 1 sản phẩm đang bán tại chi nhánh theo Barcode/SKU của Product hoặc Barcode của ProductUnit.</summary>
    public async Task<PosProductDto> GetPosProductByBarcodeAsync(
        Guid? branchId,
        string barcode,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(barcode))
        {
            throw new BusinessException("VALIDATION_ERROR", "Vui lòng nhập mã vạch hoặc mã sản phẩm.");
        }

        var effectiveBranchId = ResolvePosBranchId(branchId);
        var trimmed = barcode.Trim();
        var (product, stocks) = await _orderRepository.GetPosProductByBarcodeAsync(
            effectiveBranchId,
            trimmed,
            cancellationToken);

        if (product == null)
        {
            throw new NotFoundException($"Không tìm thấy sản phẩm với mã '{trimmed}' tại chi nhánh hiện tại.");
        }

        // Xác định xem mã vạch quét được có thuộc ĐVT quy đổi (ProductUnit) hay không
        Guid? matchedUnitId = null;
        if (product.Units != null)
        {
            foreach (var unit in product.Units)
            {
                if (unit.IsDeleted || string.IsNullOrWhiteSpace(unit.Barcode))
                {
                    continue;
                }

                if (string.Equals(unit.Barcode.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    matchedUnitId = unit.Id;
                    break;
                }
            }
        }

        return MapPosProductDto(product, stocks, BranchStockAvailability.StoreToday, DateTime.UtcNow, matchedUnitId);
    }

    /// <summary>
    /// Thêm nhanh sản phẩm mới ngay tại quầy POS kèm tạo lô tồn kho ban đầu (BranchStocks) để bán ngay mà không bán âm.
    /// </summary>
    public Task<PosProductDto> QuickCreatePosProductAsync(
        QuickCreatePosProductRequest request,
        CancellationToken cancellationToken = default)
    {
        return RunInTransactionIfSupportedAsync(
            ct => ExecuteQuickCreatePosProductCoreAsync(request, ct),
            cancellationToken);
    }

    private async Task<PosProductDto> ExecuteQuickCreatePosProductCoreAsync(
        QuickCreatePosProductRequest request,
        CancellationToken cancellationToken)
    {
        if (request == null)
        {
            throw new BusinessException("VALIDATION_ERROR", "Dữ liệu thêm nhanh sản phẩm không được để trống.");
        }

        var trimmedName = (request.Name ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmedName))
        {
            throw new BusinessException("VALIDATION_ERROR", "Vui lòng nhập tên sản phẩm.");
        }

        if (request.SellingPrice < 0m)
        {
            throw new BusinessException("VALIDATION_ERROR", "Giá bán không được âm.");
        }

        if (request.CostPrice < 0m)
        {
            throw new BusinessException("VALIDATION_ERROR", "Giá vốn không được âm.");
        }

        if (request.InitialStock < 0m)
        {
            throw new BusinessException("VALIDATION_ERROR", "Số lượng tồn kho ban đầu không được âm.");
        }

        if (!request.SellRawByWeight && request.InitialStock % 1m != 0m)
        {
            throw new BusinessException("VALIDATION_ERROR", "Sản phẩm không bán số lẻ phải nhập số lượng tồn ban đầu là số nguyên.");
        }

        var effectiveBranchId = ResolvePosBranchId(request.BranchId);
        var branch = await _orderRepository.GetBranchByIdAsync(effectiveBranchId, cancellationToken);
        if (branch == null)
        {
            throw new NotFoundException($"Không tìm thấy chi nhánh với ID '{effectiveBranchId}'.");
        }

        var tenantId = !string.IsNullOrWhiteSpace(branch.TenantId)
            ? branch.TenantId
            : (_tenantContext?.CurrentTenantId ?? string.Empty);

        var trimmedUnit = string.IsNullOrWhiteSpace(request.BaseUnit) ? "Cái" : request.BaseUnit.Trim();
        var sku = string.IsNullOrWhiteSpace(request.Sku)
            ? $"SP{DateTime.UtcNow:yyMMddHHmmss}{Random.Shared.Next(10, 99)}"
            : request.Sku.Trim().ToUpperInvariant();
        var barcode = string.IsNullOrWhiteSpace(request.Barcode) ? sku : request.Barcode.Trim();

        var (codeExists, barcodeExists) = await _orderRepository.ExistsProductCodeOrBarcodeInBranchAsync(
            effectiveBranchId,
            sku,
            barcode,
            cancellationToken);
        if (codeExists)
        {
            throw new BusinessException("DUPLICATE_CODE", $"Mã hàng '{sku}' đã tồn tại tại chi nhánh này.");
        }
        if (barcodeExists)
        {
            throw new BusinessException("DUPLICATE_BARCODE", $"Mã vạch '{barcode}' đã tồn tại tại chi nhánh này.");
        }

        var category = await _orderRepository.GetOrCreateDefaultCategoryAsync(tenantId, request.CategoryId, cancellationToken);

        var productId = Guid.NewGuid();
        var utcNow = DateTime.UtcNow;
        var product = new Product
        {
            Id = productId,
            TenantId = tenantId,
            BranchId = effectiveBranchId,
            CategoryId = category.Id,
            Category = category,
            ProductCode = sku,
            Barcode = barcode,
            Name = trimmedName,
            BaseUnit = trimmedUnit,
            CostPrice = request.CostPrice,
            ProductType = "STANDARD",
            Status = ProductStatus.Active,
            HasBatches = request.HasBatches,
            IsRawMaterial = false,
            SellRawByWeight = request.SellRawByWeight,
            TaxCategory = "STANDARD_1PCT",
            CreatedAt = utcNow,
            UpdatedAt = utcNow
        };

        var baseUnitEntity = new ProductUnit(
            productId,
            trimmedUnit,
            1.00m,
            request.SellingPrice,
            barcode,
            isBaseUnit: true,
            isPurchaseUnit: true)
        {
            TenantId = tenantId,
            CreatedAt = utcNow
        };
        product.Units.Add(baseUnitEntity);

        BranchStock? initialStock = null;
        var stocks = new List<BranchStock>();
        if (request.InitialStock > 0m)
        {
            DateTime? expiryDateUtc = null;
            if (request.HasBatches && request.ExpiryDate.HasValue)
            {
                expiryDateUtc = DateTime.SpecifyKind(request.ExpiryDate.Value.Date, DateTimeKind.Utc);
            }

            initialStock = new BranchStock
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                BranchId = effectiveBranchId,
                ProductId = productId,
                BatchCode = $"NHAPNHANH-{utcNow:yyMMddHHmmss}",
                ManufactureDate = utcNow.Date,
                ExpiryDate = expiryDateUtc,
                QuantityOnHand = request.InitialStock,
                QuantityReserved = 0m,
                QuantityQuarantined = 0m,
                LandedCostPerUnit = request.CostPrice,
                Status = "Active",
                CreatedAt = utcNow,
                UpdatedAt = utcNow
            };
            stocks.Add(initialStock);
        }

        await _orderRepository.AddQuickProductWithStockAsync(product, initialStock, cancellationToken);
        if (initialStock != null)
        {
            var quickCost = product.CostPrice ?? request.CostPrice;
            await CreateQuickGoodsReceiptIfPossibleAsync(
                tenantId,
                effectiveBranchId,
                product,
                initialStock,
                request.InitialStock,
                quickCost,
                "Phiếu nhập nhanh khi thêm mới hàng hóa tại quầy POS",
                cancellationToken);
        }
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapPosProductDto(product, stocks, BranchStockAvailability.StoreToday, utcNow, matchedUnitId: null);
    }

    /// <summary>
    /// Nhập kho nhanh ngay tại quầy POS cho sản phẩm đã có (tự lấy giá vốn từ Products.CostPrice nếu không truyền),
    /// tự sinh chứng từ phiếu nhập GoodsReceipt và tăng lô BranchStocks để bán ngay mà không bán âm.
    /// </summary>
    public Task<PosProductDto> QuickStockInPosProductAsync(
        Guid productId,
        QuickStockInPosProductRequest request,
        CancellationToken cancellationToken = default)
    {
        return RunInTransactionIfSupportedAsync(
            ct => ExecuteQuickStockInPosProductCoreAsync(productId, request, ct),
            cancellationToken);
    }

    private async Task<PosProductDto> ExecuteQuickStockInPosProductCoreAsync(
        Guid productId,
        QuickStockInPosProductRequest request,
        CancellationToken cancellationToken)
    {
        if (request == null || request.Quantity <= 0m)
        {
            throw new BusinessException("VALIDATION_ERROR", "Số lượng nhập nhanh phải lớn hơn 0.");
        }

        var effectiveBranchId = ResolvePosBranchId(request.BranchId);
        var branch = await _orderRepository.GetBranchByIdAsync(effectiveBranchId, cancellationToken);
        if (branch == null)
        {
            throw new NotFoundException($"Không tìm thấy chi nhánh với ID '{effectiveBranchId}'.");
        }

        var productsMap = await _orderRepository.GetProductsByIdsAsync(new[] { productId }, cancellationToken);
        if (!productsMap.TryGetValue(productId, out var product))
        {
            throw new NotFoundException($"Không tìm thấy sản phẩm với ID '{productId}'.");
        }

        if (product.BranchId != effectiveBranchId || product.Status != ProductStatus.Active)
        {
            throw new BusinessException("PRODUCT_NOT_IN_BRANCH", $"Sản phẩm '{product.Name}' không thuộc danh mục đang bán của chi nhánh này.");
        }

        if (product.IsRawMaterial)
        {
            throw new BusinessException("PRODUCT_RAW_MATERIAL_NOT_FOR_SALE", $"Sản phẩm '{product.Name}' là nguyên liệu chế biến, không nhập bán lẻ trực tiếp tại POS.");
        }

        if (!product.SellRawByWeight && request.Quantity % 1m != 0m)
        {
            throw new BusinessException("VALIDATION_ERROR", $"Sản phẩm '{product.Name}' không bán số lẻ, vui lòng nhập số lượng nguyên.");
        }

        // Ưu tiên lấy giá vốn từ Products.CostPrice nếu người dùng không nhập giá mới
        decimal resolvedCost;
        if (request.CostPrice.HasValue)
        {
            resolvedCost = request.CostPrice.Value;
        }
        else
        {
            resolvedCost = product.CostPrice ?? 0m;
        }

        var existingStocks = await _orderRepository.GetBranchStocksForProductFefoAsync(effectiveBranchId, productId, cancellationToken);
        var prevQty = SumRawSellable(existingStocks);

        var tenantId = !string.IsNullOrWhiteSpace(branch.TenantId)
            ? branch.TenantId
            : (_tenantContext?.CurrentTenantId ?? string.Empty);
        var utcNow = DateTime.UtcNow;

        DateTime? expiryDateUtc = null;
        if (product.HasBatches && request.ExpiryDate.HasValue)
        {
            expiryDateUtc = DateTime.SpecifyKind(request.ExpiryDate.Value.Date, DateTimeKind.Utc);
        }

        var newStock = new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BranchId = effectiveBranchId,
            ProductId = productId,
            BatchCode = $"NHAPNHANH-{utcNow:yyMMddHHmmss}",
            ManufactureDate = utcNow.Date,
            ExpiryDate = expiryDateUtc,
            QuantityOnHand = request.Quantity,
            QuantityReserved = 0m,
            QuantityQuarantined = 0m,
            LandedCostPerUnit = resolvedCost,
            Status = "Active",
            CreatedAt = utcNow,
            UpdatedAt = utcNow
        };

        await _orderRepository.AddBranchStockAsync(newStock, cancellationToken);

        // Cập nhật lại giá vốn bình quân gia quyền vào Products.CostPrice nếu nhập giá mới khác giá cũ
        if (resolvedCost > 0m)
        {
            var oldCost = product.CostPrice ?? 0m;
            if (prevQty > 0m && oldCost > 0m && oldCost != resolvedCost)
            {
                product.CostPrice = Math.Round(((prevQty * oldCost) + (request.Quantity * resolvedCost)) / (prevQty + request.Quantity), 2);
            }
            else if (oldCost <= 0m || request.CostPrice.HasValue)
            {
                product.CostPrice = Math.Round(resolvedCost, 2);
            }
            product.UpdatedAt = utcNow;
        }

        var note = string.IsNullOrWhiteSpace(request.Note)
            ? "Phiếu nhập nhanh tồn kho tại quầy POS"
            : $"Phiếu nhập nhanh tại quầy POS: {request.Note.Trim()}";

        await CreateQuickGoodsReceiptIfPossibleAsync(
            tenantId,
            effectiveBranchId,
            product,
            newStock,
            request.Quantity,
            resolvedCost,
            note,
            cancellationToken);

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var allStocks = new List<BranchStock>(existingStocks) { newStock };
        return MapPosProductDto(product, allStocks, BranchStockAvailability.StoreToday, utcNow, matchedUnitId: null);
    }

    /// <summary>Tự động tạo chứng từ phiếu nhập kho nhanh (GoodsReceipts + GoodsReceiptDetails) gắn vào lô vừa nhập.</summary>
    private async Task CreateQuickGoodsReceiptIfPossibleAsync(
        string tenantId,
        Guid branchId,
        Product product,
        BranchStock stock,
        decimal quantity,
        decimal unitCost,
        string note,
        CancellationToken cancellationToken)
    {
        var receiverUserId = await _orderRepository.ResolveValidReceiverUserIdAsync(
            tenantId,
            _tenantContext?.CurrentUserId,
            cancellationToken);
        if (string.IsNullOrWhiteSpace(receiverUserId))
        {
            return;
        }

        var supplier = await _orderRepository.GetOrCreateQuickReceiptSupplierAsync(tenantId, branchId, cancellationToken);
        var utcNow = DateTime.UtcNow;
        var lineAmount = Math.Round(quantity * unitCost, 2);
        var baseUnitEntity = product.Units?.FirstOrDefault(u => u.IsBaseUnit && !u.IsDeleted);

        var receiptId = Guid.NewGuid();
        var receipt = new GoodsReceipt
        {
            Id = receiptId,
            TenantId = tenantId,
            Code = $"GRN-QUICK-{utcNow:yyMMddHHmmss}{Random.Shared.Next(10, 99)}",
            SupplierId = supplier.Id,
            BranchId = branchId,
            Status = "COMPLETED",
            ReceivedAtUtc = utcNow,
            ReceiverUserId = receiverUserId,
            ConfirmedByUserId = receiverUserId,
            ConfirmedAtUtc = utcNow,
            SubTotal = lineAmount,
            DiscountAmount = 0m,
            VatPercent = 0m,
            VatAmount = 0m,
            GrandTotal = lineAmount,
            PaymentMethod = "CASH",
            CreateApOnConfirm = false,
            Note = note,
            CreatedBy = _tenantContext != null && _tenantContext.CurrentUserId != Guid.Empty ? _tenantContext.CurrentUserId : null,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
            Lines = new List<GoodsReceiptDetail>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    GoodsReceiptId = receiptId,
                    ProductId = product.Id,
                    UnitId = baseUnitEntity?.Id,
                    UnitName = product.BaseUnit,
                    ConversionRate = 1.0000m,
                    DeliveredQty = quantity,
                    AcceptedQty = quantity,
                    UnitPrice = unitCost,
                    LineAmount = lineAmount,
                    BatchCode = stock.BatchCode,
                    ManufactureDate = stock.ManufactureDate,
                    ExpiryDate = stock.ExpiryDate,
                    PurchaseUnitCost = unitCost,
                    QualityStatus = "ACCEPTED",
                    BranchStockId = stock.Id,
                    Note = note,
                    CreatedBy = _tenantContext != null && _tenantContext.CurrentUserId != Guid.Empty ? _tenantContext.CurrentUserId : null,
                    CreatedAt = utcNow
                }
            }
        };

        await _orderRepository.AddQuickGoodsReceiptAsync(receipt, cancellationToken);
    }

    /// <summary>
    /// Gợi ý thông tin sản phẩm mẫu (tên, ảnh, ĐVT, giá bán) từ chi nhánh khác trong gian hàng khi quét mã vạch chưa có tại quầy.
    /// </summary>
    public async Task<PosBarcodeSuggestionDto?> SuggestProductByBarcodeAsync(
        Guid? branchId,
        string barcode,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(barcode))
        {
            return null;
        }

        ResolvePosBranchId(branchId);
        var template = await _orderRepository.FindProductTemplateByBarcodeInTenantAsync(barcode.Trim(), cancellationToken);
        if (template == null)
        {
            return null;
        }

        string? imageUrl = null;
        if (template.ImageUrls != null && template.ImageUrls.Count > 0)
        {
            imageUrl = template.ImageUrls[0];
        }

        return new PosBarcodeSuggestionDto(
            Barcode: template.Barcode ?? barcode.Trim(),
            Name: template.Name,
            BaseUnit: template.BaseUnit,
            SellingPrice: template.GetBaseSellingPrice(),
            CostPrice: template.CostPrice ?? 0m,
            ImageUrl: imageUrl,
            HasBatches: template.HasBatches,
            SellRawByWeight: template.SellRawByWeight,
            CategoryId: template.CategoryId,
            CategoryName: template.Category?.Name
        );
    }

    /// <summary>Ánh xạ Product + ProductUnits + BranchStocks sang PosProductDto hiển thị trên màn POS.</summary>
    private static PosProductDto MapPosProductDto(
        Product product,
        IReadOnlyList<BranchStock> productStocks,
        DateTime storeToday,
        DateTime utcNow,
        Guid? matchedUnitId)
    {
        var activeUnits = new List<ProductUnit>();
        if (product.Units != null)
        {
            foreach (var u in product.Units)
            {
                if (!u.IsDeleted)
                {
                    activeUnits.Add(u);
                }
            }
        }

        ProductUnit? baseUnitEntity = activeUnits.FirstOrDefault(u => u.IsBaseUnit);
        var basePrice = product.GetBaseSellingPrice();
        var unitDtos = new List<PosProductUnitDto>();

        if (baseUnitEntity != null)
        {
            unitDtos.Add(new PosProductUnitDto(
                UnitId: baseUnitEntity.Id,
                UnitName: string.IsNullOrWhiteSpace(baseUnitEntity.UnitName) ? product.BaseUnit : baseUnitEntity.UnitName,
                ConversionRate: 1m,
                Price: baseUnitEntity.Price,
                Barcode: string.IsNullOrWhiteSpace(baseUnitEntity.Barcode) ? product.Barcode : baseUnitEntity.Barcode,
                IsBaseUnit: true,
                IsPurchaseUnit: baseUnitEntity.IsPurchaseUnit
            ));
        }
        else
        {
            unitDtos.Add(new PosProductUnitDto(
                UnitId: Guid.Empty,
                UnitName: product.BaseUnit,
                ConversionRate: 1m,
                Price: basePrice,
                Barcode: product.Barcode,
                IsBaseUnit: true,
                IsPurchaseUnit: true
            ));
        }

        foreach (var unit in activeUnits.Where(u => !u.IsBaseUnit).OrderBy(u => u.ConversionRate).ThenBy(u => u.UnitName))
        {
            unitDtos.Add(new PosProductUnitDto(
                UnitId: unit.Id,
                UnitName: unit.UnitName,
                ConversionRate: unit.ConversionRate > 0m ? unit.ConversionRate : 1m,
                Price: unit.Price,
                Barcode: unit.Barcode,
                IsBaseUnit: false,
                IsPurchaseUnit: unit.IsPurchaseUnit
            ));
        }

        // Tính tổng tồn kho bán được và chọn lô FEFO đầu tiên từ BranchStocks
        decimal sellableQuantity = 0m;
        decimal physicalQty = 0m;
        decimal weightedCostSum = 0m;
        BranchStock? earliestSellableLot = null;

        var orderedLots = productStocks
            .OrderBy(bs => bs.ExpiryDate ?? DateTime.MaxValue)
            .ThenBy(bs => bs.ManufactureDate ?? DateTime.MaxValue)
            .ThenBy(bs => bs.CreatedAt);

        foreach (var lot in orderedLots)
        {
            var available = BranchStockAvailability.GetSellableAvailable(lot, storeToday);
            sellableQuantity += available;

            if (lot.QuantityOnHand > 0m)
            {
                physicalQty += lot.QuantityOnHand;
                weightedCostSum += lot.QuantityOnHand * lot.LandedCostPerUnit;
            }

            if (earliestSellableLot == null && available > 0m)
            {
                earliestSellableLot = lot;
            }
        }

        decimal fefoDiscountPercent = 0m;
        if (earliestSellableLot != null && FefoDiscountWindow.IsEffective(earliestSellableLot, utcNow))
        {
            fefoDiscountPercent = earliestSellableLot.FefoDiscountPercent;
        }

        decimal resolvedCostPrice;
        if (physicalQty > 0m)
        {
            resolvedCostPrice = Math.Round(weightedCostSum / physicalQty, 2);
        }
        else if (product.CostPrice.HasValue)
        {
            resolvedCostPrice = product.CostPrice.Value;
        }
        else
        {
            resolvedCostPrice = 0m;
        }

        string categoryName;
        if (product.Category != null && !string.IsNullOrWhiteSpace(product.Category.Name))
        {
            categoryName = product.Category.Name;
        }
        else
        {
            categoryName = "Chưa phân loại";
        }

        string? imageUrl = null;
        if (product.ImageUrls != null && product.ImageUrls.Count > 0)
        {
            imageUrl = product.ImageUrls[0];
        }

        return new PosProductDto(
            Id: product.Id,
            BranchId: product.BranchId,
            Sku: product.ProductCode,
            Barcode: product.Barcode ?? string.Empty,
            Name: product.Name,
            CategoryId: product.CategoryId,
            CategoryName: categoryName,
            BaseUnit: product.BaseUnit,
            BasePrice: basePrice,
            CostPrice: resolvedCostPrice,
            QuantityOnHand: sellableQuantity,
            HasBatches: product.HasBatches,
            FefoDiscountPercent: fefoDiscountPercent,
            ImageUrl: imageUrl,
            UnitPrices: unitDtos,
            SellRawByWeight: product.SellRawByWeight,
            MatchedUnitId: matchedUnitId,
            NearestExpiryDate: earliestSellableLot?.ExpiryDate,
            NearestBatchCode: earliestSellableLot?.BatchCode
        );
    }

    /// <summary>Tạo đơn hàng bán lẻ POS trong transaction Serializable để khóa tồn kho FEFO an toàn.</summary>
    public Task<OrderResponse> CreateOrderAsync(OrderCreateRequest request, CancellationToken cancellationToken = default)
    {
        return RunInTransactionIfSupportedAsync(
            ct => ExecuteCreateOrderCoreAsync(request, ct),
            cancellationToken);
    }

    private async Task<OrderResponse> ExecuteCreateOrderCoreAsync(OrderCreateRequest request, CancellationToken cancellationToken)
    {
        if (_validator != null)
        {
            var valResult = await _validator.ValidateAsync(request, cancellationToken);
            if (!valResult.IsValid)
            {
                throw new ValidationException(valResult.Errors);
            }
        }

        if (request.Items == null || request.Items.Count == 0)
        {
            throw new ValidationException("Giỏ hàng không được để trống.");
        }

        // 1. Kiểm tra quyền hạn và vai trò
        if (_tenantContext != null)
        {
            var role = (_tenantContext.CurrentRole ?? string.Empty).Trim().ToUpperInvariant();
            if (role is "ADMIN")
            {
                throw new UnauthorizedAccessException("Quản trị viên hệ thống không được phép thực hiện giao dịch của cửa hàng.");
            }
        }
        else if (string.Equals(request.CreatorRole, "ADMIN", StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Quản trị viên hệ thống không được phép thực hiện giao dịch của cửa hàng.");
        }

        // 1a. Kiểm tra chi nhánh
        if (!request.BranchId.HasValue || request.BranchId.Value == Guid.Empty)
        {
            throw new ValidationException("Chi nhánh (BranchId) là bắt buộc.");
        }
        var branchId = request.BranchId.Value;

        if (_tenantContext != null)
        {
            var role = (_tenantContext.CurrentRole ?? string.Empty).Trim().ToUpperInvariant();
            if (role is "STAFF" or "EMPLOYEE" or "CASHIER")
            {
                if (!_tenantContext.CurrentBranchId.HasValue || _tenantContext.CurrentBranchId.Value == Guid.Empty ||
                    _tenantContext.CurrentBranchId.Value != branchId)
                {
                    throw new UnauthorizedAccessException("Không có quyền thao tác tại chi nhánh khác.");
                }
            }
        }

        var branch = await _orderRepository.GetBranchByIdAsync(branchId, cancellationToken);
        if (branch == null)
        {
            throw new InvalidOperationException($"Chi nhánh với ID '{branchId}' không tồn tại trong hệ thống.");
        }

        if (_tenantContext != null && !string.IsNullOrWhiteSpace(_tenantContext.CurrentTenantId))
        {
            if (!string.Equals(branch.TenantId, _tenantContext.CurrentTenantId, StringComparison.Ordinal))
            {
                throw new UnauthorizedAccessException("Chi nhánh không thuộc cửa hàng hiện tại.");
            }
        }

        // 1b. Kiểm tra ca bán hàng của chi nhánh (REQ-SHIFT-SHARED-03 & REQ-OWNER-SHIFTLESS-04)
        bool isOwnerOrAdmin = IsOwnerCaller();
        ShiftZReport? activeShift = null;
        if (_shiftRepository != null)
        {
            activeShift = request.ShiftId.HasValue
                ? await _shiftRepository.GetByIdAsync(request.ShiftId.Value, cancellationToken)
                : await _shiftRepository.GetActiveShiftAsync(branchId, cancellationToken: cancellationToken);
            if (!isOwnerOrAdmin)
            {
                if (_tenantContext != null
                    && !string.IsNullOrWhiteSpace(_tenantContext.CurrentRole)
                    && activeShift == null
                    && !request.ShiftId.HasValue)
                {
                    throw new BusinessException(
                        "SHIFT_NOT_OPEN",
                        "Chi nhánh chưa mở ca bán hàng. Thu ngân vui lòng mở ca trước khi thanh toán.");
                }

                if (activeShift != null && activeShift.Status == ShiftState.Closing)
                {
                    throw new BusinessException(
                        "SHIFT_CLOSING_LOCKDOWN",
                        "Ca bán hàng của chi nhánh đang trong trạng thái kiểm đếm chốt ca (Closing). Không thể tạo đơn mới.");
                }
            }
            if (request.ShiftId.HasValue)
            {
                if (activeShift == null || activeShift.BranchId != branchId || activeShift.Id != request.ShiftId.Value || activeShift.Status != ShiftState.Open)
                {
                    if (activeShift != null && activeShift.Id == request.ShiftId.Value && activeShift.Status == ShiftState.Closing)
                    {
                        throw new BusinessException(
                            "SHIFT_CLOSING_LOCKDOWN",
                            "Ca bán hàng được chọn đang trong trạng thái kiểm đếm chốt ca (Closing). Không thể tạo đơn mới.");
                    }

                    throw new BusinessException(
                        "SHIFT_CLOSED_OR_INVALID",
                        "Ca bán hàng được chọn đã kết thúc hoặc không tồn tại trên chi nhánh hiện tại. Vui lòng kiểm tra lại chế độ bán hàng.");
                }
            }
        }

        // 1c. Kiểm tra tính đủ điều kiện trực ca của nhân viên thu ngân (REQ-STRICT-SCHEDULE-VALIDATION)
        if (!isOwnerOrAdmin && _shiftService != null && _tenantContext != null)
        {
            var cashierId = _tenantContext.CurrentUserId;
            if (cashierId != Guid.Empty)
            {
                var eligibility = await _shiftService.CheckCashierShiftEligibilityAsync(
                    branchId,
                    cashierId,
                    _tenantContext.CurrentRole,
                    cancellationToken);

                if (!eligibility.IsAllowed)
                {
                    throw new BusinessException(
                        "EMPLOYEE_NOT_SCHEDULED",
                        eligibility.Reason ?? "Bạn không có lịch làm việc trong ca hiện tại của chi nhánh.");
                }

                if (activeShift != null)
                {
                    await _shiftService.RecordParticipantAsync(
                        activeShift.Id,
                        cashierId,
                        eligibility.EmployeeName,
                        eligibility.EmployeeName,
                        cancellationToken);
                }
            }
        }

        // 2. Kiểm tra khách hàng (nếu có)
        Customer? customer = null;
        if (request.CustomerId.HasValue && request.CustomerId.Value != Guid.Empty)
        {
            customer = await _orderRepository.GetCustomerByIdAsync(request.CustomerId.Value, cancellationToken);
            if (customer == null)
            {
                throw new InvalidOperationException($"Khách hàng với ID '{request.CustomerId.Value}' không tồn tại.");
            }
        }

        // 3. Tải danh mục sản phẩm tương ứng của chi nhánh (Product.BranchId)
        var productIds = request.Items.Select(i => i.ProductId).Distinct();
        var products = await _orderRepository.GetProductsByIdsAsync(productIds, cancellationToken);

        foreach (var item in request.Items)
        {
            if (!products.TryGetValue(item.ProductId, out _))
            {
                throw new InvalidOperationException($"Sản phẩm với ID '{item.ProductId}' không tồn tại.");
            }
        }

        // REQ-BRANCH-SCOPE-02: Chặn nguyên liệu chế biến, sản phẩm không thuộc chi nhánh và số lẻ không hợp lệ
        foreach (var item in request.Items.Where(i => !i.IsGift))
        {
            var prod = products[item.ProductId];
            if (prod.IsRawMaterial)
            {
                throw new BusinessException(
                    "PRODUCT_RAW_MATERIAL_NOT_FOR_SALE",
                    $"Sản phẩm '{prod.Name}' là nguyên liệu chế biến, không được phép bán trực tiếp tại quầy POS.");
            }

            if (prod.BranchId != branchId || prod.Status != ProductStatus.Active)
            {
                throw new BusinessException("PRODUCT_NOT_IN_BRANCH", $"Sản phẩm '{prod.Name}' chưa được kích hoạt hoặc không thuộc danh mục bán của chi nhánh.");
            }

            var isFractionalQty = item.Quantity % 1m != 0m;
            if (isFractionalQty && !prod.SellRawByWeight)
            {
                throw new BusinessException(
                    "FRACTIONAL_QUANTITY_NOT_ALLOWED",
                    $"Sản phẩm '{prod.Name}' chỉ bán theo số nguyên, không hỗ trợ bán số lẻ ({item.Quantity:0.###}).");
            }
        }

        if (!request.Items.Any(i => !i.IsGift))
        {
            throw new ValidationException("Đơn hàng bắt buộc phải có ít nhất 1 mặt hàng mua trả tiền (không thể chỉ gồm quà tặng khuyến mãi).");
        }

        // 4. Trừ tồn kho BranchStocks theo FEFO: ưu tiên mặt hàng khách mua chính (!IsGift) trước, quà tặng (IsGift) trừ trên tồn dư (REQ-POS-11, REQ-ORD-BOGO-02)
        var selectedStocks = new Dictionary<Guid, Domain.Entities.Inventory.BranchStock>();
        var stocksCache = new Dictionary<Guid, IReadOnlyList<Domain.Entities.Inventory.BranchStock>>();
        async Task<IReadOnlyList<Domain.Entities.Inventory.BranchStock>> GetStocksCachedAsync(Guid pId)
        {
            if (!stocksCache.TryGetValue(pId, out var list))
            {
                var loaded = (await _orderRepository.GetBranchStocksForProductFefoAsync(branchId, pId, cancellationToken))?.ToList()
                    ?? new List<Domain.Entities.Inventory.BranchStock>();
                for (var idx = 0; idx < loaded.Count; idx++)
                {
                    if (selectedStocks.TryGetValue(loaded[idx].Id, out var alreadyTracked))
                    {
                        loaded[idx] = alreadyTracked;
                    }
                }
                list = loaded;
                stocksCache[pId] = list;
            }
            return list;
        }

        decimal GetConversionRate(OrderItemCreateDto item)
        {
            var prod = products[item.ProductId];
            if (item.UnitId.HasValue && item.UnitId.Value != Guid.Empty)
            {
                var matchedUnit = prod.Units?.FirstOrDefault(u => u.Id == item.UnitId.Value && !u.IsDeleted);
                if (matchedUnit != null && matchedUnit.ConversionRate > 0)
                {
                    return matchedUnit.ConversionRate;
                }
            }
            if (!string.IsNullOrWhiteSpace(item.UnitName) && prod.Units != null)
            {
                var matchedByName = prod.Units.FirstOrDefault(u => string.Equals(u.UnitName, item.UnitName, StringComparison.OrdinalIgnoreCase) && !u.IsDeleted);
                if (matchedByName != null && matchedByName.ConversionRate > 0)
                {
                    return matchedByName.ConversionRate;
                }
            }
            return 1.00m;
        }

        var allocationsByItem = new Dictionary<int, List<OrderStockAllocationDto>>();
        for (var itemIndex = 0; itemIndex < request.Items.Count; itemIndex++)
        {
            var item = request.Items[itemIndex];
            if (item.IsGift || !item.BatchId.HasValue) continue;
            var batchId = item.BatchId!.Value;
            if (!selectedStocks.TryGetValue(batchId, out var selectedStock))
            {
                var cachedForProd = stocksCache.TryGetValue(item.ProductId, out var cachedList)
                    ? cachedList
                    : null;
                selectedStock = cachedForProd?.FirstOrDefault(s => s.Id == batchId)
                    ?? await _orderRepository.GetBranchStockByIdAsync(branchId, item.ProductId, batchId, cancellationToken)
                    ?? throw new BusinessException("BATCH_NOT_FOUND", "Lô được chọn không tồn tại hoặc không thuộc sản phẩm/chi nhánh hiện tại.");
                selectedStocks[batchId] = selectedStock;
            }

            if (selectedStock.ExpiryDate.HasValue && selectedStock.ExpiryDate.Value.Date < BranchStockAvailability.StoreToday)
                throw new BusinessException("BATCH_EXPIRED", $"Lô {selectedStock.BatchCode} đã hết hạn và không được phép bán.");

            var required = item.Quantity * GetConversionRate(item);
            var available = BranchStockAvailability.GetSellableAvailable(selectedStock);
            if (available < required)
                throw new BusinessException("BATCH_INSUFFICIENT_STOCK", $"Lô {selectedStock.BatchCode} không đủ tồn khả dụng (còn {available:0.##}, cần {required:0.##}).");

            selectedStock.QuantityOnHand -= required;
            selectedStock.UpdatedAt = DateTime.UtcNow;
            allocationsByItem[itemIndex] = new List<OrderStockAllocationDto> { new(selectedStock.Id, selectedStock.BatchCode, required, CostPerBase: selectedStock.LandedCostPerUnit, IsManualSelection: true) };
        }

        for (var itemIndex = 0; itemIndex < request.Items.Count; itemIndex++)
        {
            var item = request.Items[itemIndex];
            if (item.IsGift || item.BatchId.HasValue) continue;
            var pId = item.ProductId;
            var requiredBaseQty = item.Quantity * GetConversionRate(item);
            var prod = products[pId];

            var branchStocks = await GetStocksCachedAsync(pId);
            allocationsByItem[itemIndex] = DeductSellableFefo(branchStocks, requiredBaseQty, prod.Name, "bán");
        }

        // 5. Tính toán chi tiết đơn hàng (Phân giải giá Product/ProductUnit & xử lý dòng quà tặng IsGift = 0đ) (REQ-POS-09, REQ-POS-10, REQ-ORD-BOGO-02)
        decimal totalAmount = 0m;
        decimal itemDiscountTotal = 0m;
        decimal giftEquivalenceTotal = 0m;
        var giftWarnings = new List<string>();
        var orderDetails = new List<OrderDetail>();
        int lineNumber = 1;

        for (var itemIndex = 0; itemIndex < request.Items.Count; itemIndex++)
        {
            var item = request.Items[itemIndex];
            var prod = products[item.ProductId];

            decimal resolvedUnitPrice;
            if (item.UnitId.HasValue && item.UnitId.Value != Guid.Empty)
            {
                var matchedUnit = prod.Units?.FirstOrDefault(u => u.Id == item.UnitId.Value && !u.IsDeleted);
                if (matchedUnit != null && matchedUnit.Price > 0)
                {
                    resolvedUnitPrice = matchedUnit.Price;
                }
                else
                {
                    var conversion = matchedUnit?.ConversionRate > 0 ? matchedUnit.ConversionRate : 1.00m;
                    resolvedUnitPrice = prod.GetBaseSellingPrice() * conversion;
                }
            }
            else
            {
                resolvedUnitPrice = prod.GetBaseSellingPrice();
            }

            if (item.IsGift)
            {
                var hasActiveProduct = prod.BranchId == branchId && prod.Status == ProductStatus.Active;
                if (!hasActiveProduct)
                {
                    giftWarnings.Add($"Quà tặng '{prod.Name}' chưa được kích hoạt tại chi nhánh nên tạm thời không áp dụng");
                    continue;
                }

                var rate = GetConversionRate(item);
                var giftStocks = await GetStocksCachedAsync(item.ProductId);
                var remainingBaseStock = SumRawSellable(giftStocks);
                var availableGiftUnits = Math.Floor(remainingBaseStock / rate);
                var actualGiftQty = Math.Min(item.Quantity, Math.Max(0m, availableGiftUnits));

                if (actualGiftQty < item.Quantity)
                {
                    giftWarnings.Add(actualGiftQty <= 0m
                        ? $"Quà tặng '{prod.Name}' tạm hết tồn kho (0/{item.Quantity:0.##})"
                        : $"Quà tặng '{prod.Name}' chỉ xuất được {actualGiftQty:0.##}/{item.Quantity:0.##} do giới hạn tồn kho");
                }

                if (actualGiftQty <= 0m)
                {
                    continue;
                }

                var giftAllocations = DeductSellableFefo(giftStocks, actualGiftQty * rate, prod.Name, "xuất quà", throwIfInsufficient: false);

                var refGiftValue = resolvedUnitPrice * actualGiftQty;
                giftEquivalenceTotal += refGiftValue;

                var giftConvRate = GetConversionRate(item);
                var giftUnitName = !string.IsNullOrWhiteSpace(item.UnitName)
                    ? item.UnitName
                    : (item.UnitId.HasValue && item.UnitId.Value != Guid.Empty
                        ? prod.Units?.FirstOrDefault(u => u.Id == item.UnitId.Value && !u.IsDeleted)?.UnitName ?? prod.BaseUnit
                        : prod.BaseUnit);

                orderDetails.Add(new OrderDetail
                {
                    Id = Guid.NewGuid(),
                    ProductId = item.ProductId,
                    PromotionId = item.PromotionId ?? request.AppliedPromotionId,
                    LineNumber = lineNumber++,
                    Qty = actualGiftQty,
                    UnitPrice = resolvedUnitPrice,
                    DiscountAmount = refGiftValue,
                    ActualPrice = 0m,
                    CostPriceAtSale = ResolveProductCostPriceAtSale(prod.CostPrice, giftAllocations, giftConvRate),
                    IsGift = true,
                    StockAllocationsJson = JsonSerializer.Serialize(giftAllocations),
                    AppliedVatRate = ResolveEffectiveProductVatRate(prod.VatRate, DateTime.UtcNow, _taxPolicy),
                    VatAmount = 0m,
                    ProductName = !string.IsNullOrWhiteSpace(item.ProductName) ? item.ProductName : prod.Name,
                    ProductUnitId = item.UnitId,
                    UnitName = giftUnitName,
                    ConversionRate = giftConvRate,
                    Product = prod
                });
                continue;
            }

            decimal effectiveUnitPrice;
            if (item.UnitId.HasValue && item.UnitId.Value != Guid.Empty)
            {
                effectiveUnitPrice = (item.UnitPrice > 0 && item.UnitPrice != prod.GetBaseSellingPrice()) ? item.UnitPrice : resolvedUnitPrice;
            }
            else
            {
                effectiveUnitPrice = item.UnitPrice > 0 ? item.UnitPrice : resolvedUnitPrice;
            }

            decimal lineTotal = item.Quantity * effectiveUnitPrice;
            var lineAllocations = allocationsByItem[itemIndex];
            var allocatedStocks = lineAllocations.Select(a => selectedStocks.GetValueOrDefault(a.BranchStockId)
                ?? stocksCache.GetValueOrDefault(item.ProductId)?.FirstOrDefault(s => s.Id == a.BranchStockId)).ToList();
            var allocatedBase = lineAllocations.Sum(a => a.QuantityBase);
            var pricingUtcNow = DateTime.UtcNow;
            decimal fefoDiscount = allocatedBase <= 0m ? 0m : Math.Round(
                lineAllocations.Select((a, i) =>
                    FefoDiscountWindow.IsEffective(allocatedStocks[i], pricingUtcNow)
                        ? lineTotal * a.QuantityBase / allocatedBase * allocatedStocks[i]!.FefoDiscountPercent / 100m
                        : 0m).Sum(), 2);
            decimal itemDiscount = Math.Max(item.DiscountAmount ?? 0m, fefoDiscount);
            decimal actualPrice = item.Quantity > 0 ? Math.Max(0, (lineTotal - itemDiscount) / item.Quantity) : effectiveUnitPrice;

            // Tính VAT theo tỷ lệ của sản phẩm (tự động về 1.0% sau 31/12/2026 khi hết NQ 204/2025/QH15)
            decimal vatRate = ResolveEffectiveProductVatRate(prod.VatRate, pricingUtcNow, _taxPolicy);
            decimal vatAmount = (actualPrice * item.Quantity) * vatRate;

            totalAmount += lineTotal;
            itemDiscountTotal += itemDiscount;

            var itemConvRate = GetConversionRate(item);
            var itemUnitName = !string.IsNullOrWhiteSpace(item.UnitName)
                ? item.UnitName
                : (item.UnitId.HasValue && item.UnitId.Value != Guid.Empty
                    ? prod.Units?.FirstOrDefault(u => u.Id == item.UnitId.Value && !u.IsDeleted)?.UnitName ?? prod.BaseUnit
                    : prod.BaseUnit);

            var detail = new OrderDetail
            {
                Id = Guid.NewGuid(),
                ProductId = item.ProductId,
                PromotionId = item.PromotionId,
                LineNumber = lineNumber++,
                Qty = item.Quantity,
                UnitPrice = effectiveUnitPrice,
                DiscountAmount = itemDiscount,
                ActualPrice = actualPrice,
                CostPriceAtSale = ResolveProductCostPriceAtSale(
                    prod.CostPrice,
                    lineAllocations,
                    itemConvRate,
                    allocatedStocks.Where(s => s != null).GroupBy(s => s!.Id).ToDictionary(g => g.Key, g => g.First()!.LandedCostPerUnit)),
                BatchId = lineAllocations.Count == 1 ? lineAllocations[0].BranchStockId : null,
                BatchCode = lineAllocations.Count == 1 ? lineAllocations[0].BatchCode : null,
                BatchExpiryDate = lineAllocations.Count == 1 ? allocatedStocks[0]?.ExpiryDate : null,
                StockAllocationsJson = JsonSerializer.Serialize(allocationsByItem[itemIndex]),
                IsGift = false,
                AppliedVatRate = vatRate,
                VatAmount = vatAmount,
                ProductName = !string.IsNullOrWhiteSpace(item.ProductName) ? item.ProductName : prod.Name,
                ProductUnitId = item.UnitId,
                UnitName = itemUnitName,
                ConversionRate = itemConvRate,
                Product = prod
            };
            orderDetails.Add(detail);
        }

        decimal orderDiscount = Math.Max(0m, request.DiscountAmount ?? 0m);
        decimal totalDiscount = Math.Min(totalAmount, itemDiscountTotal + orderDiscount);
        decimal finalAmount = Math.Max(0, totalAmount - totalDiscount);
        string? giftStockWarning = giftWarnings.Count > 0 ? string.Join("; ", giftWarnings) : null;

        // Phân bổ chiết khấu cấp hóa đơn (orderDiscount) vào từng dòng hàng bán (không áp dụng quà tặng)
        // để chốt đúng ActualPrice phục vụ đổi/trả hàng và hạch toán COGS/doanh thu thuần theo chuẩn KiotViet/Sapo
        decimal nonGiftSubtotal = orderDetails.Where(d => !d.IsGift).Sum(d => d.UnitPrice * d.Qty - d.DiscountAmount);
        if (orderDiscount > 0 && nonGiftSubtotal > 0)
        {
            decimal remainingToAllocate = orderDiscount;
            var nonGiftItems = orderDetails.Where(d => !d.IsGift).ToList();
            for (int i = 0; i < nonGiftItems.Count; i++)
            {
                var d = nonGiftItems[i];
                decimal lineBase = (d.UnitPrice * d.Qty) - d.DiscountAmount;
                decimal allocated;
                if (i == nonGiftItems.Count - 1)
                {
                    allocated = Math.Min(remainingToAllocate, lineBase);
                }
                else
                {
                    allocated = Math.Min(remainingToAllocate, Math.Round(orderDiscount * (lineBase / nonGiftSubtotal), 2));
                    remainingToAllocate -= allocated;
                }

                d.ActualPrice = d.Qty > 0 ? Math.Max(0, (lineBase - allocated) / d.Qty) : d.UnitPrice;
                d.VatAmount = (d.ActualPrice * d.Qty) * d.AppliedVatRate;
            }
        }

        // 6. Xử lý phương thức thanh toán: Tiền mặt, VietQR/Chuyển khoản, Bán nợ (toàn phần / trả trước 1 phần) và Thanh toán kết hợp (MIXED)
        string paymentMethodUpper = string.IsNullOrWhiteSpace(request.PaymentMethod) ? "CASH" : request.PaymentMethod.Trim().ToUpperInvariant();
        decimal cashTendered = request.CashTendered ?? finalAmount;
        decimal cashAllocated = 0m;
        decimal bankAllocated = 0m;
        decimal debtAllocated = 0m;
        decimal changeAmount = 0m;
        string paymentStatus = "PAID";
        string? paymentSplitsJson = null;

        bool isWalkIn = customer == null
            || string.Equals(customer.CustomerCode, "KHACHLE", StringComparison.OrdinalIgnoreCase)
            || string.Equals(customer.Name?.Trim(), "Khách lẻ", StringComparison.OrdinalIgnoreCase)
            || string.Equals(customer.Name?.Trim(), "Khách hàng lẻ", StringComparison.OrdinalIgnoreCase);

        if (paymentMethodUpper == "MIXED")
        {
            if (request.PaymentSplits == null || request.PaymentSplits.Count == 0)
            {
                throw new BusinessException("INVALID_PAYMENT_SPLITS", "Thanh toán kết hợp bắt buộc phải có danh sách phân bổ số tiền theo từng phương thức.");
            }

            decimal rawCash = 0m;
            decimal rawBank = 0m;
            decimal rawCredit = 0m;

            foreach (var split in request.PaymentSplits)
            {
                if (split.Amount <= 0m)
                {
                    throw new BusinessException("INVALID_PAYMENT_SPLITS", "Số tiền của từng phương thức thanh toán kết hợp phải lớn hơn 0.");
                }

                var normalizedMethod = OrderPaymentSplitHelper.NormalizeSplitMethod(split.Method);
                if (normalizedMethod == "CASH")
                {
                    rawCash += split.Amount;
                }
                else if (normalizedMethod == "BANK")
                {
                    rawBank += split.Amount;
                }
                else if (normalizedMethod == "CREDIT")
                {
                    rawCredit += split.Amount;
                }
                else
                {
                    throw new BusinessException("INVALID_PAYMENT_SPLITS", $"Phương thức thanh toán thành phần '{split.Method}' không hợp lệ (chỉ hỗ trợ CASH, BANK, CREDIT).");
                }
            }

            if (rawCredit > 0m)
            {
                if (customer == null)
                {
                    throw new InvalidOperationException("Bán nợ (ghi sổ) bắt buộc phải chọn thông tin khách hàng.");
                }
                if (isWalkIn)
                {
                    throw new BusinessException("WALKIN_DEBT_NOT_ALLOWED", "Không thể bán nợ (ghi sổ) cho khách lẻ (KHACHLE).");
                }
                var roleUpper = (_tenantContext?.CurrentRole ?? string.Empty).Trim().ToUpperInvariant();
                if (roleUpper != "STORE_OWNER")
                {
                    throw new UnauthorizedAccessException("Chỉ Chủ cửa hàng mới có quyền bán nợ / ghi nợ đơn hàng.");
                }
            }

            if (rawBank + rawCredit > finalAmount)
            {
                throw new BusinessException("SPLIT_EXCEEDS_TOTAL", "Tổng tiền Chuyển khoản + Ghi nợ không được vượt quá số tiền khách cần trả.");
            }

            if (rawCash + rawBank + rawCredit < finalAmount)
            {
                throw new BusinessException(
                    "SPLIT_INSUFFICIENT",
                    $"Tổng số tiền phân bổ ({rawCash + rawBank + rawCredit:#,##0} đ) chưa đủ số tiền khách cần trả ({finalAmount:#,##0} đ).");
            }

            bankAllocated = rawBank;
            debtAllocated = rawCredit;
            cashAllocated = Math.Max(0m, finalAmount - bankAllocated - debtAllocated);
            cashTendered = Math.Max(request.CashTendered ?? 0m, rawCash);
            changeAmount = Math.Max(0m, cashTendered - cashAllocated);

            var normalizedSplits = new List<OrderPaymentSplitEntry>();
            if (cashAllocated > 0m)
            {
                normalizedSplits.Add(new OrderPaymentSplitEntry("CASH", cashAllocated));
            }
            if (bankAllocated > 0m)
            {
                normalizedSplits.Add(new OrderPaymentSplitEntry("BANK", bankAllocated));
            }
            if (debtAllocated > 0m)
            {
                normalizedSplits.Add(new OrderPaymentSplitEntry("CREDIT", debtAllocated));
            }
            paymentSplitsJson = OrderPaymentSplitHelper.SerializeSplits(normalizedSplits);

            if (request.IsPendingPayment && bankAllocated > 0m)
            {
                paymentStatus = "PENDING_PAYMENT";
            }
            else if (debtAllocated > 0m)
            {
                paymentStatus = (cashAllocated > 0m || bankAllocated > 0m) ? "PARTIALLY_PAID" : "DEBT";
            }
            else
            {
                paymentStatus = "PAID";
            }
        }
        else if (paymentMethodUpper == "CREDIT" || paymentMethodUpper == "DEBT")
        {
            if (customer == null)
            {
                throw new InvalidOperationException("Bán nợ (ghi sổ) bắt buộc phải chọn thông tin khách hàng.");
            }

            if (isWalkIn)
            {
                throw new BusinessException("WALKIN_DEBT_NOT_ALLOWED", "Không thể bán nợ (ghi sổ) cho khách lẻ (KHACHLE).");
            }

            var roleUpper = (_tenantContext?.CurrentRole ?? string.Empty).Trim().ToUpperInvariant();
            if (roleUpper != "STORE_OWNER")
            {
                throw new UnauthorizedAccessException("Chỉ Chủ cửa hàng mới có quyền bán nợ / ghi nợ đơn hàng.");
            }

            decimal prepaidCash = Math.Max(0m, request.CashTendered ?? 0m);
            if (prepaidCash >= finalAmount && finalAmount > 0m)
            {
                throw new BusinessException("CREDIT_PREPAID_COVERS_TOTAL", "Tiền khách trả trước đã đủ tổng hóa đơn. Vui lòng chọn phương thức Tiền mặt thay vì Ghi nợ.");
            }

            cashAllocated = prepaidCash;
            debtAllocated = Math.Max(0m, finalAmount - prepaidCash);
            cashTendered = prepaidCash;
            changeAmount = 0m;

            if (prepaidCash > 0m)
            {
                paymentStatus = "PARTIALLY_PAID";
                paymentSplitsJson = OrderPaymentSplitHelper.SerializeSplits(new[]
                {
                    new OrderPaymentSplitEntry("CASH", prepaidCash),
                    new OrderPaymentSplitEntry("CREDIT", debtAllocated)
                });
            }
            else
            {
                paymentStatus = "DEBT";
            }
        }
        else if (paymentMethodUpper == "CASH")
        {
            if (cashTendered < finalAmount)
            {
                throw new InvalidOperationException($"Tiền khách đưa ({cashTendered:#,##0} đ) không đủ để thanh toán tổng tiền ({finalAmount:#,##0} đ).");
            }
            cashAllocated = finalAmount;
            changeAmount = cashTendered - finalAmount;
            paymentStatus = "PAID";
        }
        else
        {
            // VIETQR / BANK_TRANSFER / BANK / CARD
            bankAllocated = finalAmount;
            cashTendered = finalAmount;
            changeAmount = 0m;
            paymentStatus = request.IsPendingPayment ? "PENDING_PAYMENT" : "PAID";
        }

        bool isWaitingForBankQr = request.IsPendingPayment && bankAllocated > 0m;
        if (isWaitingForBankQr)
        {
            paymentStatus = "PENDING_PAYMENT";
        }

        // Chỉ cộng công nợ ngay khi đơn hoàn tất luôn (nếu đang chờ quét VietQR sẽ cộng khi xác nhận thanh toán / webhook)
        if (!isWaitingForBankQr && debtAllocated > 0m && customer != null)
        {
            customer.TotalDebt += debtAllocated;
            customer.LastDebtIncurredAtUtc = DateTime.UtcNow;
            customer.UpdatedAt = DateTime.UtcNow;
        }

        // 7. Tích điểm thưởng cho khách hàng (Khách lẻ KHÔNG tích điểm, tuân thủ cấu hình LoyaltySetting)
        bool isLoyaltyEnabled = true;
        if (!isWalkIn && customer != null)
        {
            decimal earningRate = 10000m;
            int earningPoints = 1;
            int redemptionRatePoints = 1;
            decimal redemptionRateAmount = 1000m;
            int minRedemptionPoints = 20;
            int maxRedemptionPercent = 50;
            bool allowPointsWithPromotions = true;

            if (_promotionRepository != null)
            {
                var loyaltySetting = await _promotionRepository.GetLoyaltySettingAsync(customer.TenantId, cancellationToken);
                if (loyaltySetting != null)
                {
                    isLoyaltyEnabled = loyaltySetting.IsEnabled;
                    earningRate = loyaltySetting.EarningRateAmount > 0 ? loyaltySetting.EarningRateAmount : 10000m;
                    earningPoints = loyaltySetting.EarningPoints > 0 ? loyaltySetting.EarningPoints : 1;
                    redemptionRatePoints = loyaltySetting.RedemptionRatePoints > 0 ? loyaltySetting.RedemptionRatePoints : 1;
                    redemptionRateAmount = loyaltySetting.RedemptionRateAmount > 0 ? loyaltySetting.RedemptionRateAmount : 1000m;
                    minRedemptionPoints = Math.Max(0, loyaltySetting.MinRedemptionPoints);
                    maxRedemptionPercent = loyaltySetting.MaxRedemptionPercent > 0 ? Math.Clamp(loyaltySetting.MaxRedemptionPercent, 1, 100) : 50;
                    allowPointsWithPromotions = loyaltySetting.AllowPointsWithPromotions;
                }
            }

            if (request.PointsRedeemed.HasValue && request.PointsRedeemed.Value > 0)
            {
                if (!isLoyaltyEnabled)
                    throw new BusinessException("LOYALTY_DISABLED", "Hệ thống tích điểm đang tạm tắt, không thể sử dụng điểm thưởng.");

                if (request.PointsRedeemed.Value < minRedemptionPoints)
                    throw new BusinessException("MIN_REDEMPTION_POINTS", $"Cần tối thiểu {minRedemptionPoints} điểm để đổi thưởng.");

                if (request.PointsRedeemed.Value > customer.RewardPoints)
                    throw new BusinessException("INSUFFICIENT_POINTS", $"Khách hàng chỉ có {customer.RewardPoints} điểm, không đủ để đổi {request.PointsRedeemed.Value} điểm.");

                bool hasPromosOrVoucher = (request.PromotionDiscountAmount ?? 0m) > 0m
                    || (request.VoucherDiscountAmount ?? 0m) > 0m
                    || request.Items.Any(i => i.IsGift);
                if (!allowPointsWithPromotions && hasPromosOrVoucher)
                    throw new BusinessException("LOYALTY_NOT_STACKABLE", "Cấu hình không cho phép dùng điểm thưởng đồng thời với khuyến mãi hoặc voucher.");

                decimal computedPointsDiscount = Math.Round(
                    (decimal)request.PointsRedeemed.Value / redemptionRatePoints * redemptionRateAmount, 2);
                decimal requestedPointsDiscount = request.PointsDiscountAmount.HasValue && request.PointsDiscountAmount.Value > 0
                    ? request.PointsDiscountAmount.Value
                    : computedPointsDiscount;
                decimal nonPointsOrderDiscount = Math.Max(0m, orderDiscount - requestedPointsDiscount);
                decimal subTotalBeforePoints = Math.Max(0m, totalAmount - itemDiscountTotal - nonPointsOrderDiscount);
                decimal maxAllowedPointsDiscount = Math.Round(subTotalBeforePoints * (maxRedemptionPercent / 100m), 2);

                if (requestedPointsDiscount > maxAllowedPointsDiscount + 1m)
                    throw new BusinessException(
                        "LOYALTY_MAX_REDEMPTION_EXCEEDED",
                        $"Giá trị đổi điểm ({requestedPointsDiscount:N0} đ) không được vượt quá {maxRedemptionPercent}% giá trị hóa đơn (tối đa {maxAllowedPointsDiscount:N0} đ).");

                customer.RewardPoints -= request.PointsRedeemed.Value;
                customer.UpdatedAt = DateTime.UtcNow;
            }

            if (isLoyaltyEnabled)
            {
                if (!request.IsPendingPayment)
                {
                    int earnedPoints = (int)(finalAmount / earningRate) * earningPoints;
                    customer.RewardPoints += earnedPoints;
                    customer.TotalSpending += finalAmount;
                }
                customer.UpdatedAt = DateTime.UtcNow;
            }
        }

        // 8. Lưu Order Entity
        Guid? shiftId = request.ShiftId ?? (isOwnerOrAdmin ? null : activeShift?.Id);
        Guid? creatorId = null;
        if (_tenantContext != null && _tenantContext.CurrentUserId != Guid.Empty)
        {
            creatorId = _tenantContext.CurrentUserId;
        }

        string? resolvedCashierName = !string.IsNullOrWhiteSpace(request.CashierName)
            ? request.CashierName.Trim()
            : (_tenantContext?.CurrentRole == "STORE_OWNER" ? "Chủ cửa hàng" : "Thu ngân POS");

        string? normalizedVoucherCode = !string.IsNullOrWhiteSpace(request.VoucherCode)
            ? request.VoucherCode.Trim().ToUpperInvariant()
            : null;
        decimal recordedPromoDiscount = Math.Max(0m, request.PromotionDiscountAmount ?? 0m);
        decimal recordedVoucherDiscount = Math.Max(0m, request.VoucherDiscountAmount ?? 0m);
        decimal recordedPointsDiscount = (!isWalkIn && isLoyaltyEnabled) ? Math.Max(0m, request.PointsDiscountAmount ?? 0m) : 0m;
        int recordedPointsRedeemed = (!isWalkIn && isLoyaltyEnabled) ? Math.Max(0, request.PointsRedeemed ?? 0) : 0;
        string? combinedPromoSummary = !string.IsNullOrWhiteSpace(request.AppliedPromotionSummary)
            ? request.AppliedPromotionSummary.Trim()
            : null;
        if (combinedPromoSummary != null && combinedPromoSummary.Length > 300)
        {
            combinedPromoSummary = combinedPromoSummary.Substring(0, 300);
        }

        bool hadGiftRequest = request.Items.Any(i => i.IsGift);
        bool hasDeliveredGift = orderDetails.Any(d => d.IsGift);
        Guid? effectiveAppliedPromoId = (hadGiftRequest && !hasDeliveredGift && recordedPromoDiscount <= 0m)
            ? null
            : request.AppliedPromotionId;
        string? effectivePromoSummary = (hadGiftRequest && !hasDeliveredGift && recordedPromoDiscount <= 0m)
            ? null
            : combinedPromoSummary;

        string orderCode = $"HD{DateTime.UtcNow:yyMMddHHmmss}{Random.Shared.Next(100, 999)}";
        var orderBusinessDate = await ResolveBusinessDateAsync(branchId, shiftId.HasValue ? activeShift : null, cancellationToken);
        var requiresBankAccount = isWaitingForBankQr;
        if (requiresBankAccount && !branch.CurrentBankFinanceAccountId.HasValue)
        {
            throw new BusinessException("BANK_ACCOUNT_NOT_CONFIGURED", "Chi nhánh chưa chọn tài khoản ngân hàng nhận chuyển khoản.");
        }

        decimal initialDepositAmount;
        if (isWaitingForBankQr)
        {
            initialDepositAmount = 0m;
        }
        else if (paymentMethodUpper == "CASH")
        {
            initialDepositAmount = cashTendered;
        }
        else if (paymentMethodUpper == "CREDIT" || paymentMethodUpper == "DEBT")
        {
            initialDepositAmount = cashAllocated;
        }
        else if (paymentMethodUpper == "MIXED")
        {
            initialDepositAmount = cashAllocated + bankAllocated;
        }
        else
        {
            initialDepositAmount = finalAmount;
        }

        var order = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = branch.TenantId ?? (_tenantContext?.CurrentTenantId ?? string.Empty),
            BranchId = branchId,
            FinanceAccountId = requiresBankAccount
                ? branch.CurrentBankFinanceAccountId : null,
            CustomerId = request.CustomerId,
            ShiftId = shiftId,
            OrderCode = orderCode,
            CashierName = resolvedCashierName,
            CreatedBy = creatorId,
            OrderDate = DateTime.UtcNow,
            BusinessDate = orderBusinessDate,
            TotalAmount = totalAmount,
            DiscountAmount = totalDiscount,
            FinalAmount = finalAmount,
            DepositAmount = initialDepositAmount,
            PaymentMethod = paymentMethodUpper,
            PaymentSplitsJson = paymentSplitsJson,
            PaymentStatus = paymentStatus,
            Status = isWaitingForBankQr ? "PendingPayment" : "Completed",
            Note = request.Note,
            AppliedPromotionId = effectiveAppliedPromoId,
            AppliedPromotionSummary = effectivePromoSummary,
            PromotionDiscountAmount = recordedPromoDiscount,
            AppliedVoucherCode = normalizedVoucherCode,
            VoucherDiscountAmount = recordedVoucherDiscount,
            PointsRedeemed = recordedPointsRedeemed,
            PointsDiscountAmount = recordedPointsDiscount,
            Details = orderDetails,
            Branch = branch,
            Customer = customer,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        foreach (var d in orderDetails)
        {
            d.OrderId = order.Id;
        }

        // Tự động cộng đúng phần tiền mặt thực thu vào Két sắt chi nhánh nếu Chủ cửa hàng bán trực tiếp không mở ca
        bool isShiftlessOwnerCash = !shiftId.HasValue && cashAllocated > 0m && !isWaitingForBankQr;
        if (isShiftlessOwnerCash)
        {
            order.Note = string.IsNullOrWhiteSpace(order.Note) ? "[ĐÃ VÀO KÉT SẮT]" : $"{order.Note} [ĐÃ VÀO KÉT SẮT]";
        }

        bool isImmediateBank = bankAllocated > 0m && !isWaitingForBankQr && _cashbookService != null;
        if (isImmediateBank)
        {
            order.Note = string.IsNullOrWhiteSpace(order.Note) ? "[ĐÃ VÀO NGÂN HÀNG]" : $"{order.Note} [ĐÃ VÀO NGÂN HÀNG]";
        }

        await _orderRepository.AddAsync(order, cancellationToken);
        if (!isWaitingForBankQr && debtAllocated > 0m && customer != null && _notificationOutbox != null)
        {
            await _notificationOutbox.EnqueueDebtThresholdAsync(customer, order.Id, debtAllocated, cancellationToken);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (isShiftlessOwnerCash && _cashbookService != null)
        {
            var safe = await _cashbookService.GetOrCreateSafeAsync(branchId, cancellationToken);
            await _cashbookService.ReceiveCashAsync(
                safe.Id,
                FinanceAccountType.Safe,
                cashAllocated,
                "POS_SALE",
                order.Id,
                order.OrderCode,
                $"Thu tiền mặt đơn bán lẻ '{order.OrderCode}' (Chủ cửa hàng)",
                cancellationToken
            );
        }

        if (isImmediateBank && _cashbookService != null)
        {
            Guid bankAccountId;
            if (branch.CurrentBankFinanceAccountId.HasValue)
            {
                bankAccountId = branch.CurrentBankFinanceAccountId.Value;
            }
            else
            {
                var bankAcc = await _cashbookService.GetOrCreateBankAccountAsync(branchId, ct: cancellationToken);
                bankAccountId = bankAcc.Id;
            }

            await _cashbookService.ReceiveCashAsync(
                bankAccountId,
                FinanceAccountType.Bank,
                bankAllocated,
                "POS_SALE",
                order.Id,
                order.OrderCode,
                $"Thu chuyển khoản đơn '{order.OrderCode}'",
                cancellationToken
            );
        }

        // 9. Đổi mã voucher (Redeem) nguyên tử và đồng bộ UsedCount / TotalDiscountGiven của chương trình KM & Voucher (REQ-ORD-PROMO-02)
        if (_promotionRepository != null)
        {
            bool voucherRedeemed = false;
            if (!string.IsNullOrWhiteSpace(normalizedVoucherCode))
            {
                voucherRedeemed = await _promotionRepository.RedeemVoucherCodeAtomicAsync(
                    normalizedVoucherCode,
                    order.Id,
                    order.OrderCode,
                    customer?.Id,
                    customer?.Name,
                    customer?.Phone,
                    cancellationToken
                );
            }

            decimal promoBudgetConsumed = recordedPromoDiscount + giftEquivalenceTotal;
            if (order.AppliedPromotionId.HasValue || (voucherRedeemed && recordedVoucherDiscount > 0m))
            {
                await _promotionRepository.RecordPromotionUsageAsync(
                    order.AppliedPromotionId,
                    promoBudgetConsumed,
                    voucherRedeemed ? normalizedVoucherCode : null,
                    voucherRedeemed ? recordedVoucherDiscount : 0m,
                    order.TenantId,
                    cancellationToken
                );
            }
        }

        return MapToOrderResponse(order, cashTendered, changeAmount, giftStockWarning);
    }

    /// <summary>Lấy chi tiết 1 hóa đơn theo ID và ánh xạ sang OrderResponse.</summary>
    public async Task<OrderResponse?> GetOrderByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var order = await _orderRepository.GetOrderWithDetailsAsync(id, cancellationToken);
        if (order == null) return null;

        decimal cash = order.DepositAmount;
        decimal change = order.PaymentMethod == "CASH" ? Math.Max(0, cash - order.FinalAmount) : 0m;
        return MapToOrderResponse(order, cash, change);
    }

    /// <summary>Lấy danh sách hóa đơn có phân trang và bộ lọc.</summary>
    public async Task<(IReadOnlyList<OrderResponse> Items, int TotalCount)> GetOrdersAsync(OrderFilterRequest filter, CancellationToken cancellationToken = default)
    {
        var orders = await _orderRepository.GetOrdersWithFilterAsync(
            filter.BranchId,
            filter.CustomerId,
            filter.PaymentMethod,
            filter.Status,
            filter.FromDate,
            filter.ToDate,
            filter.PageNumber,
            filter.PageSize,
            cancellationToken);

        int totalCount = await _orderRepository.CountOrdersWithFilterAsync(
            filter.BranchId,
            filter.CustomerId,
            filter.PaymentMethod,
            filter.Status,
            filter.FromDate,
            filter.ToDate,
            cancellationToken);

        var responses = orders.Select(o =>
        {
            decimal cash = o.DepositAmount;
            decimal change = o.PaymentMethod == "CASH" ? Math.Max(0, cash - o.FinalAmount) : 0m;
            return MapToOrderResponse(o, cash, change);
        }).ToList();

        return (responses, totalCount);
    }

    /// <summary>Lấy danh sách hóa đơn rút gọn theo chi nhánh, khách hàng hoặc khoảng ngày.</summary>
    public async Task<List<OrderResponse>> GetOrdersAsync(Guid? branchId = null, Guid? customerId = null, DateTime? fromDate = null, DateTime? toDate = null, CancellationToken cancellationToken = default)
    {
        var (items, _) = await GetOrdersAsync(new OrderFilterRequest
        {
            BranchId = branchId,
            CustomerId = customerId,
            FromDate = fromDate,
            ToDate = toDate,
            PageSize = 1000
        }, cancellationToken);
        return items.ToList();
    }

    /// <summary>Gửi lệnh in hóa đơn nhiệt POS-58 trực tiếp qua Windows Print Spooler.</summary>
    public async Task<bool> PrintOrderInvoiceAsync(Guid orderId, PrintOrderRequest? printRequest = null, CancellationToken cancellationToken = default)
    {
        var order = await _orderRepository.GetOrderWithDetailsAsync(orderId, cancellationToken);
        if (order == null)
        {
            throw new InvalidOperationException($"Không tìm thấy đơn hàng với ID '{orderId}'.");
        }

        string printer = string.IsNullOrWhiteSpace(printRequest?.PrinterName) ? "POS-58" : printRequest.PrinterName;
        decimal? cash = printRequest?.CashTendered ?? (order.PaymentMethod == "CASH" ? order.DepositAmount : null);
        decimal? change = cash.HasValue ? Math.Max(0, cash.Value - order.FinalAmount) : null;

        return _thermalPrintService.PrintOrderInvoice(order, printer, cash, change, printRequest?.CashierName);
    }

    /// <summary>Sinh mảng byte ESC/POS cho hóa đơn nhiệt POS-58.</summary>
    public async Task<byte[]> GetOrderReceiptEscPosBytesAsync(Guid orderId, decimal? cashReceived = null, string? cashierName = null, CancellationToken cancellationToken = default)
    {
        var order = await _orderRepository.GetOrderWithDetailsAsync(orderId, cancellationToken);
        if (order == null)
        {
            throw new InvalidOperationException($"Không tìm thấy đơn hàng với ID '{orderId}'.");
        }

        decimal? cash = cashReceived ?? (order.PaymentMethod == "CASH" ? order.DepositAmount : null);
        decimal? change = cash.HasValue ? Math.Max(0, cash.Value - order.FinalAmount) : null;

        return _thermalPrintService.BuildEscPosReceipt(order, cash, change, cashierName);
    }

    public Task<OrderResponse> CancelOrderAsync(Guid orderId, CancelOrderRequest request, CancellationToken cancellationToken = default)
    {
        return RunInTransactionIfSupportedAsync(
            ct => ExecuteCancelOrderCoreAsync(orderId, request, ct),
            cancellationToken);
    }

    private async Task<OrderResponse> ExecuteCancelOrderCoreAsync(Guid orderId, CancelOrderRequest request, CancellationToken cancellationToken)
    {
        var order = await _orderRepository.GetOrderWithDetailsForUpdateAsync(orderId, cancellationToken)
            ?? await _orderRepository.GetOrderWithDetailsAsync(orderId, cancellationToken);
        if (order == null)
        {
            throw new InvalidOperationException($"Không tìm thấy đơn hàng với ID '{orderId}'.");
        }

        if (order.Status == "Cancelled")
        {
            throw new InvalidOperationException($"Đơn hàng '{order.OrderCode}' đã bị hủy trước đó.");
        }

        if (_tenantContext != null)
        {
            var role = (_tenantContext.CurrentRole ?? string.Empty).Trim().ToUpperInvariant();
            if (role is "ADMIN")
            {
                throw new UnauthorizedAccessException("Quản trị viên hệ thống không được phép thực hiện giao dịch của cửa hàng.");
            }
        }

        var effectiveRole = !string.IsNullOrWhiteSpace(request.UserRole) ? request.UserRole : _tenantContext?.CurrentRole;
        bool isStoreOwner = string.Equals(effectiveRole, "STORE_OWNER", StringComparison.OrdinalIgnoreCase)
            || string.Equals(effectiveRole, "StoreOwner", StringComparison.OrdinalIgnoreCase);
        bool isUnpaidPendingPayment = string.Equals(order.Status, "PendingPayment", StringComparison.OrdinalIgnoreCase)
            && order.DepositAmount <= 0m
            && !string.Equals(order.PaymentStatus, "PAID", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(order.PaymentStatus, "PARTIALLY_PAID", StringComparison.OrdinalIgnoreCase);

        if (!isStoreOwner && !isUnpaidPendingPayment && (order.Status == "Completed" || order.Status == "PendingPayment" || !string.IsNullOrWhiteSpace(effectiveRole)))
        {
            throw new UnauthorizedAccessException("Chỉ Chủ cửa hàng (STORE_OWNER) mới có quyền hủy hóa đơn. Nhân viên không được phép tự ý hủy.");
        }

        bool isPendingPreOrder = string.Equals(order.Status, "PendingPickup", StringComparison.OrdinalIgnoreCase)
            || string.Equals(order.Status, "PreOrder", StringComparison.OrdinalIgnoreCase);

        if (order.Status == "Completed")
            throw new BusinessException("PAID_ORDER_RETURN_REQUIRED", "Đơn đã thanh toán cần xử lý qua Đổi/Trả để ghi nhận hàng nhận lại và hoàn tiền đúng nguồn.");
        if (!isPendingPreOrder && (order.DepositAmount > 0 || string.Equals(order.PaymentStatus, "PAID", StringComparison.OrdinalIgnoreCase)))
            throw new BusinessException("PAID_ORDER_RETURN_REQUIRED", "Đơn đã nhận tiền hoặc tiền cọc cần xử lý qua Đổi/Trả để ghi nhận hoàn tiền đúng nguồn.");
        if (isPendingPreOrder && order.DepositAmount > 0 && !isStoreOwner)
            throw new UnauthorizedAccessException("Chỉ Chủ cửa hàng (STORE_OWNER) mới có quyền hủy và hoàn cọc đơn đặt trước.");

        // Hoàn trả tồn kho về BranchStocks (quy đổi về ĐVT cơ sở)
        foreach (var detail in order.Details)
        {
            var allocations = ReadAllocations(detail);
            if (allocations.Count == 0 && detail.BatchId.HasValue)
                allocations.Add(new OrderStockAllocationDto(detail.BatchId.Value, detail.BatchCode, detail.Qty * (detail.ConversionRate > 0m ? detail.ConversionRate : 1m)));
            if (allocations.Count == 0)
                throw new BusinessException("ORDER_STOCK_TRACE_MISSING", "Hóa đơn cũ không có thông tin lô xuất; cần đối soát kho trước khi hủy.");

            foreach (var allocation in allocations)
            {
                var stock = await _orderRepository.GetBranchStockByIdAsync(order.BranchId, detail.ProductId, allocation.BranchStockId, cancellationToken)
                    ?? throw new BusinessException("ORDER_STOCK_TRACE_MISSING", "Lô xuất trên hóa đơn không còn tồn tại.");
                if (order.Status == "PendingPickup" && !string.IsNullOrWhiteSpace(detail.StockAllocationsJson))
                {
                    if (stock.QuantityReserved < allocation.QuantityBase)
                        throw new BusinessException("PREORDER_RESERVATION_MISSING", "Lượng giữ cho đơn đặt trước đã thay đổi; cần đối soát trước khi hủy.");
                    stock.QuantityReserved -= allocation.QuantityBase;
                }
                else
                    stock.QuantityOnHand += allocation.QuantityBase - allocation.ReturnedBase;
                stock.UpdatedAt = DateTime.UtcNow;
            }
        }

        // Nếu là đơn bán nợ / thanh toán kết hợp có ghi nợ thì hoàn đúng phần nợ, đồng thời hoàn điểm đã quy đổi nếu hủy đơn
        if (order.CustomerId.HasValue)
        {
            var customer = await _orderRepository.GetCustomerByIdAsync(order.CustomerId.Value, cancellationToken);
            if (customer != null)
            {
                decimal orderDebtAmount = OrderPaymentSplitHelper.GetDebtAmount(order);
                if (orderDebtAmount > 0m && !string.Equals(order.Status, "PendingPayment", StringComparison.OrdinalIgnoreCase))
                {
                    customer.TotalDebt = Math.Max(0m, customer.TotalDebt - orderDebtAmount);
                }
                if (order.PointsRedeemed > 0)
                {
                    customer.RewardPoints += order.PointsRedeemed;
                }
                customer.UpdatedAt = DateTime.UtcNow;
            }
        }

        bool wasPendingPayment = string.Equals(order.Status, "PendingPayment", StringComparison.OrdinalIgnoreCase);
        order.Status = "Cancelled";
        order.PaymentStatus = wasPendingPayment ||
            (isPendingPreOrder && order.DepositAmount <= 0) ||
            string.Equals(order.PaymentMethod, "CREDIT", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(order.PaymentMethod, "DEBT", StringComparison.OrdinalIgnoreCase)
            ? "CANCELLED" : "REFUNDED";
        var reasonText = (request.Reason ?? string.Empty).Trim();
        var noteText = (request.Note ?? string.Empty).Trim();
        var previousNote = (order.Note ?? string.Empty).Trim();
        var cancelSummary = string.IsNullOrEmpty(noteText)
            ? $"Đã hủy: {reasonText}"
            : $"Đã hủy: {reasonText}. {noteText}";
        order.Note = string.IsNullOrEmpty(previousNote)
            ? cancelSummary
            : $"{cancelSummary} | Trước đó: {previousNote}";

        // Hoàn tiền cọc đơn đặt trước từ Két sắt chi nhánh khi Chủ cửa hàng hủy đơn đã cọc (DEF-SC71-001)
        if (isPendingPreOrder && order.DepositAmount > 0 && string.Equals(order.PaymentMethod, "CASH", StringComparison.OrdinalIgnoreCase) && _cashbookService != null)
        {
            var safe = await _cashbookService.GetOrCreateSafeAsync(order.BranchId, cancellationToken);
            await _cashbookService.DisburseCashAsync(
                safe.Id,
                FinanceAccountType.Safe,
                order.DepositAmount,
                "PREORDER_CANCEL_REFUND",
                order.Id,
                order.OrderCode,
                $"Hoàn tiền cọc hủy đơn đặt trước '{order.OrderCode}' (Chủ cửa hàng)",
                cancellationToken
            );
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (_promotionRepository != null && (order.AppliedPromotionId.HasValue || !string.IsNullOrWhiteSpace(order.AppliedVoucherCode)))
        {
            decimal giftBudget = order.Details.Where(d => d.IsGift).Sum(d => d.DiscountAmount);
            await _promotionRepository.RestoreOrderPromotionsOnCancelAsync(
                order.AppliedPromotionId,
                order.PromotionDiscountAmount + giftBudget,
                order.AppliedVoucherCode,
                order.VoucherDiscountAmount,
                order.TenantId,
                cancellationToken
            );
        }

        return MapToOrderResponse(order, 0m, 0m);
    }

    public Task<OrderResponse> ProcessReturnExchangeAsync(Guid orderId, ReturnExchangeRequest request, CancellationToken cancellationToken = default)
        => _unitOfWork.ExecuteInTransactionAsync(
            ct => ProcessReturnExchangeCoreAsync(orderId, request, ct), cancellationToken,
            System.Data.IsolationLevel.Serializable);

    private async Task<OrderResponse> ProcessReturnExchangeCoreAsync(Guid orderId, ReturnExchangeRequest request, CancellationToken cancellationToken)
    {
        if (_tenantContext != null)
        {
            var role = (_tenantContext.CurrentRole ?? string.Empty).Trim().ToUpperInvariant();
            if (role is "ADMIN")
            {
                throw new UnauthorizedAccessException("Quản trị viên hệ thống không được phép thực hiện giao dịch của cửa hàng.");
            }
        }

        if (request == null)
        {
            throw new InvalidOperationException("Dữ liệu đổi/trả hàng không hợp lệ.");
        }

        var originalOrder = await _orderRepository.GetOrderWithDetailsAsync(orderId, cancellationToken);
        if (originalOrder == null)
        {
            throw new InvalidOperationException($"Không tìm thấy đơn hàng với ID '{orderId}'.");
        }

        if (_tenantContext != null)
        {
            var role = (_tenantContext.CurrentRole ?? string.Empty).Trim().ToUpperInvariant();
            if (role is "STAFF" or "EMPLOYEE" or "CASHIER")
            {
                if (!_tenantContext.CurrentBranchId.HasValue || _tenantContext.CurrentBranchId.Value == Guid.Empty ||
                    _tenantContext.CurrentBranchId.Value != originalOrder.BranchId)
                {
                    throw new UnauthorizedAccessException("Không có quyền thao tác tại chi nhánh khác.");
                }
            }
        }

        if (originalOrder.Status != "Completed")
        {
            throw new InvalidOperationException($"Chỉ có thể đổi/trả cho đơn hàng đã hoàn thành (Trạng thái hiện tại: {originalOrder.Status}).");
        }

        if ((request.ReturnedItems == null || request.ReturnedItems.Count == 0) &&
            (request.NewItems == null || request.NewItems.Count == 0))
        {
            throw new InvalidOperationException("Yêu cầu đổi trả phải có ít nhất một mặt hàng trả hoặc mặt hàng đổi mới.");
        }

        if (string.IsNullOrWhiteSpace(request.SettlementMethod))
        {
            throw new InvalidOperationException("Phương thức bù trừ không được để trống.");
        }

        string settlementMethodUpper = request.SettlementMethod.Trim().ToUpperInvariant();
        if (settlementMethodUpper is not ("CASH" or "VIETQR" or "TRANSFER" or "BANK" or "DEBT" or "REDUCE_DEBT"))
        {
            throw new InvalidOperationException($"Phương thức bù trừ '{request.SettlementMethod}' không hợp lệ.");
        }

        if (request.Note != null && request.Note.Trim().Length > 500)
        {
            throw new InvalidOperationException("Ghi chú đổi/trả hàng tối đa 500 ký tự.");
        }

        if (string.Equals(request.Reason?.Trim(), "OTHER", StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(request.Note))
        {
            throw new InvalidOperationException("Khi chọn lý do khác, bắt buộc nhập ghi chú chi tiết.");
        }

        // Tiền kiểm tra NewItems: dữ liệu hợp lệ, sản phẩm tồn tại và thuộc danh mục Active của chi nhánh đơn gốc (REQ-BRANCH-SCOPE-02)
        Dictionary<Guid, Product>? newProducts = null;
        decimal totalNewAmount = 0m;
        if (request.NewItems != null && request.NewItems.Count > 0)
        {
            var newProductIds = request.NewItems.Select(i => i.ProductId).Distinct().ToList();
            newProducts = await _orderRepository.GetProductsByIdsAsync(newProductIds, cancellationToken);

            foreach (var newItem in request.NewItems)
            {
                if (newItem.Quantity <= 0)
                {
                    throw new InvalidOperationException("Số lượng sản phẩm đổi mới phải lớn hơn 0.");
                }

                if (newItem.UnitPrice < 0)
                {
                    throw new InvalidOperationException("Đơn giá sản phẩm đổi mới không được âm.");
                }

                if (newItem.DiscountAmount.HasValue && newItem.DiscountAmount.Value < 0)
                {
                    throw new InvalidOperationException("Chiết khấu sản phẩm đổi mới không được âm.");
                }

                if (newItem.ConversionRate < 0)
                {
                    throw new InvalidOperationException("Hệ số quy đổi đơn vị sản phẩm đổi mới không hợp lệ.");
                }

                if (!newProducts.TryGetValue(newItem.ProductId, out var nProd))
                {
                    throw new InvalidOperationException($"Sản phẩm đổi mới với ID '{newItem.ProductId}' không tồn tại.");
                }

                if (nProd.BranchId != originalOrder.BranchId || nProd.Status != ProductStatus.Active)
                {
                    throw new BusinessException("PRODUCT_NOT_IN_BRANCH", $"Sản phẩm '{nProd.Name}' chưa được kích hoạt hoặc không thuộc danh mục bán của chi nhánh.");
                }

                decimal lineTotal = newItem.Quantity * newItem.UnitPrice;
                decimal itemDiscount = newItem.DiscountAmount ?? 0m;
                if (itemDiscount > lineTotal)
                {
                    throw new InvalidOperationException($"Chiết khấu sản phẩm '{nProd.Name}' không được vượt quá thành tiền.");
                }
                totalNewAmount += lineTotal - itemDiscount;
            }
        }

        // 1. Tiền kiểm tra toàn bộ mặt hàng khách trả trước khi ghi kho
        decimal totalReturnAmount = 0m;
        var resolvedReturns = new List<(ReturnItemDto RetItem, OrderDetail OrigDetail)>();
        var returnedQtyByDetailId = new Dictionary<Guid, decimal>();
        if (request.ReturnedItems != null && request.ReturnedItems.Count > 0)
        {
            foreach (var retItem in request.ReturnedItems)
            {
                if (retItem.Quantity <= 0)
                {
                    throw new InvalidOperationException("Số lượng trả phải lớn hơn 0.");
                }

                if (retItem.UnitPrice < 0)
                {
                    throw new InvalidOperationException("Đơn giá hàng trả không được âm.");
                }

                if (!string.IsNullOrWhiteSpace(retItem.Condition) &&
                    !string.Equals(retItem.Condition.Trim(), "Restock", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(retItem.Condition.Trim(), "Damaged", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"Tình trạng hàng trả '{retItem.Condition}' không hợp lệ (chỉ hỗ trợ Restock hoặc Damaged).");
                }

                OrderDetail? origDetail = null;
                if (retItem.OrderDetailId.HasValue && retItem.OrderDetailId.Value != Guid.Empty)
                {
                    origDetail = originalOrder.Details.FirstOrDefault(d => d.Id == retItem.OrderDetailId.Value);
                }
                origDetail ??= originalOrder.Details.FirstOrDefault(d => d.ProductId == retItem.ProductId && d.IsGift == retItem.IsGift)
                            ?? originalOrder.Details.FirstOrDefault(d => d.ProductId == retItem.ProductId);

                if (origDetail == null)
                {
                    throw new InvalidOperationException($"Sản phẩm với ID '{retItem.ProductId}' không có trong hóa đơn gốc '{originalOrder.OrderCode}'.");
                }

                decimal cumulativeReturnQty = returnedQtyByDetailId.GetValueOrDefault(origDetail.Id) + retItem.Quantity;
                var previousReturnedBase = ReadAllocations(origDetail).Sum(a => a.ReturnedBase);
                var conversionRate = origDetail.ConversionRate > 0m ? origDetail.ConversionRate : 1m;
                if (previousReturnedBase + cumulativeReturnQty * conversionRate > origDetail.Qty * conversionRate)
                {
                    var origName = !string.IsNullOrWhiteSpace(origDetail.ProductName) ? origDetail.ProductName : (origDetail.Product?.Name ?? "Sản phẩm");
                    throw new InvalidOperationException($"Số lượng trả vượt quá số lượng còn được trả của sản phẩm '{origName}'.");
                }
                returnedQtyByDetailId[origDetail.Id] = cumulativeReturnQty;

                // Khóa cứng hoàn tiền 0đ đối với dòng quà tặng khuyến mãi (REQ-ORD-BOGO-03)
                decimal refundableUnitPrice = origDetail.IsGift
                    ? 0m
                    : (origDetail.ActualPrice > 0m ? Math.Min(Math.Max(0m, retItem.UnitPrice), origDetail.ActualPrice) : Math.Max(0m, retItem.UnitPrice));

                totalReturnAmount += retItem.Quantity * refundableUnitPrice;
                resolvedReturns.Add((retItem, origDetail));
            }
        }

        // Kiểm tra quy tắc Đơn Đặt Trước (PreOrder): chỉ cho đổi sang sản phẩm tương đương trở lên, chặn hoàn tiền trừ khi lỗi NSX
        decimal netAmount = totalNewAmount - totalReturnAmount;
        bool isPreOrderOrder = originalOrder.OrderCode.StartsWith("PO", StringComparison.OrdinalIgnoreCase) ||
                               originalOrder.OrderCode.StartsWith("PRE-", StringComparison.OrdinalIgnoreCase);
        if (isPreOrderOrder &&
            (request.NewItems == null || request.NewItems.Count == 0 || netAmount < 0m) &&
            !string.Equals(request.Reason?.Trim(), "DEFECTIVE", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Đơn đặt trước chỉ hỗ trợ đổi sang sản phẩm khác có giá trị tương đương trở lên, không hỗ trợ hoàn tiền trừ khi sản phẩm lỗi do Nhà Sản Xuất.");
        }

        // 2. Tiền kiểm tra tồn kho FEFO các mặt hàng đổi mới trước khi mutate kho
        var fefoDeductions = new List<(Guid ProductId, string ProductName, decimal RequiredQty, IReadOnlyList<Domain.Entities.Inventory.BranchStock> Stocks)>();
        if (request.NewItems != null && request.NewItems.Count > 0 && newProducts != null)
        {
            var itemGroups = request.NewItems.GroupBy(i => i.ProductId);
            foreach (var group in itemGroups)
            {
                var pId = group.Key;
                var prod = newProducts[pId];
                var requiredQty = group.Sum(x => x.Quantity * (x.ConversionRate > 0m ? x.ConversionRate : (prod.Units?.FirstOrDefault(u => u.Id == x.UnitId)?.ConversionRate ?? 1.00m)));

                var branchStocks = await _orderRepository.GetBranchStocksForProductFefoAsync(originalOrder.BranchId, pId, cancellationToken);
                var totalOnHand = branchStocks.Sum(s => s.QuantityOnHand);
                if (totalOnHand < requiredQty)
                {
                    throw new InvalidOperationException($"Sản phẩm '{prod.Name}' không đủ tồn kho tại chi nhánh để đổi (Hiện còn: {totalOnHand:0.##}, Cần: {requiredQty:0.##}).");
                }

                fefoDeductions.Add((prod.Id, prod.Name, requiredQty, branchStocks));
            }
        }

        // 3. Kiểm tra công nợ & két quầy trước khi ghi kho
        Customer? customer = null;
        if (originalOrder.CustomerId.HasValue)
        {
            customer = await _orderRepository.GetCustomerByIdAsync(originalOrder.CustomerId.Value, cancellationToken);
        }

        if (netAmount > 0 && settlementMethodUpper == "DEBT" && customer == null)
        {
            throw new InvalidOperationException("Bán nợ bù trừ bắt buộc phải có thông tin khách hàng.");
        }

        if (netAmount < 0 && (settlementMethodUpper == "REDUCE_DEBT" || settlementMethodUpper == "DEBT") && customer == null)
        {
            throw new InvalidOperationException("Trừ nợ khách hàng bắt buộc phải có thông tin khách hàng.");
        }

        var cashFundSource = request.CashFundSource?.Trim().ToUpperInvariant()
            ?? (IsOwnerCaller() ? "SAFE" : "SHIFT");
        if (cashFundSource is not ("SAFE" or "SHIFT"))
            throw new BusinessException("INVALID_REFUND_SOURCE", "Nguồn tiền hoàn không hợp lệ.");
        if (cashFundSource == "SAFE" && !IsOwnerCaller())
            throw new UnauthorizedAccessException("Chỉ Chủ cửa hàng được chi từ két sắt.");
        Domain.Entities.Finance.ShiftZReport? currentOpenShift = null;
        if (cashFundSource == "SHIFT" && _shiftRepository != null)
        {
            currentOpenShift = await _shiftRepository.GetActiveShiftAsync(originalOrder.BranchId, cancellationToken: cancellationToken);
        }
        if (cashFundSource == "SHIFT" && currentOpenShift == null)
            throw new BusinessException("OPEN_SHIFT_REQUIRED", "Chi nhánh chưa có ca mở để thu hoặc hoàn tiền tại két quầy.");

        var exchangeBusinessDate = await ResolveBusinessDateAsync(originalOrder.BranchId, currentOpenShift, cancellationToken);

        bool isBankSettlement = settlementMethodUpper is "BANK" or "VIETQR" or "TRANSFER";

        if (netAmount < 0 && cashFundSource == "SHIFT" && !isBankSettlement &&
            settlementMethodUpper is not ("REDUCE_DEBT" or "DEBT") && !IsOwnerCaller() && _shiftRepository != null)
        {
            var paymentConfig = await _shiftRepository.GetPaymentConfigAsync(originalOrder.TenantId, cancellationToken);
            var approvalThreshold = paymentConfig?.CashOutApprovalThreshold ?? 200000m;
            if (Math.Abs(netAmount) > approvalThreshold)
                throw new BusinessException("RETURN_APPROVAL_REQUIRED",
                    $"Khoản hoàn {Math.Abs(netAmount):N0} đ vượt hạn mức {approvalThreshold:N0} đ. Chủ cửa hàng cần trực tiếp xác nhận giao dịch.");
        }

        if (netAmount < 0 &&
            !isBankSettlement &&
            settlementMethodUpper != "REDUCE_DEBT" &&
            settlementMethodUpper != "DEBT" &&
            currentOpenShift != null)
        {
            decimal previewRefundAmount = Math.Abs(netAmount);
            if (currentOpenShift.ExpectedCash < previewRefundAmount)
            {
                throw new InvalidOperationException($"Số dư tiền mặt trong két quầy không đủ để hoàn trả (Hiện có: {currentOpenShift.ExpectedCash:N0} đ, Cần hoàn: {previewRefundAmount:N0} đ). Vui lòng nạp thêm tiền vào két ca.");
            }
        }

        // Hoàn lại kho BranchStock cho hàng trả Restock / Damaged (Hướng B: Linh hoạt thực tế cho hàng bán tự động FEFO/FIFO)
        var damagedReturns = new Dictionary<Guid, (BranchStock Stock, decimal Quantity)>();
        foreach (var (retItem, origDetail) in resolvedReturns)
        {
            var allocations = ReadAllocations(origDetail);
            if (allocations.Count == 0 && origDetail.BatchId.HasValue)
                allocations.Add(new OrderStockAllocationDto(origDetail.BatchId.Value, origDetail.BatchCode,
                    origDetail.Qty * (origDetail.ConversionRate > 0m ? origDetail.ConversionRate : 1m)));
            if (allocations.Count == 0)
                throw new BusinessException("RETURN_LOT_UNTRACED", "Hóa đơn cũ không lưu lô đã xuất; cần quản lý đối soát trước khi nhập lại kho.");
            var batchId = retItem.BatchId ?? (allocations.Count == 1 ? allocations[0].BranchStockId : null);
            if (!batchId.HasValue)
                throw new BusinessException("RETURN_BATCH_REQUIRED", "Chọn lô thực tế của hàng trả trước khi hoàn kho.");

            var baseQty = retItem.Quantity * (origDetail.ConversionRate > 0m ? origDetail.ConversionRate : 1m);
            var allocationIndex = allocations.FindIndex(a => a.BranchStockId == batchId.Value);

            if (allocationIndex < 0 || allocations[allocationIndex].QuantityBase - allocations[allocationIndex].ReturnedBase < baseQty)
                throw new BusinessException("RETURN_BATCH_QUANTITY", "Lô hoàn phải là lô đã xuất và số lượng trả không được vượt lượng còn có thể trả của lô.");

            var stock = await _orderRepository.GetBranchStockByIdAsync(originalOrder.BranchId, retItem.ProductId, batchId.Value, cancellationToken)
                ?? throw new BusinessException("RETURN_BATCH_NOT_FOUND", "Lô hàng trả không còn thuộc sản phẩm/chi nhánh của hóa đơn.");

            bool isDamaged = string.Equals(retItem.Condition?.Trim(), "Damaged", StringComparison.OrdinalIgnoreCase);
            if (!isDamaged)
            {
                if (stock.ExpiryDate.HasValue && stock.ExpiryDate.Value.Date < BranchStockAvailability.StoreToday)
                    throw new BusinessException("RETURN_BATCH_EXPIRED", $"Lô {stock.BatchCode} đã hết hạn sử dụng ({stock.ExpiryDate:dd/MM/yyyy}), không thể nhập lại kho bán (Restock). Vui lòng chọn tình trạng Hàng lỗi/hỏng hoặc chọn lô khác còn hạn.");
                var batchStatus = (stock.Status ?? string.Empty).Trim();
                bool isSellableStatus = string.IsNullOrEmpty(batchStatus)
                    || string.Equals(batchStatus, "Active", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(batchStatus, "Good", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(batchStatus, "Normal", StringComparison.OrdinalIgnoreCase);
                if (!isSellableStatus)
                    throw new BusinessException("RETURN_BATCH_INACTIVE", $"Lô {stock.BatchCode} không còn hoạt động ({stock.Status}), không thể nhập lại kho bán.");
            }

            stock.QuantityOnHand += baseQty;
            if (isDamaged)
            {
                stock.QuantityQuarantined += baseQty;
                damagedReturns[stock.Id] = damagedReturns.TryGetValue(stock.Id, out var existing)
                    ? (stock, existing.Quantity + baseQty) : (stock, baseQty);
            }
            stock.UpdatedAt = DateTime.UtcNow;

            allocations[allocationIndex] = allocations[allocationIndex] with { ReturnedBase = allocations[allocationIndex].ReturnedBase + baseQty };
            origDetail.StockAllocationsJson = JsonSerializer.Serialize(allocations);
        }

        // Trừ kho FEFO cho hàng đổi mới & build chi tiết hóa đơn mới
        var newOrderDetails = new List<OrderDetail>();
        if (request.NewItems != null && request.NewItems.Count > 0 && newProducts != null)
        {
            var exchangeAllocations = new Dictionary<int, List<OrderStockAllocationDto>>();
            for (var itemIndex = 0; itemIndex < request.NewItems.Count; itemIndex++)
            {
                var item = request.NewItems[itemIndex];
                var (productId, pName, _, branchStocks) = fefoDeductions.First(x => x.ProductId == item.ProductId);
                var rate = item.ConversionRate > 0m ? item.ConversionRate : (newProducts[productId].Units?.FirstOrDefault(u => u.Id == item.UnitId)?.ConversionRate ?? 1m);
                exchangeAllocations[itemIndex] = DeductSellableFefo(branchStocks, item.Quantity * rate, pName, "đổi hàng");
            }

            int line = 1;
            for (var itemIndex = 0; itemIndex < request.NewItems.Count; itemIndex++)
            {
                var item = request.NewItems[itemIndex];
                var prod = newProducts[item.ProductId];
                decimal lineTotal = item.Quantity * item.UnitPrice;
                decimal itemDiscount = item.DiscountAmount ?? 0m;
                decimal actualPrice = item.Quantity > 0 ? Math.Max(0, (lineTotal - itemDiscount) / item.Quantity) : item.UnitPrice;
                decimal vatRate = ResolveEffectiveProductVatRate(prod.VatRate, DateTime.UtcNow, _taxPolicy);
                decimal vatAmount = (actualPrice * item.Quantity) * vatRate;

                var rate = item.ConversionRate > 0m ? item.ConversionRate : (prod.Units?.FirstOrDefault(u => u.Id == item.UnitId)?.ConversionRate ?? 1.00m);
                var uName = !string.IsNullOrWhiteSpace(item.UnitName) ? item.UnitName : (prod.Units?.FirstOrDefault(u => u.Id == item.UnitId)?.UnitName ?? prod.BaseUnit);

                newOrderDetails.Add(new OrderDetail
                {
                    Id = Guid.NewGuid(),
                    ProductId = item.ProductId,
                    LineNumber = line++,
                    Qty = item.Quantity,
                    UnitPrice = item.UnitPrice,
                    DiscountAmount = itemDiscount,
                    ActualPrice = actualPrice,
                    CostPriceAtSale = CalculateAllocatedUnitCost(exchangeAllocations[itemIndex], prod.CostPrice, rate),
                    StockAllocationsJson = JsonSerializer.Serialize(exchangeAllocations[itemIndex]),
                    AppliedVatRate = vatRate,
                    VatAmount = vatAmount,
                    ProductName = prod.Name,
                    ProductUnitId = item.UnitId,
                    UnitName = uName,
                    ConversionRate = rate,
                    Product = prod
                });
            }
        }

        // Ghi nhận thanh toán / hoàn tiền / công nợ
        string paymentStatus = "PAID";
        decimal cashTendered = 0m;
        decimal changeAmount = 0m;
        string? exchangeCashierName = originalOrder.CashierName ?? (_tenantContext?.CurrentRole == "STORE_OWNER" ? "Chủ cửa hàng" : "Thu ngân POS");

        decimal debtOffsetAmount = 0m;
        if (netAmount > 0)
        {
            if (settlementMethodUpper == "DEBT")
            {
                if (!IsOwnerCaller())
                    throw new UnauthorizedAccessException("Chỉ Chủ cửa hàng mới có quyền ghi nợ phần chênh lệch đổi/trả.");
                if (customer == null
                    || string.Equals(customer.CustomerCode, "KHACHLE", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(customer.Name?.Trim(), "Khách lẻ", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(customer.Name?.Trim(), "Khách hàng lẻ", StringComparison.OrdinalIgnoreCase))
                {
                    throw new BusinessException("WALKIN_DEBT_NOT_ALLOWED", "Không thể ghi nợ chênh lệch đổi/trả cho khách lẻ (KHACHLE).");
                }
                customer.TotalDebt += netAmount;
                customer.LastDebtIncurredAtUtc = DateTime.UtcNow;
                customer.UpdatedAt = DateTime.UtcNow;
                paymentStatus = "DEBT";
            }
            else
            {
                cashTendered = netAmount;
            }
        }
        else if (netAmount < 0)
        {
            decimal refundAmount = Math.Abs(netAmount);
            if (settlementMethodUpper == "REDUCE_DEBT" || settlementMethodUpper == "DEBT")
            {
                if (customer!.TotalDebt < refundAmount)
                    throw new InvalidOperationException("Số tiền hoàn lớn hơn tổng nợ của khách. Hãy chọn hoàn tiền thay vì trừ nợ.");
                debtOffsetAmount = refundAmount;
                customer.TotalDebt -= debtOffsetAmount;
                customer.UpdatedAt = DateTime.UtcNow;
            }
            else
            {
                changeAmount = refundAmount;

                // Tự động hạch toán phiếu chi hoàn tiền đúng nguồn (Ngân hàng / Két sắt chi nhánh / Két ca thu ngân)
                if (isBankSettlement)
                {
                    if (_cashbookService != null)
                    {
                        var bankAccount = await _cashbookService.GetOrCreateBankAccountAsync(originalOrder.BranchId, ct: cancellationToken);
                        await _cashbookService.DisburseCashAsync(
                            bankAccount.Id,
                            FinanceAccountType.Bank,
                            refundAmount,
                            "RETURN_REFUND",
                            originalOrder.Id,
                            originalOrder.OrderCode,
                            $"Hoàn tiền chuyển khoản đổi/trả đơn '{originalOrder.OrderCode}'",
                            cancellationToken
                        );
                    }
                }
                else if (cashFundSource == "SAFE")
                {
                    if (_cashbookService != null)
                    {
                        var safe = await _cashbookService.GetOrCreateSafeAsync(originalOrder.BranchId, cancellationToken);
                        await _cashbookService.DisburseCashAsync(
                            safe.Id,
                            FinanceAccountType.Safe,
                            refundAmount,
                            "RETURN_REFUND",
                            originalOrder.Id,
                            originalOrder.OrderCode,
                            $"Hoàn tiền mặt đổi/trả đơn '{originalOrder.OrderCode}' (Chủ cửa hàng)",
                            cancellationToken
                        );
                    }
                }
                else if (currentOpenShift != null && _shiftRepository != null)
                {
                    var movement = new ShiftCashMovement
                    {
                        Id = Guid.NewGuid(),
                        TenantId = originalOrder.TenantId,
                        ShiftId = currentOpenShift.Id,
                        MovementType = CashMovementType.OUT,
                        Category = CashMovementCategory.RETURN_REFUND,
                        Amount = refundAmount,
                        Reason = $"Hoàn tiền mặt đổi/trả đơn '{originalOrder.OrderCode}'. Lý do: {request.Reason ?? request.Note ?? "Khách trả hàng"}",
                        CreatedByName = exchangeCashierName,
                        OccurredAtUtc = DateTime.UtcNow,
                        Status = CashMovementStatus.Recorded,
                        IsConfirmedByOwner = true
                    };
                    await _shiftRepository.AddCashMovementAsync(movement, cancellationToken);
                    currentOpenShift.TotalCashOut += refundAmount;
                    currentOpenShift.ExpectedCash -= refundAmount;
                }
            }
        }

        // 4. Sinh đơn mới liên kết (gắn vào ca đang mở nếu nhân viên thực hiện đổi trả sau khi ca cũ đã đóng)
        Guid? currentActiveShiftId = currentOpenShift?.Id;

        string exchangeCode = $"DT{DateTime.UtcNow:yyMMddHHmmss}{Random.Shared.Next(100, 999)}";
        var returnedItemSummaries = resolvedReturns.Select(r =>
        {
            var (retItem, origDetail) = r;
            var rawName = !string.IsNullOrWhiteSpace(origDetail.ProductName)
                ? origDetail.ProductName
                : (origDetail.Product?.Name ?? "Sản phẩm");
            var name = rawName.Replace(";", ",").Replace("]", ")");
            var unit = !string.IsNullOrWhiteSpace(origDetail.UnitName) ? origDetail.UnitName : "Cái";
            var condLabel = string.Equals(retItem.Condition?.Trim(), "Damaged", StringComparison.OrdinalIgnoreCase) ? "Hàng lỗi" : "Nhập lại kho";
            var unitRefund = origDetail.IsGift
                ? 0m
                : (origDetail.ActualPrice > 0m ? Math.Min(Math.Max(0m, retItem.UnitPrice), origDetail.ActualPrice) : Math.Max(0m, retItem.UnitPrice));
            var lineRefund = retItem.Quantity * unitRefund;
            return $"{name} x {retItem.Quantity:0.###} {unit} ({condLabel}) - {lineRefund:N0} đ";
        }).ToList();

        var noteSegments = new List<string>
        {
            $"Đổi/Trả từ đơn '{originalOrder.OrderCode}'. Tiền hàng trả: {totalReturnAmount:N0} đ. Tiền hàng mới: {totalNewAmount:N0} đ. Chênh lệch: {netAmount:N0} đ."
        };
        if (returnedItemSummaries.Count > 0)
            noteSegments.Add($"[HÀNG TRẢ: {string.Join("; ", returnedItemSummaries)}]");
        if (!string.IsNullOrWhiteSpace(request.Reason))
            noteSegments.Add($"[LÝ DO: {request.Reason.Trim()}]");
        if (!string.IsNullOrWhiteSpace(request.Note))
            noteSegments.Add(request.Note.Trim());

        var exchangeOrder = new Order
        {
            Id = Guid.NewGuid(),
            BranchId = originalOrder.BranchId,
            ShiftId = currentActiveShiftId,
            CustomerId = originalOrder.CustomerId,
            OrderCode = exchangeCode,
            CashierName = exchangeCashierName,
            OrderDate = DateTime.UtcNow,
            BusinessDate = exchangeBusinessDate,
            TotalAmount = totalNewAmount,
            DiscountAmount = 0m,
            FinalAmount = Math.Max(0, netAmount),
            ReturnedAmount = totalReturnAmount,
            DebtOffsetAmount = debtOffsetAmount,
            DepositAmount = netAmount > 0 ? netAmount : 0m,
            PaymentMethod = settlementMethodUpper,
            PaymentStatus = paymentStatus,
            Status = "Completed",
            Note = string.Join(" ", noteSegments).Trim(),
            Details = newOrderDetails,
            Branch = originalOrder.Branch,
            Customer = customer,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        foreach (var d in newOrderDetails)
        {
            d.OrderId = exchangeOrder.Id;
        }

        // Chỉ hạch toán ReturnedAmount trên phiếu Đổi/Trả (DT...) đúng ngày phát sinh,
        // không cộng trùng lên đơn gốc để tránh trừ doanh thu 2 lần trong Dashboard / P&L / Thuế.

        await _orderRepository.AddAsync(exchangeOrder, cancellationToken);
        if (damagedReturns.Count > 0)
        {
            if (_stocktakeRepository == null)
                throw new BusinessException("STOCKTAKE_REQUIRED", "Không thể tạo phiếu kiểm kê cho hàng lỗi; giao dịch đổi/trả chưa được ghi nhận.");

            var stocktake = new Stocktake
            {
                Id = Guid.NewGuid(),
                TenantId = originalOrder.TenantId,
                BranchId = originalOrder.BranchId,
                Code = await _stocktakeRepository.GenerateCodeAsync(originalOrder.TenantId, cancellationToken),
                Scope = "LOT",
                ReasonType = "CUSTOMER_RETURN",
                Status = "DRAFT",
                StartedAt = DateTime.UtcNow,
                CreatedByName = exchangeCashierName,
                Note = $"Hàng lỗi đổi/trả từ đơn {originalOrder.OrderCode}; phiếu {exchangeOrder.OrderCode}. Đã cách ly trong tồn kho.",
                Lines = damagedReturns.Values.Select(x => new StocktakeDetail
                {
                    Id = Guid.NewGuid(),
                    TenantId = originalOrder.TenantId,
                    ProductId = x.Stock.ProductId,
                    BranchStockId = x.Stock.Id,
                    BatchCode = x.Stock.BatchCode,
                    ManufactureDate = x.Stock.ManufactureDate,
                    ExpiryDate = x.Stock.ExpiryDate,
                    UnitCost = x.Stock.LandedCostPerUnit,
                    SystemQty = x.Stock.QuantityOnHand,
                    GoodQty = x.Stock.QuantityOnHand - x.Quantity,
                    DamagedQty = x.Quantity,
                    ActualQty = x.Stock.QuantityOnHand,
                    VarianceQty = 0m,
                    SupplierId = x.Stock.SupplierId,
                    Note = $"Hàng lỗi trả từ đơn {originalOrder.OrderCode}; đã cách ly {x.Quantity:0.###}."
                }).ToList()
            };
            await _stocktakeRepository.AddAsync(stocktake, cancellationToken);
        }
        if (paymentStatus == "DEBT" && customer != null && _notificationOutbox != null)
            await _notificationOutbox.EnqueueDebtThresholdAsync(customer, exchangeOrder.Id, netAmount, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        // Thu thêm tiền chênh lệch đổi/trả vào Két sắt (tiền mặt chủ bán không ca) hoặc Ngân hàng (chuyển khoản)
        if (netAmount > 0 && _cashbookService != null)
        {
            if (isBankSettlement)
            {
                var bankAccount = await _cashbookService.GetOrCreateBankAccountAsync(originalOrder.BranchId, ct: cancellationToken);
                await _cashbookService.ReceiveCashAsync(
                    bankAccount.Id,
                    FinanceAccountType.Bank,
                    netAmount,
                    "EXCHANGE_EXTRA",
                    exchangeOrder.Id,
                    exchangeOrder.OrderCode,
                    $"Thu thêm chuyển khoản chênh lệch đổi/trả đơn '{exchangeOrder.OrderCode}'",
                    cancellationToken
                );
                exchangeOrder.FinanceAccountId = bankAccount.Id;
                exchangeOrder.Note = $"{exchangeOrder.Note} [ĐÃ VÀO NGÂN HÀNG]".Trim();
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }
            else if (IsOwnerCaller() && !currentActiveShiftId.HasValue && string.Equals(settlementMethodUpper, "CASH", StringComparison.OrdinalIgnoreCase))
            {
                var safe = await _cashbookService.GetOrCreateSafeAsync(originalOrder.BranchId, cancellationToken);
                await _cashbookService.ReceiveCashAsync(
                    safe.Id,
                    FinanceAccountType.Safe,
                    netAmount,
                    "EXCHANGE_EXTRA",
                    exchangeOrder.Id,
                    exchangeOrder.OrderCode,
                    $"Thu thêm tiền mặt chênh lệch đổi/trả đơn '{exchangeOrder.OrderCode}' (Chủ cửa hàng)",
                    cancellationToken
                );
                exchangeOrder.Note = $"{exchangeOrder.Note} [ĐÃ VÀO KÉT SẮT]".Trim();
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }
        }

        return MapToOrderResponse(exchangeOrder, cashTendered, changeAmount);
    }

    /// <summary>Thống kê tổng hợp số lượng đơn và doanh thu Tiền mặt / Chuyển khoản (tính đúng cả đơn MIXED và trả trước).</summary>
    public async Task<OrderSummaryResponse> GetOrderSummaryAsync(Guid? branchId, DateTime? fromDate, DateTime? toDate, CancellationToken cancellationToken = default)
    {
        var orders = await _orderRepository.GetAllOrdersForSummaryAsync(branchId, fromDate, toDate, cancellationToken);

        int totalOrders = orders.Count;
        int completedCount = orders.Count(o => o.Status == "Completed");
        int pendingPreOrders = orders.Count(o => o.Status == "PendingPickup");
        int cancelledCount = orders.Count(o => o.Status == "Cancelled");

        // Doanh thu = Hóa đơn Completed (FinalAmount) + Tiền cọc đơn PreOrder (DepositAmount)
        decimal completedRevenue = orders.Where(o => o.Status == "Completed").Sum(o => o.FinalAmount);
        decimal preOrderDepositRevenue = orders.Where(o => o.Status == "PendingPickup").Sum(o => o.DepositAmount);
        decimal totalRevenue = completedRevenue + preOrderDepositRevenue;

        decimal cashRevenue = 0m;
        decimal transferRevenue = 0m;
        foreach (var order in orders)
        {
            if (order.Status == "Cancelled" || order.Status == "PendingPayment")
            {
                continue;
            }

            cashRevenue += OrderPaymentSplitHelper.GetCashAmount(order);
            transferRevenue += OrderPaymentSplitHelper.GetBankAmount(order);
        }

        return new OrderSummaryResponse(
            TotalOrders: totalOrders,
            TotalRevenue: totalRevenue,
            CashRevenue: cashRevenue,
            TransferRevenue: transferRevenue,
            PendingPreOrdersCount: pendingPreOrders,
            CompletedOrdersCount: completedCount,
            CancelledOrdersCount: cancelledCount
        );
    }

    /// <summary>Xác nhận thanh toán thủ công cho đơn chờ VietQR trong transaction (hỗ trợ cả đơn MIXED và thu phần thiếu bằng tiền mặt).</summary>
    public Task<OrderResponse> ConfirmOrderPaymentAsync(
        Guid orderId,
        ConfirmOrderPaymentRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        return RunInTransactionIfSupportedAsync(
            ct => ExecuteConfirmOrderPaymentCoreAsync(orderId, request, ct),
            cancellationToken);
    }

    private async Task<OrderResponse> ExecuteConfirmOrderPaymentCoreAsync(
        Guid orderId,
        ConfirmOrderPaymentRequest? request,
        CancellationToken cancellationToken)
    {
        var order = await _orderRepository.GetOrderWithDetailsForUpdateAsync(orderId, cancellationToken)
            ?? await _orderRepository.GetOrderWithDetailsAsync(orderId, cancellationToken);
        if (order == null)
        {
            throw new InvalidOperationException($"Không tìm thấy đơn hàng với ID '{orderId}'.");
        }

        if (order.Status == "Cancelled")
        {
            throw new InvalidOperationException($"Đơn hàng '{order.OrderCode}' đã bị hủy, không thể xác nhận thanh toán.");
        }

        if (order.Status == "Completed" && (order.PaymentStatus == "PAID" || order.PaymentStatus == "PARTIALLY_PAID"))
        {
            return MapToOrderResponse(order, order.DepositAmount, 0m);
        }

        var wasPendingPayment = string.Equals(order.Status, "PendingPayment", StringComparison.OrdinalIgnoreCase);
        var settleMethod = string.IsNullOrWhiteSpace(request?.RemainingSettlementMethod)
            ? "BANK"
            : request.RemainingSettlementMethod.Trim().ToUpperInvariant();
        if (settleMethod != "BANK" && settleMethod != "CASH")
        {
            throw new BusinessException("INVALID_SETTLEMENT_METHOD", "Phương thức thu phần còn thiếu chỉ hỗ trợ BANK hoặc CASH.");
        }

        decimal existingCash = OrderPaymentSplitHelper.GetCashAmount(order);
        decimal expectedBank = OrderPaymentSplitHelper.GetExpectedBankAmount(order);
        decimal existingCredit = OrderPaymentSplitHelper.GetDebtAmount(order);
        if (expectedBank <= 0m)
        {
            expectedBank = order.FinalAmount;
        }

        decimal alreadyPaidBank = Math.Min(expectedBank, Math.Max(0m, order.DepositAmount));
        decimal remainingBankToSettle = Math.Max(0m, expectedBank - alreadyPaidBank);

        decimal finalCashAmount = existingCash;
        decimal finalBankAmount = expectedBank;
        decimal bankAmountToPostNow = 0m;
        decimal cashAmountToPostSafeNow = 0m;

        if (settleMethod == "CASH" && remainingBankToSettle > 0m)
        {
            // Khách quét QR chuyển thiếu (hoặc đổi sang trả tiền mặt) -> thu phần còn thiếu bằng tiền mặt tại quầy
            finalBankAmount = alreadyPaidBank;
            finalCashAmount = existingCash + remainingBankToSettle;
            bankAmountToPostNow = 0m;
            cashAmountToPostSafeNow = finalCashAmount;

            var updatedSplits = new List<OrderPaymentSplitEntry>();
            if (finalCashAmount > 0m)
            {
                updatedSplits.Add(new OrderPaymentSplitEntry("CASH", finalCashAmount));
            }
            if (finalBankAmount > 0m)
            {
                updatedSplits.Add(new OrderPaymentSplitEntry("BANK", finalBankAmount));
            }
            if (existingCredit > 0m)
            {
                updatedSplits.Add(new OrderPaymentSplitEntry("CREDIT", existingCredit));
            }

            if (updatedSplits.Count > 1)
            {
                order.PaymentMethod = "MIXED";
                order.PaymentSplitsJson = OrderPaymentSplitHelper.SerializeSplits(updatedSplits);
            }
            else
            {
                order.PaymentMethod = "CASH";
                order.PaymentSplitsJson = null;
            }

            var cashSupplementTag = $"[QR thiếu -> Thu tiền mặt phần còn thiếu: {remainingBankToSettle:N0}đ]";
            order.Note = string.IsNullOrWhiteSpace(order.Note) ? cashSupplementTag : $"{order.Note} {cashSupplementTag}";
        }
        else
        {
            // Xác nhận đã nhận đủ phần chuyển khoản qua ngân hàng
            bankAmountToPostNow = remainingBankToSettle;
            cashAmountToPostSafeNow = existingCash;
        }

        var alreadyPostedBank = order.Note != null && order.Note.Contains("[ĐÃ VÀO NGÂN HÀNG]");
        var shouldCreditBankCashbook = wasPendingPayment
            && bankAmountToPostNow > 0m
            && _cashbookService != null
            && !alreadyPostedBank;

        var alreadyPostedSafe = order.Note != null && order.Note.Contains("[ĐÃ VÀO KÉT SẮT]");
        var shouldCreditSafeCashbook = wasPendingPayment
            && !order.ShiftId.HasValue
            && cashAmountToPostSafeNow > 0m
            && _cashbookService != null
            && !alreadyPostedSafe;

        order.Status = "Completed";
        order.PaymentStatus = existingCredit > 0m ? "PARTIALLY_PAID" : "PAID";
        order.DepositAmount = finalCashAmount + finalBankAmount;

        if (shouldCreditBankCashbook)
        {
            order.Note = string.IsNullOrWhiteSpace(order.Note)
                ? "[ĐÃ VÀO NGÂN HÀNG]"
                : $"{order.Note} [ĐÃ VÀO NGÂN HÀNG]";
        }
        if (shouldCreditSafeCashbook)
        {
            order.Note = string.IsNullOrWhiteSpace(order.Note)
                ? "[ĐÃ VÀO KÉT SẮT]"
                : $"{order.Note} [ĐÃ VÀO KÉT SẮT]";
        }
        order.UpdatedAt = DateTime.UtcNow;

        if (wasPendingPayment && order.CustomerId.HasValue && order.FinalAmount > 0m)
        {
            var customer = await _orderRepository.GetCustomerByIdAsync(order.CustomerId.Value, cancellationToken);
            if (customer != null)
            {
                bool isWalkInCustomer =
                    string.Equals(customer.CustomerCode, "KHACHLE", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(customer.Name?.Trim(), "Khách lẻ", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(customer.Name?.Trim(), "Khách hàng lẻ", StringComparison.OrdinalIgnoreCase);

                // Nếu đơn thanh toán kết hợp có phần ghi nợ -> cộng đúng phần nợ vào công nợ khách hàng
                if (!isWalkInCustomer && existingCredit > 0m)
                {
                    customer.TotalDebt += existingCredit;
                    customer.LastDebtIncurredAtUtc = DateTime.UtcNow;
                }

                if (!isWalkInCustomer)
                {
                    var isLoyaltyEnabled = true;
                    var earningRate = 10000m;
                    var earningPoints = 1;

                    if (_promotionRepository != null)
                    {
                        var loyaltySetting = await _promotionRepository.GetLoyaltySettingAsync(order.TenantId, cancellationToken);
                        if (loyaltySetting != null)
                        {
                            isLoyaltyEnabled = loyaltySetting.IsEnabled;
                            if (isLoyaltyEnabled)
                            {
                                if (loyaltySetting.EarningRateAmount > 0m)
                                {
                                    earningRate = loyaltySetting.EarningRateAmount;
                                }
                                if (loyaltySetting.EarningPoints > 0)
                                {
                                    earningPoints = loyaltySetting.EarningPoints;
                                }
                            }
                        }
                    }

                    if (isLoyaltyEnabled)
                    {
                        var pointsEarned = (int)(order.FinalAmount / earningRate) * earningPoints;
                        customer.RewardPoints += pointsEarned;
                    }
                }
                customer.TotalSpending += order.FinalAmount;
                customer.UpdatedAt = DateTime.UtcNow;

                if (!isWalkInCustomer && existingCredit > 0m && _notificationOutbox != null)
                {
                    await _notificationOutbox.EnqueueDebtThresholdAsync(customer, order.Id, existingCredit, cancellationToken);
                }
            }
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (shouldCreditBankCashbook && _cashbookService != null)
        {
            Guid bankAccountId;
            if (order.FinanceAccountId.HasValue)
            {
                bankAccountId = order.FinanceAccountId.Value;
            }
            else
            {
                var bankAccount = await _cashbookService.GetOrCreateBankAccountAsync(order.BranchId, ct: cancellationToken);
                bankAccountId = bankAccount.Id;
            }

            await _cashbookService.ReceiveCashAsync(
                bankAccountId,
                FinanceAccountType.Bank,
                bankAmountToPostNow,
                "POS_SALE",
                order.Id,
                order.OrderCode,
                $"Thu chuyển khoản đơn '{order.OrderCode}' (Xác nhận thủ công)",
                cancellationToken
            );
        }

        if (shouldCreditSafeCashbook && _cashbookService != null)
        {
            var safe = await _cashbookService.GetOrCreateSafeAsync(order.BranchId, cancellationToken);
            await _cashbookService.ReceiveCashAsync(
                safe.Id,
                FinanceAccountType.Safe,
                cashAmountToPostSafeNow,
                "POS_SALE",
                order.Id,
                order.OrderCode,
                $"Thu tiền mặt đơn '{order.OrderCode}' (Chủ cửa hàng)",
                cancellationToken
            );
        }

        return MapToOrderResponse(order, order.DepositAmount, 0m);
    }

    /// <summary>
    /// Ghi nhận thu ngân lấy tiền mặt từ két thối lại phần khách chuyển khoản dư (VietQR) và ghi chú vào hóa đơn.
    /// </summary>
    public Task<OrderResponse> RefundOverpaymentAsync(
        Guid orderId,
        RefundOverpaymentRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        return RunInTransactionIfSupportedAsync(
            ct => ExecuteRefundOverpaymentCoreAsync(orderId, request, ct),
            cancellationToken);
    }

    private async Task<OrderResponse> ExecuteRefundOverpaymentCoreAsync(
        Guid orderId,
        RefundOverpaymentRequest? request,
        CancellationToken cancellationToken)
    {
        var order = await _orderRepository.GetOrderWithDetailsForUpdateAsync(orderId, cancellationToken)
            ?? await _orderRepository.GetOrderWithDetailsAsync(orderId, cancellationToken);
        if (order == null)
        {
            throw new NotFoundException($"Không tìm thấy đơn hàng với ID '{orderId}'.");
        }

        if (order.OverpaidAmount <= 0m)
        {
            throw new BusinessException("NO_OVERPAYMENT", $"Đơn hàng '{order.OrderCode}' không có khoản chuyển khoản dư cần thối lại.");
        }

        if (order.OverpaidRefunded)
        {
            return MapToOrderResponse(order, order.DepositAmount, 0m);
        }

        var refundAmount = order.OverpaidAmount;
        var extraNote = string.IsNullOrWhiteSpace(request?.Note) ? string.Empty : $" ({request.Note.Trim()})";
        var refundTag = $"[ĐÃ THỐI TIỀN MẶT CHUYỂN THỪA: {refundAmount:N0}đ{extraNote}]";

        // Hạch toán chi tiền mặt thối lại:
        // - Đơn bán trong ca (ShiftId != null): ưu tiên trừ két quầy (cả Chủ và NV khi ca đang Open & đủ tiền).
        // - Đơn Chủ tự bán không ca (ShiftId == null) hoặc ca đã đóng / két quầy hết tiền (với Chủ): trừ Két sắt chi nhánh.
        bool refundedFromShift = false;
        if (order.ShiftId.HasValue && _shiftRepository != null)
        {
            var shift = await _shiftRepository.GetByIdAsync(order.ShiftId.Value, cancellationToken);
            if (shift != null && shift.Status == ShiftState.Open)
            {
                if (!IsOwnerCaller())
                {
                    var paymentConfig = await _shiftRepository.GetPaymentConfigAsync(order.TenantId, cancellationToken);
                    decimal approvalThreshold = paymentConfig?.CashOutApprovalThreshold ?? 200000m;
                    if (refundAmount > approvalThreshold)
                    {
                        throw new BusinessException(
                            "OVERPAYMENT_APPROVAL_REQUIRED",
                            $"Khoản thối tiền chuyển thừa {refundAmount:N0} đ vượt hạn mức duyệt két ({approvalThreshold:N0} đ) do Chủ cửa hàng cấu hình. Vui lòng nhờ Chủ cửa hàng trực tiếp xử lý.");
                    }
                }

                var (cashSales, _, _) = await _shiftRepository.GetShiftSalesMetricsAsync(shift.Id, cancellationToken);
                decimal availableCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut;
                if (availableCash == 0m && shift.ExpectedCash > 0m && shift.OpeningFloat == 0m && cashSales == 0m && shift.TotalCashIn == 0m && shift.TotalCashOut == 0m)
                {
                    availableCash = shift.ExpectedCash;
                }

                if (availableCash < refundAmount)
                {
                    if (!IsOwnerCaller())
                    {
                        throw new BusinessException(
                            "INSUFFICIENT_SHIFT_CASH",
                            $"Số dư tiền mặt trong két quầy không đủ để thối thừa (Hiện có: {availableCash:N0} đ, Cần thối: {refundAmount:N0} đ). Vui lòng chọn Chưa thối ngay, nạp thêm tiền vào két hoặc nhờ Chủ cửa hàng xử lý.");
                    }
                    // Chủ cửa hàng bán trong ca nhưng két quầy thiếu tiền lẻ -> tự động chi từ Két sắt chi nhánh
                }
                else
                {
                    var movement = new ShiftCashMovement
                    {
                        Id = Guid.NewGuid(),
                        TenantId = order.TenantId,
                        ShiftId = shift.Id,
                        MovementType = CashMovementType.OUT,
                        Category = CashMovementCategory.RETURN_REFUND,
                        Amount = refundAmount,
                        Reason = $"Thối tiền mặt phần khách chuyển thừa VietQR đơn '{order.OrderCode}'{extraNote}",
                        CreatedByName = order.CashierName ?? "Thu ngân POS",
                        CreatedBy = _tenantContext != null && _tenantContext.CurrentUserId != Guid.Empty ? _tenantContext.CurrentUserId : null,
                        OccurredAtUtc = DateTime.UtcNow,
                        Status = CashMovementStatus.Recorded,
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow
                    };
                    await _shiftRepository.AddCashMovementAsync(movement, cancellationToken);
                    shift.TotalCashOut += refundAmount;
                    shift.ExpectedCash = availableCash - refundAmount;
                    shift.UpdatedAt = DateTime.UtcNow;
                    refundedFromShift = true;
                }
            }
            else if (shift != null && !IsOwnerCaller())
            {
                throw new BusinessException("SHIFT_CLOSED", "Ca thu ngân của đơn hàng đã đóng. Vui lòng nhờ Chủ cửa hàng thối lại từ Két sắt chi nhánh.");
            }
        }

        if (!refundedFromShift && _cashbookService != null)
        {
            var safe = await _cashbookService.GetOrCreateSafeAsync(order.BranchId, cancellationToken);
            await _cashbookService.DisburseCashAsync(
                safe.Id,
                FinanceAccountType.Safe,
                refundAmount,
                "OVERPAYMENT_REFUND",
                order.Id,
                order.OrderCode,
                $"Thối tiền mặt phần khách chuyển thừa VietQR đơn '{order.OrderCode}'{extraNote}",
                cancellationToken
            );
        }

        order.OverpaidRefunded = true;
        order.Note = string.IsNullOrWhiteSpace(order.Note) ? refundTag : $"{order.Note} {refundTag}";
        order.UpdatedAt = DateTime.UtcNow;

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return MapToOrderResponse(order, order.DepositAmount, 0m);
    }

    private async Task<DateOnly> ResolveBusinessDateAsync(
        Guid branchId,
        Domain.Entities.Finance.ShiftZReport? shift,
        CancellationToken cancellationToken)
    {
        if (shift != null && shift.BusinessDate != default)
            return shift.BusinessDate;

        var startTime = _shiftRepository != null
            ? await _shiftRepository.GetBusinessDayStartTimeAsync(branchId, cancellationToken)
            : new TimeSpan(6, 0, 0);
        if (startTime == default)
            startTime = new TimeSpan(6, 0, 0);

        return BusinessDateResolver.Resolve(DateTime.UtcNow, startTime);
    }

    /// <summary>Ánh xạ entity Order cùng danh sách dòng hàng và phân bổ thanh toán sang OrderResponse trả về FE.</summary>
    private static OrderResponse MapToOrderResponse(
        Order order,
        decimal cashTendered,
        decimal changeAmount,
        string? giftStockWarning = null)
    {
        var items = order.Details.Select(d => new OrderItemResponse(
            Id: d.Id,
            ProductId: d.ProductId,
            ProductName: !string.IsNullOrWhiteSpace(d.ProductName) ? d.ProductName : (d.Product?.Name ?? "Sản phẩm"),
            Barcode: d.Product?.Barcode,
            UnitName: !string.IsNullOrWhiteSpace(d.UnitName) ? d.UnitName : d.Product?.BaseUnit,
            Quantity: d.Qty,
            UnitPrice: d.UnitPrice,
            DiscountAmount: d.DiscountAmount,
            ActualPrice: d.ActualPrice,
            CostPriceAtSale: d.CostPriceAtSale,
            TotalLineAmount: d.ActualPrice * d.Qty,
            AppliedVatRate: d.AppliedVatRate,
            VatAmount: d.VatAmount,
            BatchCode: d.BatchCode,
            IsGift: d.IsGift,
            PromotionId: d.PromotionId,
            BatchId: d.BatchId,
            StockAllocations: ReadAllocations(d),
            ConversionRate: d.ConversionRate > 0m ? d.ConversionRate : 1m
        )).ToList();

        var parsedSplits = OrderPaymentSplitHelper.ParseSplits(order.PaymentSplitsJson);
        List<OrderPaymentSplitDto>? splitDtos = null;
        if (parsedSplits.Count > 0)
        {
            splitDtos = parsedSplits.Select(s => new OrderPaymentSplitDto(s.Method, s.Amount)).ToList();
        }
        decimal debtAmount = OrderPaymentSplitHelper.GetDebtAmount(order);

        return new OrderResponse(
            Id: order.Id,
            OrderCode: order.OrderCode,
            BranchId: order.BranchId,
            BranchName: order.Branch?.Name,
            CustomerId: order.CustomerId,
            CustomerName: order.Customer?.Name,
            OrderDate: order.OrderDate,
            TotalAmount: order.TotalAmount,
            DiscountAmount: order.DiscountAmount,
            FinalAmount: order.FinalAmount,
            CashTendered: cashTendered,
            ChangeAmount: changeAmount,
            PaymentMethod: order.PaymentMethod,
            PaymentStatus: order.PaymentStatus,
            Status: order.Status,
            Items: items,
            CustomerPhone: order.Customer?.Phone,
            DepositAmount: order.DepositAmount,
            Note: order.Note,
            ShiftId: order.ShiftId,
            CashierName: order.CashierName ?? (order.Shift != null ? "Thu ngân POS" : null),
            FulfilledByCashierName: order.FulfilledByCashierName,
            FulfilledAtUtc: order.FulfilledAtUtc,
            AppliedPromotionId: order.AppliedPromotionId,
            AppliedPromotionSummary: order.AppliedPromotionSummary,
            PromotionDiscountAmount: order.PromotionDiscountAmount,
            AppliedVoucherCode: order.AppliedVoucherCode,
            VoucherDiscountAmount: order.VoucherDiscountAmount,
            PointsRedeemed: order.PointsRedeemed,
            PointsDiscountAmount: order.PointsDiscountAmount,
            ReturnedAmount: order.ReturnedAmount,
            GiftStockWarning: giftStockWarning,
            ExpectedPickupDate: order.ExpectedPickupDate.HasValue
                ? (order.ExpectedPickupDate.Value.Kind == DateTimeKind.Local
                    ? order.ExpectedPickupDate.Value.ToUniversalTime()
                    : DateTime.SpecifyKind(order.ExpectedPickupDate.Value, DateTimeKind.Utc))
                : null,
            PaymentSplits: splitDtos,
            DebtAmount: debtAmount,
            OverpaidAmount: order.OverpaidAmount,
            OverpaidRefunded: order.OverpaidRefunded
        );
    }

    /// <summary>Kiểm tra người gọi API hiện tại có phải Chủ cửa hàng (STORE_OWNER) hay không.</summary>
    private bool IsOwnerCaller()
    {
        var role = _tenantContext?.CurrentRole;
        return string.Equals(role, "STORE_OWNER", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly JsonSerializerOptions _allocationJsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// RULE-01: trừ tồn theo SellableAvailable (OnHand - Reserved - Quarantined; hết hạn = 0), FEFO đã sort sẵn.
    /// </summary>
    private static List<OrderStockAllocationDto> ReadAllocations(OrderDetail detail)
        => string.IsNullOrWhiteSpace(detail.StockAllocationsJson)
            ? new List<OrderStockAllocationDto>()
            : JsonSerializer.Deserialize<List<OrderStockAllocationDto>>(detail.StockAllocationsJson, _allocationJsonOptions) ?? new List<OrderStockAllocationDto>();

    /// <summary>
    /// Lấy giá vốn snapshot lúc bán ưu tiên từ Products.CostPrice (giá vốn bình quân theo ĐVT cơ bản) * ConversionRate;
    /// chỉ fallback sang giá vốn từng lô BranchStocks.LandedCostPerUnit khi Products.CostPrice chưa được thiết lập (<= 0).
    /// </summary>
    private static decimal ResolveProductCostPriceAtSale(
        decimal? productCostPrice,
        IReadOnlyList<OrderStockAllocationDto>? allocations,
        decimal conversionRate,
        IReadOnlyDictionary<Guid, decimal>? stockCostLookup = null)
    {
        if (productCostPrice.HasValue && productCostPrice.Value > 0m)
        {
            return productCostPrice.Value * conversionRate;
        }

        return CalculateAllocatedUnitCost(allocations, productCostPrice, conversionRate, stockCostLookup);
    }

    /// <summary>Tính giá vốn bình quân gia quyền theo các lô đã phân bổ và quy đổi theo hệ số ĐVT bán.</summary>
    private static decimal CalculateAllocatedUnitCost(
        IReadOnlyList<OrderStockAllocationDto>? allocations,
        decimal? fallbackBaseCost,
        decimal conversionRate,
        IReadOnlyDictionary<Guid, decimal>? stockCostLookup = null)
    {
        decimal fallback = fallbackBaseCost ?? 0m;
        if (allocations == null || allocations.Count == 0)
            return fallback * conversionRate;

        decimal allocatedBase = allocations.Sum(a => a.QuantityBase);
        if (allocatedBase <= 0m)
            return fallback * conversionRate;

        decimal weightedBaseCost = allocations.Sum(a =>
        {
            decimal batchCost = stockCostLookup != null
                && stockCostLookup.TryGetValue(a.BranchStockId, out var latestCost)
                && latestCost > 0m
                ? latestCost
                : (a.CostPerBase > 0m ? a.CostPerBase : fallback);
            return a.QuantityBase * batchCost;
        }) / allocatedBase;

        return weightedBaseCost * conversionRate;
    }

    /// <summary>Tính tổng số lượng tồn kho khả dụng để bán trên danh sách lô BranchStocks.</summary>
    private static decimal SumRawSellable(IReadOnlyList<BranchStock> stocks)
        => stocks.Sum(stock => BranchStockAvailability.GetSellableAvailable(stock));

    /// <summary>Trừ tồn kho theo thứ tự lô FEFO; chặn bán âm nếu tổng tồn khả dụng không đủ.</summary>
    private static List<OrderStockAllocationDto> DeductSellableFefo(
        IReadOnlyList<BranchStock> stocks,
        decimal requiredBaseQty,
        string productName,
        string actionLabel,
        bool throwIfInsufficient = true)
    {
        var allocations = new List<OrderStockAllocationDto>();
        if (requiredBaseQty <= 0) return allocations;

        var totalAvailable = SumRawSellable(stocks);
        if (totalAvailable < requiredBaseQty && throwIfInsufficient)
        {
            throw new InvalidOperationException(
                $"Sản phẩm '{productName}' không đủ tồn kho tại chi nhánh (khả dụng để {actionLabel}: {totalAvailable:0.##}, cần: {requiredBaseQty:0.##}).");
        }

        var remainingToDeduct = Math.Min(requiredBaseQty, totalAvailable);
        foreach (var stock in stocks)
        {
            if (remainingToDeduct <= 0) break;
            var sellable = BranchStockAvailability.GetSellableAvailable(stock);
            if (sellable <= 0) continue;

            var deduct = Math.Min(sellable, remainingToDeduct);
            stock.QuantityOnHand -= deduct;
            stock.UpdatedAt = DateTime.UtcNow;
            remainingToDeduct -= deduct;
            allocations.Add(new OrderStockAllocationDto(stock.Id, stock.BatchCode, deduct, CostPerBase: stock.LandedCostPerUnit));
        }
        return allocations;
    }
}
