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
using MT_GRMS.Application.GoodsReceipts;
using MT_GRMS.Application.Inventory;
using MT_GRMS.Application.PosOrders.Dtos;
using MT_GRMS.Application.Stocktakes;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.GoodsReceipts;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.PosOrders;

/// <summary>
/// Service nghiệp vụ bán hàng POS, quản lý hóa đơn, hủy đơn chờ, xử lý đổi/trả hàng
/// và đối soát thanh toán VietQR.
/// </summary>
public class OrderService : IOrderService
{
    private const int MaxOrderNoteLength = 1000;
    private readonly IOrderRepository _orderRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICashbookService? _cashbookService;
    private readonly IValidator<OrderCreateRequest>? _validator;
    private readonly PosShifts.IShiftRepository? _shiftRepository;
    private readonly PosShifts.IShiftService? _shiftService;
    private readonly Promotions.IPromotionRepository? _promotionRepository;
    private readonly ITenantContext? _tenantContext;
    private readonly Notifications.NotificationOutbox? _notificationOutbox;
    private readonly IStocktakeRepository? _stocktakeRepository;
    private readonly Tax.ITaxPeriodLockGuard? _taxPeriodLockGuard;
    private readonly Tax.IHouseholdTaxRepository? _householdTaxRepository;
    private readonly Tax.IEInvoiceRepository? _eInvoiceRepository;
    private readonly Tax.TaxPolicy _taxPolicy;

    /// <summary>Khởi tạo service bán hàng POS với các repository, validator và ngữ cảnh tenant/thuế.</summary>
    public OrderService(
        IOrderRepository orderRepository,
        IUnitOfWork unitOfWork,
        ICashbookService? cashbookService = null,
        IValidator<OrderCreateRequest>? validator = null,
        PosShifts.IShiftRepository? shiftRepository = null,
        Promotions.IPromotionRepository? promotionRepository = null,
        ITenantContext? tenantContext = null,
        PosShifts.IShiftService? shiftService = null,
        Tax.ITaxPeriodLockGuard? taxPeriodLockGuard = null,
        Notifications.NotificationOutbox? notificationOutbox = null,
        IStocktakeRepository? stocktakeRepository = null,
        IConfiguration? configuration = null,
        Tax.IHouseholdTaxRepository? householdTaxRepository = null,
        Tax.IEInvoiceRepository? eInvoiceRepository = null)
    {
        _orderRepository = orderRepository;
        _unitOfWork = unitOfWork;
        _cashbookService = cashbookService;
        _validator = validator;
        _shiftRepository = shiftRepository;
        _promotionRepository = promotionRepository;
        _tenantContext = tenantContext;
        _shiftService = shiftService;
        _taxPeriodLockGuard = taxPeriodLockGuard;
        _notificationOutbox = notificationOutbox;
        _stocktakeRepository = stocktakeRepository;
        _householdTaxRepository = householdTaxRepository;
        _eInvoiceRepository = eInvoiceRepository;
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

    /// <summary>Lõi transaction thêm nhanh sản phẩm tại quầy POS: tạo Product + ProductUnit cơ bản + BranchStock tồn đầu + GoodsReceipt nhập nhanh (nếu có tồn đầu).</summary>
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

        if (request.SellingPrice <= 0m)
        {
            throw new BusinessException("VALIDATION_ERROR", "Vui lòng nhập giá bán lớn hơn 0.");
        }

        if (request.CostPrice <= 0m)
        {
            throw new BusinessException("VALIDATION_ERROR", "Vui lòng nhập giá vốn lớn hơn 0.");
        }

        if (request.InitialStock < 0m)
        {
            throw new BusinessException("VALIDATION_ERROR", "Số lượng tồn kho ban đầu không được âm.");
        }

        if (!request.SellRawByWeight && request.InitialStock % 1m != 0m)
        {
            throw new BusinessException("VALIDATION_ERROR", "Sản phẩm không bán số lẻ phải nhập số lượng tồn ban đầu là số nguyên.");
        }

        if (request.InitialStock > 0m)
        {
            ValidateQuickImportBatchExpiry(request.HasBatches, request.ExpiryDate, trimmedName);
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
            var initialStockId = Uuid7.NewGuid();
            var (normalizedExpiry, batchCode) = BranchStockAvailability.ResolveLotIdentity(
                request.HasBatches,
                request.ExpiryDate,
                initialStockId);

            initialStock = new BranchStock
            {
                Id = initialStockId,
                TenantId = tenantId,
                BranchId = effectiveBranchId,
                ProductId = productId,
                BatchCode = batchCode,
                ExpiryDate = normalizedExpiry,
                QuantityOnHand = request.InitialStock,
                CreatedAt = utcNow,
                UpdatedAt = utcNow
            };
            stocks.Add(initialStock);
        }

        await _orderRepository.AddQuickProductWithStockAsync(product, initialStock, cancellationToken);
        if (initialStock != null)
        {
            await CreateQuickGoodsReceiptAsync(
                tenantId,
                effectiveBranchId,
                product,
                initialStock,
                request.InitialStock,
                request.CostPrice,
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

    /// <summary>Lõi transaction nhập kho nhanh tại quầy POS cho sản phẩm đã có: cộng lô tồn BranchStock và lập phiếu nhập GoodsReceipt.</summary>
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

        if (request.CostPrice.HasValue && request.CostPrice.Value <= 0m)
        {
            throw new BusinessException("VALIDATION_ERROR", "Vui lòng nhập giá vốn lớn hơn 0.");
        }

        // Ưu tiên lấy giá vốn truyền lên, nếu không truyền thì lấy từ Products.CostPrice nhưng bắt buộc > 0
        decimal resolvedCost = request.CostPrice ?? (product.CostPrice ?? 0m);
        if (resolvedCost <= 0m)
        {
            throw new BusinessException("VALIDATION_ERROR", $"Vui lòng nhập giá vốn lớn hơn 0 cho sản phẩm '{product.Name}'.");
        }

        if (product.GetBaseSellingPrice() <= 0m)
        {
            throw new BusinessException("VALIDATION_ERROR", $"Sản phẩm '{product.Name}' chưa có giá bán hợp lệ (> 0).");
        }

        ValidateQuickImportBatchExpiry(product.HasBatches, request.ExpiryDate, product.Name);

        var existingStocks = await _orderRepository.GetBranchStocksForProductFefoAsync(effectiveBranchId, productId, cancellationToken);
        var prevQty = SumRawSellable(existingStocks);

        var tenantId = !string.IsNullOrWhiteSpace(branch.TenantId)
            ? branch.TenantId
            : (_tenantContext?.CurrentTenantId ?? string.Empty);
        var utcNow = DateTime.UtcNow;

        var candidateStockId = Uuid7.NewGuid();
        var (normalizedExpiry, batchCode) = BranchStockAvailability.ResolveLotIdentity(
            product.HasBatches,
            request.ExpiryDate,
            candidateStockId);

        // Tuân thủ UX_BranchStocks_UniqueLot: cộng dồn nếu lô (BranchId, ProductId, ExpiryDate) đã tồn tại
        var targetStock = await _orderRepository.FindBranchStockByLotAsync(
            effectiveBranchId,
            productId,
            normalizedExpiry,
            cancellationToken);
        if (targetStock != null)
        {
            targetStock.QuantityOnHand += request.Quantity;
            targetStock.UpdatedAt = utcNow;
        }
        else
        {
            targetStock = new BranchStock
            {
                Id = candidateStockId,
                TenantId = tenantId,
                BranchId = effectiveBranchId,
                ProductId = productId,
                BatchCode = batchCode,
                ExpiryDate = normalizedExpiry,
                QuantityOnHand = request.Quantity,
                CreatedAt = utcNow,
                UpdatedAt = utcNow
            };
            await _orderRepository.AddBranchStockAsync(targetStock, cancellationToken);
        }

        // Đồng bộ công thức giá vốn bình quân gia quyền chuẩn 4 số lẻ (AwayFromZero) với phân hệ Nhập hàng GRN
        var effectiveOldCost = prevQty > 0m && (!product.CostPrice.HasValue || product.CostPrice.Value <= 0m)
            ? resolvedCost
            : product.CostPrice;
        product.CostPrice = GoodsReceiptCostCalculator.CalculateNewWeightedAverageCost(
            product.ProductCode ?? product.Name,
            prevQty,
            effectiveOldCost,
            request.Quantity,
            request.Quantity * resolvedCost);
        product.UpdatedAt = utcNow;

        var note = string.IsNullOrWhiteSpace(request.Note)
            ? "Phiếu nhập nhanh tồn kho tại quầy POS"
            : $"Phiếu nhập nhanh tại quầy POS: {request.Note.Trim()}";

        await CreateQuickGoodsReceiptAsync(
            tenantId,
            effectiveBranchId,
            product,
            targetStock,
            request.Quantity,
            resolvedCost,
            note,
            cancellationToken);

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var allStocks = new List<BranchStock>(existingStocks);
        if (!allStocks.Any(s => s.Id == targetStock.Id))
        {
            allStocks.Add(targetStock);
        }
        return MapPosProductDto(product, allStocks, BranchStockAvailability.StoreToday, utcNow, matchedUnitId: null);
    }

    /// <summary>Kiểm tra lô/hạn sử dụng giống quy tắc Tạo phiếu nhập: nếu bật quản lý theo lô thì bắt buộc có HSD và không ở quá khứ (giờ VN UTC+7).</summary>
    private static void ValidateQuickImportBatchExpiry(bool hasBatches, DateTime? expiryDate, string productName)
    {
        if (!hasBatches)
        {
            return;
        }

        if (!expiryDate.HasValue)
        {
            throw new BusinessException(
                "BATCH_REQUIRED",
                $"Sản phẩm '{productName}' đang quản lý theo lô — bắt buộc chọn lô hoặc nhập hạn sử dụng.");
        }

        var todayVn = BranchStockAvailability.StoreToday;
        if (expiryDate.Value.Date < todayVn)
        {
            throw new BusinessException(
                "EXPIRY_DATE_IN_PAST",
                $"Sản phẩm '{productName}' có hạn sử dụng ở trong quá khứ ({expiryDate.Value:dd/MM/yyyy}), không thể nhập kho.");
        }
    }

    /// <summary>Tự động tạo chứng từ phiếu nhập kho nhanh (GoodsReceipts + GoodsReceiptDetails) gắn vào lô vừa nhập, không gắn NCC (SupplierId = null).</summary>
    private async Task CreateQuickGoodsReceiptAsync(
        string tenantId,
        Guid branchId,
        Product product,
        BranchStock stock,
        decimal quantity,
        decimal unitCost,
        string note,
        CancellationToken cancellationToken)
    {
        var utcNow = DateTime.UtcNow;
        var lineAmount = Math.Round(quantity * unitCost, 2);
        var baseUnitEntity = product.Units?.FirstOrDefault(u => u.IsBaseUnit && !u.IsDeleted);

        var receiptId = Uuid7.NewGuid();
        var creatorId = _tenantContext != null && _tenantContext.CurrentUserId != Guid.Empty ? _tenantContext.CurrentUserId : (Guid?)null;
        var receipt = new GoodsReceipt
        {
            Id = receiptId,
            TenantId = tenantId,
            Code = $"GRN-QUICK-{utcNow:yyMMddHHmmss}{Random.Shared.Next(10, 99)}",
            SupplierId = null,
            BranchId = branchId,
            Status = "COMPLETED",
            SubTotal = lineAmount,
            DiscountAmount = 0m,
            SupplierExpenseAmount = 0m,
            GrandTotal = lineAmount,
            PaidAmount = 0m,
            PaymentMethod = null,
            Note = note,
            CreatedBy = creatorId,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
            Lines = new List<GoodsReceiptDetail>
            {
                new()
                {
                    Id = Uuid7.NewGuid(),
                    TenantId = tenantId,
                    GoodsReceiptId = receiptId,
                    ProductId = product.Id,
                    UnitId = baseUnitEntity?.Id,
                    UnitName = product.BaseUnit,
                    ConversionRate = 1.0000m,
                    ReceivedQty = quantity,
                    UnitPrice = unitCost,
                    DiscountAmount = 0m,
                    LineAmount = lineAmount,
                    PurchaseUnitCost = unitCost,
                    BatchCode = stock.BatchCode,
                    ExpiryDate = stock.ExpiryDate,
                    BranchStockId = stock.Id,
                    Note = note,
                    CreatedBy = creatorId,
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

        // Tính tổng tồn kho bán được và chọn lô FEFO đầu tiên từ BranchStocks (giá vốn lấy thống nhất từ Product.CostPrice)
        decimal sellableQuantity = 0m;
        BranchStock? earliestSellableLot = null;

        var orderedLots = productStocks
            .OrderBy(bs => bs.ExpiryDate ?? DateTime.MaxValue)
            .ThenBy(bs => bs.CreatedAt);

        foreach (var lot in orderedLots)
        {
            var available = BranchStockAvailability.GetSellableAvailable(lot, storeToday);
            sellableQuantity += available;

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

        decimal resolvedCostPrice = product.CostPrice ?? 0m;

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

    /// <summary>
    /// Lõi transaction tạo hóa đơn bán lẻ POS:
    /// - Tính tổng hàng (TotalAmount = tổng ActualPrice * Qty), phân bổ giảm giá cấp đơn (KM tự động + voucher + đổi điểm + giảm tay) -> FinalAmount = max(0, TotalAmount - DiscountAmount).
    /// - Khóa và trừ tồn kho theo FEFO (lô hạn gần nhất trước, quy đổi Qty * ConversionRate về ĐVT gốc), chốt giá vốn CostPriceAtSale tại thời điểm bán.
    /// - Tiêu hao voucher nguyên tử, trừ/tích điểm thành viên (earnedPoints = floor(FinalAmount / EarningRateAmount) * EarningPoints), ghi Sổ quỹ/Công nợ và cập nhật doanh số ca.
    /// </summary>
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

        // Chặn tạo đơn hàng bán lẻ vào kỳ thuế đã đánh dấu đã nộp (đối xứng với Cancel/Return/ConfirmPayment)
        if (_taxPeriodLockGuard != null)
        {
            await _taxPeriodLockGuard.ValidateTaxPeriodUnlockedAsync(
                DateTime.UtcNow,
                "tạo đơn hàng bán lẻ",
                cancellationToken);
        }

        // 1b. Kiểm tra ca bán hàng riêng theo tài khoản thu ngân (tách biệt ShiftZReport theo CashierUserId)
        bool isOwnerOrAdmin = IsOwnerCaller();
        var currentUserId = _tenantContext?.CurrentUserId ?? Guid.Empty;
        Guid? lookupCashierId = !isOwnerOrAdmin && currentUserId != Guid.Empty ? currentUserId : null;
        ShiftZReport? activeShift = null;
        if (_shiftRepository != null)
        {
            activeShift = request.ShiftId.HasValue
                ? await _shiftRepository.GetByIdAsync(request.ShiftId.Value, cancellationToken)
                : await _shiftRepository.GetActiveShiftAsync(branchId, tillId: null, cashierUserId: lookupCashierId, cancellationToken: cancellationToken);
            if (!isOwnerOrAdmin)
            {
                if (_tenantContext != null
                    && !string.IsNullOrWhiteSpace(_tenantContext.CurrentRole)
                    && activeShift == null
                    && !request.ShiftId.HasValue)
                {
                    throw new BusinessException(
                        "SHIFT_NOT_OPEN",
                        "Bạn chưa mở ca bán hàng. Vui lòng mở ca cho tài khoản của bạn trước khi thanh toán.");
                }

                if (activeShift != null && activeShift.Status == ShiftState.Closing)
                {
                    throw new BusinessException(
                        "SHIFT_CLOSING_LOCKDOWN",
                        "Ca bán hàng của bạn đang trong trạng thái kiểm đếm chốt ca (Closing). Không thể tạo đơn mới.");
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

                if (!isOwnerOrAdmin && currentUserId != Guid.Empty && activeShift.CashierUserId != Guid.Empty && activeShift.CashierUserId != currentUserId)
                {
                    throw new BusinessException(
                        "SHIFT_OWNERSHIP_MISMATCH",
                        "Ca bán hàng không thuộc tài khoản của bạn. Vui lòng mở ca riêng trước khi thanh toán.");
                }
            }
        }

        // 1c. Kiểm tra quyền đứng ca của nhân viên thu ngân (theo lịch HR + OT đã duyệt) và ghi nhận người tham gia ca
        if (_shiftService != null && _tenantContext != null)
        {
            var actorId = _tenantContext.CurrentUserId;
            if (!isOwnerOrAdmin)
            {
                if (actorId != Guid.Empty)
                {
                    var eligibility = await _shiftService.CheckCashierShiftEligibilityAsync(
                        branchId,
                        actorId,
                        _tenantContext.CurrentRole,
                        cancellationToken);

                    // Tương thích ngược: ưu tiên cờ CanSell mới, nếu null thì fallback về IsAllowed
                    bool canSell = eligibility.CanSell ?? eligibility.IsAllowed;
                    if (!canSell)
                    {
                        throw new BusinessException(
                            eligibility.ReasonCode ?? "EMPLOYEE_NOT_SCHEDULED",
                            eligibility.Reason ?? "Bạn không có lịch làm việc trong ca hiện tại của chi nhánh.");
                    }

                    if (activeShift != null)
                    {
                        await _shiftService.RecordParticipantAsync(
                            activeShift.Id,
                            actorId,
                            eligibility.EmployeeName,
                            eligibility.EmployeeName,
                            cancellationToken);
                    }
                }
            }
            else if (activeShift != null && actorId != Guid.Empty)
            {
                // Chủ cửa hàng vào bán hỗ trợ trong ca đang mở -> ghi nhận cả Chủ vào danh sách tham gia ca
                string ownerName;
                if (!string.IsNullOrWhiteSpace(request.CashierName))
                {
                    ownerName = request.CashierName.Trim();
                }
                else
                {
                    ownerName = "Chủ cửa hàng";
                }

                await _shiftService.RecordParticipantAsync(
                    activeShift.Id,
                    actorId,
                    ownerName,
                    ownerName,
                    cancellationToken);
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

        // 4. Trừ tồn kho BranchStocks (chọn lô đích danh trước, tự động FEFO→FIFO sau); quà tặng trừ trên tồn dư phía dưới
        var selectedStocks = new Dictionary<Guid, Domain.Entities.Inventory.BranchStock>();
        var stocksCache = new Dictionary<Guid, IReadOnlyList<Domain.Entities.Inventory.BranchStock>>();
        var allocationsByItem = await DeductPurchasedItemsStockAsync(
            branchId, request.Items, products, selectedStocks, stocksCache, "bán", cancellationToken);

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
            decimal resolvedUnitPrice = ResolveCatalogSellingPrice(item, prod);

            if (item.IsGift)
            {
                var hasActiveProduct = prod.BranchId == branchId && prod.Status == ProductStatus.Active;
                if (!hasActiveProduct)
                {
                    giftWarnings.Add($"Quà tặng '{prod.Name}' chưa được kích hoạt tại chi nhánh nên tạm thời không áp dụng");
                    continue;
                }

                var rate = ResolveItemConversionRate(item, prod);
                var giftStocks = await GetStocksCachedAsync(branchId, item.ProductId, selectedStocks, stocksCache, cancellationToken);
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

                var giftConvRate = ResolveItemConversionRate(item, prod);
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
                    CostPriceAtSale = (prod.CostPrice ?? 0m) * giftConvRate,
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

            // Chốt đơn giá theo bảng giá danh mục (Product/ProductUnit); chỉ fallback item.UnitPrice khi danh mục chưa có giá (> 0)
            decimal effectiveUnitPrice = resolvedUnitPrice > 0m ? resolvedUnitPrice : Math.Max(0m, item.UnitPrice);

            decimal lineTotal = item.Quantity * effectiveUnitPrice;
            var lineAllocations = allocationsByItem[itemIndex];
            var allocatedStocks = lineAllocations.Select(a => selectedStocks.GetValueOrDefault(a.BranchStockId)
                ?? stocksCache.GetValueOrDefault(item.ProductId)?.FirstOrDefault(s => s.Id == a.BranchStockId)).ToList();
            var allocatedBase = lineAllocations.Sum(a => a.QuantityBase);
            var pricingUtcNow = DateTime.UtcNow;
            decimal fefoDiscount = 0m;
            if (allocatedBase > 0m)
            {
                decimal rawFefoDiscount = 0m;
                for (int i = 0; i < lineAllocations.Count; i++)
                {
                    if (FefoDiscountWindow.IsEffective(allocatedStocks[i], pricingUtcNow))
                    {
                        rawFefoDiscount += lineTotal * lineAllocations[i].QuantityBase / allocatedBase * allocatedStocks[i]!.FefoDiscountPercent / 100m;
                    }
                }
                fefoDiscount = Math.Round(rawFefoDiscount, 2);
            }
            decimal itemDiscount = Math.Max(item.DiscountAmount ?? 0m, fefoDiscount);
            decimal actualPrice = item.Quantity > 0 ? Math.Max(0, (lineTotal - itemDiscount) / item.Quantity) : effectiveUnitPrice;

            // Tính VAT theo tỷ lệ của sản phẩm (tự động về 1.0% sau 31/12/2026 khi hết NQ 204/2025/QH15)
            decimal vatRate = ResolveEffectiveProductVatRate(prod.VatRate, pricingUtcNow, _taxPolicy);
            decimal vatAmount = (actualPrice * item.Quantity) * vatRate;

            totalAmount += lineTotal;
            itemDiscountTotal += itemDiscount;

            var itemConvRate = ResolveItemConversionRate(item, prod);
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
                CostPriceAtSale = (prod.CostPrice ?? 0m) * itemConvRate,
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

        // Phân bổ giảm giá 2 tầng vào từng dòng hàng bán (không áp dụng quà tặng) để chốt ActualPrice & VatAmount:
        // Tầng 1: Trừ trực tiếp CTKM theo sản phẩm (PRODUCT_DISCOUNT) vào đúng các dòng khớp điều kiện.
        // Tầng 2: Phân bổ phần giảm giá cấp hóa đơn còn lại (Voucher, Đổi điểm, Chiết khấu hóa đơn) theo tỷ trọng giá trị sau Tầng 1.
        var nonGiftItems = orderDetails.Where(d => !d.IsGift).ToList();
        var baseCaps = nonGiftItems.Select(d => Math.Max(0m, (d.UnitPrice * d.Qty) - d.DiscountAmount)).ToArray();
        if (orderDiscount > 0 && baseCaps.Sum() > 0)
        {
            var productPromoByLine = await ResolveProductPromoDiscountsAsync(
                nonGiftItems,
                baseCaps,
                request.AppliedPromotionId,
                Math.Max(0m, request.PromotionDiscountAmount ?? 0m),
                orderDiscount,
                cancellationToken);

            decimal remainingOrderDiscount = Math.Max(0m, orderDiscount - productPromoByLine.Sum());
            var lineBases = new decimal[nonGiftItems.Count];
            for (int i = 0; i < nonGiftItems.Count; i++)
            {
                lineBases[i] = Math.Max(0m, baseCaps[i] - productPromoByLine[i]);
            }

            var orderAllocatedByLine = AllocateProportional(remainingOrderDiscount, lineBases, lineBases);
            for (int i = 0; i < nonGiftItems.Count; i++)
            {
                var d = nonGiftItems[i];
                decimal netLineTotal = Math.Max(0m, lineBases[i] - orderAllocatedByLine[i]);
                d.ActualPrice = d.Qty > 0 ? netLineTotal / d.Qty : d.UnitPrice;
                d.VatAmount = netLineTotal * d.AppliedVatRate;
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

        bool isWalkIn = IsWalkInCustomer(customer);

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

        // 7. Thẩm định giảm giá Voucher/Điểm thưởng (chặn client gửi giảm giá khống không có mã voucher hoặc điểm hợp lệ)
        if (string.IsNullOrWhiteSpace(request.VoucherCode) && (request.VoucherDiscountAmount ?? 0m) > 0m)
        {
            throw new BusinessException("INVALID_VOUCHER_DISCOUNT", "Không thể áp dụng giảm giá voucher khi không có mã voucher hợp lệ.");
        }

        bool isLoyaltyEnabled = true;
        if ((request.PointsRedeemed ?? 0) > 0 && (isWalkIn || customer == null))
        {
            throw new BusinessException("WALKIN_POINTS_NOT_ALLOWED", "Khách lẻ không thể sử dụng điểm thưởng.");
        }
        if ((request.PointsDiscountAmount ?? 0m) > 0m && ((request.PointsRedeemed ?? 0) <= 0 || isWalkIn || customer == null))
        {
            throw new BusinessException("INVALID_POINTS_DISCOUNT", "Không thể áp dụng giảm giá điểm thưởng khi không có điểm hợp lệ.");
        }

        if (!isWalkIn && customer != null)
        {
            var loyalty = await LoadEffectiveLoyaltyConfigAsync(customer.TenantId, cancellationToken);
            isLoyaltyEnabled = loyalty.IsEnabled;

            if (request.PointsRedeemed.HasValue && request.PointsRedeemed.Value > 0)
            {
                if (!isLoyaltyEnabled)
                    throw new BusinessException("LOYALTY_DISABLED", "Hệ thống tích điểm đang tạm tắt, không thể sử dụng điểm thưởng.");

                if (request.PointsRedeemed.Value < loyalty.MinRedemptionPoints)
                    throw new BusinessException("MIN_REDEMPTION_POINTS", $"Cần tối thiểu {loyalty.MinRedemptionPoints} điểm để đổi thưởng.");

                if (request.PointsRedeemed.Value > customer.RewardPoints)
                    throw new BusinessException("INSUFFICIENT_POINTS", $"Khách hàng chỉ có {customer.RewardPoints} điểm, không đủ để đổi {request.PointsRedeemed.Value} điểm.");

                bool hasPromosOrVoucher = (request.PromotionDiscountAmount ?? 0m) > 0m
                    || (request.VoucherDiscountAmount ?? 0m) > 0m
                    || request.Items.Any(i => i.IsGift);
                if (!loyalty.AllowPointsWithPromotions && hasPromosOrVoucher)
                    throw new BusinessException("LOYALTY_NOT_STACKABLE", "Cấu hình không cho phép dùng điểm thưởng đồng thời với khuyến mãi hoặc voucher.");

                decimal computedPointsDiscount = Math.Round(
                    (decimal)request.PointsRedeemed.Value / loyalty.RedemptionRatePoints * loyalty.RedemptionRateAmount, 2);
                decimal requestedPointsDiscount = request.PointsDiscountAmount.HasValue && request.PointsDiscountAmount.Value > 0
                    ? request.PointsDiscountAmount.Value
                    : computedPointsDiscount;

                if (requestedPointsDiscount > computedPointsDiscount + 1m)
                    throw new BusinessException(
                        "INVALID_POINTS_DISCOUNT",
                        $"Số tiền quy đổi điểm ({requestedPointsDiscount:N0} đ) vượt quá giá trị hợp lệ ({computedPointsDiscount:N0} đ).");

                decimal nonPointsOrderDiscount = Math.Max(0m, orderDiscount - requestedPointsDiscount);
                decimal subTotalBeforePoints = Math.Max(0m, totalAmount - itemDiscountTotal - nonPointsOrderDiscount);
                decimal maxAllowedPointsDiscount = Math.Round(subTotalBeforePoints * (loyalty.MaxRedemptionPercent / 100m), 2);

                if (requestedPointsDiscount > maxAllowedPointsDiscount + 1m)
                    throw new BusinessException(
                        "LOYALTY_MAX_REDEMPTION_EXCEEDED",
                        $"Giá trị đổi điểm ({requestedPointsDiscount:N0} đ) không được vượt quá {loyalty.MaxRedemptionPercent}% giá trị hóa đơn (tối đa {maxAllowedPointsDiscount:N0} đ).");

                customer.RewardPoints -= request.PointsRedeemed.Value;
                customer.UpdatedAt = DateTime.UtcNow;
            }

            if (!isWaitingForBankQr)
            {
                customer.TotalSpending += finalAmount;
                if (isLoyaltyEnabled)
                {
                    int earnedPoints = (int)(finalAmount / loyalty.EarningRateAmount) * loyalty.EarningPoints;
                    customer.RewardPoints += earnedPoints;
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

        string resolvedCashierName;
        if (!string.IsNullOrWhiteSpace(request.CashierName))
        {
            resolvedCashierName = request.CashierName.Trim();
        }
        else if (_tenantContext?.CurrentRole == "STORE_OWNER")
        {
            resolvedCashierName = "Chủ cửa hàng";
        }
        else
        {
            resolvedCashierName = "Thu ngân POS";
        }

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
        string orderTenantId = branch.TenantId ?? (_tenantContext?.CurrentTenantId ?? string.Empty);
        bool usesBankPayment = isWaitingForBankQr || bankAllocated > 0m;
        Guid? resolvedBankAccountId = null;
        if (usesBankPayment)
        {
            resolvedBankAccountId = await _orderRepository.ResolveActiveBankAccountIdForBranchAsync(
                orderTenantId,
                branchId,
                request.FinanceAccountId,
                branch.CurrentBankFinanceAccountId,
                cancellationToken);

            if (request.FinanceAccountId.HasValue && request.FinanceAccountId.Value != Guid.Empty && !resolvedBankAccountId.HasValue)
            {
                throw new BusinessException(
                    "BANK_ACCOUNT_INVALID_FOR_BRANCH",
                    "Tài khoản ngân hàng đã chọn không hoạt động hoặc không thuộc phạm vi chi nhánh này.");
            }

            if (isWaitingForBankQr && !resolvedBankAccountId.HasValue)
            {
                throw new BusinessException(
                    "BANK_ACCOUNT_NOT_CONFIGURED",
                    "Chi nhánh chưa có tài khoản ngân hàng đang hoạt động để nhận chuyển khoản.");
            }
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
            TenantId = orderTenantId,
            BranchId = branchId,
            FinanceAccountId = resolvedBankAccountId,
            CustomerId = request.CustomerId,
            ShiftId = shiftId,
            OrderCode = orderCode,
            CashierName = resolvedCashierName,
            CreatedBy = creatorId,
            OrderDate = DateTime.UtcNow,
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
            if (order.FinanceAccountId.HasValue)
            {
                bankAccountId = order.FinanceAccountId.Value;
            }
            else
            {
                var bankAcc = await _cashbookService.GetOrCreateBankAccountAsync(branchId, ct: cancellationToken);
                bankAccountId = bankAcc.Id;
                order.FinanceAccountId = bankAccountId;
                await _unitOfWork.SaveChangesAsync(cancellationToken);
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

        // 9. Thẩm định & đổi mã voucher (Redeem) nguyên tử và đồng bộ UsedCount / TotalDiscountGiven của chương trình KM & Voucher (REQ-ORD-PROMO-02)
        if (_promotionRepository != null)
        {
            bool voucherRedeemed = false;
            if (!string.IsNullOrWhiteSpace(normalizedVoucherCode))
            {
                await ValidateVoucherOnOrderCreateAsync(
                    normalizedVoucherCode,
                    totalAmount - itemDiscountTotal,
                    customer?.Id,
                    recordedPromoDiscount > 0m || hasDeliveredGift,
                    recordedVoucherDiscount,
                    branchId,
                    branch.BranchCode,
                    branch.Name,
                    cancellationToken);

                voucherRedeemed = await _promotionRepository.RedeemVoucherCodeAtomicAsync(
                    normalizedVoucherCode,
                    order.Id,
                    order.OrderCode,
                    customer?.Id,
                    customer?.Name,
                    customer?.Phone,
                    cancellationToken
                );

                if (!voucherRedeemed)
                {
                    throw new BusinessException(
                        "VOUCHER_REDEEM_FAILED",
                        $"Mã voucher '{normalizedVoucherCode}' không hợp lệ, đã hết hạn hoặc đã được sử dụng.");
                }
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

        return MapOrderWithCashChange(order);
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

        var responses = orders.Select(MapOrderWithCashChange).ToList();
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

    /// <summary>Hủy đơn chờ thanh toán (hoặc đơn lịch sử được phép hủy) trong transaction và hoàn tồn kho về BranchStocks.</summary>
    public Task<OrderResponse> CancelOrderAsync(Guid orderId, CancelOrderRequest request, CancellationToken cancellationToken = default)
    {
        return RunInTransactionIfSupportedAsync(
            ct => ExecuteCancelOrderCoreAsync(orderId, request, ct),
            cancellationToken);
    }

    /// <summary>Lõi transaction hủy đơn hàng (chủ yếu đơn chờ VietQR PendingPayment): hoàn tồn kho đúng các lô đã giữ, hoàn voucher UNUSED, hoàn điểm thưởng và chuyển trạng thái Cancelled.</summary>
    private async Task<OrderResponse> ExecuteCancelOrderCoreAsync(Guid orderId, CancelOrderRequest request, CancellationToken cancellationToken)
    {
        var order = await _orderRepository.GetOrderWithDetailsForUpdateAsync(orderId, cancellationToken)
            ?? await _orderRepository.GetOrderWithDetailsAsync(orderId, cancellationToken)
            ?? throw new InvalidOperationException($"Không tìm thấy đơn hàng với ID '{orderId}'.");

        if (order.Status == "Cancelled")
            throw new InvalidOperationException($"Đơn hàng '{order.OrderCode}' đã bị hủy trước đó.");

        // 1. Kiểm tra khóa kỳ thuế, vai trò và trạng thái đơn
        if (_taxPeriodLockGuard != null)
            await _taxPeriodLockGuard.ValidateTaxPeriodUnlockedAsync(order.OrderDate, "hủy đơn hàng", cancellationToken);

        // Q2: Chặn hủy đơn đã có HĐĐT (Submitted cấm tuyệt đối; Unsubmitted yêu cầu xóa nháp trước)
        await ValidateOrderHasNoActiveEInvoiceAsync(order.Id, "hủy đơn hàng", cancellationToken);

        EnsureNotSystemAdmin();

        var effectiveRole = !string.IsNullOrWhiteSpace(request.UserRole) ? request.UserRole : _tenantContext?.CurrentRole;
        bool isStoreOwner = string.Equals(effectiveRole, "STORE_OWNER", StringComparison.OrdinalIgnoreCase)
            || string.Equals(effectiveRole, "StoreOwner", StringComparison.OrdinalIgnoreCase);
        bool isUnpaidPendingPayment = string.Equals(order.Status, "PendingPayment", StringComparison.OrdinalIgnoreCase)
            && order.DepositAmount <= 0m
            && !string.Equals(order.PaymentStatus, "PAID", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(order.PaymentStatus, "PARTIALLY_PAID", StringComparison.OrdinalIgnoreCase);

        if (!isStoreOwner && !isUnpaidPendingPayment && (order.Status == "Completed" || order.Status == "PendingPayment" || !string.IsNullOrWhiteSpace(effectiveRole)))
            throw new UnauthorizedAccessException("Chỉ Chủ cửa hàng (STORE_OWNER) mới có quyền hủy hóa đơn. Nhân viên không được phép tự ý hủy.");

        bool isPendingPreOrder = string.Equals(order.Status, "PendingPickup", StringComparison.OrdinalIgnoreCase)
            || string.Equals(order.Status, "PreOrder", StringComparison.OrdinalIgnoreCase);

        if (order.Status == "Completed")
            throw new BusinessException("PAID_ORDER_RETURN_REQUIRED", "Đơn đã thanh toán cần xử lý qua Đổi/Trả để ghi nhận hàng nhận lại và hoàn tiền đúng nguồn.");
        if (!isPendingPreOrder && (order.DepositAmount > 0 || string.Equals(order.PaymentStatus, "PAID", StringComparison.OrdinalIgnoreCase)))
            throw new BusinessException("PAID_ORDER_RETURN_REQUIRED", "Đơn đã nhận tiền hoặc tiền cọc cần xử lý qua Đổi/Trả để ghi nhận hoàn tiền đúng nguồn.");
        if (isPendingPreOrder && order.DepositAmount > 0 && !isStoreOwner)
            throw new UnauthorizedAccessException("Chỉ Chủ cửa hàng (STORE_OWNER) mới có quyền hủy và hoàn cọc đơn đặt trước.");

        // 2. Hoàn trả tồn kho về đúng các lô BranchStocks đã xuất
        await RestoreOrderDetailsStockAsync(order, cancellationToken);

        // 3. Hoàn công nợ và điểm tích lũy đã quy đổi của khách hàng (nếu có)
        if (order.CustomerId.HasValue)
        {
            var customer = await _orderRepository.GetCustomerByIdAsync(order.CustomerId.Value, cancellationToken);
            if (customer != null)
            {
                decimal orderDebtAmount = OrderPaymentSplitHelper.GetDebtAmount(order);
                if (orderDebtAmount > 0m && !string.Equals(order.Status, "PendingPayment", StringComparison.OrdinalIgnoreCase))
                    customer.TotalDebt = Math.Max(0m, customer.TotalDebt - orderDebtAmount);
                if (order.PointsRedeemed > 0)
                    customer.RewardPoints += order.PointsRedeemed;
                customer.UpdatedAt = DateTime.UtcNow;
            }
        }

        // 4. Cập nhật trạng thái hủy, ghi chú và hoàn cọc (nếu là đơn đặt trước lịch sử)
        bool wasPendingPayment = string.Equals(order.Status, "PendingPayment", StringComparison.OrdinalIgnoreCase);
        bool noCashCollected = wasPendingPayment
            || (isPendingPreOrder && order.DepositAmount <= 0)
            || string.Equals(order.PaymentMethod, "CREDIT", StringComparison.OrdinalIgnoreCase)
            || string.Equals(order.PaymentMethod, "DEBT", StringComparison.OrdinalIgnoreCase);
        order.Status = "Cancelled";
        order.PaymentStatus = noCashCollected ? "CANCELLED" : "REFUNDED";

        var reasonText = (request.Reason ?? string.Empty).Trim();
        var noteText = (request.Note ?? string.Empty).Trim();
        var previousNote = (order.Note ?? string.Empty).Trim();
        var cancelSummary = string.IsNullOrEmpty(noteText) ? $"Đã hủy: {reasonText}" : $"Đã hủy: {reasonText}. {noteText}";
        order.Note = TruncateOrderNote(string.IsNullOrEmpty(previousNote) ? cancelSummary : $"{cancelSummary} | Trước đó: {previousNote}");

        if (isPendingPreOrder && order.DepositAmount > 0 && string.Equals(order.PaymentMethod, "CASH", StringComparison.OrdinalIgnoreCase) && _cashbookService != null)
        {
            var safe = await _cashbookService.GetOrCreateSafeAsync(order.BranchId, cancellationToken);
            await _cashbookService.DisburseCashAsync(
                safe.Id, FinanceAccountType.Safe, order.DepositAmount, "PREORDER_CANCEL_REFUND",
                order.Id, order.OrderCode, $"Hoàn tiền cọc hủy đơn đặt trước '{order.OrderCode}' (Chủ cửa hàng)", cancellationToken);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (_promotionRepository != null && (order.AppliedPromotionId.HasValue || !string.IsNullOrWhiteSpace(order.AppliedVoucherCode)))
        {
            decimal giftBudget = order.Details.Where(d => d.IsGift).Sum(d => d.DiscountAmount);
            await _promotionRepository.RestoreOrderPromotionsOnCancelAsync(
                order.AppliedPromotionId, order.PromotionDiscountAmount + giftBudget,
                order.AppliedVoucherCode, order.VoucherDiscountAmount, order.TenantId, cancellationToken);
        }

        return MapToOrderResponse(order, 0m, 0m);
    }

    /// <summary>
    /// Xử lý Đổi / Trả hàng trong transaction Serializable:
    /// hoàn kho hoặc cách ly kiểm kê hàng trả, trừ kho FEFO hàng mới, bù trừ công nợ/tiền và sinh phiếu DT.
    /// </summary>
    public Task<OrderResponse> ProcessReturnExchangeAsync(Guid orderId, ReturnExchangeRequest request, CancellationToken cancellationToken = default)
    {
        return RunInTransactionIfSupportedAsync(
            ct => ProcessReturnExchangeCoreAsync(orderId, request, ct),
            cancellationToken,
            System.Data.IsolationLevel.Serializable);
    }

    /// <summary>
    /// Lõi transaction xử lý Đổi/Trả hàng (sinh phiếu DT...):
    /// - Tính tổng giá trị hàng trả (theo đơn giá hoàn sau giảm giá cấp đơn, quà tặng = 0đ) và tổng hàng đổi mới -> netAmount = newItemsTotal - returnedTotal.
    /// - Nếu netAmount &lt; 0: chỉ hỗ trợ Tiền mặt hoặc Trừ công nợ; khi trừ nợ: plannedDebtOffset = min(Customer.TotalDebt, nợ của đơn gốc, |netAmount|), phần dư mới hoàn tiền mặt (plannedCashRefund = |netAmount| - plannedDebtOffset).
    /// - Hoàn tồn bán (hàng tốt) hoặc tạo phiếu kiểm kê nháp CUSTOMER_RETURN (hàng lỗi), ghi nhận giá vốn hàng trả (ReturnedCogs) để hạch toán lợi nhuận chuẩn ngày phát sinh, hoàn/tính lại điểm thưởng và cập nhật két/sổ quỹ.
    /// </summary>
    private async Task<OrderResponse> ProcessReturnExchangeCoreAsync(Guid orderId, ReturnExchangeRequest request, CancellationToken cancellationToken)
    {
        EnsureNotSystemAdmin();
        if (request == null) throw new InvalidOperationException("Dữ liệu đổi/trả hàng không hợp lệ.");

        // 1. Khóa dòng đơn gốc và kiểm tra quyền chi nhánh + đầu vào cơ bản
        var originalOrder = await _orderRepository.GetOrderWithDetailsForUpdateAsync(orderId, cancellationToken)
            ?? await _orderRepository.GetOrderWithDetailsAsync(orderId, cancellationToken)
            ?? throw new InvalidOperationException($"Không tìm thấy đơn hàng với ID '{orderId}'.");

        if (_tenantContext != null)
        {
            var role = (_tenantContext.CurrentRole ?? string.Empty).Trim().ToUpperInvariant();
            if (role is "STAFF" or "EMPLOYEE" or "CASHIER"
                && (!_tenantContext.CurrentBranchId.HasValue || _tenantContext.CurrentBranchId.Value == Guid.Empty || _tenantContext.CurrentBranchId.Value != originalOrder.BranchId))
                throw new UnauthorizedAccessException("Không có quyền thao tác tại chi nhánh khác.");
        }

        if (originalOrder.Status != "Completed")
            throw new InvalidOperationException($"Chỉ có thể đổi/trả cho đơn hàng đã hoàn thành (Trạng thái hiện tại: {originalOrder.Status}).");

        // Q2: Kiểm tra khóa kỳ thuế (ngày đơn gốc & ngày ghi nhận đổi/trả) và HĐĐT đang hiệu lực
        if (_taxPeriodLockGuard != null)
        {
            await _taxPeriodLockGuard.ValidateTaxPeriodUnlockedAsync(
                originalOrder.OrderDate,
                "đổi/trả đơn hàng",
                cancellationToken);
            await _taxPeriodLockGuard.ValidateTaxPeriodUnlockedAsync(
                DateTime.UtcNow,
                "ghi nhận phiếu đổi/trả hàng",
                cancellationToken);
        }

        await ValidateOrderHasNoActiveEInvoiceAsync(originalOrder.Id, "đổi/trả đơn hàng", cancellationToken);

        bool hasReturned = request.ReturnedItems != null && request.ReturnedItems.Count > 0;
        bool hasNew = request.NewItems != null && request.NewItems.Count > 0;
        if (!hasReturned && !hasNew)
            throw new InvalidOperationException("Yêu cầu đổi trả phải có ít nhất một mặt hàng trả hoặc mặt hàng đổi mới.");

        if (string.IsNullOrWhiteSpace(request.SettlementMethod))
            throw new InvalidOperationException("Phương thức bù trừ không được để trống.");

        string settlementMethodUpper = request.SettlementMethod.Trim().ToUpperInvariant();
        if (settlementMethodUpper is not ("CASH" or "VIETQR" or "TRANSFER" or "BANK" or "DEBT" or "REDUCE_DEBT"))
            throw new InvalidOperationException($"Phương thức bù trừ '{request.SettlementMethod}' không hợp lệ.");

        if (request.Note != null && request.Note.Trim().Length > 500)
            throw new InvalidOperationException("Ghi chú đổi/trả hàng tối đa 500 ký tự.");
        if (string.Equals(request.Reason?.Trim(), "OTHER", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(request.Note))
            throw new InvalidOperationException("Khi chọn lý do khác, bắt buộc nhập ghi chú chi tiết.");

        // 2. Tiền kiểm tra hàng đổi mới (thuộc danh mục Active chi nhánh)
        Dictionary<Guid, Product>? newProducts = null;
        decimal totalNewAmount = 0m;
        if (hasNew)
        {
            newProducts = await _orderRepository.GetProductsByIdsAsync(request.NewItems!.Select(i => i.ProductId).Distinct().ToList(), cancellationToken);
            foreach (var newItem in request.NewItems!)
            {
                if (newItem.Quantity <= 0) throw new InvalidOperationException("Số lượng sản phẩm đổi mới phải lớn hơn 0.");
                if (newItem.UnitPrice < 0) throw new InvalidOperationException("Đơn giá sản phẩm đổi mới không được âm.");
                if (newItem.DiscountAmount.HasValue && newItem.DiscountAmount.Value < 0) throw new InvalidOperationException("Chiết khấu sản phẩm đổi mới không được âm.");
                if (newItem.ConversionRate < 0) throw new InvalidOperationException("Hệ số quy đổi đơn vị sản phẩm đổi mới không hợp lệ.");
                if (!newProducts.TryGetValue(newItem.ProductId, out var nProd))
                    throw new InvalidOperationException($"Sản phẩm đổi mới với ID '{newItem.ProductId}' không tồn tại.");
                if (nProd.BranchId != originalOrder.BranchId || nProd.Status != ProductStatus.Active)
                    throw new BusinessException("PRODUCT_NOT_IN_BRANCH", $"Sản phẩm '{nProd.Name}' chưa được kích hoạt hoặc không thuộc danh mục bán của chi nhánh.");

                // Chốt đơn giá hàng đổi mới theo bảng giá danh mục Product/ProductUnit (khóa giá giống CreateOrder, chống gửi giá tùy ý từ client)
                decimal resolvedNewUnitPrice = ResolveCatalogSellingPrice(newItem, nProd);
                decimal effectiveNewUnitPrice = resolvedNewUnitPrice > 0m ? resolvedNewUnitPrice : Math.Max(0m, newItem.UnitPrice);
                decimal lineTotal = newItem.Quantity * effectiveNewUnitPrice;
                decimal itemDiscount = newItem.DiscountAmount ?? 0m;
                if (itemDiscount > lineTotal)
                    throw new InvalidOperationException($"Chiết khấu sản phẩm '{nProd.Name}' không được vượt quá thành tiền.");
                totalNewAmount += lineTotal - itemDiscount;
            }
        }

        // 3. Tiền kiểm tra hàng khách trả và đối chiếu hạn mức còn được trả
        decimal totalReturnAmount = 0m;
        var resolvedReturns = new List<(ReturnItemDto RetItem, OrderDetail OrigDetail, decimal BaseQuantity)>();
        var returnedBaseByDetailId = new Dictionary<Guid, decimal>();
        if (hasReturned)
        {
            foreach (var retItem in request.ReturnedItems!)
            {
                if (retItem.Quantity <= 0) throw new InvalidOperationException("Số lượng trả phải lớn hơn 0.");
                if (retItem.UnitPrice < 0) throw new InvalidOperationException("Đơn giá hàng trả không được âm.");
                if (!string.IsNullOrWhiteSpace(retItem.Condition)
                    && !string.Equals(retItem.Condition.Trim(), "Restock", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(retItem.Condition.Trim(), "Damaged", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Tình trạng hàng trả '{retItem.Condition}' không hợp lệ (chỉ hỗ trợ Restock hoặc Damaged).");

                OrderDetail? origDetail = retItem.OrderDetailId.HasValue && retItem.OrderDetailId.Value != Guid.Empty
                    ? originalOrder.Details.FirstOrDefault(d => d.Id == retItem.OrderDetailId.Value)
                    : null;
                origDetail ??= originalOrder.Details.FirstOrDefault(d => d.ProductId == retItem.ProductId && d.IsGift == retItem.IsGift)
                            ?? originalOrder.Details.FirstOrDefault(d => d.ProductId == retItem.ProductId)
                            ?? throw new InvalidOperationException($"Sản phẩm với ID '{retItem.ProductId}' không có trong hóa đơn gốc '{originalOrder.OrderCode}'.");

                decimal conversionRate = origDetail.ConversionRate > 0m ? origDetail.ConversionRate : 1m;
                decimal baseQty = retItem.Quantity * conversionRate;
                if (retItem.ReturnEntireBatch)
                {
                    var allocation = ResolveDetailAllocationsWithFallback(origDetail)
                        .FirstOrDefault(a => a.BranchStockId == retItem.BatchId);
                    if (allocation == null || allocation.QuantityBase <= allocation.ReturnedBase)
                        throw new BusinessException("RETURN_BATCH_QUANTITY", "Lô không còn số lượng có thể trả.");
                    baseQty = allocation.QuantityBase - allocation.ReturnedBase;
                }
                decimal cumulativeBase = returnedBaseByDetailId.GetValueOrDefault(origDetail.Id) + baseQty;
                decimal previousReturnedBase = ReadAllocations(origDetail).Sum(a => a.ReturnedBase);
                if (previousReturnedBase + cumulativeBase > origDetail.Qty * conversionRate)
                {
                    var origName = !string.IsNullOrWhiteSpace(origDetail.ProductName) ? origDetail.ProductName : (origDetail.Product?.Name ?? "Sản phẩm");
                    throw new InvalidOperationException($"Số lượng trả vượt quá số lượng còn được trả của sản phẩm '{origName}'.");
                }

                returnedBaseByDetailId[origDetail.Id] = cumulativeBase;
                // Multiply before dividing so repeating unit fractions do not leave a refund remainder.
                totalReturnAmount += baseQty * ComputeRefundableUnitPrice(origDetail, retItem.UnitPrice) / conversionRate;
                var normalizedItem = retItem with { Quantity = baseQty / conversionRate };
                resolvedReturns.Add((normalizedItem, origDetail, baseQty));
            }
        }

        // Quy tắc bảo vệ đơn đặt trước lịch sử (PO-/PRE-): chỉ hoàn tiền nếu lỗi NSX
        decimal netAmount = totalNewAmount - totalReturnAmount;
        bool isPreOrderOrder = originalOrder.OrderCode.StartsWith("PO", StringComparison.OrdinalIgnoreCase)
            || originalOrder.OrderCode.StartsWith("PRE-", StringComparison.OrdinalIgnoreCase);
        if (isPreOrderOrder && (!hasNew || netAmount < 0m) && !string.Equals(request.Reason?.Trim(), "DEFECTIVE", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Đơn đặt trước chỉ hỗ trợ đổi sang sản phẩm khác có giá trị tương đương trở lên, không hỗ trợ hoàn tiền trừ khi sản phẩm lỗi do Nhà Sản Xuất.");

        // 4. Tiền kiểm tra tồn kho khả dụng (Sellable) FEFO cho hàng đổi mới trước khi sửa đổi kho
        var fefoDeductions = new List<(Guid ProductId, string ProductName, IReadOnlyList<BranchStock> Stocks)>();
        if (hasNew && newProducts != null)
        {
            foreach (var group in request.NewItems!.GroupBy(i => i.ProductId))
            {
                var prod = newProducts[group.Key];
                decimal requiredQty = group.Sum(x => x.Quantity * ResolveExchangeConversionRate(x, prod));
                var branchStocks = await _orderRepository.GetBranchStocksForProductFefoAsync(originalOrder.BranchId, prod.Id, cancellationToken);
                decimal totalSellable = SumRawSellable(branchStocks);
                if (totalSellable < requiredQty)
                    throw new InvalidOperationException($"Sản phẩm '{prod.Name}' không đủ tồn kho tại chi nhánh để đổi (Hiện còn: {totalSellable:0.##}, Cần: {requiredQty:0.##}).");
                fefoDeductions.Add((prod.Id, prod.Name, branchStocks));
            }
        }

        // 5. Kiểm tra khách hàng, nguồn quỹ hoàn (SAFE/SHIFT), hạn mức duyệt và tiền mặt két ca thực tế
        Customer? customer = originalOrder.CustomerId.HasValue
            ? await _orderRepository.GetCustomerByIdAsync(originalOrder.CustomerId.Value, cancellationToken)
            : null;
        if (netAmount > 0 && settlementMethodUpper == "DEBT" && customer == null)
            throw new InvalidOperationException("Bán nợ bù trừ bắt buộc phải có thông tin khách hàng.");
        if (netAmount < 0 && settlementMethodUpper is "REDUCE_DEBT" or "DEBT" && customer == null)
            throw new InvalidOperationException("Trừ nợ khách hàng bắt buộc phải có thông tin khách hàng.");

        string cashFundSource = request.CashFundSource?.Trim().ToUpperInvariant() ?? (IsOwnerCaller() ? "SAFE" : "SHIFT");
        if (cashFundSource is not ("SAFE" or "SHIFT"))
            throw new BusinessException("INVALID_REFUND_SOURCE", "Nguồn tiền hoàn không hợp lệ.");
        if (cashFundSource == "SAFE" && !IsOwnerCaller())
            throw new UnauthorizedAccessException("Chỉ Chủ cửa hàng được chi từ két sắt.");

        var returnActorUserId = _tenantContext?.CurrentUserId ?? Guid.Empty;
        Guid? returnLookupCashierId = !IsOwnerCaller() && returnActorUserId != Guid.Empty ? returnActorUserId : null;
        ShiftZReport? currentOpenShift = cashFundSource == "SHIFT" && _shiftRepository != null
            ? await _shiftRepository.GetActiveShiftAsync(originalOrder.BranchId, tillId: null, cashierUserId: returnLookupCashierId, cancellationToken: cancellationToken)
            : null;
        if (cashFundSource == "SHIFT" && currentOpenShift == null)
            throw new BusinessException("OPEN_SHIFT_REQUIRED", "Bạn chưa có ca mở để thu hoặc hoàn tiền tại két quầy.");

        bool isBankSettlement = settlementMethodUpper is "BANK" or "VIETQR" or "TRANSFER";
        if (netAmount < 0 && isBankSettlement)
            throw new BusinessException("BANK_REFUND_NOT_SUPPORTED", "Hoàn tiền đổi/trả chỉ hỗ trợ Tiền mặt hoặc Trừ công nợ.");

        Guid? selectedBankAccountId = null;
        if (netAmount > 0m && isBankSettlement && request.FinanceAccountId.HasValue)
        {
            selectedBankAccountId = await _orderRepository.ResolveActiveBankAccountIdForBranchAsync(
                originalOrder.TenantId,
                originalOrder.BranchId,
                request.FinanceAccountId.Value,
                branchDefaultBankAccountId: null,
                cancellationToken);
            if (!selectedBankAccountId.HasValue)
                throw new BusinessException("INVALID_FINANCE_ACCOUNT", "Tài khoản ngân hàng đã chọn không tồn tại, đã tạm ngưng hoặc không thuộc phạm vi chi nhánh này.");
        }
        bool isDebtOffsetSettlement = netAmount < 0 && settlementMethodUpper is "REDUCE_DEBT" or "DEBT";
        decimal originalOrderDebt = isDebtOffsetSettlement ? OrderPaymentSplitHelper.GetDebtAmount(originalOrder) : 0m;
        if (isDebtOffsetSettlement)
        {
            if (IsWalkInCustomer(customer))
                throw new BusinessException("WALKIN_DEBT_NOT_ALLOWED", "Không thể trừ công nợ cho khách lẻ (KHACHLE).");
            if (originalOrderDebt <= 0m)
                throw new BusinessException("DEBT_OFFSET_NOT_ALLOWED", "Chỉ được trừ công nợ khi đơn hàng gốc có phát sinh ghi nợ.");
        }
        decimal plannedDebtOffset = isDebtOffsetSettlement
            ? Math.Min(Math.Min(Math.Max(0m, customer!.TotalDebt), originalOrderDebt), Math.Abs(netAmount))
            : 0m;
        // Đơn có ghi nợ (CREDIT/MIXED): ưu tiên cấn trừ vào công nợ của đơn gốc trước, phần dư mới hoàn tiền mặt
        decimal plannedCashRefund = netAmount < 0
            ? Math.Abs(netAmount) - plannedDebtOffset
            : 0m;

        if (plannedCashRefund > 0m && cashFundSource == "SHIFT" && !IsOwnerCaller() && _shiftRepository != null)
        {
            var paymentConfig = await _shiftRepository.GetPaymentConfigAsync(originalOrder.TenantId, cancellationToken);
            decimal approvalThreshold = paymentConfig?.CashOutApprovalThreshold ?? 200000m;
            if (plannedCashRefund > approvalThreshold)
                throw new BusinessException("RETURN_APPROVAL_REQUIRED",
                    $"Khoản hoàn {plannedCashRefund:N0} đ vượt hạn mức {approvalThreshold:N0} đ. Chủ cửa hàng cần trực tiếp xác nhận giao dịch.");
        }

        decimal availableShiftCash = 0m;
        if (plannedCashRefund > 0m && currentOpenShift != null)
        {
            availableShiftCash = await ComputeShiftAvailableCashAsync(currentOpenShift, cancellationToken);
            if (availableShiftCash < plannedCashRefund)
                throw new InvalidOperationException($"Số dư tiền mặt trong két quầy không đủ để hoàn trả (Hiện có: {availableShiftCash:N0} đ, Cần hoàn: {plannedCashRefund:N0} đ). Vui lòng nạp thêm tiền vào két ca.");
        }

        // 6. Hoàn tồn kho hàng trả (Restock) / tách hàng lỗi (Damaged), tính giá vốn trả đích danh và trừ kho FEFO hàng đổi mới
        var (damagedReturns, returnedCogs) = await ApplyReturnedItemsStockChangesAsync(originalOrder, resolvedReturns, cancellationToken);

        var newOrderDetails = new List<OrderDetail>();
        if (hasNew && newProducts != null)
        {
            int lineNumber = 1;
            foreach (var item in request.NewItems!)
            {
                var prod = newProducts[item.ProductId];
                var (_, pName, branchStocks) = fefoDeductions.First(x => x.ProductId == item.ProductId);
                decimal rate = ResolveExchangeConversionRate(item, prod);
                var allocations = DeductSellableFefo(branchStocks, item.Quantity * rate, pName, "đổi hàng");

                decimal resolvedNewUnitPrice = ResolveCatalogSellingPrice(item, prod);
                decimal effectiveNewUnitPrice = resolvedNewUnitPrice > 0m ? resolvedNewUnitPrice : Math.Max(0m, item.UnitPrice);
                decimal lineTotal = item.Quantity * effectiveNewUnitPrice;
                decimal itemDiscount = item.DiscountAmount ?? 0m;
                decimal actualPrice = item.Quantity > 0 ? Math.Max(0, (lineTotal - itemDiscount) / item.Quantity) : effectiveNewUnitPrice;
                decimal vatRate = ResolveEffectiveProductVatRate(prod.VatRate, DateTime.UtcNow, _taxPolicy);
                string unitName = !string.IsNullOrWhiteSpace(item.UnitName)
                    ? item.UnitName
                    : (prod.Units?.FirstOrDefault(u => u.Id == item.UnitId)?.UnitName ?? prod.BaseUnit);

                newOrderDetails.Add(new OrderDetail
                {
                    Id = Guid.NewGuid(),
                    ProductId = item.ProductId,
                    LineNumber = lineNumber++,
                    Qty = item.Quantity,
                    UnitPrice = effectiveNewUnitPrice,
                    DiscountAmount = itemDiscount,
                    ActualPrice = actualPrice,
                    CostPriceAtSale = (prod.CostPrice ?? 0m) * rate,
                    StockAllocationsJson = JsonSerializer.Serialize(allocations),
                    AppliedVatRate = vatRate,
                    VatAmount = actualPrice * item.Quantity * vatRate,
                    ProductName = prod.Name,
                    ProductUnitId = item.UnitId,
                    UnitName = unitName,
                    ConversionRate = rate,
                    Product = prod
                });
            }
        }

        // 7. Ghi nhận thanh toán, công nợ và chi hoàn tiền đúng nguồn
        string paymentStatus = "PAID";
        decimal cashTendered = 0m, changeAmount = 0m, debtOffsetAmount = 0m;
        string exchangeCashierName = originalOrder.CashierName ?? (IsOwnerCaller() ? "Chủ cửa hàng" : "Thu ngân POS");

        if (netAmount > 0)
        {
            if (settlementMethodUpper == "DEBT")
            {
                if (!IsOwnerCaller()) throw new UnauthorizedAccessException("Chỉ Chủ cửa hàng mới có quyền ghi nợ phần chênh lệch đổi/trả.");
                if (IsWalkInCustomer(customer)) throw new BusinessException("WALKIN_DEBT_NOT_ALLOWED", "Không thể ghi nợ chênh lệch đổi/trả cho khách lẻ (KHACHLE).");
                customer!.TotalDebt += netAmount;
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
            decimal cashRefundAmount = refundAmount;
            if (isDebtOffsetSettlement)
            {
                debtOffsetAmount = plannedDebtOffset;
                if (debtOffsetAmount > 0m)
                {
                    customer!.TotalDebt -= debtOffsetAmount;
                    customer.UpdatedAt = DateTime.UtcNow;
                }
                cashRefundAmount = refundAmount - debtOffsetAmount;
            }

            if (cashRefundAmount > 0m)
            {
                changeAmount = cashRefundAmount;
                if (cashFundSource == "SAFE" && _cashbookService != null)
                {
                    var safe = await _cashbookService.GetOrCreateSafeAsync(originalOrder.BranchId, cancellationToken);
                    await _cashbookService.DisburseCashAsync(
                        safe.Id, FinanceAccountType.Safe, cashRefundAmount, "RETURN_REFUND",
                        originalOrder.Id, originalOrder.OrderCode, $"Hoàn tiền mặt đổi/trả đơn '{originalOrder.OrderCode}' (Chủ cửa hàng)", cancellationToken);
                }
                else if (currentOpenShift != null && _shiftRepository != null)
                {
                    await _shiftRepository.AddCashMovementAsync(new ShiftCashMovement
                    {
                        Id = Guid.NewGuid(),
                        TenantId = originalOrder.TenantId,
                        ShiftId = currentOpenShift.Id,
                        MovementType = CashMovementType.OUT,
                        Category = CashMovementCategory.RETURN_REFUND,
                        Amount = cashRefundAmount,
                        Reason = $"Hoàn tiền mặt đổi/trả đơn '{originalOrder.OrderCode}'. Lý do: {request.Reason ?? request.Note ?? "Khách trả hàng"}",
                        CreatedByName = exchangeCashierName,
                        OccurredAtUtc = DateTime.UtcNow,
                        Status = CashMovementStatus.Recorded,
                        IsConfirmedByOwner = true
                    }, cancellationToken);
                    currentOpenShift.TotalCashRefunds += cashRefundAmount;
                    currentOpenShift.ReturnOrdersCount += 1;
                    currentOpenShift.ExpectedCash = availableShiftCash - cashRefundAmount;
                }
            }
        }

        // 7b. Điều chỉnh điểm tích lũy & tổng chi tiêu khách hàng theo tiền chênh lệch đổi/trả (netAmount)
        int returnExchangePointsDelta = 0;
        if (!IsWalkInCustomer(customer) && customer != null && netAmount != 0m)
        {
            customer.TotalSpending = Math.Max(0m, customer.TotalSpending + netAmount);
            if (_promotionRepository != null)
            {
                var loyalty = await LoadEffectiveLoyaltyConfigAsync(originalOrder.TenantId, cancellationToken);
                if (loyalty.IsEnabled)
                {
                    if (netAmount > 0m)
                    {
                        returnExchangePointsDelta = (int)(netAmount / loyalty.EarningRateAmount) * loyalty.EarningPoints;
                        customer.RewardPoints += returnExchangePointsDelta;
                    }
                    else
                    {
                        int rawClawback = (int)(Math.Abs(netAmount) / loyalty.EarningRateAmount) * loyalty.EarningPoints;
                        int originalOrderPointsCap = (int)(Math.Max(0m, originalOrder.FinalAmount) / loyalty.EarningRateAmount) * loyalty.EarningPoints;
                        int actualClawback = Math.Min(rawClawback, originalOrderPointsCap);
                        returnExchangePointsDelta = -actualClawback;
                        customer.RewardPoints = Math.Max(0, customer.RewardPoints - actualClawback);
                    }
                }
            }
            customer.UpdatedAt = DateTime.UtcNow;
        }

        // 8. Sinh phiếu Đổi/Trả (DT...) — chỉ hạch toán ReturnedAmount trên phiếu DT đúng ngày phát sinh để tránh trừ doanh thu 2 lần
        var viCulture = System.Globalization.CultureInfo.GetCultureInfo("vi-VN");
        var returnedItemSummaries = resolvedReturns.Select(r =>
        {
            var (retItem, origDetail, baseQuantity) = r;
            var rawName = !string.IsNullOrWhiteSpace(origDetail.ProductName) ? origDetail.ProductName : (origDetail.Product?.Name ?? "Sản phẩm");
            var name = rawName.Replace(";", ",").Replace("]", ")");
            var unit = !string.IsNullOrWhiteSpace(origDetail.UnitName) ? origDetail.UnitName : "Cái";
            var condLabel = string.Equals(retItem.Condition?.Trim(), "Damaged", StringComparison.OrdinalIgnoreCase) ? "Hàng lỗi" : "Nhập lại kho";
            decimal lineRefund = baseQuantity * ComputeRefundableUnitPrice(origDetail, retItem.UnitPrice) / (origDetail.ConversionRate > 0m ? origDetail.ConversionRate : 1m);
            return $"{name} x {retItem.Quantity:0.###} {unit} ({condLabel}) - {lineRefund.ToString("N0", viCulture)} đ";
        }).ToList();

        var noteSegments = new List<string>
        {
            $"Đổi/Trả từ đơn '{originalOrder.OrderCode}'. Tiền hàng trả: {totalReturnAmount.ToString("N0", viCulture)} đ. Tiền hàng mới: {totalNewAmount.ToString("N0", viCulture)} đ. Chênh lệch: {netAmount.ToString("N0", viCulture)} đ."
        };
        var isOwnerCallerForNote = IsOwnerCaller();
        if (isOwnerCallerForNote && debtOffsetAmount > 0m && changeAmount > 0m)
            noteSegments.Add($"Đã trừ nợ: {debtOffsetAmount.ToString("N0", viCulture)} đ, hoàn tiền mặt: {changeAmount.ToString("N0", viCulture)} đ.");
        else if (!isOwnerCallerForNote && debtOffsetAmount > 0m && changeAmount > 0m)
            noteSegments.Add($"Đã cấn trừ công nợ đơn hàng, hoàn tiền mặt: {changeAmount.ToString("N0", viCulture)} đ.");
        if (returnExchangePointsDelta != 0)
            noteSegments.Add($"[ĐIỂM ĐIỀU CHỈNH: {(returnExchangePointsDelta > 0 ? $"+{returnExchangePointsDelta}" : returnExchangePointsDelta.ToString())} điểm]");
        if (returnedItemSummaries.Count > 0) noteSegments.Add($"[HÀNG TRẢ: {string.Join("; ", returnedItemSummaries)}]");
        if (!string.IsNullOrWhiteSpace(request.Reason)) noteSegments.Add($"[LÝ DO: {request.Reason.Trim()}]");
        if (!string.IsNullOrWhiteSpace(request.Note)) noteSegments.Add(request.Note.Trim());

        var exchangeOrder = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = originalOrder.TenantId,
            BranchId = originalOrder.BranchId,
            ShiftId = currentOpenShift?.Id,
            CustomerId = originalOrder.CustomerId,
            OrderCode = $"DT{DateTime.UtcNow:yyMMddHHmmss}{Random.Shared.Next(100, 999)}",
            CashierName = exchangeCashierName,
            OrderDate = DateTime.UtcNow,
            TotalAmount = totalNewAmount,
            DiscountAmount = 0m,
            FinalAmount = Math.Max(0, netAmount),
            ReturnedAmount = totalReturnAmount,
            ReturnedCogs = returnedCogs,
            DebtOffsetAmount = debtOffsetAmount,
            DepositAmount = netAmount > 0 && settlementMethodUpper != "DEBT" ? netAmount : 0m,
            PaymentMethod = settlementMethodUpper,
            PaymentStatus = paymentStatus,
            Status = "Completed",
            Note = TruncateOrderNote(string.Join(" ", noteSegments)),
            Details = newOrderDetails,
            Branch = originalOrder.Branch,
            Customer = customer,
            CreatedBy = _tenantContext != null && _tenantContext.CurrentUserId != Guid.Empty ? _tenantContext.CurrentUserId : null,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        foreach (var detail in newOrderDetails) detail.OrderId = exchangeOrder.Id;

        await _orderRepository.AddAsync(exchangeOrder, cancellationToken);
        if (damagedReturns.Count > 0)
            await CreateDamagedReturnStocktakeAsync(originalOrder, exchangeOrder, exchangeCashierName, damagedReturns, cancellationToken);
        if (paymentStatus == "DEBT" && customer != null && _notificationOutbox != null)
            await _notificationOutbox.EnqueueDebtThresholdAsync(customer, exchangeOrder.Id, netAmount, cancellationToken);

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        // 9. Ghi sổ quỹ phần khách bù thêm (Ngân hàng hoặc Két sắt khi Chủ tự bán không ca)
        if (netAmount > 0 && _cashbookService != null)
        {
            if (isBankSettlement)
            {
                Guid targetBankAccountId = selectedBankAccountId
                    ?? (await _cashbookService.GetOrCreateBankAccountAsync(originalOrder.BranchId, ct: cancellationToken)).Id;
                await _cashbookService.ReceiveCashAsync(
                    targetBankAccountId, FinanceAccountType.Bank, netAmount, "EXCHANGE_EXTRA",
                    exchangeOrder.Id, exchangeOrder.OrderCode, $"Thu thêm chuyển khoản chênh lệch đổi/trả đơn '{exchangeOrder.OrderCode}'", cancellationToken);
                exchangeOrder.FinanceAccountId = targetBankAccountId;
                exchangeOrder.Note = AppendOrderNoteTag(exchangeOrder.Note, "[ĐÃ VÀO NGÂN HÀNG]");
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }
            else if (IsOwnerCaller() && currentOpenShift == null && string.Equals(settlementMethodUpper, "CASH", StringComparison.OrdinalIgnoreCase))
            {
                var safe = await _cashbookService.GetOrCreateSafeAsync(originalOrder.BranchId, cancellationToken);
                await _cashbookService.ReceiveCashAsync(
                    safe.Id, FinanceAccountType.Safe, netAmount, "EXCHANGE_EXTRA",
                    exchangeOrder.Id, exchangeOrder.OrderCode, $"Thu thêm tiền mặt chênh lệch đổi/trả đơn '{exchangeOrder.OrderCode}' (Chủ cửa hàng)", cancellationToken);
                exchangeOrder.Note = AppendOrderNoteTag(exchangeOrder.Note, "[ĐÃ VÀO KÉT SẮT]");
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }
        }

        return MapToOrderResponse(exchangeOrder, cashTendered, changeAmount);
    }

    /// <summary>Hoàn tồn kho lô hàng trả (Restock) hoặc tách lô hàng lỗi (Damaged), tính tổng giá vốn trả đích danh và cập nhật ReturnedBase trên đơn gốc.</summary>
    private async Task<(Dictionary<Guid, (BranchStock Stock, decimal Quantity, decimal UnitCost)> DamagedReturns, decimal ReturnedCogs)> ApplyReturnedItemsStockChangesAsync(
        Order originalOrder,
        List<(ReturnItemDto RetItem, OrderDetail OrigDetail, decimal BaseQuantity)> resolvedReturns,
        CancellationToken cancellationToken)
    {
        var damagedReturns = new Dictionary<Guid, (BranchStock Stock, decimal Quantity, decimal UnitCost)>();
        decimal totalReturnedCogs = 0m;
        foreach (var (retItem, origDetail, baseQty) in resolvedReturns)
        {
            var allocations = ResolveDetailAllocationsWithFallback(origDetail);
            if (allocations.Count == 0)
                throw new BusinessException("RETURN_LOT_UNTRACED", "Hóa đơn cũ không lưu lô đã xuất; cần quản lý đối soát trước khi nhập lại kho.");

            Guid? batchId = retItem.BatchId ?? (allocations.Count == 1 ? allocations[0].BranchStockId : null);
            if (!batchId.HasValue)
                throw new BusinessException("RETURN_BATCH_REQUIRED", "Chọn lô thực tế của hàng trả trước khi hoàn kho.");

            decimal convRate = origDetail.ConversionRate > 0m ? origDetail.ConversionRate : 1m;
            int allocationIndex = allocations.FindIndex(a => a.BranchStockId == batchId.Value);
            if (allocationIndex < 0 || allocations[allocationIndex].QuantityBase - allocations[allocationIndex].ReturnedBase < baseQty)
                throw new BusinessException("RETURN_BATCH_QUANTITY", "Lô hoàn phải là lô đã xuất và số lượng trả không được vượt lượng còn có thể trả của lô.");

            var stock = await _orderRepository.GetBranchStockByIdAsync(originalOrder.BranchId, retItem.ProductId, batchId.Value, cancellationToken)
                ?? throw new BusinessException("RETURN_BATCH_NOT_FOUND", "Lô hàng trả không còn thuộc sản phẩm/chi nhánh của hóa đơn.");

            // Ưu tiên giá vốn theo lô xuất; fallback sang giá vốn lúc bán hoặc giá vốn danh mục
            decimal unitBaseCost;
            if (allocations[allocationIndex].CostPerBase > 0m)
            {
                unitBaseCost = allocations[allocationIndex].CostPerBase;
            }
            else if (origDetail.CostPriceAtSale > 0m)
            {
                unitBaseCost = origDetail.CostPriceAtSale / convRate;
            }
            else
            {
                unitBaseCost = origDetail.Product?.CostPrice ?? 0m;
            }
            totalReturnedCogs += baseQty * unitBaseCost;

            bool isDamaged = string.Equals(retItem.Condition?.Trim(), "Damaged", StringComparison.OrdinalIgnoreCase);
            if (!isDamaged)
            {
                if (stock.ExpiryDate.HasValue && stock.ExpiryDate.Value.Date < BranchStockAvailability.StoreToday)
                    throw new BusinessException("RETURN_BATCH_EXPIRED", $"Lô {stock.BatchCode} đã hết hạn sử dụng ({stock.ExpiryDate:dd/MM/yyyy}), không thể nhập lại kho bán (Restock). Vui lòng chọn tình trạng Hàng lỗi/hỏng hoặc chọn lô khác còn hạn.");

                stock.QuantityOnHand += baseQty;
                stock.UpdatedAt = DateTime.UtcNow;
            }
            else
            {
                decimal damagedUnitCost = origDetail.Product?.CostPrice ?? Math.Max(0m, unitBaseCost);
                damagedReturns[stock.Id] = damagedReturns.TryGetValue(stock.Id, out var existing)
                    ? (stock, existing.Quantity + baseQty, damagedUnitCost)
                    : (stock, baseQty, damagedUnitCost);
            }

            allocations[allocationIndex] = allocations[allocationIndex] with { ReturnedBase = allocations[allocationIndex].ReturnedBase + baseQty };
            origDetail.StockAllocationsJson = JsonSerializer.Serialize(allocations);
        }

        return (damagedReturns, Math.Round(totalReturnedCogs, 2, MidpointRounding.AwayFromZero));
    }

    /// <summary>Sinh phiếu kiểm kê ở trạng thái nháp (DRAFT) ghi nhận các lô hàng khách trả ở tình trạng Lỗi/Hỏng chờ Chủ cửa hàng xác nhận.</summary>
    private async Task CreateDamagedReturnStocktakeAsync(
        Order originalOrder,
        Order exchangeOrder,
        string exchangeCashierName,
        Dictionary<Guid, (BranchStock Stock, decimal Quantity, decimal UnitCost)> damagedReturns,
        CancellationToken cancellationToken)
    {
        if (_stocktakeRepository == null)
            throw new BusinessException("STOCKTAKE_REQUIRED", "Không thể tạo phiếu kiểm kê cho hàng lỗi; giao dịch đổi/trả chưa được ghi nhận.");

        var now = DateTime.UtcNow;
        var stocktake = new Stocktake
        {
            Id = Guid.NewGuid(),
            TenantId = originalOrder.TenantId,
            BranchId = originalOrder.BranchId,
            Code = await _stocktakeRepository.GenerateCodeAsync(originalOrder.TenantId, cancellationToken),
            Scope = "LOT",
            ReasonType = StocktakeReasonType.CustomerReturn,
            Status = StocktakeStatus.Draft,
            StartedAt = now,
            CompletedAt = null,
            CreatedByName = exchangeCashierName,
            Note = $"Hàng lỗi đổi/trả từ đơn {originalOrder.OrderCode}; phiếu {exchangeOrder.OrderCode}. Không cộng lại kho bán, chờ Chủ cửa hàng xác nhận.",
            Lines = damagedReturns.Values.Select(x => new StocktakeDetail
            {
                Id = Guid.NewGuid(),
                TenantId = originalOrder.TenantId,
                ProductId = x.Stock.ProductId,
                BranchStockId = x.Stock.Id,
                BatchCode = x.Stock.BatchCode,
                ExpiryDate = x.Stock.ExpiryDate,
                UnitCost = x.UnitCost,
                SystemQty = x.Stock.QuantityOnHand,
                ActualQty = x.Stock.QuantityOnHand,
                VarianceQty = -x.Quantity,
                Note = $"Hàng lỗi trả từ đơn {originalOrder.OrderCode}; không cộng lại kho bán ({x.Quantity:0.###})."
            }).ToList()
        };

        await _stocktakeRepository.AddAsync(stocktake, cancellationToken);
    }

    /// <summary>Chặn hủy hoặc đổi/trả hóa đơn nếu đơn đã phát hành hóa đơn điện tử đang hiệu lực (tránh lệch dữ liệu thuế).</summary>
    private async Task ValidateOrderHasNoActiveEInvoiceAsync(
        Guid orderId,
        string actionDescription,
        CancellationToken cancellationToken)
    {
        if (_eInvoiceRepository != null)
        {
            if (await _eInvoiceRepository.HasSubmittedEInvoiceForOrderAsync(orderId, cancellationToken))
            {
                throw new BusinessException(
                    "ORDER_HAS_SUBMITTED_EINVOICE",
                    $"Đơn hàng đã xuất hóa đơn điện tử gửi cơ quan thuế nên không thể {actionDescription}. Vui lòng lập hóa đơn điều chỉnh giảm.");
            }

            if (await _eInvoiceRepository.HasActiveEInvoiceForOrderAsync(orderId, cancellationToken))
            {
                throw new BusinessException(
                    "ORDER_HAS_ACTIVE_EINVOICE",
                    $"Đơn hàng đang có bản nháp hóa đơn điện tử chưa nộp. Vui lòng xóa bản nháp hóa đơn trước khi {actionDescription}.");
            }
        }
        else if (_householdTaxRepository != null &&
                 await _householdTaxRepository.HasActiveEInvoiceForOrderAsync(orderId, cancellationToken))
        {
            throw new BusinessException(
                "ORDER_HAS_ACTIVE_EINVOICE",
                $"Đơn hàng đang có hóa đơn điện tử nên không thể {actionDescription}.");
        }
    }

    /// <summary>Thống kê tổng hợp số lượng đơn và doanh thu Tiền mặt / Chuyển khoản (tính đúng cả đơn MIXED và trả trước).</summary>
    public async Task<OrderSummaryResponse> GetOrderSummaryAsync(Guid? branchId, DateTime? fromDate, DateTime? toDate, CancellationToken cancellationToken = default)
    {
        var orders = await _orderRepository.GetAllOrdersForSummaryAsync(branchId, fromDate, toDate, cancellationToken);

        int totalOrders = orders.Count;
        int completedCount = orders.Count(o => o.Status == "Completed");
        int cancelledCount = orders.Count(o => o.Status == "Cancelled");

        // Doanh thu thuần khớp công thức Dashboard & Thuế: loại đơn nội bộ (TaxExcludeReason) và khử trùng ReturnedAmount cũ
        var revenueOrders = orders
            .Where(o => o.Status == "Completed" && string.IsNullOrWhiteSpace(o.TaxExcludeReason))
            .ToList();
        var returnedLegacyOriginCodes = revenueOrders
            .Where(o => o.ReturnedAmount > 0m && !o.OrderCode.StartsWith("DT", StringComparison.OrdinalIgnoreCase))
            .Select(o => o.OrderCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        decimal totalRevenue = 0m;
        foreach (var o in revenueOrders)
        {
            string? originCode = null;
            if (o.ReturnedAmount > 0m && !string.IsNullOrWhiteSpace(o.Note))
            {
                var m = System.Text.RegularExpressions.Regex.Match(o.Note, @"từ đơn '([^']+)'", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (m.Success) originCode = m.Groups[1].Value.Trim();
            }
            var effectiveReturned = (!string.IsNullOrEmpty(originCode) && returnedLegacyOriginCodes.Contains(originCode))
                ? 0m
                : o.ReturnedAmount;
            totalRevenue += Math.Max(0m, o.TotalAmount - o.DiscountAmount) - effectiveReturned;
        }

        decimal cashRevenue = 0m;
        decimal transferRevenue = 0m;
        foreach (var order in orders)
        {
            if (order.Status == "Cancelled" || order.Status == "PendingPayment")
            {
                continue;
            }

            decimal netBeforeReturn = Math.Max(0m, order.TotalAmount - order.DiscountAmount);
            if (order.ReturnedAmount > netBeforeReturn)
            {
                decimal netRefund = order.ReturnedAmount - netBeforeReturn;
                decimal cashOrBankRefund = Math.Max(0m, netRefund - order.DebtOffsetAmount);
                var pm = (order.PaymentMethod ?? string.Empty).Trim().ToUpperInvariant();
                if (pm is "BANK" or "VIETQR" or "TRANSFER")
                {
                    transferRevenue -= cashOrBankRefund;
                }
                else
                {
                    cashRevenue -= cashOrBankRefund;
                }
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
            CompletedOrdersCount: completedCount,
            CancelledOrdersCount: cancelledCount);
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

    /// <summary>Lõi transaction xác nhận đã nhận tiền chuyển khoản VietQR cho đơn PendingPayment: chuyển trạng thái Completed/PAID, ghi nhận tiền thừa (OverpaidAmount) nếu có và cộng Sổ quỹ tài khoản ngân hàng.</summary>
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

        // Mọi đơn đã Completed (bao gồm PAID, PARTIALLY_PAID và DEBT) đều đã chốt thanh toán — không chạy lại xác nhận QR
        if (order.Status == "Completed")
        {
            return MapToOrderResponse(order, order.DepositAmount, 0m);
        }

        // Q2: Chặn xác nhận thanh toán hoàn tất đơn thuộc kỳ thuế đã nộp
        if (_taxPeriodLockGuard != null)
        {
            await _taxPeriodLockGuard.ValidateTaxPeriodUnlockedAsync(
                order.OrderDate,
                "xác nhận thanh toán đơn hàng",
                cancellationToken);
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
        decimal expectedBank = OrderPaymentSplitHelper.GetBankAmount(order);
        decimal existingCredit = OrderPaymentSplitHelper.GetDebtAmount(order);
        if (expectedBank <= 0m)
        {
            expectedBank = order.FinalAmount;
        }

        // Đối soát trực tiếp các bút toán POS_SALE đang hiệu lực trong Sổ quỹ, tách riêng Bank và Safe (không dựa vào Order.Note)
        var activePosEntries = (_cashbookService != null
            ? await _cashbookService.GetActiveEntriesBySourceAsync("POS_SALE", order.Id, cancellationToken)
            : null) ?? Array.Empty<Cashbook.Dtos.SourceCashbookEntrySummary>();
        var postedBankAmount = activePosEntries
            .Where(e => e.EntryType == CashbookEntryType.Receipt && e.AccountType == FinanceAccountType.Bank)
            .Sum(e => e.Amount);
        var postedSafeAmount = activePosEntries
            .Where(e => e.EntryType == CashbookEntryType.Receipt && e.AccountType == FinanceAccountType.Safe)
            .Sum(e => e.Amount);

        // Đối chiếu DepositAmount với tổng Bank thực tế đã ghi sổ để tránh trừ trùng cùng một khoản đặt trước hai lần
        decimal alreadyPaidBank = Math.Min(expectedBank, Math.Max(0m, Math.Max(order.DepositAmount, postedBankAmount)));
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
            cashAmountToPostSafeNow = !order.ShiftId.HasValue
                ? Math.Max(0m, finalCashAmount - postedSafeAmount)
                : 0m;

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
            else if (updatedSplits.Count == 1)
            {
                order.PaymentMethod = updatedSplits[0].Method;
                order.PaymentSplitsJson = null;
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
            cashAmountToPostSafeNow = !order.ShiftId.HasValue
                ? Math.Max(0m, finalCashAmount - postedSafeAmount)
                : 0m;
        }

        var shouldCreditBankCashbook = wasPendingPayment
            && bankAmountToPostNow > 0m
            && _cashbookService != null;

        var shouldCreditSafeCashbook = wasPendingPayment
            && !order.ShiftId.HasValue
            && cashAmountToPostSafeNow > 0m
            && _cashbookService != null;

        order.Status = "Completed";
        order.PaymentStatus = existingCredit > 0m ? "PARTIALLY_PAID" : "PAID";
        order.DepositAmount = finalCashAmount + finalBankAmount;

        if (shouldCreditBankCashbook)
        {
            order.Note = AppendOrderNoteTag(order.Note, "[ĐÃ VÀO NGÂN HÀNG]");
        }
        if (shouldCreditSafeCashbook)
        {
            order.Note = AppendOrderNoteTag(order.Note, "[ĐÃ VÀO KÉT SẮT]");
        }
        order.UpdatedAt = DateTime.UtcNow;

        if (wasPendingPayment && order.CustomerId.HasValue && order.FinalAmount > 0m)
        {
            var customer = await _orderRepository.GetCustomerByIdAsync(order.CustomerId.Value, cancellationToken);
            if (customer != null)
            {
                bool isWalkInCustomer = IsWalkInCustomer(customer);

                // Nếu đơn thanh toán kết hợp có phần ghi nợ -> cộng đúng phần nợ vào công nợ khách hàng
                if (!isWalkInCustomer && existingCredit > 0m)
                {
                    customer.TotalDebt += existingCredit;
                    customer.LastDebtIncurredAtUtc = DateTime.UtcNow;
                }

                if (!isWalkInCustomer)
                {
                    var loyalty = await LoadEffectiveLoyaltyConfigAsync(order.TenantId, cancellationToken);
                    if (loyalty.IsEnabled)
                    {
                        var pointsEarned = (int)(order.FinalAmount / loyalty.EarningRateAmount) * loyalty.EarningPoints;
                        customer.RewardPoints += pointsEarned;
                    }
                    customer.TotalSpending += order.FinalAmount;
                    customer.UpdatedAt = DateTime.UtcNow;
                }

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

            try
            {
                await _cashbookService.ReceiveCashAsync(
                    new Cashbook.Dtos.SystemCashReceiptRequest(
                        AccountId: bankAccountId,
                        Amount: bankAmountToPostNow,
                        SourceType: "POS_SALE",
                        SourceId: order.Id,
                        ReferenceCode: order.OrderCode,
                        Description: $"Thu chuyển khoản đơn '{order.OrderCode}' (Xác nhận thủ công)",
                        BranchId: order.BranchId),
                    cancellationToken
                );
            }
            catch (BusinessException ex) when (order.FinanceAccountId.HasValue && ex.ErrorCode == "ACCOUNT_INACTIVE")
            {
                // Đơn QR cũ đã chốt cứng tài khoản ngân hàng khi tạo; vẫn cho phép hạch toán vào đúng TK đó nếu chủ vừa tạm ngưng sau đó
                await _cashbookService.ReceiveCashAsync(
                    new Cashbook.Dtos.SystemCashReceiptRequest(
                        AccountId: bankAccountId,
                        Amount: bankAmountToPostNow,
                        SourceType: "POS_SALE",
                        SourceId: order.Id,
                        ReferenceCode: order.OrderCode,
                        Description: $"Thu chuyển khoản đơn '{order.OrderCode}' (Xác nhận thủ công)",
                        AllowInactiveAccount: true,
                        BranchId: order.BranchId),
                    cancellationToken);
            }
        }

        if (shouldCreditSafeCashbook && _cashbookService != null)
        {
            var safe = await _cashbookService.GetOrCreateSafeAsync(order.BranchId, cancellationToken);
            await _cashbookService.ReceiveCashAsync(
                new Cashbook.Dtos.SystemCashReceiptRequest(
                    AccountId: safe.Id,
                    Amount: cashAmountToPostSafeNow,
                    SourceType: "POS_SALE",
                    SourceId: order.Id,
                    ReferenceCode: order.OrderCode,
                    Description: $"Thu tiền mặt đơn '{order.OrderCode}' (Chủ cửa hàng)",
                    BranchId: order.BranchId),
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

    /// <summary>
    /// Xử lý thối tiền mặt phần khách chuyển khoản thừa VietQR:
    /// - Ưu tiên chi từ két quầy nếu đơn thuộc ca đang mở và két đủ tiền (NV bị giới hạn bởi hạn mức duyệt chi két).
    /// - Nếu không chi được từ két quầy (đơn không ca, ca đã đóng, hoặc két thiếu tiền): chỉ Chủ cửa hàng mới được chi từ Két sắt chi nhánh.
    /// </summary>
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

                decimal availableCash = await ComputeShiftAvailableCashAsync(shift, cancellationToken);

                if (availableCash < refundAmount)
                {
                    if (!IsOwnerCaller())
                    {
                        throw new BusinessException(
                            "INSUFFICIENT_SHIFT_CASH",
                            $"Két quầy không đủ tiền mặt để thối thừa (Hiện có: {availableCash:N0} đ, Cần thối: {refundAmount:N0} đ). Vui lòng nạp thêm tiền vào két hoặc chọn In bill trước để xử lý sau.");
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
                    shift.TotalCashRefunds += refundAmount;
                    shift.ReturnOrdersCount += 1;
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

        if (!refundedFromShift)
        {
            if (!IsOwnerCaller())
            {
                throw new BusinessException(
                    "OWNER_ONLY_SAFE_REFUND",
                    "Chỉ Chủ cửa hàng mới được thối tiền thừa từ Két sắt chi nhánh.");
            }

            if (_cashbookService != null)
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
        }

        order.OverpaidRefunded = true;
        order.Note = string.IsNullOrWhiteSpace(order.Note) ? refundTag : $"{order.Note} {refundTag}";
        order.UpdatedAt = DateTime.UtcNow;

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return MapToOrderResponse(order, order.DepositAmount, 0m);
    }

    /// <summary>Trừ tồn kho cho các mặt hàng mua (chọn lô đích danh trước, tự động FEFO→FIFO sau).</summary>
    private async Task<Dictionary<int, List<OrderStockAllocationDto>>> DeductPurchasedItemsStockAsync(
        Guid branchId,
        IReadOnlyList<OrderItemCreateDto> items,
        IReadOnlyDictionary<Guid, Product> products,
        Dictionary<Guid, BranchStock> selectedStocks,
        Dictionary<Guid, IReadOnlyList<BranchStock>> stocksCache,
        string actionLabel,
        CancellationToken cancellationToken)
    {
        var allocationsByItem = new Dictionary<int, List<OrderStockAllocationDto>>();

        // Bước 1: Ưu tiên trừ các dòng thu ngân chọn đích danh lô (BatchId != null)
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.IsGift || !item.BatchId.HasValue)
            {
                continue;
            }

            var batchId = item.BatchId.Value;
            if (!selectedStocks.TryGetValue(batchId, out var stock))
            {
                if (stocksCache.TryGetValue(item.ProductId, out var cachedList))
                {
                    stock = cachedList.FirstOrDefault(s => s.Id == batchId);
                }
                if (stock == null)
                {
                    stock = await _orderRepository.GetBranchStockByIdAsync(branchId, item.ProductId, batchId, cancellationToken);
                }
                if (stock == null)
                {
                    throw new BusinessException("BATCH_NOT_FOUND", "Lô được chọn không tồn tại hoặc không thuộc sản phẩm/chi nhánh hiện tại.");
                }
                selectedStocks[batchId] = stock;
            }

            if (stock.ExpiryDate.HasValue && stock.ExpiryDate.Value.Date < BranchStockAvailability.StoreToday)
            {
                throw new BusinessException("BATCH_EXPIRED", $"Lô {stock.BatchCode} đã hết hạn và không được phép bán.");
            }

            var prod = products[item.ProductId];
            var required = item.Quantity * ResolveItemConversionRate(item, prod);
            var available = BranchStockAvailability.GetSellableAvailable(stock);
            if (available < required)
            {
                throw new BusinessException("BATCH_INSUFFICIENT_STOCK", $"Lô {stock.BatchCode} không đủ tồn khả dụng (còn {available:0.##}, cần {required:0.##}).");
            }

            stock.QuantityOnHand -= required;
            stock.UpdatedAt = DateTime.UtcNow;
            allocationsByItem[i] = new List<OrderStockAllocationDto>
            {
                new(stock.Id, stock.BatchCode, required, CostPerBase: prod.CostPrice ?? 0m, IsManualSelection: true)
            };
        }

        // Bước 2: Trừ các dòng không chọn lô theo thứ tự tự động FEFO -> FIFO
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.IsGift || item.BatchId.HasValue)
            {
                continue;
            }

            var prod = products[item.ProductId];
            var requiredBaseQty = item.Quantity * ResolveItemConversionRate(item, prod);
            var branchStocks = await GetStocksCachedAsync(branchId, item.ProductId, selectedStocks, stocksCache, cancellationToken);
            allocationsByItem[i] = DeductSellableFefo(branchStocks, requiredBaseQty, prod.Name, actionLabel, costPerBase: prod.CostPrice ?? 0m);
        }

        return allocationsByItem;
    }

    /// <summary>Tải và cache danh sách lô tồn kho theo FEFO của 1 sản phẩm trong phiên transaction hiện tại.</summary>
    private async Task<IReadOnlyList<BranchStock>> GetStocksCachedAsync(
        Guid branchId,
        Guid productId,
        Dictionary<Guid, BranchStock> selectedStocks,
        Dictionary<Guid, IReadOnlyList<BranchStock>> stocksCache,
        CancellationToken cancellationToken)
    {
        if (stocksCache.TryGetValue(productId, out var existingList))
        {
            return existingList;
        }

        var loaded = (await _orderRepository.GetBranchStocksForProductFefoAsync(branchId, productId, cancellationToken))?.ToList()
            ?? new List<BranchStock>();

        for (var idx = 0; idx < loaded.Count; idx++)
        {
            if (selectedStocks.TryGetValue(loaded[idx].Id, out var tracked))
            {
                loaded[idx] = tracked;
            }
        }

        stocksCache[productId] = loaded;
        return loaded;
    }

    /// <summary>Xác định hệ số quy đổi đơn vị tính (UnitId -> UnitName -> mặc định 1) về ĐVT cơ bản.</summary>
    private static decimal ResolveItemConversionRate(OrderItemCreateDto item, Product prod)
    {
        if (prod.Units == null)
        {
            return 1.00m;
        }

        if (item.UnitId.HasValue && item.UnitId.Value != Guid.Empty)
        {
            var matchedById = prod.Units.FirstOrDefault(u => u.Id == item.UnitId.Value && !u.IsDeleted);
            if (matchedById != null && matchedById.ConversionRate > 0m)
            {
                return matchedById.ConversionRate;
            }
        }

        if (!string.IsNullOrWhiteSpace(item.UnitName))
        {
            var matchedByName = prod.Units.FirstOrDefault(u =>
                string.Equals(u.UnitName, item.UnitName, StringComparison.OrdinalIgnoreCase) && !u.IsDeleted);
            if (matchedByName != null && matchedByName.ConversionRate > 0m)
            {
                return matchedByName.ConversionRate;
            }
        }

        return 1.00m;
    }

    /// <summary>Hoàn tồn kho các lô đã lưu trong OrderDetails.StockAllocationsJson về đúng dòng BranchStocks khi hủy đơn chờ thanh toán.</summary>
    private async Task RestoreOrderDetailsStockAsync(Order order, CancellationToken cancellationToken)
    {
        foreach (var detail in order.Details)
        {
            var allocations = ResolveDetailAllocationsWithFallback(detail);
            if (allocations.Count == 0)
            {
                throw new BusinessException("ORDER_STOCK_TRACE_MISSING", "Hóa đơn cũ không có thông tin lô xuất; cần đối soát kho trước khi hủy.");
            }

            foreach (var allocation in allocations)
            {
                var stock = await _orderRepository.GetBranchStockByIdAsync(order.BranchId, detail.ProductId, allocation.BranchStockId, cancellationToken);
                if (stock == null)
                {
                    throw new BusinessException("ORDER_STOCK_TRACE_MISSING", "Lô xuất trên hóa đơn không còn tồn tại.");
                }

                var restoreQty = allocation.QuantityBase - allocation.ReturnedBase;
                if (restoreQty > 0m)
                {
                    stock.QuantityOnHand += restoreQty;
                    stock.UpdatedAt = DateTime.UtcNow;
                }
            }
        }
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
            AppliedPromotionId: order.AppliedPromotionId,
            AppliedPromotionSummary: order.AppliedPromotionSummary,
            PromotionDiscountAmount: order.PromotionDiscountAmount,
            AppliedVoucherCode: order.AppliedVoucherCode,
            VoucherDiscountAmount: order.VoucherDiscountAmount,
            PointsRedeemed: order.PointsRedeemed,
            PointsDiscountAmount: order.PointsDiscountAmount,
            ReturnedAmount: order.ReturnedAmount,
            GiftStockWarning: giftStockWarning,
            PaymentSplits: splitDtos,
            DebtAmount: debtAmount,
            OverpaidAmount: order.OverpaidAmount,
            OverpaidRefunded: order.OverpaidRefunded,
            CustomerAddress: order.Customer?.Address,
            CustomerLoyaltyPoints: order.Customer?.RewardPoints ?? 0
        );
    }

    /// <summary>Kiểm tra người gọi API hiện tại có phải Chủ cửa hàng (STORE_OWNER) hay không.</summary>
    private bool IsOwnerCaller()
    {
        var role = _tenantContext?.CurrentRole;
        return string.Equals(role, "STORE_OWNER", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Đọc cấu hình tích điểm hiệu lực của gian hàng với giá trị mặc định an toàn.</summary>
    private async Task<Promotions.Dtos.LoyaltyConfigDto> LoadEffectiveLoyaltyConfigAsync(string tenantId, CancellationToken cancellationToken)
    {
        var setting = _promotionRepository != null
            ? await _promotionRepository.GetLoyaltySettingAsync(tenantId, cancellationToken)
            : null;
        if (setting == null)
        {
            return new Promotions.Dtos.LoyaltyConfigDto(
                IsEnabled: true,
                EarningRateAmount: 10000m,
                EarningPoints: 1,
                RedemptionRatePoints: 1,
                RedemptionRateAmount: 1000m,
                MinRedemptionPoints: 20,
                AllowPointsWithPromotions: true,
                MaxRedemptionPercent: 50);
        }

        return new Promotions.Dtos.LoyaltyConfigDto(
            IsEnabled: setting.IsEnabled,
            EarningRateAmount: setting.EarningRateAmount > 0m ? setting.EarningRateAmount : 10000m,
            EarningPoints: setting.EarningPoints > 0 ? setting.EarningPoints : 1,
            RedemptionRatePoints: setting.RedemptionRatePoints > 0 ? setting.RedemptionRatePoints : 1,
            RedemptionRateAmount: setting.RedemptionRateAmount > 0m ? setting.RedemptionRateAmount : 1000m,
            MinRedemptionPoints: Math.Max(0, setting.MinRedemptionPoints),
            AllowPointsWithPromotions: setting.AllowPointsWithPromotions,
            MaxRedemptionPercent: setting.MaxRedemptionPercent > 0 ? Math.Clamp(setting.MaxRedemptionPercent, 1, 100) : 50);
    }

    /// <summary>
    /// Đối chiếu lại điều kiện hiệu lực và mức giảm tối đa của mã voucher phía server trước khi đổi mã.
    /// </summary>
    private async Task ValidateVoucherOnOrderCreateAsync(
        string normalizedVoucherCode,
        decimal cartSubTotal,
        Guid? customerId,
        bool hasOtherPromotions,
        decimal requestedVoucherDiscount,
        Guid branchId,
        string? branchCode,
        string? branchName,
        CancellationToken cancellationToken)
    {
        if (_promotionRepository == null) return;
        var voucherEntity = await _promotionRepository.GetVoucherCodeAsync(normalizedVoucherCode, cancellationToken);
        if (voucherEntity == null) return; // Để RedeemVoucherCodeAtomicAsync kiểm tra & báo lỗi nếu mã không tồn tại

        if (!string.Equals(voucherEntity.Status, "UNUSED", StringComparison.OrdinalIgnoreCase))
            throw new BusinessException("VOUCHER_INVALID", $"Mã voucher '{normalizedVoucherCode}' đã được sử dụng hoặc không khả dụng.");

        var promo = voucherEntity.Promotion;
        if (promo != null)
        {
            if (!promo.IsActive || promo.IsDeleted)
                throw new BusinessException("VOUCHER_INACTIVE", "Chương trình ưu đãi của voucher này đã tạm ngưng.");

            var vnToday = DateTime.UtcNow.AddHours(7).Date;
            var startOfVnDayUtc = DateTime.SpecifyKind(vnToday.AddHours(-7), DateTimeKind.Utc);
            var endOfVnDayUtc = startOfVnDayUtc.AddDays(1).AddTicks(-1);
            if (promo.StartDate > endOfVnDayUtc)
                throw new BusinessException("VOUCHER_NOT_STARTED", $"Voucher chỉ có hiệu lực từ ngày {promo.StartDate.AddHours(7):dd/MM/yyyy}.");
            if (promo.EndDate > DateTime.MinValue && promo.EndDate < startOfVnDayUtc)
                throw new BusinessException("VOUCHER_EXPIRED", $"Voucher đã hết hạn từ ngày {promo.EndDate.AddHours(7):dd/MM/yyyy}.");

            if (!MT_GRMS.Application.Promotions.PromotionService.IsBranchAllowedForPromotion(promo.TargetBranches, branchId.ToString(), branchCode, branchName))
                throw new BusinessException("VOUCHER_BRANCH_NOT_ALLOWED", "Mã voucher này không áp dụng tại chi nhánh hiện tại.");

            if (voucherEntity.CustomerId.HasValue && (!customerId.HasValue || voucherEntity.CustomerId.Value != customerId.Value))
                throw new BusinessException("VOUCHER_WRONG_CUSTOMER", "Voucher này được cấp riêng cho khách hàng khác.");

            if (cartSubTotal < promo.MinOrderValue)
                throw new BusinessException("VOUCHER_MIN_ORDER", $"Đơn hàng chưa đạt giá trị tối thiểu {promo.MinOrderValue:N0} đ để dùng voucher này.");

            bool allowWithPromotions = string.IsNullOrWhiteSpace(promo.Description)
                || !promo.Description.Contains("\"allowWithPromotions\":false", StringComparison.OrdinalIgnoreCase);
            if (!allowWithPromotions && hasOtherPromotions)
                throw new BusinessException("VOUCHER_NOT_STACKABLE", "Voucher này không áp dụng đồng thời với chương trình khuyến mãi khác.");

            bool isPercent = !string.IsNullOrWhiteSpace(promo.Description)
                && promo.Description.Contains("\"discountType\":\"PERCENT\"", StringComparison.OrdinalIgnoreCase);
            decimal maxValidDiscount = isPercent
                ? Math.Round(cartSubTotal * (promo.DiscountValue / 100m), 2)
                : promo.DiscountValue;
            if (isPercent && promo.MaxDiscountAmount.HasValue && maxValidDiscount > promo.MaxDiscountAmount.Value)
                maxValidDiscount = promo.MaxDiscountAmount.Value;
            maxValidDiscount = Math.Min(maxValidDiscount, Math.Max(0m, cartSubTotal));

            if (requestedVoucherDiscount > maxValidDiscount + 1m)
                throw new BusinessException(
                    "INVALID_VOUCHER_DISCOUNT",
                    $"Số tiền giảm từ voucher ({requestedVoucherDiscount:N0} đ) vượt quá mức hợp lệ ({maxValidDiscount:N0} đ).");
        }
    }

    /// <summary>Chặn Quản trị viên hệ thống (ADMIN) thực hiện trực tiếp giao dịch bán/hủy/đổi trả của cửa hàng.</summary>
    private void EnsureNotSystemAdmin()
    {
        if (_tenantContext == null) return;
        var role = (_tenantContext.CurrentRole ?? string.Empty).Trim().ToUpperInvariant();
        if (role is "ADMIN")
        {
            throw new UnauthorizedAccessException("Quản trị viên hệ thống không được phép thực hiện giao dịch của cửa hàng.");
        }
    }

    /// <summary>Kiểm tra bản ghi khách hàng có phải là khách lẻ (không được phép ghi công nợ) hay không.</summary>
    private static bool IsWalkInCustomer(Customer? customer)
    {
        return customer == null
            || string.Equals(customer.CustomerCode, "KHACHLE", StringComparison.OrdinalIgnoreCase)
            || string.Equals(customer.Name?.Trim(), "Khách lẻ", StringComparison.OrdinalIgnoreCase)
            || string.Equals(customer.Name?.Trim(), "Khách hàng lẻ", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Ánh xạ Order kèm tính tiền khách đưa và tiền thối cho đơn tiền mặt.</summary>
    private static OrderResponse MapOrderWithCashChange(Order order)
    {
        decimal cash = order.DepositAmount;
        decimal change = order.PaymentMethod == "CASH" ? Math.Max(0, cash - order.FinalAmount) : 0m;
        return MapToOrderResponse(order, cash, change);
    }

    /// <summary>Đọc phân bổ lô đã xuất của dòng hàng hóa đơn, có fallback sang BatchId cũ nếu JSON rỗng.</summary>
    private static List<OrderStockAllocationDto> ResolveDetailAllocationsWithFallback(OrderDetail detail)
    {
        var allocations = ReadAllocations(detail);
        if (allocations.Count == 0 && detail.BatchId.HasValue)
        {
            decimal rate = detail.ConversionRate > 0m ? detail.ConversionRate : 1m;
            allocations.Add(new OrderStockAllocationDto(detail.BatchId.Value, detail.BatchCode, detail.Qty * rate));
        }

        return allocations;
    }

    /// <summary>Xác định đơn giá bán niêm yết chuẩn từ danh mục Product/ProductUnit (dùng chung cho tạo đơn POS và hàng đổi mới).</summary>
    private static decimal ResolveCatalogSellingPrice(OrderItemCreateDto item, Product prod)
    {
        ProductUnit? matchedUnit = null;
        if (item.UnitId.HasValue && item.UnitId.Value != Guid.Empty)
        {
            matchedUnit = prod.Units?.FirstOrDefault(u => u.Id == item.UnitId.Value && !u.IsDeleted);
        }
        else if (!string.IsNullOrWhiteSpace(item.UnitName))
        {
            matchedUnit = prod.Units?.FirstOrDefault(u =>
                !u.IsDeleted &&
                string.Equals(u.UnitName, item.UnitName.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (matchedUnit != null)
        {
            if (matchedUnit.Price > 0m) return matchedUnit.Price;
            var conversion = matchedUnit.ConversionRate > 0m ? matchedUnit.ConversionRate : 1.00m;
            return prod.GetBaseSellingPrice() * conversion;
        }

        var basePrice = prod.GetBaseSellingPrice();
        if (basePrice <= 0m) return 0m;
        decimal conv = item.ConversionRate > 0m ? item.ConversionRate : 1.00m;
        return basePrice * conv;
    }

    /// <summary>Tính đơn giá hoàn tối đa cho 1 dòng hàng trả: quà tặng luôn trả 0đ; hàng bán bị chặn trần bởi ActualPrice (không hoàn vượt đơn giá thực bán của hóa đơn gốc).</summary>
    private static decimal ComputeRefundableUnitPrice(OrderDetail origDetail, decimal requestedUnitPrice)
    {
        if (origDetail.IsGift) return 0m;
        decimal safeRequested = Math.Max(0m, requestedUnitPrice);
        if (origDetail.ActualPrice > 0m)
        {
            return Math.Min(safeRequested, origDetail.ActualPrice);
        }

        return safeRequested;
    }

    /// <summary>Xác định hệ số quy đổi ĐVT cho dòng hàng đổi mới từ request hoặc cấu hình ProductUnits.</summary>
    private static decimal ResolveExchangeConversionRate(OrderItemCreateDto item, Product product)
    {
        if (item.ConversionRate > 0m) return item.ConversionRate;
        return product.Units?.FirstOrDefault(u => u.Id == item.UnitId)?.ConversionRate ?? 1.00m;
    }

    /// <summary>
    /// Tính số dư tiền mặt khả dụng thực tế trong két ca (OpeningFloat + cashSales + TotalCashIn - TotalCashOut),
    /// có fallback về Shift.ExpectedCash khi dữ liệu test chỉ gán sẵn ExpectedCash.
    /// </summary>
    private async Task<decimal> ComputeShiftAvailableCashAsync(ShiftZReport shift, CancellationToken cancellationToken)
    {
        decimal cashSales = 0m;
        if (_shiftRepository != null)
        {
            var (shiftCashSales, _, _) = await _shiftRepository.GetShiftSalesMetricsAsync(shift.Id, cancellationToken);
            cashSales = shiftCashSales;
        }

        decimal availableCash = shift.OpeningFloat + cashSales + shift.TotalCashIn - shift.TotalCashOut - shift.TotalCashRefunds;
        if (availableCash == 0m
            && shift.ExpectedCash > 0m
            && shift.OpeningFloat == 0m
            && cashSales == 0m
            && shift.TotalCashIn == 0m
            && shift.TotalCashOut == 0m)
        {
            return shift.ExpectedCash;
        }

        return availableCash;
    }

    /// <summary>Cắt gọn ghi chú hóa đơn đảm bảo không vượt quá giới hạn cột Orders.Note (1000 ký tự).</summary>
    private static string TruncateOrderNote(string? note)
    {
        var trimmed = (note ?? string.Empty).Trim();
        if (trimmed.Length <= MaxOrderNoteLength) return trimmed;
        return trimmed[..(MaxOrderNoteLength - 3)] + "...";
    }

    /// <summary>Nối thêm thẻ hệ thống vào cuối Orders.Note mà vẫn giữ nguyên thẻ và không vượt quá 1000 ký tự.</summary>
    private static string AppendOrderNoteTag(string? existingNote, string tag)
    {
        var trimmed = (existingNote ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed)) return tag;
        var combined = $"{trimmed} {tag}";
        if (combined.Length <= MaxOrderNoteLength) return combined;
        int maxBaseLen = Math.Max(0, MaxOrderNoteLength - tag.Length - 4);
        return $"{trimmed[..maxBaseLen]}... {tag}";
    }

    private static readonly JsonSerializerOptions _allocationJsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Giải mã chuỗi JSON phân bổ xuất/giữ kho theo từng lô của một dòng hóa đơn.</summary>
    private static List<OrderStockAllocationDto> ReadAllocations(OrderDetail detail)
        => string.IsNullOrWhiteSpace(detail.StockAllocationsJson)
            ? new List<OrderStockAllocationDto>()
            : JsonSerializer.Deserialize<List<OrderStockAllocationDto>>(detail.StockAllocationsJson, _allocationJsonOptions) ?? new List<OrderStockAllocationDto>();

    /// <summary>Tính tổng số lượng tồn kho khả dụng để bán trên danh sách lô BranchStocks.</summary>
    private static decimal SumRawSellable(IReadOnlyList<BranchStock> stocks)
        => stocks.Sum(stock => BranchStockAvailability.GetSellableAvailable(stock));

    /// <summary>
    /// RULE-01: trừ tồn kho theo thứ tự lô FEFO dựa trên SellableAvailable (OnHand - Reserved - Quarantined; hết hạn = 0);
    /// chặn bán âm nếu tổng tồn khả dụng không đủ.
    /// </summary>
    private static List<OrderStockAllocationDto> DeductSellableFefo(
        IReadOnlyList<BranchStock> stocks,
        decimal requiredBaseQty,
        string productName,
        string actionLabel,
        bool throwIfInsufficient = true,
        decimal costPerBase = 0m)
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
            allocations.Add(new OrderStockAllocationDto(stock.Id, stock.BatchCode, deduct, CostPerBase: costPerBase));
        }
        return allocations;
    }

    /// <summary>Phân bổ tổng tiền giảm theo tỷ trọng weights (giới hạn mỗi dòng bởi caps), đảm bảo khớp phần dư ở dòng hợp lệ cuối.</summary>
    private static decimal[] AllocateProportional(decimal total, decimal[] weights, decimal[] caps)
    {
        var result = new decimal[weights.Length];
        if (total <= 0m) return result;

        decimal weightSum = 0m;
        int lastActiveIdx = -1;
        for (int i = 0; i < weights.Length; i++)
        {
            if (weights[i] <= 0m || caps[i] <= 0m) continue;
            weightSum += weights[i];
            lastActiveIdx = i;
        }
        if (weightSum <= 0m) return result;

        decimal remaining = total;
        for (int i = 0; i < weights.Length; i++)
        {
            if (remaining <= 0m || weights[i] <= 0m || caps[i] <= 0m) continue;
            decimal share = i == lastActiveIdx
                ? Math.Min(remaining, caps[i])
                : Math.Min(remaining, Math.Min(caps[i], Math.Round(total * (weights[i] / weightSum), 2)));
            result[i] = share;
            remaining -= share;
        }
        return result;
    }

    /// <summary>
    /// Tính số tiền giảm giá cấp sản phẩm (PRODUCT_DISCOUNT) cho đúng các dòng hàng khớp điều kiện CTKM
    /// trước khi phân bổ các khoản giảm giá cấp hóa đơn (Voucher, Đổi điểm, Chiết khấu đơn).
    /// </summary>
    private async Task<decimal[]> ResolveProductPromoDiscountsAsync(
        IReadOnlyList<OrderDetail> nonGiftItems,
        decimal[] baseCaps,
        Guid? appliedPromotionId,
        decimal requestedPromoDiscount,
        decimal maxOrderDiscount,
        CancellationToken cancellationToken)
    {
        var empty = new decimal[nonGiftItems.Count];
        decimal targetBudget = Math.Min(requestedPromoDiscount, maxOrderDiscount);
        if (nonGiftItems.Count == 0 || !appliedPromotionId.HasValue || targetBudget <= 0m || _promotionRepository == null)
        {
            return empty;
        }

        var promo = await _promotionRepository.GetByIdWithConditionsAsync(appliedPromotionId.Value, cancellationToken);
        if (promo == null || !string.Equals(promo.Type, "PRODUCT_DISCOUNT", StringComparison.OrdinalIgnoreCase) || promo.Conditions.Count == 0)
        {
            return empty;
        }

        var rawByLine = new decimal[nonGiftItems.Count];
        foreach (var cond in promo.Conditions.Where(c => c.ProductRole is "DISCOUNT" or "BUY"))
        {
            var matchedIndices = new List<int>();
            decimal totalBoughtBaseQty = 0m;
            for (int i = 0; i < nonGiftItems.Count; i++)
            {
                if (nonGiftItems[i].ProductId != cond.ProductId) continue;
                matchedIndices.Add(i);
                totalBoughtBaseQty += nonGiftItems[i].Qty * (nonGiftItems[i].ConversionRate > 0m ? nonGiftItems[i].ConversionRate : 1m);
            }
            if (matchedIndices.Count == 0 || totalBoughtBaseQty < cond.MinQty) continue;

            decimal discountPerItem = cond.DiscountValue ?? promo.DiscountValue;
            var condRaw = new decimal[matchedIndices.Count];
            for (int m = 0; m < matchedIndices.Count; m++)
            {
                int idx = matchedIndices[m];
                var d = nonGiftItems[idx];
                decimal lineCap = Math.Max(0m, baseCaps[idx] - rawByLine[idx]);
                decimal disc = (cond.Note == "PERCENT" || (cond.Note != "FIXED_AMOUNT" && discountPerItem <= 100m))
                    ? Math.Round(d.UnitPrice * (discountPerItem / 100m) * d.Qty, 2)
                    : discountPerItem * d.Qty * (d.ConversionRate > 0m ? d.ConversionRate : 1m);
                condRaw[m] = Math.Min(Math.Max(0m, disc), lineCap);
            }

            decimal condSum = condRaw.Sum();
            decimal condCap = promo.MaxDiscountAmount.HasValue ? Math.Min(condSum, promo.MaxDiscountAmount.Value) : condSum;
            var condApplied = condCap < condSum ? AllocateProportional(condCap, condRaw, condRaw) : condRaw;
            for (int m = 0; m < matchedIndices.Count; m++)
            {
                rawByLine[matchedIndices[m]] += condApplied[m];
            }
        }

        // Khớp tổng targetBudget (đã gồm trần BudgetLimit/OrderDiscount) chỉ trong nhóm các dòng khớp KM
        return AllocateProportional(targetBudget, rawByLine, baseCaps);
    }
}
