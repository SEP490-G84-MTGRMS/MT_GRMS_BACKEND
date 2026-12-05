using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Auth;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.GoodsReceipts.Dtos;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Identity;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.GoodsReceipts;

public class GoodsReceiptService : IGoodsReceiptService
{
    private readonly IGoodsReceiptRepository _repository;
    private readonly ITenantContext _tenantContext;
    private readonly IUserRepository? _userRepository;

    public GoodsReceiptService(
        IGoodsReceiptRepository repository,
        ITenantContext tenantContext,
        IUserRepository? userRepository = null)
    {
        _repository = repository;
        _tenantContext = tenantContext;
        _userRepository = userRepository;
    }

    public async Task<PagedResult<GoodsReceiptDto>> GetGoodsReceiptsAsync(
        GoodsReceiptFilterQuery query,
        CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.CurrentTenantId ?? string.Empty;
        var effectiveBranchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, query.BranchId);
        var scopedQuery = new GoodsReceiptFilterQuery
        {
            BranchId = effectiveBranchId,
            SupplierId = query.SupplierId,
            Status = query.Status,
            Keyword = query.Keyword,
            FromDate = query.FromDate,
            ToDate = query.ToDate,
            IsTodayDelivery = query.IsTodayDelivery,
            PageIndex = query.PageIndex,
            PageSize = query.PageSize
        };
        return await _repository.GetPagedAsync(tenantId, scopedQuery, cancellationToken);
    }

    public async Task<GoodsReceiptDto> GetGoodsReceiptByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.CurrentTenantId ?? string.Empty;
        var receipt = await _repository.GetByIdAsync(tenantId, id, cancellationToken);
        if (receipt == null || receipt.IsDeleted)
        {
            throw new NotFoundException("Phiếu nhập kho", id);
        }

        BranchScopeGuard.EnsureCanAccessBranch(_tenantContext, receipt.BranchId);
        var dto = MapToDto(receipt);
        await EnrichUserNamesAsync(dto, cancellationToken);
        return dto;
    }

    public async Task<GoodsReceiptDto> CreateGoodsReceiptAsync(
        CreateGoodsReceiptCommand command,
        CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.CurrentTenantId ?? string.Empty;

        if (command.SupplierId == Guid.Empty)
        {
            throw new BusinessException("SUPPLIER_REQUIRED", "Vui lòng chọn nhà cung cấp.");
        }

        var supplier = await _repository.GetSupplierByIdAsync(tenantId, command.SupplierId, cancellationToken);
        if (supplier == null || supplier.IsDeleted)
        {
            throw new NotFoundException("Nhà cung cấp", command.SupplierId);
        }

        var branchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, command.BranchId)
                       ?? command.BranchId;
        if (branchId == Guid.Empty)
        {
            throw new BusinessException("BRANCH_REQUIRED", "Vui lòng chọn chi nhánh nhập hàng.");
        }

        if (supplier.BranchId.HasValue && supplier.BranchId != branchId)
            throw new BusinessException("SUPPLIER_BRANCH_MISMATCH", "Nhà cung cấp không thuộc chi nhánh nhập hàng.");

        var branch = await _repository.GetBranchByIdAsync(tenantId, branchId, cancellationToken);
        if (branch == null || branch.IsDeleted)
        {
            throw new NotFoundException("Chi nhánh", branchId);
        }

        if (command.Lines == null || command.Lines.Count == 0)
        {
            throw new BusinessException("LINES_REQUIRED", "Phiếu nhập kho bắt buộc phải có ít nhất 1 dòng sản phẩm.");
        }

        var actorUserId = await ResolveValidActorUserIdAsync(cancellationToken);
        var code = await _repository.GenerateCodeAsync(tenantId, cancellationToken);

        var receipt = new GoodsReceipt
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Code = code,
            SupplierId = supplier.Id,
            BranchId = branch.Id,
            Status = "DRAFT",
            ReceivedAtUtc = command.ReceivedAtUtc ?? DateTime.UtcNow,
            InvoiceNo = string.IsNullOrWhiteSpace(command.InvoiceNo) ? null : command.InvoiceNo.Trim(),
            ReceiverUserId = actorUserId,
            DiscountAmount = Math.Max(0, command.DiscountAmount),
            VatPercent = Math.Max(0, command.VatPercent),
            PaymentMethod = NormalizePaymentMethod(command.PaymentMethod),
            PaymentDueDate = command.PaymentDueDate,
            CreateApOnConfirm = true,
            Note = command.Note,
            CreatedAt = DateTime.UtcNow
        };

        var productsById = await LoadProductsForLinesAsync(tenantId, command.Lines, cancellationToken);
        BuildAndAllocateLines(tenantId, receipt, command.Lines, productsById);

        if (command.AutoComplete)
        {
            ValidateForCompletion(receipt, productsById);
            receipt.Status = "COMPLETED";
            receipt.ConfirmedByUserId = actorUserId;
            receipt.ConfirmedAtUtc = DateTime.UtcNow;

            await ApplyStockAndSupplierUpdatesAsync(tenantId, receipt, productsById, cancellationToken);
        }

        await _repository.AddAsync(receipt, cancellationToken);
        return await GetGoodsReceiptByIdAsync(receipt.Id, cancellationToken);
    }

    public async Task<GoodsReceiptDto> UpdateDraftGoodsReceiptAsync(
        Guid id,
        CreateGoodsReceiptCommand command,
        CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.CurrentTenantId ?? string.Empty;
        var receipt = await _repository.GetByIdAsync(tenantId, id, cancellationToken);
        if (receipt == null || receipt.IsDeleted)
        {
            throw new NotFoundException("Phiếu nhập kho", id);
        }

        BranchScopeGuard.EnsureCanAccessBranch(_tenantContext, receipt.BranchId);

        if (!string.Equals(receipt.Status, "DRAFT", StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException(
                "GRN_NOT_DRAFT",
                $"Chỉ được sửa phiếu nhập ở trạng thái nháp. Phiếu {receipt.Code} đang {receipt.Status}.");
        }

        if (command.SupplierId != Guid.Empty && command.SupplierId != receipt.SupplierId)
        {
            var supplier = await _repository.GetSupplierByIdAsync(tenantId, command.SupplierId, cancellationToken);
            if (supplier == null || supplier.IsDeleted)
            {
                throw new NotFoundException("Nhà cung cấp", command.SupplierId);
            }
            if (supplier.BranchId.HasValue && supplier.BranchId != receipt.BranchId)
                throw new BusinessException("SUPPLIER_BRANCH_MISMATCH", "Nhà cung cấp không thuộc chi nhánh nhập hàng.");
            receipt.SupplierId = supplier.Id;
        }

        if (command.Lines == null || command.Lines.Count == 0)
        {
            throw new BusinessException("LINES_REQUIRED", "Phiếu nhập kho bắt buộc phải có ít nhất 1 dòng sản phẩm.");
        }

        receipt.InvoiceNo = string.IsNullOrWhiteSpace(command.InvoiceNo) ? null : command.InvoiceNo.Trim();
        receipt.ReceivedAtUtc = command.ReceivedAtUtc ?? receipt.ReceivedAtUtc;
        receipt.DiscountAmount = Math.Max(0, command.DiscountAmount);
        receipt.VatPercent = Math.Max(0, command.VatPercent);
        receipt.PaymentMethod = NormalizePaymentMethod(command.PaymentMethod);
        receipt.PaymentDueDate = command.PaymentDueDate;
        receipt.Note = command.Note;
        receipt.UpdatedAt = DateTime.UtcNow;

        receipt.Lines.Clear();

        var productsById = await LoadProductsForLinesAsync(tenantId, command.Lines, cancellationToken);
        BuildAndAllocateLines(tenantId, receipt, command.Lines, productsById);

        if (command.AutoComplete)
        {
            var actorUserId = await ResolveValidActorUserIdAsync(cancellationToken);
            ValidateForCompletion(receipt, productsById);
            receipt.Status = "COMPLETED";
            receipt.ConfirmedByUserId = actorUserId;
            receipt.ConfirmedAtUtc = DateTime.UtcNow;

            await ApplyStockAndSupplierUpdatesAsync(tenantId, receipt, productsById, cancellationToken);
        }

        await _repository.UpdateAsync(receipt, cancellationToken);
        return await GetGoodsReceiptByIdAsync(receipt.Id, cancellationToken);
    }

    public async Task<GoodsReceiptDto> CompleteGoodsReceiptAsync(
        Guid id,
        CompleteGoodsReceiptCommand command,
        CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.CurrentTenantId ?? string.Empty;
        var receipt = await _repository.GetByIdAsync(tenantId, id, cancellationToken);
        if (receipt == null || receipt.IsDeleted)
        {
            throw new NotFoundException("Phiếu nhập kho", id);
        }

        BranchScopeGuard.EnsureCanAccessBranch(_tenantContext, receipt.BranchId);

        if (string.Equals(receipt.Status, "COMPLETED", StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException("ALREADY_COMPLETED", "Phiếu nhập kho này đã được hoàn tất trước đó.");
        }

        if (string.Equals(receipt.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException("CANNOT_COMPLETE_CANCELLED", "Không thể hoàn tất phiếu nhập kho đã bị hủy.");
        }

        var productIds = receipt.Lines.Select(l => l.ProductId).Distinct().ToList();
        var productsById = await _repository.GetProductsByIdsAsync(productIds, cancellationToken);

        ValidateForCompletion(receipt, productsById);

        var actorUserId = await ResolveValidActorUserIdAsync(cancellationToken);
        receipt.Status = "COMPLETED";
        receipt.ConfirmedByUserId = actorUserId;
        receipt.ConfirmedAtUtc = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(command?.Note))
        {
            receipt.Note = string.IsNullOrWhiteSpace(receipt.Note) ? command.Note : $"{receipt.Note} | {command.Note}";
        }
        receipt.UpdatedAt = DateTime.UtcNow;

        await ApplyStockAndSupplierUpdatesAsync(tenantId, receipt, productsById, cancellationToken);
        await _repository.UpdateAsync(receipt, cancellationToken);

        return await GetGoodsReceiptByIdAsync(receipt.Id, cancellationToken);
    }

    public async Task<GoodsReceiptDto> CancelGoodsReceiptAsync(
        Guid id,
        CancelGoodsReceiptCommand command,
        CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.CurrentTenantId ?? string.Empty;
        var receipt = await _repository.GetByIdAsync(tenantId, id, cancellationToken);
        if (receipt == null || receipt.IsDeleted)
        {
            throw new NotFoundException("Phiếu nhập kho", id);
        }

        BranchScopeGuard.EnsureCanAccessBranch(_tenantContext, receipt.BranchId);

        if (string.Equals(receipt.Status, "COMPLETED", StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException("CANNOT_CANCEL_COMPLETED", "Không cho phép hủy phiếu nhập kho đã ở trạng thái COMPLETED.");
        }

        if (string.Equals(receipt.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException("ALREADY_CANCELLED", "Phiếu nhập kho này đã bị hủy trước đó.");
        }

        if (string.IsNullOrWhiteSpace(command?.Reason))
        {
            throw new BusinessException("REASON_REQUIRED", "Bắt buộc phải ghi nhận lý do khi hủy phiếu nhập kho.");
        }

        receipt.Status = "CANCELLED";
        receipt.RejectedByUserId = await ResolveValidActorUserIdAsync(cancellationToken);
        receipt.RejectedAtUtc = DateTime.UtcNow;
        receipt.RejectionReason = command.Reason.Trim();
        receipt.UpdatedAt = DateTime.UtcNow;

        await _repository.UpdateAsync(receipt, cancellationToken);
        return await GetGoodsReceiptByIdAsync(receipt.Id, cancellationToken);
    }

    private async Task<IReadOnlyDictionary<Guid, Product>> LoadProductsForLinesAsync(
        string tenantId,
        IEnumerable<CreateGoodsReceiptLineCommand> lines,
        CancellationToken cancellationToken)
    {
        var productIds = lines
            .Where(l => l.ProductId != Guid.Empty)
            .Select(l => l.ProductId)
            .Distinct()
            .ToList();

        var productsById = await _repository.GetProductsByIdsAsync(productIds, cancellationToken);
        foreach (var pid in productIds)
        {
            if (!productsById.TryGetValue(pid, out var prod) || !string.Equals(prod.TenantId, tenantId, StringComparison.Ordinal))
            {
                throw new NotFoundException("Sản phẩm", pid);
            }
        }

        return productsById;
    }

    private static void BuildAndAllocateLines(
        string tenantId,
        GoodsReceipt receipt,
        List<CreateGoodsReceiptLineCommand> commandLines,
        IReadOnlyDictionary<Guid, Product> productsById)
    {
        var builtLines = new List<GoodsReceiptDetail>();

        foreach (var cmd in commandLines)
        {
            if (!productsById.TryGetValue(cmd.ProductId, out var product))
            {
                throw new NotFoundException("Sản phẩm", cmd.ProductId);
            }

            if (cmd.ManageBatch && !product.HasBatches)
            {
                product.HasBatches = true;
                product.UpdatedAt = DateTime.UtcNow;
            }

            var (unitId, unitName, conversionRate) = ResolveUnitAndRate(product, cmd.UnitId, cmd.UnitName, cmd.ConversionRate);
            var unitPrice = Math.Max(0, cmd.UnitPrice);

            var validBatches = cmd.Batches?.Where(b => b.AcceptedQty > 0).ToList();
            if (validBatches != null && validBatches.Count > 0)
            {
                foreach (var batch in validBatches)
                {
                    var qty = Math.Round(batch.AcceptedQty, 3);
                    var lineAmount = Math.Round(qty * unitPrice, 2);
                    builtLines.Add(new GoodsReceiptDetail
                    {
                        Id = Guid.NewGuid(),
                        TenantId = tenantId,
                        GoodsReceiptId = receipt.Id,
                        ProductId = product.Id,
                        UnitId = unitId,
                        UnitName = unitName,
                        ConversionRate = conversionRate,
                        DeliveredQty = qty,
                        AcceptedQty = qty,
                        UnitPrice = unitPrice,
                        LineAmount = lineAmount,
                        BatchCode = string.IsNullOrWhiteSpace(batch.BatchCode) ? null : batch.BatchCode.Trim(),
                        ManufactureDate = batch.ManufactureDate,
                        ExpiryDate = batch.ExpiryDate,
                        QualityStatus = NormalizeQualityStatus(cmd.QualityStatus),
                        Note = cmd.Note,
                        CreatedAt = DateTime.UtcNow
                    });
                }
            }
            else
            {
                var accepted = cmd.AcceptedQty > 0 ? cmd.AcceptedQty : cmd.DeliveredQty;
                var delivered = cmd.DeliveredQty > 0 ? cmd.DeliveredQty : accepted;
                var lineAmount = Math.Round(accepted * unitPrice, 2);

                builtLines.Add(new GoodsReceiptDetail
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    GoodsReceiptId = receipt.Id,
                    ProductId = product.Id,
                    UnitId = unitId,
                    UnitName = unitName,
                    ConversionRate = conversionRate,
                    DeliveredQty = Math.Round(delivered, 3),
                    AcceptedQty = Math.Round(accepted, 3),
                    UnitPrice = unitPrice,
                    LineAmount = lineAmount,
                    BatchCode = string.IsNullOrWhiteSpace(cmd.BatchCode) ? null : cmd.BatchCode.Trim(),
                    ManufactureDate = cmd.ManufactureDate,
                    ExpiryDate = cmd.ExpiryDate,
                    QualityStatus = NormalizeQualityStatus(cmd.QualityStatus),
                    Note = cmd.Note,
                    CreatedAt = DateTime.UtcNow
                });
            }
        }

        if (builtLines.Count == 0)
        {
            throw new BusinessException("LINES_REQUIRED", "Phiếu nhập kho cần ít nhất một dòng hàng có số lượng lớn hơn 0.");
        }

        var subTotal = builtLines.Sum(l => l.LineAmount);
        var discount = Math.Min(subTotal, Math.Max(0, receipt.DiscountAmount));
        var taxable = Math.Max(0, subTotal - discount);
        var vatAmount = Math.Round(taxable * receipt.VatPercent / 100m, 2);
        var grandTotal = taxable + vatAmount;

        receipt.SubTotal = subTotal;
        receipt.DiscountAmount = discount;
        receipt.VatAmount = vatAmount;
        receipt.GrandTotal = grandTotal;

        decimal allocatedDiscountSum = 0m;
        decimal allocatedVatSum = 0m;

        for (var i = 0; i < builtLines.Count; i++)
        {
            var line = builtLines[i];
            if (subTotal > 0)
            {
                var isLast = i == builtLines.Count - 1;
                line.DiscountAllocated = isLast
                    ? Math.Round(discount - allocatedDiscountSum, 2)
                    : Math.Round(discount * (line.LineAmount / subTotal), 2);
                line.VatAllocated = isLast
                    ? Math.Round(vatAmount - allocatedVatSum, 2)
                    : Math.Round(vatAmount * (line.LineAmount / subTotal), 2);
                allocatedDiscountSum += line.DiscountAllocated;
                allocatedVatSum += line.VatAllocated;
            }

            line.PurchaseUnitCost = line.AcceptedQty > 0
                ? Math.Round((line.LineAmount - line.DiscountAllocated + line.VatAllocated) / line.AcceptedQty, 4)
                : line.UnitPrice;

            receipt.Lines.Add(line);
        }
    }

    private static (Guid? UnitId, string UnitName, decimal ConversionRate) ResolveUnitAndRate(
        Product product,
        Guid? unitId,
        string? unitName,
        decimal? fallbackRate)
    {
        var activeUnits = product.Units?.Where(u => !u.IsDeleted).ToList() ?? new List<ProductUnit>();

        ProductUnit? matched = null;
        if (unitId.HasValue && unitId.Value != Guid.Empty)
        {
            matched = activeUnits.FirstOrDefault(u => u.Id == unitId.Value);
        }

        if (matched == null && !string.IsNullOrWhiteSpace(unitName))
        {
            var normalized = unitName.Trim();
            matched = activeUnits.FirstOrDefault(u =>
                string.Equals(u.UnitName?.Trim(), normalized, StringComparison.OrdinalIgnoreCase));
        }

        if (matched != null)
        {
            var rate = matched.ConversionRate > 0 ? matched.ConversionRate : 1m;
            var name = !string.IsNullOrWhiteSpace(matched.UnitName) ? matched.UnitName.Trim() : (product.BaseUnit ?? "Cái");
            return (matched.Id, name, rate);
        }

        var resolvedName = !string.IsNullOrWhiteSpace(unitName)
            ? unitName.Trim()
            : (!string.IsNullOrWhiteSpace(product.BaseUnit) ? product.BaseUnit.Trim() : "Cái");

        var resolvedRate = fallbackRate is > 0 ? fallbackRate.Value : 1m;
        if (!string.IsNullOrWhiteSpace(product.BaseUnit)
            && string.Equals(resolvedName, product.BaseUnit.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            resolvedRate = 1m;
        }

        return (null, resolvedName, resolvedRate);
    }

    private static void ValidateForCompletion(
        GoodsReceipt receipt,
        IReadOnlyDictionary<Guid, Product> productsById)
    {
        if (receipt.Lines.Count == 0 || receipt.Lines.All(l => l.AcceptedQty <= 0))
        {
            throw new BusinessException("ZERO_ACCEPTED_QTY", "Không thể hoàn tất phiếu nhập kho khi chưa có sản phẩm nào có số lượng nhập > 0.");
        }

        foreach (var line in receipt.Lines.Where(l => l.AcceptedQty > 0))
        {
            productsById.TryGetValue(line.ProductId, out var product);
            var hasBatches = product?.HasBatches ?? false;
            var productName = product?.Name ?? "Sản phẩm";

            if (hasBatches)
            {
                if (!line.ExpiryDate.HasValue)
                {
                    throw new BusinessException("EXPIRY_DATE_REQUIRED", $"Sản phẩm '{productName}' quản lý theo lô nên bắt buộc có Hạn sử dụng (HSD).");
                }
                if (string.IsNullOrWhiteSpace(line.BatchCode))
                {
                    line.BatchCode = line.ExpiryDate.Value.Date.ToString("yyyyMMdd");
                }
            }

            if (line.ExpiryDate.HasValue && line.ManufactureDate.HasValue
                && line.ExpiryDate.Value.Date <= line.ManufactureDate.Value.Date)
            {
                throw new BusinessException("INVALID_BATCH_DATES", $"Sản phẩm '{productName}': Hạn sử dụng phải lớn hơn Ngày sản xuất.");
            }
        }
    }

    private async Task ApplyStockAndSupplierUpdatesAsync(
        string tenantId,
        GoodsReceipt receipt,
        IReadOnlyDictionary<Guid, Product> productsById,
        CancellationToken cancellationToken)
    {
        var productQtyTracker = new Dictionary<Guid, decimal>();

        foreach (var line in receipt.Lines.Where(l => l.AcceptedQty > 0))
        {
            var product = productsById.TryGetValue(line.ProductId, out var loadedProd)
                ? loadedProd
                : line.Product ?? await _repository.GetProductByIdAsync(tenantId, line.ProductId, cancellationToken);

            var hasBatches = product?.HasBatches ?? false;
            var conversionRate = line.ConversionRate > 0 ? line.ConversionRate : 1m;
            var stockQtyDelta = Math.Round(line.AcceptedQty * conversionRate, 3);
            var purchaseCostPerStockUnit = conversionRate > 0
                ? Math.Round(line.PurchaseUnitCost / conversionRate, 4)
                : line.PurchaseUnitCost;

            if (!hasBatches)
            {
                line.ManufactureDate = null;
                line.ExpiryDate = null;
            }
            else if (line.ExpiryDate.HasValue)
            {
                line.ExpiryDate = DateTime.SpecifyKind(line.ExpiryDate.Value.Date, DateTimeKind.Unspecified);
            }

            // Tính tồn hiện có của SP trước khi cộng dòng này để cập nhật giá vốn bình quân trên Product.CostPrice
            if (product != null && !productQtyTracker.ContainsKey(product.Id))
            {
                productQtyTracker[product.Id] = Math.Max(0m, await _repository.GetTotalProductStockAsync(tenantId, product.Id, cancellationToken));
            }

            var isQuarantined = string.Equals(line.QualityStatus, "QUARANTINED", StringComparison.OrdinalIgnoreCase);

            var stock = await _repository.GetBranchStockByExpiryAsync(
                tenantId,
                receipt.BranchId,
                line.ProductId,
                hasBatches ? line.ExpiryDate : null,
                cancellationToken);

            if (stock != null)
            {
                var (normExpiry, normBatchCode) = Inventory.BranchStockAvailability.ResolveLotIdentity(hasBatches, line.ExpiryDate, stock.Id);
                stock.ExpiryDate = normExpiry;
                stock.BatchCode = normBatchCode;
                if (!isQuarantined)
                {
                    stock.QuantityOnHand = Math.Max(0m, stock.QuantityOnHand) + stockQtyDelta;
                }
                stock.UpdatedAt = DateTime.UtcNow;
                line.BatchCode = stock.BatchCode;
                line.BranchStockId = stock.Id;
            }
            else
            {
                var newStockId = Domain.Common.Uuid7.NewGuid();
                var (normExpiry, normBatchCode) = Inventory.BranchStockAvailability.ResolveLotIdentity(hasBatches, line.ExpiryDate, newStockId);
                var newStock = new BranchStock
                {
                    Id = newStockId,
                    TenantId = tenantId,
                    BranchId = receipt.BranchId,
                    ProductId = line.ProductId,
                    BatchCode = normBatchCode,
                    ExpiryDate = normExpiry,
                    QuantityOnHand = isQuarantined ? 0m : stockQtyDelta,
                    CreatedAt = DateTime.UtcNow
                };
                await _repository.AddBranchStockAsync(newStock, cancellationToken);
                line.BatchCode = newStock.BatchCode;
                line.BranchStockId = newStock.Id;
            }

            if (product != null)
            {
                if (!isQuarantined && purchaseCostPerStockUnit > 0)
                {
                    var prevTotalQty = productQtyTracker.GetValueOrDefault(product.Id, 0m);
                    var prevCost = product.CostPrice ?? 0m;
                    var nextTotalQty = prevTotalQty + stockQtyDelta;
                    product.CostPrice = prevTotalQty > 0m && prevCost > 0m && nextTotalQty > 0m
                        ? Math.Round(((prevTotalQty * prevCost) + (stockQtyDelta * purchaseCostPerStockUnit)) / nextTotalQty, 2, MidpointRounding.AwayFromZero)
                        : Math.Round(purchaseCostPerStockUnit, 2, MidpointRounding.AwayFromZero);
                    product.UpdatedAt = DateTime.UtcNow;
                    productQtyTracker[product.Id] = nextTotalQty;
                }
                await _repository.EnsureActiveBranchProductAsync(tenantId, receipt.BranchId, product, cancellationToken);
            }
        }

        if (receipt.CreateApOnConfirm && receipt.GrandTotal > 0)
        {
            var supplier = await _repository.GetSupplierByIdAsync(tenantId, receipt.SupplierId, cancellationToken);
            if (supplier != null)
            {
                var isImmediatePaid = string.Equals(receipt.PaymentMethod, "CASH", StringComparison.OrdinalIgnoreCase)
                                   || string.Equals(receipt.PaymentMethod, "BANK", StringComparison.OrdinalIgnoreCase);

                var txDate = receipt.ConfirmedAtUtc ?? DateTime.UtcNow;
                var actor = await ResolveActorDisplayNameAsync(receipt.ConfirmedByUserId, receipt.ConfirmedByUser, cancellationToken);
                var currentDebt = await _repository.GetSupplierDebtAsync(tenantId, supplier.Id, cancellationToken);
                var debtAfterInvoice = currentDebt + receipt.GrandTotal;

                await _repository.AddSupplierLedgerAsync(new SupplierDebtHistory
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    SupplierId = supplier.Id,
                    BranchId = receipt.BranchId,
                    GoodsReceiptId = receipt.Id,
                    TransactionDate = txDate,
                    DocType = APDocType.PurchaseInvoice,
                    DocNo = receipt.Code,
                    Description = $"Nhập kho trực tiếp theo phiếu {receipt.Code}",
                    Amount = receipt.GrandTotal,
                    Direction = 1,
                    BalanceAfter = debtAfterInvoice,
                    CreatedByName = actor,
                    IdempotencyKey = $"GRN-CONFIRM-{receipt.Id}",
                    CreatedAt = DateTime.UtcNow
                }, cancellationToken);

                if (isImmediatePaid)
                {
                    var payMethod = string.Equals(receipt.PaymentMethod, "CASH", StringComparison.OrdinalIgnoreCase)
                        ? "CASH"
                        : "BANK_TRANSFER";

                    await _repository.AddSupplierLedgerAsync(new SupplierDebtHistory
                    {
                        Id = Guid.NewGuid(),
                        TenantId = tenantId,
                        SupplierId = supplier.Id,
                        BranchId = receipt.BranchId,
                        GoodsReceiptId = receipt.Id,
                        TransactionDate = txDate,
                        DocType = APDocType.PaymentVoucher,
                        DocNo = $"PAY-{receipt.Code}",
                        Description = $"Thanh toán ngay khi nhập kho {receipt.Code}",
                        Amount = receipt.GrandTotal,
                        Direction = -1,
                        BalanceAfter = currentDebt,
                        CreatedByName = actor,
                        IdempotencyKey = $"GRN-CONFIRM-{receipt.Id}-PAY",
                        PaymentMethod = payMethod,
                        CreatedAt = DateTime.UtcNow
                    }, cancellationToken);
                }

            }
        }
    }

    private async Task<string> ResolveValidActorUserIdAsync(CancellationToken cancellationToken = default)
    {
        var rawUserId = (_tenantContext.CurrentRawUserId ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(rawUserId)
            && await _repository.UserExistsAsync(rawUserId, cancellationToken))
        {
            return rawUserId;
        }

        if (_tenantContext.CurrentUserId != Guid.Empty)
        {
            var strId = _tenantContext.CurrentUserId.ToString();
            if (await _repository.UserExistsAsync(strId, cancellationToken))
            {
                return strId;
            }
        }

        var role = (_tenantContext.CurrentRole ?? string.Empty).Trim().ToUpperInvariant();
        var isStaff = role is "EMPLOYEE" or "STAFF" or "CASHIER";
        var candidates = isStaff
            ? new[] { "usr_cashier", "user-cashier-001", "user-employee-001", "usr_store_owner", "user-owner-001" }
            : new[] { "usr_store_owner", "user-owner-001", "usr_cashier", "user-cashier-001" };

        foreach (var id in candidates)
        {
            if (await _repository.UserExistsAsync(id, cancellationToken))
            {
                return id;
            }
        }

        throw new BusinessException(
            "ACTOR_USER_MISSING",
            "Không xác định được người dùng hợp lệ để ghi nhận phiếu nhập kho. Vui lòng đăng nhập lại.");
    }

    private async Task EnrichUserNamesAsync(GoodsReceiptDto dto, CancellationToken cancellationToken)
    {
        if (_userRepository == null) return;

        var missingIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(dto.ReceiverName) && !string.IsNullOrWhiteSpace(dto.ReceiverUserId))
            missingIds.Add(dto.ReceiverUserId.Trim());
        if (string.IsNullOrWhiteSpace(dto.ConfirmedByName) && !string.IsNullOrWhiteSpace(dto.ConfirmedByUserId))
            missingIds.Add(dto.ConfirmedByUserId.Trim());
        if (string.IsNullOrWhiteSpace(dto.CancelledByName) && !string.IsNullOrWhiteSpace(dto.CancelledByUserId))
            missingIds.Add(dto.CancelledByUserId.Trim());

        if (missingIds.Count == 0) return;

        var idList = missingIds.ToList();
        var users = await _userRepository.FindAsync(u => idList.Contains(u.Id), cancellationToken);
        var nameById = users
            .GroupBy(u => u.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => ResolveUserDisplayName(g.First()), StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(dto.ReceiverName) && !string.IsNullOrWhiteSpace(dto.ReceiverUserId)
            && nameById.TryGetValue(dto.ReceiverUserId.Trim(), out var rName))
            dto.ReceiverName = rName;
        if (string.IsNullOrWhiteSpace(dto.ConfirmedByName) && !string.IsNullOrWhiteSpace(dto.ConfirmedByUserId)
            && nameById.TryGetValue(dto.ConfirmedByUserId.Trim(), out var cName))
            dto.ConfirmedByName = cName;
        if (string.IsNullOrWhiteSpace(dto.CancelledByName) && !string.IsNullOrWhiteSpace(dto.CancelledByUserId)
            && nameById.TryGetValue(dto.CancelledByUserId.Trim(), out var xName))
            dto.CancelledByName = xName;
    }

    private async Task<string> ResolveActorDisplayNameAsync(string? userId, User? loadedUser, CancellationToken ct)
    {
        var fromNav = ResolveUserDisplayName(loadedUser);
        if (!string.IsNullOrWhiteSpace(fromNav)) return fromNav;

        if (_userRepository != null && !string.IsNullOrWhiteSpace(userId))
        {
            var users = await _userRepository.FindAsync(u => u.Id == userId.Trim(), ct);
            var name = ResolveUserDisplayName(users.FirstOrDefault());
            if (!string.IsNullOrWhiteSpace(name)) return name;
        }

        return string.IsNullOrWhiteSpace(userId) ? "Hệ thống" : userId;
    }

    private static string? ResolveUserDisplayName(User? user)
    {
        if (user == null) return null;
        if (!string.IsNullOrWhiteSpace(user.FullName)) return user.FullName.Trim();
        if (!string.IsNullOrWhiteSpace(user.UserName)) return user.UserName.Trim();
        return string.IsNullOrWhiteSpace(user.Email) ? null : user.Email.Trim();
    }

    private static string NormalizePaymentMethod(string? method)
    {
        var normalized = string.IsNullOrWhiteSpace(method) ? "AP" : method.Trim().ToUpperInvariant();
        return normalized is "CASH" or "BANK" or "AP" ? normalized : "AP";
    }

    private static string NormalizeQualityStatus(string? qualityStatus)
    {
        var normalized = string.IsNullOrWhiteSpace(qualityStatus) ? "ACCEPTED" : qualityStatus.Trim().ToUpperInvariant();
        return normalized is "ACCEPTED" or "QUARANTINED" ? normalized : "ACCEPTED";
    }

    private static GoodsReceiptDto MapToDto(GoodsReceipt gr)
    {
        return new GoodsReceiptDto
        {
            Id = gr.Id,
            Code = gr.Code,
            SupplierId = gr.SupplierId,
            SupplierCode = gr.Supplier?.Code ?? string.Empty,
            SupplierName = gr.Supplier?.Name ?? string.Empty,
            BranchId = gr.BranchId,
            BranchCode = gr.Branch?.BranchCode ?? string.Empty,
            BranchName = gr.Branch?.Name ?? string.Empty,
            Status = gr.Status,
            ReceivedAtUtc = gr.ReceivedAtUtc,
            InvoiceNo = gr.InvoiceNo,
            ReceiverUserId = gr.ReceiverUserId,
            ReceiverName = ResolveUserDisplayName(gr.ReceiverUser),
            ConfirmedByUserId = gr.ConfirmedByUserId,
            ConfirmedByName = ResolveUserDisplayName(gr.ConfirmedByUser),
            ConfirmedAtUtc = gr.ConfirmedAtUtc,
            CancelledByUserId = gr.RejectedByUserId,
            CancelledByName = ResolveUserDisplayName(gr.RejectedByUser),
            CancelledAtUtc = gr.RejectedAtUtc,
            CancellationReason = gr.RejectionReason,
            SubTotal = gr.SubTotal,
            DiscountAmount = gr.DiscountAmount,
            VatPercent = gr.VatPercent,
            VatAmount = gr.VatAmount,
            GrandTotal = gr.GrandTotal,
            PaymentMethod = gr.PaymentMethod,
            PaymentDueDate = gr.PaymentDueDate,
            TotalItems = gr.Lines.Count,
            TotalReceivedQty = gr.Lines.Sum(l => l.DeliveredQty),
            TotalAcceptedQty = gr.Lines.Sum(l => l.AcceptedQty),
            Note = gr.Note,
            Lines = gr.Lines.Select(l => new GoodsReceiptLineDto
            {
                Id = l.Id,
                ProductId = l.ProductId,
                ProductCode = l.Product?.ProductCode ?? string.Empty,
                ProductName = l.Product?.Name ?? string.Empty,
                UnitId = l.UnitId,
                Unit = ResolveInboundUnit(l.UnitName, l.Product),
                UnitName = ResolveInboundUnit(l.UnitName, l.Product),
                ConversionRate = l.ConversionRate > 0 ? l.ConversionRate : 1m,
                HasBatches = l.Product?.HasBatches ?? false,
                DeliveredQty = l.DeliveredQty,
                AcceptedQty = l.AcceptedQty,
                UnitPrice = l.UnitPrice,
                LineAmount = l.LineAmount,
                BatchCode = l.BatchCode,
                ManufactureDate = l.ManufactureDate,
                ExpiryDate = l.ExpiryDate,
                DiscountAllocated = l.DiscountAllocated,
                VatAllocated = l.VatAllocated,
                PurchaseUnitCost = l.PurchaseUnitCost,
                QualityStatus = l.QualityStatus,
                Note = l.Note
            }).ToList()
        };
    }

    private static string ResolveInboundUnit(string? unitName, Product? product)
    {
        if (!string.IsNullOrWhiteSpace(unitName))
        {
            return unitName.Trim();
        }

        if (product?.Units != null)
        {
            var active = product.Units.Where(u => !u.IsDeleted).ToList();
            var purchase = active.FirstOrDefault(u => u.IsPurchaseUnit)
                           ?? active.FirstOrDefault(u => u.IsBaseUnit);
            if (purchase != null && !string.IsNullOrWhiteSpace(purchase.UnitName))
            {
                return purchase.UnitName.Trim();
            }
        }

        return string.IsNullOrWhiteSpace(product?.BaseUnit) ? "Cái" : product!.BaseUnit.Trim();
    }
}
