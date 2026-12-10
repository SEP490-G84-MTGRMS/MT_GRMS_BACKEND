using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation;
using MT_GRMS.Application.Auth;
using MT_GRMS.Application.Branches;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.GoodsReceipts.Dtos;
using MT_GRMS.Application.GoodsReceipts.Validators;
using MT_GRMS.Application.Suppliers;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.GoodsReceipts;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.GoodsReceipts;

/// <summary>
/// Service điều phối nghiệp vụ Nhập hàng (GoodsReceipt):
/// - Validate qua FluentValidation (GoodsReceiptValidators).
/// - Tính giá vốn & phân bổ giảm giá qua GoodsReceiptCostCalculator.
/// - Điều phối transaction (Serializable) cập nhật GoodsReceipts, Products, BranchStocks, SupplierDebtHistories và Cashbook.
/// </summary>
public class GoodsReceiptService : IGoodsReceiptService
{
    private const string StatusDraft = "DRAFT";
    private const string StatusCompleted = "COMPLETED";
    private const string StatusCancelled = "CANCELLED";
    private const string PaymentCash = "CASH";
    private const string PaymentBankTransfer = "BANK_TRANSFER";

    private readonly IGoodsReceiptRepository _receiptRepo;
    private readonly IBranchRepository _branchRepo;
    private readonly ISupplierRepository _supplierRepo;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext _tenantContext;
    private readonly ICashbookService? _cashbookService;
    private readonly IUserRepository? _userRepository;
    private readonly IGoodsReceiptReturnRepository? _returnRepo;

    public GoodsReceiptService(
        IGoodsReceiptRepository receiptRepo,
        IBranchRepository branchRepo,
        ISupplierRepository supplierRepo,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext,
        ICashbookService? cashbookService = null,
        IUserRepository? userRepository = null,
        IGoodsReceiptReturnRepository? returnRepo = null)
    {
        _receiptRepo = receiptRepo;
        _branchRepo = branchRepo;
        _supplierRepo = supplierRepo;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
        _cashbookService = cashbookService;
        _userRepository = userRepository;
        _returnRepo = returnRepo;
    }

    public async Task<PagedResult<GoodsReceiptDto>> GetPagedAsync(GoodsReceiptQueryFilter filter, CancellationToken ct = default)
    {
        var effectiveBranchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, filter.BranchId);
        var (items, total) = await _receiptRepo.GetPagedAsync(filter, effectiveBranchId, ct);
        var userNames = await LoadTenantUserDisplayNamesAsync(items, ct);

        return new PagedResult<GoodsReceiptDto>
        {
            Items = items.Select(r => MapToDto(r, ResolveCreatedByName(r.CreatedBy, userNames))).ToList(),
            Page = Math.Max(1, filter.PageIndex),
            PageSize = Math.Clamp(filter.PageSize, 1, 100),
            TotalItems = total
        };
    }

    public async Task<GoodsReceiptDto?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var receipt = await _receiptRepo.GetByIdWithDetailsAsync(id, ct);
        if (receipt == null) return null;

        BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, receipt.BranchId);
        var userNames = await LoadTenantUserDisplayNamesAsync(new[] { receipt }, ct);

        Dictionary<Guid, decimal>? returnedBaseByDetail = null;
        Dictionary<Guid, decimal>? availableStockBaseById = null;

        if (IsStatus(receipt, StatusCompleted))
        {
            var activeLines = receipt.Lines.Where(l => !l.IsDeleted).ToList();
            if (_returnRepo != null && activeLines.Count > 0)
            {
                var detailIds = activeLines.Select(l => l.Id).ToList();
                returnedBaseByDetail = await _returnRepo.GetReturnedBaseQtyByDetailIdsAsync(detailIds, ct);
            }

            var stockIds = activeLines
                .Where(l => l.BranchStockId.HasValue)
                .Select(l => l.BranchStockId!.Value)
                .Distinct()
                .ToList();

            if (stockIds.Count > 0)
            {
                var stocks = await _receiptRepo.GetBranchStocksByIdsAsync(stockIds, ct);
                availableStockBaseById = stocks.ToDictionary(
                    s => s.Id,
                    s => Math.Max(0m, s.QuantityOnHand));
            }
        }

        return MapToDto(
            receipt,
            ResolveCreatedByName(receipt.CreatedBy, userNames),
            returnedBaseByDetail,
            availableStockBaseById);
    }

    public async Task<GoodsReceiptDto> CreateAsync(CreateGoodsReceiptRequest request, CancellationToken ct = default)
    {
        await ValidateAsync(new CreateGoodsReceiptRequestValidator(), request, ct);
        var branchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, request.BranchId) ?? request.BranchId;

        var receiptId = await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var products = await ValidateAndLoadMasterDataAsync(branchId, request.SupplierId, request.Lines, token);
            if (!request.IsDraft)
                ValidateBatchRequirements(request.Lines, products);

            var calculation = GoodsReceiptCostCalculator.CalculateLinesAndTotals(request.Lines, request.DiscountAmount, products);
            var (paidAmount, paymentMethod) = NormalizeAndValidatePayment(request.PaidAmount, request.PaymentMethod, calculation.GrandTotal);

            var nowUtc = DateTime.UtcNow;
            var actorId = ResolveCurrentUserId();

            var receipt = new GoodsReceipt
            {
                TenantId = _tenantContext.CurrentTenantId,
                Code = await GenerateReceiptCodeAsync(nowUtc, token),
                BranchId = branchId,
                SupplierId = request.SupplierId,
                Status = request.IsDraft ? StatusDraft : StatusCompleted,
                InvoiceNo = NormalizeOptionalText(request.InvoiceNo),
                SubTotal = calculation.SubTotal,
                DiscountAmount = request.DiscountAmount,
                SupplierExpenseAmount = 0m,
                GrandTotal = calculation.GrandTotal,
                PaidAmount = paidAmount,
                PaymentMethod = paymentMethod,
                Note = NormalizeOptionalText(request.Note),
                CreatedBy = actorId,
                CreatedAt = nowUtc,
                Lines = calculation.Lines.Select(x => x.Detail).ToList()
            };

            foreach (var line in calculation.Lines)
            {
                line.Detail.TenantId = _tenantContext.CurrentTenantId;
                line.Detail.GoodsReceiptId = receipt.Id;
                line.Detail.CreatedBy = actorId;
                line.Detail.CreatedAt = nowUtc;
            }

            await _receiptRepo.AddAsync(receipt, token);

            if (!request.IsDraft)
                await ApplyCompletionSideEffectsAsync(receipt, calculation.Lines, products, request.CashbookAccountId, token);

            await _unitOfWork.SaveChangesAsync(token);
            return receipt.Id;
        }, ct, IsolationLevel.Serializable);

        return (await GetByIdAsync(receiptId, ct))!;
    }

    public async Task<GoodsReceiptDto> UpdateDraftAsync(Guid id, UpdateDraftGoodsReceiptRequest request, CancellationToken ct = default)
    {
        await ValidateAsync(new UpdateDraftGoodsReceiptRequestValidator(), request, ct);
        var branchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, request.BranchId) ?? request.BranchId;

        await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var receipt = await LoadReceiptForMutationAsync(id, request.RowVersion, token);
            EnsureStatus(receipt, StatusDraft, "GRN_NOT_EDITABLE", "Chỉ được phép chỉnh sửa phiếu nhập ở trạng thái DRAFT.");

            var products = await ValidateAndLoadMasterDataAsync(branchId, request.SupplierId, request.Lines, token);
            if (!request.IsDraft)
                ValidateBatchRequirements(request.Lines, products);

            var calculation = GoodsReceiptCostCalculator.CalculateLinesAndTotals(request.Lines, request.DiscountAmount, products);
            var (paidAmount, paymentMethod) = NormalizeAndValidatePayment(request.PaidAmount, request.PaymentMethod, calculation.GrandTotal);

            var nowUtc = DateTime.UtcNow;
            var actorId = ResolveCurrentUserId();

            receipt.BranchId = branchId;
            receipt.SupplierId = request.SupplierId;
            receipt.InvoiceNo = NormalizeOptionalText(request.InvoiceNo);
            receipt.SubTotal = calculation.SubTotal;
            receipt.DiscountAmount = request.DiscountAmount;
            receipt.SupplierExpenseAmount = 0m;
            receipt.GrandTotal = calculation.GrandTotal;
            receipt.PaidAmount = paidAmount;
            receipt.PaymentMethod = paymentMethod;
            receipt.Note = NormalizeOptionalText(request.Note);
            receipt.UpdatedAt = nowUtc;
            receipt.RowVersion++;

            var replacementLines = calculation.Lines.Select(x =>
            {
                x.Detail.TenantId = _tenantContext.CurrentTenantId;
                x.Detail.GoodsReceiptId = receipt.Id;
                x.Detail.CreatedBy = actorId;
                x.Detail.CreatedAt = nowUtc;
                return x.Detail;
            }).ToList();

            await _receiptRepo.ReplaceLinesAsync(receipt, replacementLines, token);
            await _unitOfWork.SaveChangesAsync(token);
        }, ct, IsolationLevel.Serializable);

        return (await GetByIdAsync(id, ct))!;
    }

    public async Task<GoodsReceiptDto> CompleteAsync(Guid id, CompleteGoodsReceiptRequest? request = null, CancellationToken ct = default)
    {
        await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var receipt = await LoadReceiptForMutationAsync(id, request?.RowVersion, token);
            if (IsStatus(receipt, StatusCompleted))
                throw new BusinessException("GRN_ALREADY_COMPLETED", "Phiếu nhập này đã được hoàn thành.");
            EnsureStatus(receipt, StatusDraft, "GRN_NOT_EDITABLE", "Chỉ có thể hoàn thành phiếu ở trạng thái DRAFT.");

            var activeLines = receipt.Lines.Where(l => !l.IsDeleted).ToList();
            if (activeLines.Count == 0)
                throw new BusinessException("VALIDATION_ERROR", "Phiếu nhập phải có ít nhất 1 dòng hàng hóa.");

            if (!receipt.SupplierId.HasValue || receipt.SupplierId.Value == Guid.Empty)
                throw new BusinessException("VALIDATION_ERROR", "Vui lòng chọn nhà cung cấp trước khi hoàn thành phiếu nhập.");

            var lineRequests = activeLines.Select(ToLineRequest).ToList();
            var products = await ValidateAndLoadMasterDataAsync(receipt.BranchId, receipt.SupplierId.Value, lineRequests, token);
            ValidateBatchRequirements(lineRequests, products);
            var calculation = GoodsReceiptCostCalculator.CalculateLinesAndTotals(lineRequests, receipt.DiscountAmount, products);

            var nowUtc = DateTime.UtcNow;
            var boundLines = BindComputedValuesToExistingLines(activeLines, calculation.Lines, nowUtc);
            var (paidAmount, paymentMethod) = NormalizeAndValidatePayment(
                request?.PaidAmount ?? receipt.PaidAmount,
                request?.PaymentMethod ?? receipt.PaymentMethod,
                calculation.GrandTotal);

            receipt.SubTotal = calculation.SubTotal;
            receipt.GrandTotal = calculation.GrandTotal;
            receipt.PaidAmount = paidAmount;
            receipt.PaymentMethod = paymentMethod;
            if (!string.IsNullOrWhiteSpace(request?.Note)) receipt.Note = request.Note.Trim();
            receipt.Status = StatusCompleted;
            receipt.CreatedAt = nowUtc; // Mốc thời gian hoàn thành nhập hàng chính thức
            receipt.CreatedBy = ResolveCurrentUserId() ?? receipt.CreatedBy;
            receipt.UpdatedAt = nowUtc;
            receipt.RowVersion++;

            await ApplyCompletionSideEffectsAsync(receipt, boundLines, products, request?.CashbookAccountId, token);
            await _unitOfWork.SaveChangesAsync(token);
        }, ct, IsolationLevel.Serializable);

        return (await GetByIdAsync(id, ct))!;
    }

    public async Task<GoodsReceiptDto> CancelAsync(Guid id, CancelGoodsReceiptRequest request, CancellationToken ct = default)
    {
        await ValidateAsync(new CancelGoodsReceiptRequestValidator(), request, ct);

        await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var receipt = await LoadReceiptForMutationAsync(id, request.RowVersion, token);
            if (IsStatus(receipt, StatusCancelled))
                throw new BusinessException("GRN_ALREADY_CANCELLED", "Phiếu nhập này đã bị hủy trước đó.");

            var nowUtc = DateTime.UtcNow;
            var reason = request.Reason.Trim();

            if (IsStatus(receipt, StatusCompleted))
                await ReverseCompletedReceiptAsync(receipt, reason, request.RefundToCashbook, request.RefundCashbookAccountId, nowUtc, token);

            receipt.Status = StatusCancelled;
            receipt.CancelledByUserId = _tenantContext.CurrentRawUserId ?? _tenantContext.CurrentUserId.ToString();
            receipt.CancelledAtUtc = nowUtc;
            receipt.CancellationReason = reason;
            receipt.UpdatedAt = nowUtc;
            receipt.RowVersion++;

            await _unitOfWork.SaveChangesAsync(token);
        }, ct, IsolationLevel.Serializable);

        return (await GetByIdAsync(id, ct))!;
    }

    public async Task DeleteDraftAsync(Guid id, CancellationToken ct = default)
    {
        await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var receipt = await LoadReceiptForMutationAsync(id, expectedRowVersion: null, token);
            EnsureStatus(receipt, StatusDraft, "GRN_NOT_EDITABLE", "Chỉ được phép xóa phiếu nhập ở trạng thái DRAFT.");

            var nowUtc = DateTime.UtcNow;
            receipt.IsDeleted = true;
            receipt.UpdatedAt = nowUtc;
            foreach (var line in receipt.Lines)
            {
                line.IsDeleted = true;
                line.UpdatedAt = nowUtc;
            }

            await _unitOfWork.SaveChangesAsync(token);
        }, ct);
    }

    // ==================== TRANSACTION SIDE EFFECTS ====================

    private async Task ApplyCompletionSideEffectsAsync(
        GoodsReceipt receipt,
        IReadOnlyList<GoodsReceiptCostCalculator.CalculatedLine> lines,
        IReadOnlyDictionary<Guid, Product> products,
        Guid? cashbookAccountId,
        CancellationToken ct)
    {
        var nowUtc = receipt.CreatedAt;
        var productIds = lines.Select(x => x.Detail.ProductId).Distinct().ToList();
        var oldStockQtyByProduct = await _receiptRepo.GetStockQuantityByProductAsync(receipt.BranchId, productIds, ct);

        // 1. Cập nhật giá vốn bình quân gia quyền cho từng SKU
        foreach (var group in lines.GroupBy(x => x.Detail.ProductId))
        {
            var product = products[group.Key];
            product.CostPrice = GoodsReceiptCostCalculator.CalculateNewWeightedAverageCost(
                product.ProductCode,
                oldStockQtyByProduct.GetValueOrDefault(group.Key, 0m),
                product.CostPrice,
                group.Sum(x => x.BaseQty),
                group.Sum(x => x.NetCost));
            product.UpdatedAt = nowUtc;
        }

        // 2. Cộng dồn tồn kho BranchStock theo quy tắc HSD (HasBatches = true) hoặc UID duy nhất (HasBatches = false)
        var existingStocks = await _receiptRepo.GetBranchStocksByBranchAndProductsAsync(receipt.BranchId, productIds, ct);
        var stockByLotKey = new Dictionary<(Guid ProductId, DateTime? ExpiryDate), BranchStock>();
        foreach (var existing in existingStocks)
        {
            var key = (existing.ProductId, existing.ExpiryDate?.Date);
            stockByLotKey.TryAdd(key, existing);
        }

        var newStocks = new List<BranchStock>();
        foreach (var item in lines)
        {
            var product = products[item.Detail.ProductId];
            var hasBatches = product.HasBatches;
            DateTime? normalizedExpiry = hasBatches && item.Detail.ExpiryDate.HasValue
                ? DateTime.SpecifyKind(item.Detail.ExpiryDate.Value.Date, DateTimeKind.Unspecified)
                : null;
            var lotKey = (item.Detail.ProductId, normalizedExpiry);

            if (stockByLotKey.TryGetValue(lotKey, out var stock))
            {
                var (normExp, normBatchCode) = Inventory.BranchStockAvailability.ResolveLotIdentity(hasBatches, normalizedExpiry, stock.Id);
                stock.ExpiryDate = normExp;
                stock.BatchCode = normBatchCode;
                stock.QuantityOnHand = Math.Max(0m, stock.QuantityOnHand) + item.BaseQty;
                stock.UpdatedAt = nowUtc;
                item.Detail.BranchStockId = stock.Id;
            }
            else
            {
                var newStockId = Domain.Common.Uuid7.NewGuid();
                var (normExp, normBatchCode) = Inventory.BranchStockAvailability.ResolveLotIdentity(hasBatches, normalizedExpiry, newStockId);
                var newStock = new BranchStock
                {
                    Id = newStockId,
                    TenantId = _tenantContext.CurrentTenantId,
                    BranchId = receipt.BranchId,
                    ProductId = item.Detail.ProductId,
                    BatchCode = normBatchCode,
                    ExpiryDate = normExp,
                    QuantityOnHand = item.BaseQty,
                    CreatedBy = receipt.CreatedBy,
                    CreatedAt = nowUtc
                };
                newStocks.Add(newStock);
                stockByLotKey[lotKey] = newStock;
                item.Detail.BranchStockId = newStock.Id;
            }
        }
        if (newStocks.Count > 0)
            await _receiptRepo.AddBranchStocksAsync(newStocks, ct);

        // 3. Ghi sổ công nợ NCC & phiếu chi sổ quỹ
        await RecordSupplierDebtAndCashbookAsync(receipt, cashbookAccountId, nowUtc, ct);
    }

    private async Task RecordSupplierDebtAndCashbookAsync(
        GoodsReceipt receipt,
        Guid? cashbookAccountId,
        DateTime nowUtc,
        CancellationToken ct)
    {
        if (!receipt.SupplierId.HasValue || receipt.SupplierId.Value == Guid.Empty)
            return;

        var runningDebt = await _receiptRepo.GetSupplierCurrentDebtAsync(receipt.SupplierId.Value, receipt.BranchId, ct);
        var entries = new List<SupplierDebtHistory>(2);
        var actorName = ResolveActorDisplayName();

        if (receipt.GrandTotal > 0m)
        {
            runningDebt += receipt.GrandTotal;
            entries.Add(BuildDebtEntry(receipt, APDocType.PurchaseInvoice, receipt.Code,
                $"Nhập hàng theo phiếu {receipt.Code}", receipt.GrandTotal, 1, runningDebt, null, actorName, nowUtc));
        }

        if (receipt.PaidAmount > 0m)
        {
            runningDebt -= receipt.PaidAmount;
            entries.Add(BuildDebtEntry(receipt, APDocType.PaymentVoucher, $"PAY-{receipt.Code}",
                $"Thanh toán ngay khi nhập phiếu {receipt.Code}", receipt.PaidAmount, -1, runningDebt, receipt.PaymentMethod, actorName, nowUtc));

            if (_cashbookService != null)
            {
                var account = await _cashbookService.ResolveDisbursementAccountAsync(
                    receipt.BranchId, receipt.PaymentMethod!, cashbookAccountId, ct);
                await _cashbookService.DisburseCashAsync(
                    new SystemCashDisbursementRequest(
                        AccountId: account.Id,
                        Amount: receipt.PaidAmount,
                        SourceType: "GOODS_RECEIPT",
                        SourceId: receipt.Id,
                        ReferenceCode: receipt.Code,
                        Description: $"Thanh toán phiếu nhập {receipt.Code}",
                        BranchId: receipt.BranchId),
                    ct);
            }
        }

        if (entries.Count > 0)
            await _receiptRepo.AddDebtHistoriesAsync(entries, ct);
    }

    private async Task ReverseCompletedReceiptAsync(
        GoodsReceipt receipt,
        string reason,
        bool refundToCashbook,
        Guid? refundCashbookAccountId,
        DateTime nowUtc,
        CancellationToken ct)
    {
        // Chặn hủy nếu phiếu nhập gốc đã phát sinh ít nhất 1 phiếu trả hàng nhập COMPLETED
        if (_returnRepo != null && await _returnRepo.HasCompletedReturnsForReceiptAsync(receipt.Id, ct))
        {
            throw new BusinessException(
                "GRN_HAS_RETURNS",
                "Phiếu nhập đã phát sinh phiếu trả hàng nhập, không thể hủy phiếu gốc.");
        }

        var activeLines = receipt.Lines.Where(l => !l.IsDeleted).ToList();
        var stockIds = activeLines.Where(l => l.BranchStockId.HasValue).Select(l => l.BranchStockId!.Value).Distinct().ToList();
        var stocksById = (await _receiptRepo.GetBranchStocksByIdsAsync(stockIds, ct)).ToDictionary(s => s.Id);

        var requiredByStockId = new Dictionary<Guid, decimal>();
        foreach (var line in activeLines)
        {
            var expectedBaseQty = line.ReceivedQty * line.ConversionRate;
            if (!line.BranchStockId.HasValue || !stocksById.TryGetValue(line.BranchStockId.Value, out var stock))
                throw new BusinessException("GRN_STOCK_ALREADY_CONSUMED", "Không tìm thấy lớp tồn kho gốc để hủy phiếu nhập.");
            if (stock.BranchId != receipt.BranchId)
                throw new BusinessException("BRANCH_MISMATCH", "Lớp tồn kho không thuộc chi nhánh của phiếu nhập.");

            var totalRequired = requiredByStockId.GetValueOrDefault(stock.Id) + expectedBaseQty;
            if (stock.QuantityOnHand < totalRequired)
                throw new BusinessException("GRN_STOCK_ALREADY_CONSUMED",
                    $"Lô hàng không còn nguyên tồn ({stock.QuantityOnHand}/{totalRequired}), không thể hủy phiếu đã hoàn thành.");
            requiredByStockId[stock.Id] = totalRequired;
        }

        // Case C04, C05, C06: Chặn hủy nếu các lớp tồn kho đã từng phát sinh giao dịch bán POS / chuyển kho / kiểm kê
        if (await _receiptRepo.HasAnyStockUsageHistoryAsync(stockIds, ct))
        {
            throw new BusinessException(
                "GRN_STOCK_ALREADY_CONSUMED",
                "Lô hàng của phiếu nhập đã từng phát sinh giao dịch bán hàng, chuyển kho hoặc kiểm kê. Không thể hủy phiếu — vui lòng sử dụng chức năng Trả hàng nhập.");
        }

        var productIds = activeLines.Select(l => l.ProductId).Distinct().ToList();

        // Case C11, C04: Chặn hủy nếu sản phẩm đã phát sinh bán hàng / sản xuất đóng khay sau thời điểm nhập (đã chốt giá vốn bình quân)
        if (await _receiptRepo.HasSalesOrProductionAfterReceiptAsync(receipt.BranchId, productIds, receipt.CreatedAt, ct))
        {
            throw new BusinessException(
                "GRN_COST_LOCKED_BY_SALES",
                "Sản phẩm trong phiếu nhập đã phát sinh giao dịch bán hàng hoặc sản xuất/đóng khay sau thời điểm nhập (đã ảnh hưởng giá vốn bình quân). Không thể hủy phiếu — vui lòng sử dụng chức năng Trả hàng nhập.");
        }

        var products = await _receiptRepo.GetProductsWithUnitsAsync(productIds, ct);
        var currentQtyByProduct = await _receiptRepo.GetStockQuantityByProductAsync(receipt.BranchId, productIds, ct);

        foreach (var group in activeLines.GroupBy(l => l.ProductId))
        {
            var product = products[group.Key];
            product.CostPrice = GoodsReceiptCostCalculator.CalculateReversedWeightedAverageCost(
                currentQtyByProduct.GetValueOrDefault(group.Key, 0m),
                product.CostPrice,
                group.Sum(l => l.ReceivedQty * l.ConversionRate),
                group.Sum(l => l.PurchaseUnitCost * (l.ReceivedQty * l.ConversionRate)));
            product.UpdatedAt = nowUtc;
        }

        // Case C03: Chỉ soft-delete BranchStock khi tồn về 0 VÀ không có phiếu nhập COMPLETED nào khác dùng chung BranchStockId đó
        var sharedStockIds = await _receiptRepo.GetStockIdsReferencedByOtherCompletedReceiptsAsync(receipt.Id, stockIds, ct);
        foreach (var (stockId, qtyToReverse) in requiredByStockId)
        {
            var stock = stocksById[stockId];
            stock.QuantityOnHand = Math.Max(0m, stock.QuantityOnHand - qtyToReverse);
            if (stock.QuantityOnHand == 0m && !sharedStockIds.Contains(stockId))
                stock.IsDeleted = true;
            stock.UpdatedAt = nowUtc;
        }

        if (!receipt.SupplierId.HasValue || receipt.SupplierId.Value == Guid.Empty)
            return;

        var runningDebt = await _receiptRepo.GetSupplierCurrentDebtAsync(receipt.SupplierId.Value, receipt.BranchId, ct);
        var reversalEntries = new List<SupplierDebtHistory>(2);
        var actorName = ResolveActorDisplayName();

        if (receipt.GrandTotal > 0m)
        {
            runningDebt -= receipt.GrandTotal;
            reversalEntries.Add(BuildDebtEntry(receipt, APDocType.PurchaseInvoiceReversal, $"REV-{receipt.Code}",
                $"Hủy phiếu nhập {receipt.Code}: {reason}", receipt.GrandTotal, -1, runningDebt, null, actorName, nowUtc));
        }

        // Case C21: Chỉ ghi PaymentReversal + hoàn tiền Cashbook khi NCC hoàn tiền ngay (refundToCashbook == true).
        // Nếu refundToCashbook == false, số dư công nợ tự thể hiện khoản NCC phải hoàn lại cho cửa hàng mà không tăng tiền khống trong Sổ quỹ.
        if (receipt.PaidAmount > 0m && refundToCashbook)
        {
            runningDebt += receipt.PaidAmount;
            reversalEntries.Add(BuildDebtEntry(receipt, APDocType.PaymentReversal, $"REVPAY-{receipt.Code}",
                $"Hoàn thanh toán do hủy phiếu nhập {receipt.Code}", receipt.PaidAmount, 1, runningDebt, receipt.PaymentMethod, actorName, nowUtc));

            if (_cashbookService != null && !string.IsNullOrWhiteSpace(receipt.PaymentMethod))
            {
                var originalEntries = (await _cashbookService.GetActiveEntriesBySourceAsync("GOODS_RECEIPT", receipt.Id, ct))
                    ?? Array.Empty<SourceCashbookEntrySummary>();
                var originalPayment = originalEntries.LastOrDefault(e => e.EntryType == CashbookEntryType.Payment);

                Guid refundAccountId;
                bool allowInactiveOriginal;
                if (originalPayment != null)
                {
                    refundAccountId = originalPayment.AccountId;
                    allowInactiveOriginal = true;
                }
                else if (refundCashbookAccountId.HasValue && refundCashbookAccountId.Value != Guid.Empty)
                {
                    var confirmedAccount = await _cashbookService.ResolveDisbursementAccountAsync(
                        receipt.BranchId, receipt.PaymentMethod, refundCashbookAccountId, ct);
                    refundAccountId = confirmedAccount.Id;
                    allowInactiveOriginal = false;
                }
                else
                {
                    throw new BusinessException(
                        "GRN_ORIGINAL_PAYMENT_ACCOUNT_NOT_FOUND",
                        $"Không tìm thấy bút toán chi gốc của phiếu nhập {receipt.Code} trong Sổ quỹ. Vui lòng xác nhận tài khoản nhận tiền hoàn hoặc hủy không hoàn quỹ (ghi nhận công nợ NCC).");
                }

                await _cashbookService.ReceiveCashAsync(
                    new SystemCashReceiptRequest(
                        AccountId: refundAccountId,
                        Amount: receipt.PaidAmount,
                        SourceType: "GOODS_RECEIPT_CANCEL",
                        SourceId: receipt.Id,
                        ReferenceCode: receipt.Code,
                        Description: $"Hoàn quỹ do hủy phiếu nhập {receipt.Code}",
                        AllowInactiveAccount: allowInactiveOriginal,
                        BranchId: receipt.BranchId),
                    ct);
            }
        }

        if (reversalEntries.Count > 0)
            await _receiptRepo.AddDebtHistoriesAsync(reversalEntries, ct);
    }

    // ==================== VALIDATION & HELPERS ====================

    private static async Task ValidateAsync<T>(IValidator<T> validator, T instance, CancellationToken ct)
    {
        var result = await validator.ValidateAsync(instance, ct);
        if (!result.IsValid)
            throw new BusinessException("VALIDATION_ERROR", result.Errors.First().ErrorMessage);
    }

    private static (decimal PaidAmount, string? PaymentMethod) NormalizeAndValidatePayment(
        decimal paidAmount, string? rawPaymentMethod, decimal grandTotal)
    {
        if (paidAmount < 0m || paidAmount > grandTotal)
            throw new BusinessException("VALIDATION_ERROR", "Số tiền thanh toán ngay phải nằm trong khoảng từ 0 đến tổng tiền phiếu nhập.");

        if (paidAmount == 0m)
            return (0m, null);

        var normalized = (rawPaymentMethod ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized == "BANK") normalized = PaymentBankTransfer;

        if (normalized is not (PaymentCash or PaymentBankTransfer))
            throw new BusinessException("VALIDATION_ERROR", "Phương thức thanh toán ngay chỉ hỗ trợ CASH hoặc BANK_TRANSFER (không dùng AP).");

        return (paidAmount, normalized);
    }

    private async Task<Dictionary<Guid, Product>> ValidateAndLoadMasterDataAsync(
        Guid branchId, Guid supplierId, IReadOnlyList<CreateGoodsReceiptLineRequest> lines, CancellationToken ct)
    {
        var branch = await _branchRepo.GetByIdAsync(branchId, ct);
        if (branch == null || branch.IsDeleted || !branch.IsActive)
            throw new NotFoundException("Chi nhánh", branchId);

        var supplier = await _supplierRepo.GetByIdAsync(supplierId, ct);
        if (supplier == null || supplier.IsDeleted || supplier.Status != SupplierStatus.Active)
            throw new NotFoundException("Nhà cung cấp", supplierId);

        if (supplier.BranchId.HasValue && supplier.BranchId.Value != branchId)
            throw new BusinessException("BRANCH_MISMATCH", "Nhà cung cấp không thuộc chi nhánh nhập hàng.");

        var productIds = lines.Select(l => l.ProductId).Distinct().ToList();
        var products = await _receiptRepo.GetProductsWithUnitsAsync(productIds, ct);

        foreach (var productId in productIds)
        {
            if (!products.TryGetValue(productId, out var product))
                throw new NotFoundException("Sản phẩm", productId);
            if (product.BranchId != branchId)
                throw new BusinessException("BRANCH_MISMATCH", $"Sản phẩm {product.ProductCode} không thuộc chi nhánh nhập hàng.");
        }

        // Kiểm tra quy tắc cho phép nhập số lượng thập phân theo cờ SellRawByWeight của Master sản phẩm
        foreach (var line in lines)
        {
            var product = products[line.ProductId];
            if (!product.SellRawByWeight && line.ReceivedQty != Math.Truncate(line.ReceivedQty))
            {
                throw new BusinessException(
                    "DECIMAL_QTY_NOT_ALLOWED",
                    $"Sản phẩm {product.ProductCode} ({product.Name}) không cho phép nhập số lượng thập phân ({line.ReceivedQty:0.###}).");
            }
        }

        return products;
    }

    /// <summary>Bắt buộc nhập mã lô và hạn sử dụng hợp lệ (không ở quá khứ) đối với sản phẩm quản lý theo lô khi hoàn thành phiếu.</summary>
    private static void ValidateBatchRequirements(
        IReadOnlyList<CreateGoodsReceiptLineRequest> lines,
        IReadOnlyDictionary<Guid, Product> products)
    {
        var todayVn = DateTime.UtcNow.AddHours(7).Date;

        foreach (var line in lines)
        {
            if (line.ExpiryDate.HasValue && line.ExpiryDate.Value.Date < todayVn)
            {
                var prodCode = products.TryGetValue(line.ProductId, out var p) ? p.ProductCode : line.ProductId.ToString();
                var lotLabel = string.IsNullOrWhiteSpace(line.BatchCode) ? string.Empty : $" (lô {line.BatchCode.Trim()})";
                throw new BusinessException(
                    "EXPIRY_DATE_IN_PAST",
                    $"Sản phẩm {prodCode}{lotLabel} có hạn sử dụng ở trong quá khứ ({line.ExpiryDate.Value:dd/MM/yyyy}), không thể hoàn thành phiếu nhập.");
            }

            if (!products.TryGetValue(line.ProductId, out var product) || !product.HasBatches)
                continue;

            if (string.IsNullOrWhiteSpace(line.BatchCode) || !line.ExpiryDate.HasValue)
            {
                throw new BusinessException(
                    "BATCH_REQUIRED",
                    $"Sản phẩm {product.ProductCode} ({product.Name}) đang quản lý theo lô — bắt buộc nhập mã lô và hạn sử dụng.");
            }
        }
    }

    private async Task<GoodsReceipt> LoadReceiptForMutationAsync(Guid id, int? expectedRowVersion, CancellationToken ct)
    {
        var receipt = await _receiptRepo.GetByIdWithDetailsAsync(id, ct)
            ?? throw new NotFoundException("Phiếu nhập hàng", id);

        BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, receipt.BranchId);

        if (expectedRowVersion is > 0 && receipt.RowVersion != expectedRowVersion.Value)
            throw new BusinessException("CONCURRENCY_CONFLICT", "Phiếu nhập đã bị thay đổi bởi người dùng khác. Vui lòng tải lại.");

        return receipt;
    }

    private async Task<string> GenerateReceiptCodeAsync(DateTime utcNow, CancellationToken ct)
    {
        var prefix = $"GRN-{utcNow:yyyyMMdd}-";
        var count = await _receiptRepo.CountByCodePrefixAsync(prefix, ct);
        return $"{prefix}{(count + 1):D4}";
    }

    private Guid? ResolveCurrentUserId()
        => _tenantContext.CurrentUserId != Guid.Empty ? _tenantContext.CurrentUserId : null;

    private string ResolveActorDisplayName()
        => string.IsNullOrWhiteSpace(_tenantContext.CurrentUserName) ? "Hệ thống" : _tenantContext.CurrentUserName!.Trim();

    private static string? NormalizeOptionalText(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IsStatus(GoodsReceipt receipt, string status)
        => string.Equals(receipt.Status, status, StringComparison.OrdinalIgnoreCase);

    private static void EnsureStatus(GoodsReceipt receipt, string expectedStatus, string errorCode, string message)
    {
        if (!IsStatus(receipt, expectedStatus))
            throw new BusinessException(errorCode, message);
    }

    private static CreateGoodsReceiptLineRequest ToLineRequest(GoodsReceiptDetail line) => new()
    {
        ProductId = line.ProductId,
        UnitId = line.UnitId,
        ReceivedQty = line.ReceivedQty,
        UnitPrice = line.UnitPrice,
        DiscountAmount = line.DiscountAmount,
        BatchCode = line.BatchCode,
        ExpiryDate = line.ExpiryDate,
        Note = line.Note
    };

    private static List<GoodsReceiptCostCalculator.CalculatedLine> BindComputedValuesToExistingLines(
        IReadOnlyList<GoodsReceiptDetail> existingLines,
        IReadOnlyList<GoodsReceiptCostCalculator.CalculatedLine> computedLines,
        DateTime nowUtc)
    {
        var bound = new List<GoodsReceiptCostCalculator.CalculatedLine>(existingLines.Count);
        for (var i = 0; i < existingLines.Count; i++)
        {
            var entity = existingLines[i];
            var computed = computedLines[i];
            entity.UnitName = computed.Detail.UnitName;
            entity.ConversionRate = computed.Detail.ConversionRate;
            entity.LineAmount = computed.Detail.LineAmount;
            entity.PurchaseUnitCost = computed.Detail.PurchaseUnitCost;
            entity.UpdatedAt = nowUtc;
            bound.Add(new GoodsReceiptCostCalculator.CalculatedLine(entity, computed.BaseQty, computed.NetCost));
        }
        return bound;
    }

    private SupplierDebtHistory BuildDebtEntry(
        GoodsReceipt receipt, APDocType docType, string docNo, string description,
        decimal amount, int direction, decimal balanceAfter, string? paymentMethod,
        string actorName, DateTime nowUtc) => new()
        {
            TenantId = _tenantContext.CurrentTenantId,
            SupplierId = receipt.SupplierId!.Value,
            BranchId = receipt.BranchId,
            GoodsReceiptId = receipt.Id,
            TransactionDate = nowUtc,
            DocType = docType,
            DocNo = docNo,
            Description = description,
            Amount = amount,
            Direction = direction,
            BalanceAfter = balanceAfter,
            PaymentMethod = paymentMethod,
            CreatedBy = ResolveCurrentUserId(),
            CreatedByName = actorName,
            CreatedAt = nowUtc
        };

    private async Task<Dictionary<Guid, string>> LoadTenantUserDisplayNamesAsync(
        IReadOnlyCollection<GoodsReceipt> receipts,
        CancellationToken ct)
    {
        if (_userRepository == null
            || receipts.Count == 0
            || !receipts.Any(r => r.CreatedBy.HasValue)
            || string.IsNullOrWhiteSpace(_tenantContext.CurrentTenantId))
        {
            return new Dictionary<Guid, string>();
        }

        return await _userRepository.GetDisplayNamesByTenantAsync(_tenantContext.CurrentTenantId, ct);
    }

    private string? ResolveCreatedByName(Guid? createdBy, IReadOnlyDictionary<Guid, string> userNames)
    {
        if (!createdBy.HasValue || createdBy.Value == Guid.Empty)
            return null;

        if (userNames.TryGetValue(createdBy.Value, out var name) && !string.IsNullOrWhiteSpace(name))
            return name;

        if (createdBy.Value == _tenantContext.CurrentUserId && !string.IsNullOrWhiteSpace(_tenantContext.CurrentUserName))
            return _tenantContext.CurrentUserName.Trim();

        return null;
    }

    private static GoodsReceiptDto MapToDto(
        GoodsReceipt receipt,
        string? createdByName = null,
        IReadOnlyDictionary<Guid, decimal>? returnedBaseByDetail = null,
        IReadOnlyDictionary<Guid, decimal>? availableStockBaseById = null) => new()
    {
        Id = receipt.Id,
        Code = receipt.Code,
        BranchId = receipt.BranchId,
        BranchName = receipt.Branch?.Name ?? string.Empty,
        SupplierId = receipt.SupplierId,
        SupplierCode = receipt.Supplier?.Code ?? string.Empty,
        SupplierName = receipt.Supplier?.Name ?? string.Empty,
        Status = receipt.Status,
        InvoiceNo = receipt.InvoiceNo,
        SubTotal = receipt.SubTotal,
        DiscountAmount = receipt.DiscountAmount,
        GrandTotal = receipt.GrandTotal,
        PaidAmount = receipt.PaidAmount,
        PaymentMethod = receipt.PaymentMethod,
        Note = receipt.Note,
        RowVersion = receipt.RowVersion,
        CreatedBy = receipt.CreatedBy,
        CreatedByName = createdByName,
        CreatedAt = receipt.CreatedAt,
        UpdatedAt = receipt.UpdatedAt,
        CancelledByUserId = receipt.CancelledByUserId,
        CancelledAtUtc = receipt.CancelledAtUtc,
        CancellationReason = receipt.CancellationReason,
        Lines = receipt.Lines.Where(l => !l.IsDeleted).Select(l =>
        {
            var rate = l.ConversionRate > 0m ? l.ConversionRate : 1m;
            var returnedBaseQty = returnedBaseByDetail?.GetValueOrDefault(l.Id, 0m) ?? 0m;
            var returnedQty = returnedBaseQty > 0m
                ? Math.Round(returnedBaseQty / rate, 3, MidpointRounding.AwayFromZero)
                : 0m;
            decimal? availableBaseQty = l.BranchStockId.HasValue
                && availableStockBaseById != null
                && availableStockBaseById.TryGetValue(l.BranchStockId.Value, out var avail)
                    ? avail
                    : null;

            return new GoodsReceiptLineDto
            {
                Id = l.Id,
                ProductId = l.ProductId,
                ProductCode = l.Product?.ProductCode ?? string.Empty,
                ProductName = l.Product?.Name ?? string.Empty,
                BaseUnit = l.Product?.BaseUnit ?? l.UnitName,
                HasBatches = l.Product?.HasBatches ?? false,
                SellRawByWeight = l.Product?.SellRawByWeight ?? false,
                UnitId = l.UnitId,
                UnitName = l.UnitName,
                ConversionRate = l.ConversionRate,
                ReceivedQty = l.ReceivedQty,
                UnitPrice = l.UnitPrice,
                DiscountAmount = l.DiscountAmount,
                LineAmount = l.LineAmount,
                PurchaseUnitCost = l.PurchaseUnitCost,
                BatchCode = l.BatchCode,
                ExpiryDate = l.ExpiryDate,
                BranchStockId = l.BranchStockId,
                Note = l.Note,
                ReturnedQty = returnedQty,
                ReturnedBaseQty = returnedBaseQty,
                AvailableStockBaseQty = availableBaseQty,
                AvailableUnits = BuildAvailableUnits(l)
            };
        }).ToList()
    };

    private static List<GoodsReceiptProductUnitOptionDto> BuildAvailableUnits(GoodsReceiptDetail line)
    {
        var units = new List<GoodsReceiptProductUnitOptionDto>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (line.Product != null)
        {
            var activeUnits = (line.Product.Units ?? Enumerable.Empty<ProductUnit>())
                .Where(u => !u.IsDeleted && !string.IsNullOrWhiteSpace(u.UnitName))
                .OrderBy(u => u.ConversionRate)
                .ThenBy(u => u.UnitName)
                .ToList();

            var baseRecord = activeUnits.FirstOrDefault(u => u.IsBaseUnit);
            var baseName = string.IsNullOrWhiteSpace(line.Product.BaseUnit) ? line.UnitName : line.Product.BaseUnit.Trim();
            if (!string.IsNullOrWhiteSpace(baseName) && seen.Add(baseName))
            {
                units.Add(new GoodsReceiptProductUnitOptionDto(baseRecord?.Id, baseName, 1m, true));
            }

            foreach (var u in activeUnits)
            {
                var name = u.UnitName.Trim();
                if (!seen.Add(name)) continue;
                var rate = u.ConversionRate > 0m ? u.ConversionRate : 1m;
                units.Add(new GoodsReceiptProductUnitOptionDto(u.Id, name, rate, u.IsBaseUnit));
            }
        }

        if (!string.IsNullOrWhiteSpace(line.UnitName) && seen.Add(line.UnitName.Trim()))
        {
            var rate = line.ConversionRate > 0m ? line.ConversionRate : 1m;
            units.Add(new GoodsReceiptProductUnitOptionDto(line.UnitId, line.UnitName.Trim(), rate, rate == 1m));
        }

        return units.OrderBy(u => u.ConversionRate).ThenBy(u => u.UnitName).ToList();
    }
}
