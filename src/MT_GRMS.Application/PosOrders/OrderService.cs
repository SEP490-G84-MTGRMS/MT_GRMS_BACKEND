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
    private readonly Notifications.INotificationService? _notificationService;
    private readonly Notifications.NotificationOutbox? _notificationOutbox;
    private readonly IStocktakeRepository? _stocktakeRepository;
    private readonly Tax.TaxPolicy _taxPolicy;

    private static readonly Guid DefaultTillId = Guid.Parse("01a19664-6210-7b12-a9eb-6fa16ca5b9db");
    private static readonly Guid DefaultBankId = Guid.Parse("01a19664-6741-7f3d-9be7-cb4c7b876559");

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
        _notificationService = notificationService;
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

    public OrderService(
        IOrderRepository orderRepository,
        IUnitOfWork unitOfWork,
        IThermalPrintService thermalPrintService,
        IValidator<OrderCreateRequest>? validator)
        : this(orderRepository, unitOfWork, thermalPrintService, null, validator, null, null, null, null, null, null)
    {
    }

    public async Task<OrderResponse> CreateOrderAsync(OrderCreateRequest request, CancellationToken cancellationToken = default)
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

        // 3. Tải danh mục sản phẩm tương ứng và cấu hình giá chi nhánh (BranchProducts)
        var productIds = request.Items.Select(i => i.ProductId).Distinct();
        var products = await _orderRepository.GetProductsByIdsAsync(productIds, cancellationToken);
        var branchProducts = await _orderRepository.GetBranchProductsByProductIdsAsync(branchId, productIds, cancellationToken);

        foreach (var item in request.Items)
        {
            if (!products.TryGetValue(item.ProductId, out _))
            {
                throw new InvalidOperationException($"Sản phẩm với ID '{item.ProductId}' không tồn tại.");
            }
        }

        // REQ-BRANCH-SCOPE-02: Chặn sản phẩm bán không thuộc danh mục Active của chi nhánh
        foreach (var item in request.Items.Where(i => !i.IsGift))
        {
            var prod = products[item.ProductId];
            if (!branchProducts.TryGetValue(item.ProductId, out var bp) ||
                !string.Equals(bp.Status, "Active", StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessException("PRODUCT_NOT_IN_BRANCH", $"Sản phẩm '{prod.Name}' chưa được kích hoạt hoặc không thuộc danh mục bán của chi nhánh.");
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
        var soldPackagesByItem = new Dictionary<int, Package>();
        // Kg khay đã đánh dấu SOLD trong đơn này (chưa SaveChanges) — trừ khỏi trọng số active khi check invariant.
        var soldPackageWeightInTxn = new Dictionary<Guid, decimal>();
        var packageWeightsByProduct = new Dictionary<Guid, Dictionary<Guid, decimal>>();
        for (var itemIndex = 0; itemIndex < request.Items.Count; itemIndex++)
        {
            var item = request.Items[itemIndex];
            if (!item.PackageId.HasValue) continue;
            if (item.IsGift || item.Quantity != 1m)
                throw new BusinessException("PACKAGE_QUANTITY", "Mỗi khay phải là một dòng bán với số lượng 1.");

            var package = await _orderRepository.GetPackageForSaleAsync(branchId, item.ProductId, item.PackageId.Value, cancellationToken)
                ?? throw new BusinessException("PACKAGE_NOT_FOUND", "Khay không thuộc sản phẩm/chi nhánh hiện tại.");
            if (package.Status != "AVAILABLE" || package.NetWeight <= 0m)
                throw new BusinessException("PACKAGE_NOT_AVAILABLE", "Khay đã bán, cách ly hoặc không còn khả dụng.");
            if (package.ExpiryDate?.Date < BranchStockAvailability.StoreToday)
                throw new BusinessException("PACKAGE_EXPIRED", "Khay đã hết hạn sử dụng.");
            if (item.BatchId.HasValue && item.BatchId.Value != package.BranchStockId)
                throw new BusinessException("PACKAGE_BATCH_MISMATCH", "Khay không thuộc lô đã chọn.");

            if (!selectedStocks.TryGetValue(package.BranchStockId, out var stock))
            {
                stock = await _orderRepository.GetBranchStockByIdAsync(branchId, item.ProductId, package.BranchStockId, cancellationToken)
                    ?? throw new BusinessException("PACKAGE_BATCH_NOT_FOUND", "Lô của khay không còn tồn tại.");
                selectedStocks[stock.Id] = stock;
            }

            if (stock.ExpiryDate.HasValue && stock.ExpiryDate.Value.Date < BranchStockAvailability.StoreToday)
                throw new BusinessException("PACKAGE_BATCH_EXPIRED", "Lô gốc của khay đã hết hạn sử dụng.");

            if (!packageWeightsByProduct.TryGetValue(item.ProductId, out var packageWeights))
            {
                packageWeights = await _orderRepository.GetActivePackageWeightsAsync(branchId, item.ProductId, cancellationToken)
                    ?? new Dictionary<Guid, decimal>();
                packageWeightsByProduct[item.ProductId] = packageWeights;
            }

            // Active packaged còn lại sau các khay đã bán trong cùng đơn (DB vẫn thấy AVAILABLE).
            var dbPackaged = packageWeights.GetValueOrDefault(stock.Id);
            var remainingPackaged = Math.Max(0m, dbPackaged - soldPackageWeightInTxn.GetValueOrDefault(stock.Id));
            if (!BranchStockAvailability.MeetsPackageInvariant(stock.QuantityOnHand, remainingPackaged))
            {
                throw new BusinessException(
                    "PACKAGE_STOCK_INVARIANT",
                    $"Sổ tồn không còn đủ để giao khay '{package.InternalCode}' (tồn {stock.QuantityOnHand:0.###} kg, khay đang giữ {remainingPackaged:0.###} kg).");
            }

            stock.QuantityOnHand -= package.NetWeight;
            stock.UpdatedAt = DateTime.UtcNow;
            package.Status = "SOLD";
            package.SoldAt = DateTime.UtcNow;
            soldPackagesByItem[itemIndex] = package;
            soldPackageWeightInTxn[stock.Id] = soldPackageWeightInTxn.GetValueOrDefault(stock.Id) + package.NetWeight;
            allocationsByItem[itemIndex] = new List<OrderStockAllocationDto> { new(stock.Id, stock.BatchCode, package.NetWeight, CostPerBase: stock.LandedCostPerUnit) };
        }
        for (var itemIndex = 0; itemIndex < request.Items.Count; itemIndex++)
        {
            var item = request.Items[itemIndex];
            if (item.IsGift || item.PackageId.HasValue || !item.BatchId.HasValue) continue;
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
            var packageWeights = await _orderRepository.GetActivePackageWeightsAsync(branchId, item.ProductId, cancellationToken) ?? new Dictionary<Guid, decimal>();
            var available = BranchStockAvailability.GetSellableAvailable(selectedStock, packagedWeight: packageWeights.GetValueOrDefault(selectedStock.Id));
            if (available < required)
                throw new BusinessException("BATCH_INSUFFICIENT_STOCK", $"Lô {selectedStock.BatchCode} không đủ tồn khả dụng (còn {available:0.##}, cần {required:0.##}).");

            selectedStock.QuantityOnHand -= required;
            selectedStock.UpdatedAt = DateTime.UtcNow;
            allocationsByItem[itemIndex] = new List<OrderStockAllocationDto> { new(selectedStock.Id, selectedStock.BatchCode, required, CostPerBase: selectedStock.LandedCostPerUnit, IsManualSelection: true) };
        }

        for (var itemIndex = 0; itemIndex < request.Items.Count; itemIndex++)
        {
            var item = request.Items[itemIndex];
            if (item.IsGift || item.BatchId.HasValue || item.PackageId.HasValue) continue;
            var pId = item.ProductId;
            var requiredBaseQty = item.Quantity * GetConversionRate(item);
            var prod = products[pId];

            var branchStocks = await GetStocksCachedAsync(pId);
            var packageWeights = await _orderRepository.GetActivePackageWeightsAsync(branchId, pId, cancellationToken) ?? new Dictionary<Guid, decimal>();
            allocationsByItem[itemIndex] = DeductSellableFefo(branchStocks, requiredBaseQty, prod.Name, "bán", packageWeights);
        }

        // 5. Tính toán chi tiết đơn hàng (Phân giải giá BranchProduct & xử lý dòng quà tặng IsGift = 0đ) (REQ-POS-09, REQ-POS-10, REQ-ORD-BOGO-02)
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
            branchProducts.TryGetValue(item.ProductId, out var bp);

            decimal resolvedUnitPrice;
            if (item.UnitId.HasValue && item.UnitId.Value != Guid.Empty)
            {
                var matchedUnit = prod.Units?.FirstOrDefault(u => u.Id == item.UnitId.Value && !u.IsDeleted);
                var unitOverride = bp?.UnitPriceOverrides?.FirstOrDefault(o => o.ProductUnitId == item.UnitId.Value && !o.IsDeleted);
                if (unitOverride != null && unitOverride.SellingPriceOverride > 0)
                {
                    resolvedUnitPrice = unitOverride.SellingPriceOverride;
                }
                else if (matchedUnit != null && matchedUnit.Price > 0)
                {
                    resolvedUnitPrice = matchedUnit.Price;
                }
                else
                {
                    var baseSelling = (bp?.SellingPriceOverride > 0) ? bp.SellingPriceOverride.Value : prod.SellingPrice;
                    var conversion = matchedUnit?.ConversionRate > 0 ? matchedUnit.ConversionRate : 1.00m;
                    resolvedUnitPrice = baseSelling * conversion;
                }
            }
            else
            {
                resolvedUnitPrice = (bp?.SellingPriceOverride > 0) ? bp.SellingPriceOverride.Value : prod.SellingPrice;
            }

            if (item.IsGift)
            {
                var hasActiveBp = bp != null && string.Equals(bp.Status, "Active", StringComparison.OrdinalIgnoreCase);
                if (!hasActiveBp)
                {
                    giftWarnings.Add($"Quà tặng '{prod.Name}' chưa được kích hoạt tại chi nhánh nên tạm thời không áp dụng");
                    continue;
                }

                var rate = GetConversionRate(item);
                var giftStocks = await GetStocksCachedAsync(item.ProductId);
                var giftPackageWeights = await _orderRepository.GetActivePackageWeightsAsync(branchId, item.ProductId, cancellationToken) ?? new Dictionary<Guid, decimal>();
                var remainingBaseStock = SumRawSellable(giftStocks, giftPackageWeights);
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

                var giftAllocations = DeductSellableFefo(giftStocks, actualGiftQty * rate, prod.Name, "xuất quà", giftPackageWeights, throwIfInsufficient: false);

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
                    CostPriceAtSale = CalculateAllocatedUnitCost(giftAllocations, prod.CostPrice, giftConvRate),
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
                effectiveUnitPrice = (item.UnitPrice > 0 && item.UnitPrice != prod.SellingPrice) ? item.UnitPrice : resolvedUnitPrice;
            }
            else if (bp?.SellingPriceOverride > 0 && (item.UnitPrice <= 0 || item.UnitPrice == prod.SellingPrice))
            {
                effectiveUnitPrice = bp.SellingPriceOverride.Value;
            }
            else
            {
                effectiveUnitPrice = item.UnitPrice > 0 ? item.UnitPrice : resolvedUnitPrice;
            }

            if (soldPackagesByItem.TryGetValue(itemIndex, out var soldPackage))
                effectiveUnitPrice = soldPackage.SellingPrice;
            decimal lineTotal = item.Quantity * effectiveUnitPrice;
            var lineAllocations = allocationsByItem[itemIndex];
            var allocatedStocks = lineAllocations.Select(a => selectedStocks.GetValueOrDefault(a.BranchStockId)
                ?? stocksCache.GetValueOrDefault(item.ProductId)?.FirstOrDefault(s => s.Id == a.BranchStockId)).ToList();
            var allocatedBase = lineAllocations.Sum(a => a.QuantityBase);
            var pricingUtcNow = DateTime.UtcNow;
            decimal fefoDiscount = soldPackage != null || allocatedBase <= 0m ? 0m : Math.Round(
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

            var itemConvRate = soldPackage?.NetWeight ?? GetConversionRate(item);
            var itemUnitName = !string.IsNullOrWhiteSpace(item.UnitName)
                ? item.UnitName
                : soldPackage != null ? "Khay"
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
                CostPriceAtSale = (allocatedBase > 0m ? lineAllocations.Select((a, i) => a.QuantityBase
                    * (allocatedStocks[i]?.LandedCostPerUnit > 0m ? allocatedStocks[i]!.LandedCostPerUnit : (prod.CostPrice ?? 0m))).Sum() / allocatedBase
                    : (prod.CostPrice ?? 0m)) * itemConvRate,
                BatchId = lineAllocations.Count == 1 ? lineAllocations[0].BranchStockId : null,
                BatchCode = lineAllocations.Count == 1 ? lineAllocations[0].BatchCode : null,
                BatchExpiryDate = lineAllocations.Count == 1 ? allocatedStocks[0]?.ExpiryDate : null,
                PackageId = soldPackage?.Id,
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
            if (soldPackage != null)
                soldPackage.SoldOrderDetailId = detail.Id;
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

        // 6. Xử lý phương thức thanh toán & Bán nợ
        string paymentMethodUpper = string.IsNullOrWhiteSpace(request.PaymentMethod) ? "CASH" : request.PaymentMethod.Trim().ToUpperInvariant();
        decimal cashTendered = request.CashTendered ?? finalAmount;
        decimal changeAmount = 0m;
        string paymentStatus = "PAID";

        bool isWalkIn = customer == null
            || string.Equals(customer.CustomerCode, "KHACHLE", StringComparison.OrdinalIgnoreCase)
            || string.Equals(customer.Name?.Trim(), "Khách lẻ", StringComparison.OrdinalIgnoreCase)
            || string.Equals(customer.Name?.Trim(), "Khách hàng lẻ", StringComparison.OrdinalIgnoreCase);

        if (paymentMethodUpper == "CREDIT" || paymentMethodUpper == "DEBT")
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
                throw new UnauthorizedAccessException("Chỉ Chủ cửa hàng mới có quyền bán nợ / ghi nợ đơn hàng.");

            paymentStatus = "DEBT";
            cashTendered = 0m;
            changeAmount = 0m;
            customer.TotalDebt += finalAmount;
            customer.LastDebtIncurredAtUtc = DateTime.UtcNow;
            customer.UpdatedAt = DateTime.UtcNow;
        }
        else if (paymentMethodUpper == "CASH")
        {
            if (cashTendered < finalAmount)
            {
                throw new InvalidOperationException($"Tiền khách đưa ({cashTendered:#,##0} đ) không đủ để thanh toán tổng tiền ({finalAmount:#,##0} đ).");
            }
            changeAmount = cashTendered - finalAmount;
            paymentStatus = "PAID";
        }
        else
        {
            // VIETQR / BANK_TRANSFER / BANK / CARD
            cashTendered = finalAmount;
            changeAmount = 0m;
            paymentStatus = request.IsPendingPayment ? "PENDING_PAYMENT" : "PAID";
        }

        if (request.IsPendingPayment && paymentMethodUpper != "CREDIT" && paymentMethodUpper != "DEBT")
        {
            paymentStatus = "PENDING_PAYMENT";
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
        var orderBusinessDate = await ResolveBusinessDateAsync(branchId, activeShift, cancellationToken);
        if (_shiftRepository != null && await _shiftRepository.IsBusinessDayClosedAsync(branchId, orderBusinessDate, cancellationToken))
        {
            throw new BusinessException(
                "BUSINESS_DAY_CLOSED",
                $"Ngày nghiệp vụ {orderBusinessDate:dd/MM/yyyy} đã khóa sổ cuối ngày. Không thể tạo hóa đơn mới.");
        }
        var requiresBankAccount = request.IsPendingPayment && paymentMethodUpper is "VIETQR" or "TRANSFER" or "BANK";
        if (requiresBankAccount && !branch.CurrentBankFinanceAccountId.HasValue)
            throw new BusinessException("BANK_ACCOUNT_NOT_CONFIGURED", "Chi nhánh chưa chọn tài khoản ngân hàng nhận chuyển khoản.");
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
            DepositAmount = request.IsPendingPayment ? 0m : ((paymentMethodUpper == "CASH") ? cashTendered : (paymentMethodUpper == "CREDIT" ? 0m : finalAmount)),
            PaymentMethod = paymentMethodUpper,
            PaymentStatus = paymentStatus,
            Status = request.IsPendingPayment ? "PendingPayment" : "Completed",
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
        foreach (var package in soldPackagesByItem.Values)
            package.SoldOrderId = order.Id;

        // Tự động cộng tiền mặt vào Két sắt chi nhánh nếu Chủ cửa hàng bán trực tiếp không mở ca (Realtime cash into safe)
        bool isShiftlessOwnerCash = !shiftId.HasValue && string.Equals(paymentMethodUpper, "CASH", StringComparison.OrdinalIgnoreCase) && finalAmount > 0m && !request.IsPendingPayment;
        if (isShiftlessOwnerCash)
        {
            order.Note = string.IsNullOrWhiteSpace(order.Note) ? "[ĐÃ VÀO KÉT SẮT]" : $"{order.Note} [ĐÃ VÀO KÉT SẮT]";
        }

        await _orderRepository.AddAsync(order, cancellationToken);
        if (paymentStatus == "DEBT" && customer != null && _notificationOutbox != null)
            await _notificationOutbox.EnqueueDebtThresholdAsync(customer, order.Id, finalAmount, cancellationToken);

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (isShiftlessOwnerCash && _cashbookService != null)
        {
            var safe = await _cashbookService.GetOrCreateSafeAsync(branchId, cancellationToken);
            await _cashbookService.ReceiveCashAsync(
                safe.Id,
                FinanceAccountType.Safe,
                finalAmount,
                "POS_SALE",
                order.Id,
                order.OrderCode,
                $"Thu tiền mặt đơn bán lẻ '{order.OrderCode}' (Chủ cửa hàng)",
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

    public async Task<OrderResponse?> GetOrderByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var order = await _orderRepository.GetOrderWithDetailsAsync(id, cancellationToken);
        if (order == null) return null;

        decimal cash = order.DepositAmount;
        decimal change = order.PaymentMethod == "CASH" ? Math.Max(0, cash - order.FinalAmount) : 0m;
        return MapToOrderResponse(order, cash, change);
    }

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

    public async Task<OrderResponse> CreatePreOrderAsync(PreOrderCreateRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null)
        {
            throw new ValidationException("Dữ liệu đơn đặt trước không được để trống.");
        }

        if (!string.IsNullOrWhiteSpace(request.VoucherCode))
        {
            throw new ValidationException("Đơn đặt trước không hỗ trợ áp dụng mã giảm giá (Voucher) dùng 1 lần.");
        }

        if (request.BranchId == Guid.Empty)
        {
            throw new InvalidOperationException("Chi nhánh (BranchId) không được để trống.");
        }

        if (request.Items == null || request.Items.Count == 0)
        {
            throw new ValidationException("Đơn đặt trước phải có ít nhất một mặt hàng.");
        }

        if (!request.Items.Any(i => !i.IsGift))
        {
            throw new ValidationException("Đơn đặt trước phải có ít nhất một mặt hàng mua (không phải quà tặng).");
        }

        if (request.CustomerId == Guid.Empty)
        {
            throw new InvalidOperationException("Đơn đặt trước bắt buộc phải có thông tin khách hàng định danh.");
        }

        if (_tenantContext != null)
        {
            var role = (_tenantContext.CurrentRole ?? string.Empty).Trim().ToUpperInvariant();
            if (role is "ADMIN")
            {
                throw new UnauthorizedAccessException("Quản trị viên hệ thống không được phép thực hiện giao dịch của cửa hàng.");
            }
        }

        if (request.BranchId == Guid.Empty)
        {
            throw new ValidationException("Chi nhánh (BranchId) là bắt buộc.");
        }

        if (_tenantContext != null)
        {
            var role = (_tenantContext.CurrentRole ?? string.Empty).Trim().ToUpperInvariant();
            if (role is "STAFF" or "EMPLOYEE" or "CASHIER")
            {
                if (!_tenantContext.CurrentBranchId.HasValue || _tenantContext.CurrentBranchId.Value == Guid.Empty ||
                    _tenantContext.CurrentBranchId.Value != request.BranchId)
                {
                    throw new UnauthorizedAccessException("Không có quyền thao tác tại chi nhánh khác.");
                }
            }
        }

        if (request.ExpectedPickupDate == default ||
            (request.ExpectedPickupDate.Kind == DateTimeKind.Utc && request.ExpectedPickupDate <= DateTime.UtcNow.AddMinutes(-1)) ||
            (request.ExpectedPickupDate.Kind == DateTimeKind.Local && request.ExpectedPickupDate.ToUniversalTime() <= DateTime.UtcNow.AddMinutes(-1)) ||
            (request.ExpectedPickupDate.Kind == DateTimeKind.Unspecified && request.ExpectedPickupDate <= DateTime.UtcNow.AddHours(-14)))
        {
            throw new InvalidOperationException("Thời gian hẹn nhận hàng phải sau thời điểm hiện tại.");
        }

        if (string.IsNullOrWhiteSpace(request.PaymentMethod))
        {
            throw new InvalidOperationException("Phương thức thu cọc không được để trống.");
        }

        string preOrderPaymentMethod = request.PaymentMethod.Trim().ToUpperInvariant();
        if (preOrderPaymentMethod is not ("CASH" or "VIETQR" or "TRANSFER" or "BANK"))
        {
            throw new InvalidOperationException($"Phương thức thanh toán '{request.PaymentMethod}' không được hỗ trợ cho đơn đặt trước.");
        }

        if (request.Note != null && request.Note.Trim().Length > 500)
        {
            throw new InvalidOperationException("Ghi chú đơn đặt trước tối đa 500 ký tự.");
        }

        if (request.DiscountAmount.HasValue && request.DiscountAmount.Value < 0)
        {
            throw new InvalidOperationException("Chiết khấu đơn đặt trước không được âm.");
        }

        if (request.DepositAmount < 0)
        {
            throw new InvalidOperationException("Tiền đặt cọc không được là số âm.");
        }

        var branch = await _orderRepository.GetBranchByIdAsync(request.BranchId, cancellationToken);
        if (branch == null)
        {
            throw new InvalidOperationException($"Chi nhánh với ID '{request.BranchId}' không tồn tại.");
        }

        if (_tenantContext != null && !string.IsNullOrWhiteSpace(_tenantContext.CurrentTenantId))
        {
            if (!string.Equals(branch.TenantId, _tenantContext.CurrentTenantId, StringComparison.Ordinal))
            {
                throw new UnauthorizedAccessException("Chi nhánh không thuộc cửa hàng hiện tại.");
            }
        }

        var customer = await _orderRepository.GetCustomerByIdAsync(request.CustomerId, cancellationToken);
        if (customer == null)
        {
            throw new InvalidOperationException($"Khách hàng với ID '{request.CustomerId}' không tồn tại.");
        }

        bool isWalkInCustomer = string.Equals(customer.CustomerCode, "KHACHLE", StringComparison.OrdinalIgnoreCase)
            || string.Equals(customer.Name?.Trim(), "Khách lẻ", StringComparison.OrdinalIgnoreCase)
            || string.Equals(customer.Name?.Trim(), "Khách hàng lẻ", StringComparison.OrdinalIgnoreCase);
        if (isWalkInCustomer)
        {
            throw new InvalidOperationException("Đơn đặt trước bắt buộc phải chọn khách hàng định danh (không áp dụng cho Khách lẻ).");
        }

        var productIds = request.Items.Select(i => i.ProductId).Distinct().ToList();
        var products = await _orderRepository.GetProductsByIdsAsync(productIds, cancellationToken);
        var branchProducts = await _orderRepository.GetBranchProductsByProductIdsAsync(request.BranchId, productIds, cancellationToken);

        foreach (var item in request.Items)
        {
            if (item.ProductId == Guid.Empty)
            {
                throw new InvalidOperationException("Mã sản phẩm không được để trống.");
            }
            if (item.Quantity <= 0)
            {
                throw new InvalidOperationException("Số lượng sản phẩm đặt trước phải lớn hơn 0.");
            }
            if (item.UnitPrice < 0)
            {
                throw new InvalidOperationException("Đơn giá sản phẩm đặt trước không được âm.");
            }
            if (item.DiscountAmount.HasValue && item.DiscountAmount.Value < 0)
            {
                throw new InvalidOperationException("Giảm giá sản phẩm không được âm.");
            }
            if (item.ConversionRate < 0)
            {
                throw new InvalidOperationException("Hệ số quy đổi đơn vị sản phẩm không hợp lệ.");
            }
            if (!products.TryGetValue(item.ProductId, out _))
            {
                throw new InvalidOperationException($"Sản phẩm với ID '{item.ProductId}' không tồn tại.");
            }
        }

        // REQ-BRANCH-SCOPE-02: Chặn sản phẩm đặt trước không thuộc danh mục Active của chi nhánh
        foreach (var item in request.Items.Where(i => !i.IsGift))
        {
            var prod = products[item.ProductId];
            if (!branchProducts.TryGetValue(item.ProductId, out var bp) ||
                !string.Equals(bp.Status, "Active", StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessException("PRODUCT_NOT_IN_BRANCH", $"Sản phẩm '{prod.Name}' chưa được kích hoạt hoặc không thuộc danh mục bán của chi nhánh.");
            }
        }

        decimal ResolvePreOrderConversionRate(OrderItemCreateDto item)
        {
            if (item.ConversionRate > 0 && item.ConversionRate != 1.00m)
            {
                return item.ConversionRate;
            }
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
            return item.ConversionRate > 0 ? item.ConversionRate : 1.00m;
        }

        string ResolvePreOrderUnitName(OrderItemCreateDto item, Product prod)
        {
            if (!string.IsNullOrWhiteSpace(item.UnitName)) return item.UnitName;
            if (item.UnitId.HasValue && item.UnitId.Value != Guid.Empty)
            {
                var matchedUnit = prod.Units?.FirstOrDefault(u => u.Id == item.UnitId.Value && !u.IsDeleted);
                if (!string.IsNullOrWhiteSpace(matchedUnit?.UnitName)) return matchedUnit.UnitName;
            }
            return prod.BaseUnit ?? "Cái";
        }

        Order? createdOrder = null;
        string? createdGiftWarning = null;

        await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var stockCache = new Dictionary<Guid, IReadOnlyList<Domain.Entities.Inventory.BranchStock>>();
            async Task<IReadOnlyList<Domain.Entities.Inventory.BranchStock>> GetPreOrderStocksCachedAsync(Guid productId)
            {
                if (!stockCache.TryGetValue(productId, out var stocks))
                {
                    stocks = await _orderRepository.GetBranchStocksForProductFefoAsync(request.BranchId, productId, ct);
                    stockCache[productId] = stocks;
                }
                return stocks;
            }

            // 1. Trừ/giữ tồn kho FEFO ưu tiên hàng mua trả tiền trước (!IsGift) theo tổng số lượng cơ sở quy đổi
            var preOrderAllocationsByItem = new Dictionary<int, List<OrderStockAllocationDto>>();
            for (var itemIndex = 0; itemIndex < request.Items.Count; itemIndex++)
            {
                var item = request.Items[itemIndex];
                if (item.IsGift) continue;
                var rate = ResolvePreOrderConversionRate(item);
                var baseQty = item.Quantity * rate;
                var pId = item.ProductId;
                var prod = products[pId];

                var branchStocks = await GetPreOrderStocksCachedAsync(pId);
                var packageWeights = await _orderRepository.GetActivePackageWeightsAsync(request.BranchId, pId, ct) ?? new Dictionary<Guid, decimal>();
                preOrderAllocationsByItem[itemIndex] = DeductSellableFefo(branchStocks, baseQty, prod.Name, "giữ đặt trước", packageWeights, reserveOnly: true);
            }

            // 2. Tạo chi tiết đơn hàng (OrderDetails) độc lập theo từng dòng request.Items
            var orderDetails = new List<OrderDetail>();
            decimal totalAmount = 0m;
            decimal itemDiscountTotal = 0m;
            decimal giftEquivalenceTotal = 0m;
            var giftWarnings = new List<string>();
            int lineNumber = 1;

            for (var itemIndex = 0; itemIndex < request.Items.Count; itemIndex++)
            {
                var item = request.Items[itemIndex];
                var prod = products[item.ProductId];
                branchProducts.TryGetValue(item.ProductId, out var bp);
                var rate = ResolvePreOrderConversionRate(item);
                var unitName = ResolvePreOrderUnitName(item, prod);

                decimal resolvedUnitPrice;
                if (item.UnitId.HasValue && item.UnitId.Value != Guid.Empty)
                {
                    var matchedUnit = prod.Units?.FirstOrDefault(u => u.Id == item.UnitId.Value && !u.IsDeleted);
                    var unitOverride = bp?.UnitPriceOverrides?.FirstOrDefault(o => o.ProductUnitId == item.UnitId.Value && !o.IsDeleted);
                    if (unitOverride != null && unitOverride.SellingPriceOverride > 0)
                    {
                        resolvedUnitPrice = unitOverride.SellingPriceOverride;
                    }
                    else if (matchedUnit != null && matchedUnit.Price > 0)
                    {
                        resolvedUnitPrice = matchedUnit.Price;
                    }
                    else
                    {
                        var baseSelling = (bp?.SellingPriceOverride > 0) ? bp.SellingPriceOverride.Value : prod.SellingPrice;
                        resolvedUnitPrice = baseSelling * rate;
                    }
                }
                else
                {
                    resolvedUnitPrice = (bp?.SellingPriceOverride > 0) ? bp.SellingPriceOverride.Value : prod.SellingPrice;
                }

                if (item.IsGift)
                {
                    var hasActiveBp = bp != null && string.Equals(bp.Status, "Active", StringComparison.OrdinalIgnoreCase);
                    if (!hasActiveBp)
                    {
                        giftWarnings.Add($"Quà tặng '{prod.Name}' chưa được kích hoạt tại chi nhánh nên tạm thời không áp dụng");
                        continue;
                    }

                    var giftStocks = await GetPreOrderStocksCachedAsync(item.ProductId);
                    var giftPackageWeights = await _orderRepository.GetActivePackageWeightsAsync(request.BranchId, item.ProductId, ct) ?? new Dictionary<Guid, decimal>();
                    var remainingBaseStock = SumRawSellable(giftStocks, giftPackageWeights);
                    var availableGiftUnits = Math.Floor(remainingBaseStock / rate);
                    var actualGiftQty = Math.Min(item.Quantity, Math.Max(0m, availableGiftUnits));

                    if (actualGiftQty < item.Quantity)
                    {
                        giftWarnings.Add(actualGiftQty <= 0m
                            ? $"Quà tặng '{prod.Name}' tạm hết tồn kho để giữ cho đơn đặt trước (0/{item.Quantity:0.##})"
                            : $"Quà tặng '{prod.Name}' chỉ giữ được {actualGiftQty:0.##}/{item.Quantity:0.##} do giới hạn tồn kho");
                    }

                    if (actualGiftQty <= 0m) continue;

                    var giftAllocations = DeductSellableFefo(giftStocks, actualGiftQty * rate, prod.Name, "giữ quà đặt trước", giftPackageWeights, throwIfInsufficient: false, reserveOnly: true);

                    var refGiftValue = resolvedUnitPrice * actualGiftQty;
                    giftEquivalenceTotal += refGiftValue;

                    orderDetails.Add(new OrderDetail
                    {
                        Id = Guid.NewGuid(),
                        ProductId = item.ProductId,
                        PromotionId = item.PromotionId ?? request.AppliedPromotionId,
                        LineNumber = lineNumber++,
                        ProductName = !string.IsNullOrWhiteSpace(item.ProductName) ? item.ProductName : prod.Name,
                        Qty = actualGiftQty,
                        UnitPrice = resolvedUnitPrice,
                        DiscountAmount = refGiftValue,
                        ActualPrice = 0m,
                        CostPriceAtSale = CalculateAllocatedUnitCost(giftAllocations, prod.CostPrice, rate),
                        IsGift = true,
                        StockAllocationsJson = JsonSerializer.Serialize(giftAllocations),
                        AppliedVatRate = ResolveEffectiveProductVatRate(prod.VatRate, DateTime.UtcNow, _taxPolicy),
                        VatAmount = 0m,
                        ProductUnitId = item.UnitId,
                        UnitName = unitName,
                        ConversionRate = rate,
                        Product = prod
                    });
                    continue;
                }

                decimal effectiveUnitPrice;
                if (item.UnitId.HasValue && item.UnitId.Value != Guid.Empty)
                {
                    effectiveUnitPrice = (item.UnitPrice > 0 && item.UnitPrice != prod.SellingPrice) ? item.UnitPrice : resolvedUnitPrice;
                }
                else if (bp?.SellingPriceOverride > 0 && (item.UnitPrice <= 0 || item.UnitPrice == prod.SellingPrice))
                {
                    effectiveUnitPrice = bp.SellingPriceOverride.Value;
                }
                else
                {
                    effectiveUnitPrice = item.UnitPrice > 0 ? item.UnitPrice : resolvedUnitPrice;
                }

                decimal lineTotal = item.Quantity * effectiveUnitPrice;
                decimal itemDiscount = item.DiscountAmount ?? 0m;
                decimal actualPrice = item.Quantity > 0 ? Math.Max(0, (lineTotal - itemDiscount) / item.Quantity) : effectiveUnitPrice;
                decimal vatRate = ResolveEffectiveProductVatRate(prod.VatRate, DateTime.UtcNow, _taxPolicy);
                decimal vatAmount = (actualPrice * item.Quantity) * vatRate;

                totalAmount += lineTotal;
                itemDiscountTotal += itemDiscount;

                orderDetails.Add(new OrderDetail
                {
                    Id = Guid.NewGuid(),
                    ProductId = item.ProductId,
                    PromotionId = item.PromotionId,
                    LineNumber = lineNumber++,
                    ProductName = !string.IsNullOrWhiteSpace(item.ProductName) ? item.ProductName : prod.Name,
                    Qty = item.Quantity,
                    UnitPrice = effectiveUnitPrice,
                    DiscountAmount = itemDiscount,
                    ActualPrice = actualPrice,
                    CostPriceAtSale = CalculateAllocatedUnitCost(preOrderAllocationsByItem[itemIndex], prod.CostPrice, rate),
                    IsGift = false,
                    StockAllocationsJson = JsonSerializer.Serialize(preOrderAllocationsByItem[itemIndex]),
                    AppliedVatRate = vatRate,
                    VatAmount = vatAmount,
                    ProductUnitId = item.UnitId,
                    UnitName = unitName,
                    ConversionRate = rate,
                    Product = prod
                });
            }

            decimal orderDiscount = Math.Clamp(request.DiscountAmount ?? 0m, 0m, Math.Max(0m, totalAmount - itemDiscountTotal));
            decimal totalDiscount = Math.Min(totalAmount, itemDiscountTotal + orderDiscount);
            decimal finalAmount = Math.Max(0, totalAmount - totalDiscount);
            string? giftStockWarning = giftWarnings.Count > 0 ? string.Join("; ", giftWarnings) : null;

            if (request.DepositAmount < 0)
            {
                throw new InvalidOperationException("Tiền đặt cọc không được là số âm.");
            }

            if (request.DepositAmount > finalAmount)
            {
                throw new InvalidOperationException($"Tiền đặt cọc ({request.DepositAmount:N0} đ) không được lớn hơn tổng giá trị đơn hàng ({finalAmount:N0} đ).");
            }

            decimal minDeposit = Math.Round(finalAmount * 0.10m, 2);
            if (request.DepositAmount < minDeposit)
            {
                throw new InvalidOperationException($"Tiền đặt cọc tối thiểu phải bằng 10% tổng giá trị đơn hàng (Tối thiểu: {minDeposit:N0} đ, Thực tế: {request.DepositAmount:N0} đ).");
            }

            bool isOwnerPreOrder = IsOwnerCaller();
            Guid? preOrderShiftId = request.ShiftId ?? (!isOwnerPreOrder && _shiftRepository != null
                ? (await _shiftRepository.GetActiveShiftAsync(request.BranchId, cancellationToken: cancellationToken))?.Id
                : null);
            var preOrderShift = preOrderShiftId.HasValue && _shiftRepository != null
                ? await _shiftRepository.GetByIdAsync(preOrderShiftId.Value, cancellationToken)
                : null;

            string? preOrderCashierName = !string.IsNullOrWhiteSpace(request.CashierName)
                ? request.CashierName.Trim()
                : (_tenantContext?.CurrentRole == "STORE_OWNER" ? "Chủ cửa hàng" : "Thu ngân POS");

            bool hadPreOrderGiftRequest = request.Items.Any(i => i.IsGift);
            bool hasDeliveredPreOrderGift = orderDetails.Any(d => d.IsGift);
            Guid? effectivePromoId = (hadPreOrderGiftRequest && !hasDeliveredPreOrderGift && orderDiscount <= 0m)
                ? null
                : request.AppliedPromotionId;
            string? effectivePromoSummary = (hadPreOrderGiftRequest && !hasDeliveredPreOrderGift && orderDiscount <= 0m)
                ? null
                : (!string.IsNullOrWhiteSpace(request.AppliedPromotionSummary) ? request.AppliedPromotionSummary.Trim() : null);
            if (effectivePromoSummary != null && effectivePromoSummary.Length > 300)
            {
                effectivePromoSummary = effectivePromoSummary.Substring(0, 300);
            }

            var preOrderBusinessDate = await ResolveBusinessDateAsync(request.BranchId, preOrderShift, cancellationToken);
            if (_shiftRepository != null && await _shiftRepository.IsBusinessDayClosedAsync(request.BranchId, preOrderBusinessDate, cancellationToken))
            {
                throw new BusinessException(
                    "BUSINESS_DAY_CLOSED",
                    $"Ngày nghiệp vụ {preOrderBusinessDate:dd/MM/yyyy} đã khóa sổ cuối ngày. Không thể tạo đơn đặt trước mới.");
            }
            var order = new Order
            {
                Id = Guid.NewGuid(),
                TenantId = branch.TenantId ?? (_tenantContext?.CurrentTenantId ?? string.Empty),
                BranchId = request.BranchId,
                CustomerId = request.CustomerId,
                ShiftId = preOrderShiftId,
                OrderCode = "PO" + DateTime.UtcNow.ToString("yyMMddHHmmssfff"),
                CashierName = preOrderCashierName,
                CreatedBy = _tenantContext != null && _tenantContext.CurrentUserId != Guid.Empty ? _tenantContext.CurrentUserId : null,
                OrderDate = DateTime.UtcNow,
                BusinessDate = preOrderBusinessDate,
                TotalAmount = totalAmount,
                DiscountAmount = totalDiscount,
                FinalAmount = finalAmount,
                DepositAmount = request.DepositAmount,
                PaymentMethod = preOrderPaymentMethod,
                PaymentStatus = request.DepositAmount >= finalAmount ? "PAID" : "PARTIALLY_PAID",
                Status = "PendingPickup",
                ExpectedPickupDate = request.ExpectedPickupDate.Kind == DateTimeKind.Utc
                    ? request.ExpectedPickupDate
                    : request.ExpectedPickupDate.Kind == DateTimeKind.Local
                        ? request.ExpectedPickupDate.ToUniversalTime()
                        : DateTime.SpecifyKind(request.ExpectedPickupDate.AddHours(-7), DateTimeKind.Utc),
                Note = string.IsNullOrWhiteSpace(request.Note)
                    ? $"Hẹn nhận: {request.ExpectedPickupDate:dd/MM/yyyy HH:mm}"
                    : $"Hẹn nhận: {request.ExpectedPickupDate:dd/MM/yyyy HH:mm}. {request.Note.Trim()}",
                AppliedPromotionId = effectivePromoId,
                AppliedPromotionSummary = effectivePromoSummary,
                PromotionDiscountAmount = orderDiscount,
                Details = orderDetails,
                Branch = branch,
                Customer = customer
            };

            foreach (var d in orderDetails)
            {
                d.OrderId = order.Id;
            }

            bool isShiftlessOwnerDeposit = isOwnerPreOrder && !preOrderShiftId.HasValue && request.DepositAmount > 0 && string.Equals(preOrderPaymentMethod, "CASH", StringComparison.OrdinalIgnoreCase);
            if (isShiftlessOwnerDeposit)
            {
                order.Note = string.IsNullOrWhiteSpace(order.Note) ? "[ĐÃ VÀO KÉT SẮT]" : $"{order.Note} [ĐÃ VÀO KÉT SẮT]";
            }

            await _orderRepository.AddAsync(order, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            if (isShiftlessOwnerDeposit && _cashbookService != null)
            {
                var safe = await _cashbookService.GetOrCreateSafeAsync(request.BranchId, cancellationToken);
                await _cashbookService.ReceiveCashAsync(
                    safe.Id,
                    FinanceAccountType.Safe,
                    request.DepositAmount,
                    "PREORDER_DEPOSIT",
                    order.Id,
                    order.OrderCode,
                    $"Thu tiền đặt cọc đơn đặt trước '{order.OrderCode}' (Chủ cửa hàng)",
                    cancellationToken
                );
            }

            if (_promotionRepository != null && order.AppliedPromotionId.HasValue)
            {
                await _promotionRepository.RecordPromotionUsageAsync(
                    order.AppliedPromotionId,
                    orderDiscount + giftEquivalenceTotal,
                    null,
                    0m,
                    order.TenantId,
                    ct
                );
            }

            createdOrder = order;
            createdGiftWarning = giftStockWarning;
        }, cancellationToken);

        if (_notificationService != null && createdOrder != null)
        {
            try
            {
                await _notificationService.NotifyTenantOwnersAsync(
                    createdOrder.TenantId,
                    "PREORDER_CREATED",
                    $"🟠 Đơn đặt trước mới ({createdOrder.OrderCode})",
                    $"Đơn đặt hàng {createdOrder.OrderCode} hẹn nhận hàng lúc {request.ExpectedPickupDate:dd/MM/yyyy HH:mm} (Chi nhánh: {branch.Name}). Vui lòng chuẩn bị và giữ tồn kho.",
                    $"/pos",
                    cancellationToken);
            }
            catch
            {
                // Không gián đoạn luồng tạo đơn đặt trước
            }
        }

        return MapToOrderResponse(createdOrder!, request.DepositAmount, 0m, createdGiftWarning);
    }

    public async Task<OrderResponse> FulfillPreOrderAsync(Guid orderId, PreOrderFulfillRequest request, CancellationToken cancellationToken = default)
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
            throw new InvalidOperationException("Dữ liệu bàn giao đơn đặt trước không hợp lệ.");
        }

        if (string.IsNullOrWhiteSpace(request.PaymentMethod))
        {
            throw new InvalidOperationException("Phương thức thanh toán bàn giao không được để trống.");
        }

        string fulfillPaymentMethod = request.PaymentMethod.Trim().ToUpperInvariant();
        if (fulfillPaymentMethod is not ("CASH" or "VIETQR" or "TRANSFER" or "BANK"))
        {
            throw new InvalidOperationException($"Phương thức thanh toán '{request.PaymentMethod}' không được hỗ trợ khi bàn giao đơn đặt trước.");
        }

        if (request.Note != null && request.Note.Trim().Length > 500)
        {
            throw new InvalidOperationException("Ghi chú xuất hàng tối đa 500 ký tự.");
        }

        if (request.AmountPaid < 0)
        {
            throw new InvalidOperationException("Số tiền khách trả không được âm.");
        }

        var order = await _orderRepository.GetOrderWithDetailsAsync(orderId, cancellationToken);
        if (order == null)
        {
            throw new InvalidOperationException($"Không tìm thấy đơn hàng với ID '{orderId}'.");
        }

        if (_tenantContext != null)
        {
            var role = (_tenantContext.CurrentRole ?? string.Empty).Trim().ToUpperInvariant();
            if (role is "STAFF" or "EMPLOYEE" or "CASHIER")
            {
                if (!_tenantContext.CurrentBranchId.HasValue || _tenantContext.CurrentBranchId.Value == Guid.Empty ||
                    _tenantContext.CurrentBranchId.Value != order.BranchId)
                {
                    throw new UnauthorizedAccessException("Không có quyền thao tác tại chi nhánh khác.");
                }
            }
        }

        if (order.Status != "PendingPickup")
        {
            throw new InvalidOperationException($"Đơn hàng '{order.OrderCode}' không ở trạng thái Chờ nhận hàng (trạng thái hiện tại: {order.Status}).");
        }

        Domain.Entities.Finance.ShiftZReport? fulfillShift = null;
        if (_shiftRepository != null)
        {
            if (request.ShiftId.HasValue && request.ShiftId.Value != Guid.Empty)
            {
                fulfillShift = await _shiftRepository.GetByIdAsync(request.ShiftId.Value, cancellationToken);
            }
            else if (!IsOwnerCaller())
            {
                fulfillShift = await _shiftRepository.GetActiveShiftAsync(order.BranchId, cancellationToken: cancellationToken);
            }
        }

        var fulfillBusinessDate = await ResolveBusinessDateAsync(order.BranchId, fulfillShift, cancellationToken);
        if (_shiftRepository != null && await _shiftRepository.IsBusinessDayClosedAsync(order.BranchId, fulfillBusinessDate, cancellationToken))
        {
            throw new BusinessException(
                "BUSINESS_DAY_CLOSED",
                $"Ngày nghiệp vụ {fulfillBusinessDate:dd/MM/yyyy} đã khóa sổ cuối ngày. Không thể bàn giao đơn đặt trước.");
        }

        // Đơn mới giữ tồn trong QOH; chỉ xuất vật lý khi bàn giao.
        foreach (var detail in order.Details.Where(d => !string.IsNullOrWhiteSpace(d.StockAllocationsJson)))
        {
            var detailAllocations = ReadAllocations(detail);
            var stockCostById = new Dictionary<Guid, decimal>();
            foreach (var allocation in detailAllocations)
            {
                var stock = await _orderRepository.GetBranchStockByIdAsync(order.BranchId, detail.ProductId, allocation.BranchStockId, cancellationToken)
                    ?? throw new BusinessException("PREORDER_BATCH_NOT_FOUND", "Lô đã giữ cho đơn đặt trước không còn tồn tại.");
                if (stock.QuantityReserved < allocation.QuantityBase || stock.QuantityOnHand < allocation.QuantityBase)
                    throw new BusinessException("PREORDER_STOCK_CHANGED", "Tồn đã giữ cho đơn đặt trước không đủ để bàn giao.");
                stock.QuantityReserved -= allocation.QuantityBase;
                stock.QuantityOnHand -= allocation.QuantityBase;
                stock.UpdatedAt = DateTime.UtcNow;
                stockCostById[stock.Id] = stock.LandedCostPerUnit;
            }

            if (detailAllocations.Count > 0)
            {
                var convRate = detail.ConversionRate > 0m ? detail.ConversionRate : 1m;
                var fulfilledCost = CalculateAllocatedUnitCost(detailAllocations, detail.Product?.CostPrice, convRate, stockCostById);
                if (fulfilledCost > 0m)
                {
                    detail.CostPriceAtSale = fulfilledCost;
                }
            }
        }

        decimal remainingAmount = Math.Max(0, order.FinalAmount - order.DepositAmount);
        if (request.AmountPaid < remainingAmount)
        {
            throw new InvalidOperationException($"Số tiền khách trả ({request.AmountPaid:N0} đ) không đủ để thanh toán phần còn lại của đơn hàng ({remainingAmount:N0} đ).");
        }

        string? fulfillingCashierName = !string.IsNullOrWhiteSpace(request.CashierName)
            ? request.CashierName.Trim()
            : (_tenantContext?.CurrentRole == "STORE_OWNER" ? "Chủ cửa hàng" : "Thu ngân POS");

        order.Status = "Completed";
        order.PaymentStatus = "PAID";
        order.PaymentMethod = fulfillPaymentMethod;
        order.DepositAmount = order.FinalAmount;
        order.FulfilledByCashierName = fulfillingCashierName;
        order.FulfilledAtUtc = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(request.Note))
        {
            order.Note = $"{order.Note} | Xuất hàng: {request.Note}".Trim();
        }

        // Tự động ghi nhận khoản thu phần còn lại (tách Két sắt chi nhánh nếu Chủ cửa hàng giao hàng không mở ca)
        bool isOwnerOrAdminFulfill = IsOwnerCaller();
        if (remainingAmount > 0)
        {
            if (isOwnerOrAdminFulfill && !request.ShiftId.HasValue)
            {
                if (_cashbookService != null && string.Equals(request.PaymentMethod, "CASH", StringComparison.OrdinalIgnoreCase))
                {
                    var safe = await _cashbookService.GetOrCreateSafeAsync(order.BranchId, cancellationToken);
                    await _cashbookService.ReceiveCashAsync(
                        safe.Id,
                        FinanceAccountType.Safe,
                        remainingAmount,
                        "PREORDER_PICKUP",
                        order.Id,
                        order.OrderCode,
                        $"Thu tiền còn lại giao hàng đơn đặt trước '{order.OrderCode}' (Chủ cửa hàng)",
                        cancellationToken
                    );
                }
            }
            else if (_shiftRepository != null)
            {
                var activeShift = fulfillShift
                    ?? (request.ShiftId.HasValue && request.ShiftId.Value != Guid.Empty
                        ? await _shiftRepository.GetByIdAsync(request.ShiftId.Value, cancellationToken)
                        : await _shiftRepository.GetActiveShiftAsync(order.BranchId, cancellationToken: cancellationToken));

                if (activeShift != null)
                {
                    if (string.Equals(request.PaymentMethod, "CASH", StringComparison.OrdinalIgnoreCase))
                    {
                        var movement = new ShiftCashMovement
                        {
                            Id = Guid.NewGuid(),
                            TenantId = order.TenantId,
                            ShiftId = activeShift.Id,
                            MovementType = CashMovementType.IN,
                            Category = CashMovementCategory.PREORDER_PICKUP,
                            Amount = remainingAmount,
                            Reason = $"Thu tiền còn lại giao hàng đơn đặt trước '{order.OrderCode}'",
                            CreatedByName = fulfillingCashierName,
                            OccurredAtUtc = DateTime.UtcNow,
                            Status = CashMovementStatus.Recorded,
                            IsConfirmedByOwner = true
                        };
                        await _shiftRepository.AddCashMovementAsync(movement, cancellationToken);
                        activeShift.TotalCashIn += remainingAmount;
                        activeShift.ExpectedCash += remainingAmount;
                    }
                    else
                    {
                        activeShift.TotalBankRevenue += remainingAmount;
                    }
                }
            }
        }

        // Tích điểm thưởng cho khách hàng (Khách lẻ KHÔNG tích điểm, tuân thủ cấu hình LoyaltySetting)
        if (order.CustomerId.HasValue && order.CustomerId.Value != Guid.Empty)
        {
            var customer = await _orderRepository.GetCustomerByIdAsync(order.CustomerId.Value, cancellationToken);
            bool isWalkInCust = customer == null
                || string.Equals(customer.CustomerCode, "KHACHLE", StringComparison.OrdinalIgnoreCase)
                || string.Equals(customer.Name?.Trim(), "Khách lẻ", StringComparison.OrdinalIgnoreCase)
                || string.Equals(customer.Name?.Trim(), "Khách hàng lẻ", StringComparison.OrdinalIgnoreCase);

            if (!isWalkInCust && customer != null)
            {
                decimal earningRate = 10000m;
                int earningPoints = 1;
                bool isLoyaltyEnabled = true;
                if (_promotionRepository != null)
                {
                    var loyaltySetting = await _promotionRepository.GetLoyaltySettingAsync(customer.TenantId, cancellationToken);
                    if (loyaltySetting != null)
                    {
                        isLoyaltyEnabled = loyaltySetting.IsEnabled;
                        if (isLoyaltyEnabled)
                        {
                            earningRate = loyaltySetting.EarningRateAmount > 0 ? loyaltySetting.EarningRateAmount : 10000m;
                            earningPoints = loyaltySetting.EarningPoints > 0 ? loyaltySetting.EarningPoints : 1;
                        }
                    }
                }
                if (isLoyaltyEnabled)
                {
                    int pointsEarned = (int)(order.FinalAmount / earningRate) * earningPoints;
                    customer.RewardPoints += pointsEarned;
                    customer.TotalSpending += order.FinalAmount;
                    customer.UpdatedAt = DateTime.UtcNow;
                }
            }
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        decimal changeAmount = Math.Max(0, request.AmountPaid - remainingAmount);
        return MapToOrderResponse(order, request.AmountPaid, changeAmount);
    }

    public async Task<OrderResponse> CancelOrderAsync(Guid orderId, CancelOrderRequest request, CancellationToken cancellationToken = default)
    {
        var order = await _orderRepository.GetOrderWithDetailsAsync(orderId, cancellationToken);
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
            if (detail.PackageId.HasValue)
            {
                var package = await _orderRepository.GetPackageForSaleAsync(order.BranchId, detail.ProductId, detail.PackageId.Value, cancellationToken)
                    ?? throw new BusinessException("PACKAGE_NOT_FOUND", "Không tìm thấy khay đã bán của hóa đơn.");
                package.Status = "AVAILABLE";
                package.SoldOrderId = null;
                package.SoldOrderDetailId = null;
                package.SoldAt = null;
            }
        }

        // Nếu là đơn bán nợ thì hoàn nợ cho khách, hoặc hoàn điểm đã quy đổi nếu hủy đơn
        if (order.CustomerId.HasValue)
        {
            var customer = await _orderRepository.GetCustomerByIdAsync(order.CustomerId.Value, cancellationToken);
            if (customer != null)
            {
                if ((string.Equals(order.PaymentMethod, "DEBT", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(order.PaymentMethod, "CREDIT", StringComparison.OrdinalIgnoreCase)) &&
                    order.Status != "PendingPayment")
                {
                    customer.TotalDebt = Math.Max(0, customer.TotalDebt - order.FinalAmount);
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
        // Hoàn tiền mặt từ Két sắt chi nhánh nếu đơn trước đó Chủ cửa hàng đã thu tiền mặt trực tiếp
        else if (!wasPendingPayment && !isPendingPreOrder && order.PaymentMethod == "CASH" && order.FinalAmount > 0 && order.ShiftId == null && IsOwnerCaller() && _cashbookService != null)
        {
            var safe = await _cashbookService.GetOrCreateSafeAsync(order.BranchId, cancellationToken);
            await _cashbookService.DisburseCashAsync(
                safe.Id,
                FinanceAccountType.Safe,
                order.FinalAmount,
                "ORDER_CANCEL",
                order.Id,
                order.OrderCode,
                $"Hoàn tiền mặt hủy hóa đơn '{order.OrderCode}' (Chủ cửa hàng)",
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
            var newBranchProducts = await _orderRepository.GetBranchProductsByProductIdsAsync(originalOrder.BranchId, newProductIds, cancellationToken);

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

                if (!newBranchProducts.TryGetValue(newItem.ProductId, out var bp) ||
                    !string.Equals(bp.Status, "Active", StringComparison.OrdinalIgnoreCase))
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
        if (_shiftRepository != null && await _shiftRepository.IsBusinessDayClosedAsync(originalOrder.BranchId, exchangeBusinessDate, cancellationToken))
        {
            throw new BusinessException(
                "BUSINESS_DAY_CLOSED",
                $"Ngày nghiệp vụ {exchangeBusinessDate:dd/MM/yyyy} đã khóa sổ cuối ngày. Không thể thực hiện đổi/trả hàng.");
        }

        if (netAmount < 0 && cashFundSource == "SHIFT" &&
            settlementMethodUpper is not ("REDUCE_DEBT" or "DEBT") && !IsOwnerCaller() && _shiftRepository != null)
        {
            var paymentConfig = await _shiftRepository.GetPaymentConfigAsync(originalOrder.TenantId, cancellationToken);
            var approvalThreshold = paymentConfig?.CashOutApprovalThreshold ?? 200000m;
            if (Math.Abs(netAmount) > approvalThreshold)
                throw new BusinessException("RETURN_APPROVAL_REQUIRED",
                    $"Khoản hoàn {Math.Abs(netAmount):N0} đ vượt hạn mức {approvalThreshold:N0} đ. Chủ cửa hàng cần trực tiếp xác nhận giao dịch.");
        }

        if (netAmount < 0 &&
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

            if (origDetail.PackageId.HasValue)
            {
                if (retItem.Quantity != 1m)
                    throw new BusinessException("PACKAGE_RETURN_QUANTITY", "Khay chỉ được trả nguyên khay.");
                var package = await _orderRepository.GetPackageForSaleAsync(originalOrder.BranchId, retItem.ProductId, origDetail.PackageId.Value, cancellationToken)
                    ?? throw new BusinessException("PACKAGE_NOT_FOUND", "Không tìm thấy khay đã bán của hóa đơn.");
                package.Status = isDamaged ? "QUARANTINED" : "AVAILABLE";
                package.SoldOrderId = null;
                package.SoldOrderDetailId = null;
                package.SoldAt = null;
            }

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
                var packageWeights = await _orderRepository.GetActivePackageWeightsAsync(originalOrder.BranchId, productId, cancellationToken) ?? new Dictionary<Guid, decimal>();
                var rate = item.ConversionRate > 0m ? item.ConversionRate : (newProducts[productId].Units?.FirstOrDefault(u => u.Id == item.UnitId)?.ConversionRate ?? 1m);
                exchangeAllocations[itemIndex] = DeductSellableFefo(branchStocks, item.Quantity * rate, pName, "đổi hàng", packageWeights);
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

                // Tự động kiểm tra két và ghi nhận phiếu chi hoàn tiền (Chủ cửa hàng chi từ Két sắt chi nhánh, không đụng két ca thu ngân)
                if (cashFundSource == "SAFE")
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
                Id = Guid.NewGuid(), TenantId = originalOrder.TenantId,
                BranchId = originalOrder.BranchId,
                Code = await _stocktakeRepository.GenerateCodeAsync(originalOrder.TenantId, cancellationToken),
                Scope = "LOT", ReasonType = "CUSTOMER_RETURN", Status = "DRAFT",
                StartedAt = DateTime.UtcNow, CreatedByName = exchangeCashierName,
                Note = $"Hàng lỗi đổi/trả từ đơn {originalOrder.OrderCode}; phiếu {exchangeOrder.OrderCode}. Đã cách ly trong tồn kho.",
                Lines = damagedReturns.Values.Select(x => new StocktakeLine
                {
                    Id = Guid.NewGuid(), TenantId = originalOrder.TenantId,
                    ProductId = x.Stock.ProductId, BranchStockId = x.Stock.Id,
                    BatchCode = x.Stock.BatchCode, ManufactureDate = x.Stock.ManufactureDate,
                    ExpiryDate = x.Stock.ExpiryDate, UnitCost = x.Stock.LandedCostPerUnit,
                    SystemQty = x.Stock.QuantityOnHand,
                    GoodQty = x.Stock.QuantityOnHand - x.Quantity,
                    DamagedQty = x.Quantity, ActualQty = x.Stock.QuantityOnHand,
                    VarianceQty = 0m, SupplierId = x.Stock.SupplierId,
                    Note = $"Hàng lỗi trả từ đơn {originalOrder.OrderCode}; đã cách ly {x.Quantity:0.###}."
                }).ToList()
            };
            await _stocktakeRepository.AddAsync(stocktake, cancellationToken);
        }
        if (paymentStatus == "DEBT" && customer != null && _notificationOutbox != null)
            await _notificationOutbox.EnqueueDebtThresholdAsync(customer, exchangeOrder.Id, netAmount, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        // Thu thêm tiền chênh lệch đổi/trả vào Két sắt chi nhánh nếu Chủ cửa hàng thu tiền mặt trực tiếp
        if (IsOwnerCaller() && !currentActiveShiftId.HasValue && netAmount > 0 && string.Equals(settlementMethodUpper, "CASH", StringComparison.OrdinalIgnoreCase) && _cashbookService != null)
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

        return MapToOrderResponse(exchangeOrder, cashTendered, changeAmount);
    }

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

        decimal cashRevenue = orders
            .Where(o => o.PaymentMethod == "CASH" && o.Status != "Cancelled" && o.Status != "PendingPayment")
            .Sum(o => o.Status == "Completed" ? o.FinalAmount : o.DepositAmount);

        decimal transferRevenue = orders
            .Where(o => (o.PaymentMethod == "VIETQR" || o.PaymentMethod == "TRANSFER" || o.PaymentMethod == "BANK") && o.Status != "Cancelled" && o.Status != "PendingPayment")
            .Sum(o => o.Status == "Completed" ? o.FinalAmount : o.DepositAmount);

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

    public async Task<OrderResponse> ConfirmOrderPaymentAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var order = await _orderRepository.GetOrderWithDetailsAsync(orderId, cancellationToken);
        if (order == null)
        {
            throw new InvalidOperationException($"Không tìm thấy đơn hàng với ID '{orderId}'.");
        }

        if (order.Status == "Cancelled")
        {
            throw new InvalidOperationException($"Đơn hàng '{order.OrderCode}' đã bị hủy, không thể xác nhận thanh toán.");
        }

        if (order.Status == "Completed" && order.PaymentStatus == "PAID")
        {
            return MapToOrderResponse(order, order.FinalAmount, 0m);
        }

        bool wasPendingPayment = string.Equals(order.Status, "PendingPayment", StringComparison.OrdinalIgnoreCase);
        decimal previousDeposit = order.DepositAmount;
        decimal remainingToCredit = Math.Max(0m, order.FinalAmount - previousDeposit);
        bool isBankMethod = string.Equals(order.PaymentMethod, "VIETQR", StringComparison.OrdinalIgnoreCase)
            || string.Equals(order.PaymentMethod, "BANK", StringComparison.OrdinalIgnoreCase)
            || string.Equals(order.PaymentMethod, "TRANSFER", StringComparison.OrdinalIgnoreCase);
        bool shouldCreditBankCashbook = wasPendingPayment
            && isBankMethod
            && remainingToCredit > 0m
            && _cashbookService != null
            && (order.Note == null || !order.Note.Contains("[ĐÃ VÀO NGÂN HÀNG]"));

        order.Status = "Completed";
        order.PaymentStatus = "PAID";
        order.DepositAmount = order.FinalAmount;
        if (shouldCreditBankCashbook)
        {
            order.Note = string.IsNullOrWhiteSpace(order.Note)
                ? "[ĐÃ VÀO NGÂN HÀNG]"
                : $"{order.Note} [ĐÃ VÀO NGÂN HÀNG]";
        }
        order.UpdatedAt = DateTime.UtcNow;

        if (wasPendingPayment && order.CustomerId.HasValue && order.FinalAmount > 0m)
        {
            var customer = await _orderRepository.GetCustomerByIdAsync(order.CustomerId.Value, cancellationToken);
            if (customer != null)
            {
                bool isLoyaltyEnabled = true;
                decimal earningRate = 10000m;
                int earningPoints = 1;
                if (_promotionRepository != null)
                {
                    var loyaltySetting = await _promotionRepository.GetLoyaltySettingAsync(order.TenantId, cancellationToken);
                    if (loyaltySetting != null)
                    {
                        isLoyaltyEnabled = loyaltySetting.IsEnabled;
                        if (isLoyaltyEnabled)
                        {
                            earningRate = loyaltySetting.EarningRateAmount > 0 ? loyaltySetting.EarningRateAmount : 10000m;
                            earningPoints = loyaltySetting.EarningPoints > 0 ? loyaltySetting.EarningPoints : 1;
                        }
                    }
                }
                if (isLoyaltyEnabled)
                {
                    int pointsEarned = (int)(order.FinalAmount / earningRate) * earningPoints;
                    customer.RewardPoints += pointsEarned;
                }
                customer.TotalSpending += order.FinalAmount;
                customer.UpdatedAt = DateTime.UtcNow;
            }
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (shouldCreditBankCashbook && _cashbookService != null)
        {
            Guid bankAccountId = order.FinanceAccountId
                ?? (await _cashbookService.GetOrCreateBankAccountAsync(order.BranchId, ct: cancellationToken)).Id;
            await _cashbookService.ReceiveCashAsync(
                bankAccountId,
                FinanceAccountType.Bank,
                remainingToCredit,
                "POS_SALE",
                order.Id,
                order.OrderCode,
                $"Thu chuyển khoản đơn '{order.OrderCode}' (Xác nhận thủ công)",
                cancellationToken
            );
        }

        return MapToOrderResponse(order, order.FinalAmount, 0m);
    }

    public async Task<OwnerUnsettledSummaryResponse> GetOwnerUnsettledSummaryAsync(Guid? branchId = null, CancellationToken cancellationToken = default)
    {
        var orders = await _orderRepository.GetAllOrdersForSummaryAsync(branchId, null, null, cancellationToken);
        var unsettled = orders
            .Where(o => o.ShiftId == null
                && o.Status == "Completed"
                && o.PaymentMethod != "DEBT"
                && o.PaymentMethod != "CREDIT"
                && (o.Note == null || !o.Note.Contains("[CHỐT CUỐI NGÀY:")))
            .OrderByDescending(o => o.OrderDate)
            .ToList();

        var cashOrders = unsettled.Where(o => o.PaymentMethod == "CASH").ToList();
        var bankOrders = unsettled.Where(o => o.PaymentMethod == "VIETQR" || o.PaymentMethod == "BANK" || o.PaymentMethod == "TRANSFER").ToList();

        decimal cashRevenue = cashOrders.Sum(o => o.FinalAmount);
        decimal bankRevenue = bankOrders.Sum(o => o.FinalAmount);

        return new OwnerUnsettledSummaryResponse(
            UnsettledOrdersCount: unsettled.Count,
            CashRevenue: cashRevenue,
            BankRevenue: bankRevenue,
            TotalRevenue: cashRevenue + bankRevenue,
            EarliestOrderTimeUtc: unsettled.Count > 0 ? unsettled.Min(o => o.OrderDate) : null,
            LatestOrderTimeUtc: unsettled.Count > 0 ? unsettled.Max(o => o.OrderDate) : null
        );
    }

    public async Task<OwnerDailySettlementResponse> SettleOwnerDailyOrdersAsync(SettleOwnerDailyRequest request, CancellationToken cancellationToken = default)
    {
        if (!IsOwnerCaller())
        {
            throw new UnauthorizedAccessException("Chỉ Chủ cửa hàng (STORE_OWNER) mới có quyền thực hiện chốt doanh thu bán lẻ cuối ngày.");
        }

        var orders = await _orderRepository.GetAllOrdersForSummaryAsync(request.BranchId, null, null, cancellationToken);
        var unsettled = orders
            .Where(o => o.ShiftId == null
                && o.Status == "Completed"
                && o.PaymentMethod != "DEBT"
                && o.PaymentMethod != "CREDIT"
                && (o.Note == null || !o.Note.Contains("[CHỐT CUỐI NGÀY:")))
            .ToList();

        if (unsettled.Count == 0)
        {
            throw new InvalidOperationException("Hiện không có đơn hàng bán lẻ trực tiếp nào của Chủ cửa hàng chờ kết toán cuối ngày.");
        }

        string settlementCode = $"EOD-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
        string noteSuffix = !string.IsNullOrWhiteSpace(request.Note) ? $" - Ghi chú: {request.Note.Trim()}" : "";

        decimal totalCashSettled = 0m;
        decimal totalBankSettled = 0m;

        foreach (var branchGroup in unsettled.GroupBy(o => o.BranchId))
        {
            var bId = branchGroup.Key;
            var branchCashOrders = branchGroup.Where(o => o.PaymentMethod == "CASH").ToList();
            var branchBankOrders = branchGroup.Where(o => o.PaymentMethod == "VIETQR" || o.PaymentMethod == "BANK" || o.PaymentMethod == "TRANSFER").ToList();

            decimal branchCash = branchCashOrders.Sum(o => o.FinalAmount);
            decimal branchBank = branchBankOrders.Sum(o => o.FinalAmount);

            if (_cashbookService != null)
            {
                // Chỉ nộp vào két những đơn tiền mặt CHƯA từng được cộng vào két sắt realtime
                var uncreditedCashOrders = branchCashOrders.Where(o => o.Note == null || !o.Note.Contains("[ĐÃ VÀO KÉT SẮT]")).ToList();
                decimal uncreditedCash = uncreditedCashOrders.Sum(o => o.FinalAmount);

                if (uncreditedCash > 0m)
                {
                    var safe = await _cashbookService.GetOrCreateSafeAsync(bId, cancellationToken);
                    await _cashbookService.ReceiveCashAsync(
                        safe.Id,
                        FinanceAccountType.Safe,
                        uncreditedCash,
                        "POS_SALE",
                        null,
                        settlementCode,
                        $"Chốt doanh thu bán lẻ cuối ngày của Chủ cửa hàng ({uncreditedCashOrders.Count} đơn tiền mặt){noteSuffix}",
                        cancellationToken
                    );
                }

                if (branchBank > 0m)
                {
                    // Chỉ nộp vào Ngân hàng những đơn CK/VietQR CHƯA từng được cộng vào sổ quỹ Bank (qua SePay webhook hoặc xác nhận thủ công)
                    var existingBankEntries = await _cashbookService.GetEntriesAsync(
                        accountId: null,
                        branchId: bId,
                        fromDate: null,
                        toDate: null,
                        page: 1,
                        pageSize: 500,
                        entryType: CashbookEntryType.Receipt,
                        sourceType: "POS_SALE",
                        keyword: null,
                        ct: cancellationToken);
                    var postedBankOrderCodes = new HashSet<string>(
                        (existingBankEntries ?? [])
                            .Where(e => string.Equals(e.AccountType, "Bank", StringComparison.OrdinalIgnoreCase)
                                && !string.IsNullOrWhiteSpace(e.ReferenceCode))
                            .Select(e => e.ReferenceCode.Trim()),
                        StringComparer.OrdinalIgnoreCase);

                    var uncreditedBankOrders = branchBankOrders
                        .Where(o => (o.Note == null || !o.Note.Contains("[ĐÃ VÀO NGÂN HÀNG]"))
                            && !postedBankOrderCodes.Contains(o.OrderCode ?? string.Empty))
                        .ToList();
                    decimal uncreditedBank = uncreditedBankOrders.Sum(o => o.FinalAmount);

                    if (uncreditedBank > 0m)
                    {
                        var bank = await _cashbookService.GetOrCreateBankAccountAsync(bId, ct: cancellationToken);
                        await _cashbookService.ReceiveCashAsync(
                            bank.Id,
                            FinanceAccountType.Bank,
                            uncreditedBank,
                            "POS_SALE",
                            null,
                            $"{settlementCode}-BANK",
                            $"Chốt doanh thu CK/VietQR cuối ngày của Chủ cửa hàng ({uncreditedBankOrders.Count} đơn CK){noteSuffix}",
                            cancellationToken
                        );
                    }
                }
            }

            totalCashSettled += branchCash;
            totalBankSettled += branchBank;
        }

        foreach (var ord in unsettled)
        {
            ord.Note = string.IsNullOrWhiteSpace(ord.Note)
                ? $"[CHỐT CUỐI NGÀY: {settlementCode}]"
                : $"{ord.Note} | [CHỐT CUỐI NGÀY: {settlementCode}]";
            ord.UpdatedAt = DateTime.UtcNow;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return new OwnerDailySettlementResponse(
            SettledOrdersCount: unsettled.Count,
            CashSettledAmount: totalCashSettled,
            BankSettledAmount: totalBankSettled,
            TotalSettledAmount: totalCashSettled + totalBankSettled,
            SettlementCode: settlementCode,
            SettledAtUtc: DateTime.UtcNow
        );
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
                : null
        );
    }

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

    private static decimal SumRawSellable(IReadOnlyList<BranchStock> stocks, IReadOnlyDictionary<Guid, decimal> packageWeights)
        => stocks.Sum(stock => BranchStockAvailability.GetSellableAvailable(stock, packagedWeight: packageWeights.GetValueOrDefault(stock.Id)));

    private static List<OrderStockAllocationDto> DeductSellableFefo(
        IReadOnlyList<BranchStock> stocks,
        decimal requiredBaseQty,
        string productName,
        string actionLabel,
        IReadOnlyDictionary<Guid, decimal> packageWeights,
        bool throwIfInsufficient = true,
        bool reserveOnly = false)
    {
        var allocations = new List<OrderStockAllocationDto>();
        if (requiredBaseQty <= 0) return allocations;

        var totalAvailable = SumRawSellable(stocks, packageWeights);
        if (totalAvailable < requiredBaseQty)
        {
            if (throwIfInsufficient)
            {
                throw new InvalidOperationException(
                    $"Sản phẩm '{productName}' không đủ tồn kho tại chi nhánh (khả dụng để {actionLabel}: {totalAvailable:0.##}, cần: {requiredBaseQty:0.##}).");
            }
        }

        var remainingToDeduct = Math.Min(requiredBaseQty, totalAvailable);
        foreach (var stock in stocks)
        {
            if (remainingToDeduct <= 0) break;
            var sellable = BranchStockAvailability.GetSellableAvailable(stock, packagedWeight: packageWeights.GetValueOrDefault(stock.Id));
            if (sellable <= 0) continue;

            var deduct = Math.Min(sellable, remainingToDeduct);
            if (reserveOnly) stock.QuantityReserved += deduct;
            else stock.QuantityOnHand -= deduct;
            stock.UpdatedAt = DateTime.UtcNow;
            remainingToDeduct -= deduct;
            allocations.Add(new OrderStockAllocationDto(stock.Id, stock.BatchCode, deduct, CostPerBase: stock.LandedCostPerUnit));
        }
        return allocations;
    }
}
