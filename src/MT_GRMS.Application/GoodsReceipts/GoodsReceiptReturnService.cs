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
using MT_GRMS.Application.Common;
using MT_GRMS.Application.GoodsReceipts.Dtos;
using MT_GRMS.Application.GoodsReceipts.Validators;
using MT_GRMS.Application.Suppliers;
using MT_GRMS.Domain.Entities.GoodsReceipts;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.GoodsReceipts;

/// <summary>
/// Service điều phối nghiệp vụ Trả hàng nhập cho Nhà cung cấp (GoodsReceiptReturn):
/// - Validate input qua FluentValidation (số lượng trả, giá NCC đồng ý bù, hoàn tiền).
/// - Đối soát 2 lớp trần số lượng theo BaseUnit (Phiếu nhập gốc &amp; Tồn thực tế BranchStock).
/// - Tách biệt giá trị xuất kho (UnitCost = giá vốn bình quân hiện tại) và số tiền NCC bù (ReturnUnitPrice -&gt; LineAmount);
///   tuyệt đối không dùng ReturnUnitPrice để làm biến dạng giá vốn bình quân của hàng tồn còn lại.
/// - Trừ tồn kho trực tiếp trên BranchStocks (giữ nguyên IsDeleted = false để bảo toàn lịch sử FK).
/// - Ghi chứng từ GoodsReceiptReturns, sổ công nợ SupplierDebtHistories và phiếu thu Cashbook trong 1 transaction Serializable có retry.
/// </summary>
public class GoodsReceiptReturnService : IGoodsReceiptReturnService
{
    private const string StatusCompleted = "COMPLETED";
    private const string PaymentCash = "CASH";
    private const string PaymentBankTransfer = "BANK_TRANSFER";
    private const decimal QtyTolerance = 0.0005m;
    private const int MaxTransientRetries = 3;

    private readonly IGoodsReceiptReturnRepository _returnRepo;
    private readonly IGoodsReceiptRepository _receiptRepo;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext _tenantContext;
    private readonly ICashbookService? _cashbookService;
    private readonly IUserRepository? _userRepository;
    private readonly IBranchRepository? _branchRepo;
    private readonly ISupplierRepository? _supplierRepo;

    public GoodsReceiptReturnService(
        IGoodsReceiptReturnRepository returnRepo,
        IGoodsReceiptRepository receiptRepo,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext,
        ICashbookService? cashbookService = null,
        IUserRepository? userRepository = null,
        IBranchRepository? branchRepo = null,
        ISupplierRepository? supplierRepo = null)
    {
        _returnRepo = returnRepo;
        _receiptRepo = receiptRepo;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
        _cashbookService = cashbookService;
        _userRepository = userRepository;
        _branchRepo = branchRepo;
        _supplierRepo = supplierRepo;
    }

    public async Task<PagedResult<GoodsReceiptReturnDto>> GetPagedAsync(
        GoodsReceiptReturnQueryFilter filter,
        CancellationToken ct = default)
    {
        var effectiveBranchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, filter.BranchId);
        var (items, total) = await _returnRepo.GetPagedAsync(filter, effectiveBranchId, ct);
        var userNames = await LoadTenantUserDisplayNamesAsync(items, ct);

        return new PagedResult<GoodsReceiptReturnDto>
        {
            Items = items.Select(r => MapToDto(r, ResolveCreatedByName(r.CreatedBy, userNames))).ToList(),
            Page = Math.Max(1, filter.PageIndex),
            PageSize = Math.Clamp(filter.PageSize, 1, 100),
            TotalItems = total
        };
    }

    public async Task<GoodsReceiptReturnDto?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await _returnRepo.GetByIdWithDetailsAsync(id, ct);
        if (entity == null) return null;

        BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, entity.BranchId);
        var userNames = await LoadTenantUserDisplayNamesAsync(new[] { entity }, ct);
        return MapToDto(entity, ResolveCreatedByName(entity.CreatedBy, userNames));
    }

    public async Task<IReadOnlyList<SupplierReturnableStockDto>> GetReturnableStocksAsync(
        Guid branchId,
        Guid supplierId,
        CancellationToken ct = default)
    {
        var effectiveBranchId = BranchScopeGuard.ResolveRequiredBranchId(_tenantContext, branchId);
        if (supplierId == Guid.Empty)
            return Array.Empty<SupplierReturnableStockDto>();

        return await _returnRepo.GetSupplierReturnableStocksAsync(effectiveBranchId, supplierId, ct);
    }

    public async Task<GoodsReceiptReturnDto> CreateAsync(
        CreateGoodsReceiptReturnRequest request,
        CancellationToken ct = default)
    {
        await ValidateAsync(new CreateGoodsReceiptReturnRequestValidator(), request, ct);

        Guid createdId = Guid.Empty;

        // Case T07, T08: Retry có kiểm soát khi gặp PostgreSQL serialization failure (40001) hoặc xung đột sinh mã (23505)
        for (var attempt = 0; attempt < MaxTransientRetries; attempt++)
        {
            try
            {
                createdId = await ExecuteCreateReturnTransactionAsync(request, attempt, ct);
                break;
            }
            catch (Exception ex) when (attempt < MaxTransientRetries - 1 && IsTransientConcurrencyOrCodeCollision(ex))
            {
                await Task.Delay(50 * (attempt + 1), ct);
            }
        }

        return (await GetByIdAsync(createdId, ct))!;
    }

    private async Task<Guid> ExecuteCreateReturnTransactionAsync(
        CreateGoodsReceiptReturnRequest request,
        int codeAttemptOffset,
        CancellationToken ct)
    {
        Guid returnId = Guid.Empty;

        await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var isLinkedReceipt = request.GoodsReceiptId.HasValue && request.GoodsReceiptId.Value != Guid.Empty;

            Guid branchId;
            Guid supplierId;
            Guid? goodsReceiptId;
            string? goodsReceiptCode;
            Dictionary<Guid, BranchStock> stocksById;
            Dictionary<Guid, decimal> requiredBaseByStockId;
            List<StagedReturnLine> stagedLines;

            if (isLinkedReceipt)
            {
                (branchId, supplierId, goodsReceiptId, goodsReceiptCode, stocksById, requiredBaseByStockId, stagedLines) =
                    await StageLinkedReceiptReturnAsync(request, token);
            }
            else
            {
                (branchId, supplierId, stocksById, requiredBaseByStockId, stagedLines) =
                    await StageStandaloneReturnAsync(request, token);
                goodsReceiptId = null;
                goodsReceiptCode = null;
            }

            var totalReturnAmount = stagedLines.Sum(x => x.LineAmount);
            var (refundAmount, refundMethod) = NormalizeAndValidateRefund(
                request.RefundAmount,
                request.RefundMethod,
                totalReturnAmount);

            var nowUtc = DateTime.UtcNow;

            // Bước 5: Trừ tồn kho trực tiếp trên BranchStocks (giữ IsDeleted = false kể cả khi về 0 để bảo toàn FK).
            // Theo chuẩn giá vốn bình quân gia quyền liên hoàn: xuất trả theo UnitCost hiện tại nên không làm thay đổi
            // giá vốn bình quân của hàng tồn còn lại; chênh lệch (InventoryOutValue - LineAmount) được phản ánh vào P&L.
            foreach (var (stockId, qtyToDeduct) in requiredBaseByStockId)
            {
                var stock = stocksById[stockId];
                stock.QuantityOnHand = Math.Max(0m, stock.QuantityOnHand - qtyToDeduct);
                stock.RowVersion++;
                stock.UpdatedAt = nowUtc;
            }

            // Bước 6: Lưu chứng từ GoodsReceiptReturn + Công nợ NCC + Sổ quỹ Cashbook
            var code = await GenerateReturnCodeAsync(nowUtc, codeAttemptOffset, token);
            var currentUserId = ResolveCurrentUserId();
            var actorName = ResolveActorDisplayName();

            var entity = new GoodsReceiptReturn
            {
                TenantId = _tenantContext.CurrentTenantId,
                Code = code,
                GoodsReceiptId = goodsReceiptId,
                BranchId = branchId,
                SupplierId = supplierId,
                Status = StatusCompleted,
                TotalReturnAmount = totalReturnAmount,
                RefundAmount = refundAmount,
                RefundMethod = refundMethod,
                Note = NormalizeOptionalText(request.Note),
                RowVersion = 1,
                CreatedBy = currentUserId,
                CreatedAt = nowUtc,
                Lines = stagedLines.Select(item => new GoodsReceiptReturnDetail
                {
                    TenantId = _tenantContext.CurrentTenantId,
                    GoodsReceiptDetailId = item.GoodsReceiptDetailId,
                    ProductId = item.ProductId,
                    UnitId = item.ReturnUnitId,
                    UnitName = item.ReturnUnitName,
                    ConversionRate = item.ConversionRate,
                    BranchStockId = item.Stock.Id,
                    BatchCode = item.BatchCode,
                    ExpiryDate = item.ExpiryDate,
                    ReturnQty = item.ReturnQty,
                    UnitCost = item.UnitCost,
                    ReturnUnitPrice = Math.Round(item.ReturnUnitPrice, 4, MidpointRounding.AwayFromZero),
                    LineAmount = item.LineAmount,
                    CreatedBy = currentUserId,
                    CreatedAt = nowUtc
                }).ToList()
            };

            await _returnRepo.AddAsync(entity, token);

            var runningDebt = await _receiptRepo.GetSupplierCurrentDebtAsync(supplierId, branchId, token);
            var debtEntries = new List<SupplierDebtHistory>(2);

            // Bút toán 1: Giảm công nợ NCC (cho phép runningDebt âm khi NCC nợ ngược cửa hàng; bỏ qua khi hàng tặng 0đ)
            if (totalReturnAmount > 0m)
            {
                runningDebt -= totalReturnAmount;
                var debtDesc = !string.IsNullOrWhiteSpace(goodsReceiptCode)
                    ? $"Trả hàng nhập theo phiếu {entity.Code} (từ {goodsReceiptCode})"
                    : $"Trả hàng nhập theo phiếu {entity.Code}";
                debtEntries.Add(BuildDebtEntry(
                    branchId,
                    supplierId,
                    goodsReceiptId,
                    APDocType.PurchaseReturn,
                    entity.Code,
                    debtDesc,
                    totalReturnAmount,
                    -1,
                    runningDebt,
                    null,
                    actorName,
                    nowUtc));
            }

            // Bút toán 2 + Phiếu thu Cashbook: Chỉ ghi khi NCC hoàn tiền ngay (RefundAmount > 0)
            if (refundAmount > 0m)
            {
                runningDebt += refundAmount;
                debtEntries.Add(BuildDebtEntry(
                    branchId,
                    supplierId,
                    goodsReceiptId,
                    APDocType.PaymentReversal,
                    $"REF-{entity.Code}",
                    $"NCC hoàn tiền trả hàng phiếu {entity.Code}",
                    refundAmount,
                    1,
                    runningDebt,
                    refundMethod,
                    actorName,
                    nowUtc));

                if (_cashbookService != null)
                {
                    var account = await _cashbookService.ResolveDisbursementAccountAsync(
                        branchId,
                        refundMethod!,
                        request.CashbookAccountId,
                        token);

                    await _cashbookService.ReceiveCashAsync(
                        account.Id,
                        account.AccountType,
                        refundAmount,
                        "GOODS_RECEIPT_RETURN",
                        entity.Id,
                        entity.Code,
                        $"NCC hoàn tiền trả hàng {entity.Code}",
                        token);
                }
            }

            if (debtEntries.Count > 0)
                await _receiptRepo.AddDebtHistoriesAsync(debtEntries, token);

            await _unitOfWork.SaveChangesAsync(token);
            returnId = entity.Id;
        }, ct, IsolationLevel.Serializable);

        return returnId;
    }

    private async Task<(
        Guid BranchId,
        Guid SupplierId,
        Guid GoodsReceiptId,
        string GoodsReceiptCode,
        Dictionary<Guid, BranchStock> StocksById,
        Dictionary<Guid, decimal> RequiredBaseByStockId,
        List<StagedReturnLine> StagedLines)> StageLinkedReceiptReturnAsync(
        CreateGoodsReceiptReturnRequest request,
        CancellationToken token)
    {
        var receiptId = request.GoodsReceiptId!.Value;

        // Bước 1: Tải phiếu nhập gốc & xác thực phạm vi chi nhánh / trạng thái (Case T16, T20)
        var receipt = await _receiptRepo.GetByIdWithDetailsAsync(receiptId, token)
            ?? throw new NotFoundException("Phiếu nhập hàng", receiptId);

        BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, receipt.BranchId);

        if (request.BranchId.HasValue && request.BranchId.Value != Guid.Empty && request.BranchId.Value != receipt.BranchId)
            throw new BusinessException("BRANCH_MISMATCH", "Chi nhánh trên yêu cầu không khớp với chi nhánh của phiếu nhập gốc.");

        if (!string.Equals(receipt.Status, StatusCompleted, StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException(
                "GRN_NOT_RETURNABLE",
                "Chỉ có thể lập phiếu trả hàng từ phiếu nhập đã hoàn thành (COMPLETED).");
        }

        // Bước 2: Đối soát từng dòng yêu cầu với dòng phiếu nhập gốc (Case T10, T12, T13, T14)
        var originalLinesById = receipt.Lines
            .Where(l => !l.IsDeleted)
            .ToDictionary(l => l.Id);

        var detailIds = new List<Guid>(request.Lines.Count);
        var stockIds = new HashSet<Guid>();

        foreach (var reqLine in request.Lines)
        {
            if (!reqLine.GoodsReceiptDetailId.HasValue
                || !originalLinesById.TryGetValue(reqLine.GoodsReceiptDetailId.Value, out var originalLine))
            {
                throw new BusinessException(
                    "VALIDATION_ERROR",
                    "Dòng sản phẩm cần trả không thuộc phiếu nhập gốc đã chọn.");
            }

            if (reqLine.ProductId.HasValue
                && reqLine.ProductId.Value != Guid.Empty
                && reqLine.ProductId.Value != originalLine.ProductId)
            {
                throw new BusinessException(
                    "VALIDATION_ERROR",
                    "Mã sản phẩm trên dòng trả hàng không khớp với dòng phiếu nhập gốc.");
            }

            if (!originalLine.BranchStockId.HasValue)
            {
                throw new BusinessException(
                    "INSUFFICIENT_STOCK_FOR_RETURN",
                    "Dòng phiếu nhập gốc không có liên kết lớp tồn kho để xuất trả.");
            }

            // Case R08: Chặn trả số lượng thập phân nếu sản phẩm không bật SellRawByWeight ("Cho phép nhập số lượng thập phân")
            if (originalLine.Product != null
                && !originalLine.Product.SellRawByWeight
                && reqLine.ReturnQty != Math.Truncate(reqLine.ReturnQty))
            {
                throw new BusinessException(
                    "DECIMAL_QTY_NOT_ALLOWED",
                    $"Sản phẩm {originalLine.Product.ProductCode} ({originalLine.Product.Name}) không cho phép nhập số lượng thập phân ({reqLine.ReturnQty:0.###}).");
            }

            detailIds.Add(originalLine.Id);
            stockIds.Add(originalLine.BranchStockId.Value);
        }

        // Bước 3: Nạp thông tin sản phẩm (kèm ĐVT) & kiểm tra 2 lớp trần số lượng theo BaseUnit (Phiếu gốc + Tồn khả dụng BranchStock)
        var productIds = request.Lines
            .Select(req => originalLinesById[req.GoodsReceiptDetailId!.Value].ProductId)
            .Distinct()
            .ToList();
        var products = await _receiptRepo.GetProductsWithUnitsAsync(productIds, token)
            ?? new Dictionary<Guid, Domain.Entities.Catalog.Product>();
        var alreadyReturnedByDetail = await _returnRepo.GetReturnedTotalsByDetailIdsAsync(detailIds, token)
            ?? (await _returnRepo.GetReturnedBaseQtyByDetailIdsAsync(detailIds, token) ?? new Dictionary<Guid, decimal>())
                .ToDictionary(kv => kv.Key, kv => (kv.Value, 0m));
        var activeReceiptLines = receipt.Lines.Where(l => !l.IsDeleted).ToList();
        var allocatedNetCosts = GoodsReceiptCostCalculator.AllocateNetCosts(
            activeReceiptLines.Select(l => l.LineAmount).ToList(),
            receipt.DiscountAmount);
        var originalNetCostByDetailId = activeReceiptLines
            .Select((l, idx) => (l.Id, NetCost: allocatedNetCosts[idx]))
            .ToDictionary(x => x.Id, x => x.NetCost);
        var stocksById = (await _receiptRepo.GetBranchStocksByIdsAsync(stockIds, token)).ToDictionary(s => s.Id);

        var requiredBaseByStockId = new Dictionary<Guid, decimal>();
        var stagedLines = new List<StagedReturnLine>(request.Lines.Count);

        foreach (var reqLine in request.Lines)
        {
            var originalLine = originalLinesById[reqLine.GoodsReceiptDetailId!.Value];
            var product = products.GetValueOrDefault(originalLine.ProductId) ?? originalLine.Product;
            var originalRate = originalLine.ConversionRate > 0m ? originalLine.ConversionRate : 1m;
            var hasCustomUnit = (reqLine.UnitId.HasValue && reqLine.UnitId.Value != Guid.Empty && reqLine.UnitId != originalLine.UnitId)
                || (!string.IsNullOrWhiteSpace(reqLine.UnitName) && !string.Equals(reqLine.UnitName.Trim(), originalLine.UnitName, StringComparison.OrdinalIgnoreCase));
            var (returnUnitId, returnUnitName, returnRate) = hasCustomUnit && product != null
                ? GoodsReceiptCostCalculator.ResolveUnit(product, reqLine.UnitId, reqLine.UnitName)
                : (originalLine.UnitId, originalLine.UnitName, originalRate);
            var returnBaseQty = reqLine.ReturnQty * returnRate;

            // Trần 1 (Phiếu gốc — quy đổi BaseUnit, Case R01-R05, R09, Case 08)
            var originalBaseQty = originalLine.ReceivedQty * originalRate;
            var (alreadyReturnedBaseQty, alreadyReturnedAmount) = alreadyReturnedByDetail.GetValueOrDefault(originalLine.Id, (0m, 0m));
            var remainingReceiptBaseQty = Math.Max(0m, originalBaseQty - alreadyReturnedBaseQty);

            if (returnBaseQty > remainingReceiptBaseQty + QtyTolerance)
            {
                var remainingInUnit = Math.Round(remainingReceiptBaseQty / returnRate, 3, MidpointRounding.AwayFromZero);
                throw new BusinessException(
                    "RETURN_QTY_EXCEEDS_RECEIPT",
                    $"Số lượng trả ({reqLine.ReturnQty:0.###} {returnUnitName}) vượt quá số lượng còn lại trên phiếu nhập gốc ({remainingInUnit:0.###} {returnUnitName}).");
            }

            // Trần 2 (Tồn kho khả dụng thực tế của lớp BranchStock, cộng dồn theo stockId, Case R06, R14-R21, T11)
            var stockId = originalLine.BranchStockId!.Value;
            if (!stocksById.TryGetValue(stockId, out var stock))
            {
                throw new BusinessException(
                    "INSUFFICIENT_STOCK_FOR_RETURN",
                    "Không tìm thấy lớp tồn kho gốc để xuất trả hàng.");
            }

            if (stock.BranchId != receipt.BranchId)
            {
                throw new BusinessException(
                    "BRANCH_MISMATCH",
                    "Lớp tồn kho không thuộc chi nhánh của phiếu nhập gốc.");
            }

            var availableBaseQty = Math.Max(0m, stock.QuantityOnHand);
            var cumulativeRequiredBase = requiredBaseByStockId.GetValueOrDefault(stockId) + returnBaseQty;

            if (cumulativeRequiredBase > availableBaseQty + QtyTolerance)
            {
                var availableInUnit = Math.Round(availableBaseQty / returnRate, 3, MidpointRounding.AwayFromZero);
                throw new BusinessException(
                    "INSUFFICIENT_STOCK_FOR_RETURN",
                    $"Tồn kho khả dụng của lô hàng không đủ để trả (Khả dụng: {availableInUnit:0.###} {returnUnitName}, Yêu cầu: {reqLine.ReturnQty:0.###} {returnUnitName}).");
            }

            requiredBaseByStockId[stockId] = cumulativeRequiredBase;

            // Bước 4: Tách biệt giá trị xuất kho (UnitCost = giá vốn bình quân hiện tại) và số tiền NCC bù (ReturnUnitPrice)
            if (returnRate <= 0m)
                throw new BusinessException("VALIDATION_ERROR", "Tỷ lệ quy đổi đơn vị tính trả hàng phải lớn hơn 0.");

            var originalUnitPrice = originalLine.PurchaseUnitCost * returnRate;
            var returnUnitPrice = reqLine.ReturnUnitPrice ?? originalUnitPrice;
            if (returnUnitPrice < 0m)
                throw new BusinessException("VALIDATION_ERROR", "Giá trả hàng (số tiền NCC đồng ý bù) không được âm.");

            var unitCost = product?.CostPrice is > 0m ? product.CostPrice.Value : originalLine.PurchaseUnitCost;
            var lineAmount = Math.Round(reqLine.ReturnQty * returnUnitPrice, 2, MidpointRounding.AwayFromZero);

            // Case 14: Khi trả nốt toàn bộ SL còn lại của dòng nhập gốc theo đúng giá nhập gốc,
            // bù phần sai số làm tròn (<= 1đ) vào lần trả cuối để Sum(LineAmount) khớp tuyệt đối giá trị nhập thực tế.
            var isFinalReturn = Math.Abs(returnBaseQty - remainingReceiptBaseQty) <= QtyTolerance;
            var isAtOriginalPrice = !reqLine.ReturnUnitPrice.HasValue
                || Math.Abs(returnUnitPrice - originalUnitPrice) <= 0.0001m;
            if (isFinalReturn && isAtOriginalPrice && alreadyReturnedBaseQty > 0m
                && originalNetCostByDetailId.TryGetValue(originalLine.Id, out var originalNetCost))
            {
                var remainderAmount = Math.Round(originalNetCost - alreadyReturnedAmount, 2, MidpointRounding.AwayFromZero);
                if (remainderAmount >= 0m && Math.Abs(remainderAmount - lineAmount) <= 1m)
                {
                    lineAmount = remainderAmount;
                }
            }

            stagedLines.Add(new StagedReturnLine(
                originalLine.Id,
                originalLine.ProductId,
                stock,
                originalLine.BatchCode,
                originalLine.ExpiryDate,
                returnUnitId,
                returnUnitName,
                reqLine.ReturnQty,
                returnRate,
                returnBaseQty,
                unitCost,
                returnUnitPrice,
                lineAmount));
        }

        if (!receipt.SupplierId.HasValue || receipt.SupplierId.Value == Guid.Empty)
            throw new BusinessException("GRN_NO_SUPPLIER", "Phiếu nhập nhanh tại quầy POS không gắn nhà cung cấp nên không thể lập phiếu trả hàng nhà cung cấp.");

        return (receipt.BranchId, receipt.SupplierId.Value, receipt.Id, receipt.Code, stocksById, requiredBaseByStockId, stagedLines);
    }

    private async Task<(
        Guid BranchId,
        Guid SupplierId,
        Dictionary<Guid, BranchStock> StocksById,
        Dictionary<Guid, decimal> RequiredBaseByStockId,
        List<StagedReturnLine> StagedLines)> StageStandaloneReturnAsync(
        CreateGoodsReceiptReturnRequest request,
        CancellationToken token)
    {
        var effectiveBranchId = BranchScopeGuard.ResolveRequiredBranchId(_tenantContext, request.BranchId ?? Guid.Empty);
        var supplierId = request.SupplierId ?? Guid.Empty;
        if (supplierId == Guid.Empty)
            throw new BusinessException("VALIDATION_ERROR", "Vui lòng chọn nhà cung cấp.");

        if (_branchRepo != null)
        {
            var branch = await _branchRepo.GetByIdAsync(effectiveBranchId, token);
            if (branch == null || branch.IsDeleted || !branch.IsActive)
                throw new NotFoundException("Chi nhánh", effectiveBranchId);
        }

        if (_supplierRepo != null)
        {
            var supplier = await _supplierRepo.GetByIdAsync(supplierId, token);
            if (supplier == null || supplier.IsDeleted || supplier.Status != SupplierStatus.Active)
                throw new NotFoundException("Nhà cung cấp", supplierId);

            if (supplier.BranchId.HasValue && supplier.BranchId.Value != effectiveBranchId)
                throw new BusinessException("BRANCH_MISMATCH", "Nhà cung cấp không thuộc chi nhánh xuất trả.");
        }

        var productIds = request.Lines
            .Where(l => l.ProductId.HasValue && l.ProductId.Value != Guid.Empty)
            .Select(l => l.ProductId!.Value)
            .Distinct()
            .ToList();
        var products = await _receiptRepo.GetProductsWithUnitsAsync(productIds, token)
            ?? new Dictionary<Guid, Domain.Entities.Catalog.Product>();

        var explicitStockIds = request.Lines
            .Where(l => l.BranchStockId.HasValue && l.BranchStockId.Value != Guid.Empty)
            .Select(l => l.BranchStockId!.Value)
            .Distinct()
            .ToList();

        var stocksById = explicitStockIds.Count > 0
            ? (await _receiptRepo.GetBranchStocksByIdsAsync(explicitStockIds, token)).ToDictionary(s => s.Id)
            : new Dictionary<Guid, BranchStock>();

        var productsNeedingDefaultStock = request.Lines
            .Where(l => (!l.BranchStockId.HasValue || l.BranchStockId.Value == Guid.Empty)
                     && l.ProductId.HasValue && l.ProductId.Value != Guid.Empty)
            .Select(l => l.ProductId!.Value)
            .Distinct()
            .ToList();

        var defaultStocksByProduct = new Dictionary<Guid, List<BranchStock>>();
        if (productsNeedingDefaultStock.Count > 0)
        {
            var branchStocks = await _receiptRepo.GetBranchStocksByBranchAndProductsAsync(
                effectiveBranchId,
                productsNeedingDefaultStock,
                token);
            foreach (var stock in branchStocks)
            {
                stocksById.TryAdd(stock.Id, stock);
                if (!defaultStocksByProduct.TryGetValue(stock.ProductId, out var list))
                {
                    list = new List<BranchStock>();
                    defaultStocksByProduct[stock.ProductId] = list;
                }
                list.Add(stock);
            }
        }

        var requiredBaseByStockId = new Dictionary<Guid, decimal>();
        var stagedLines = new List<StagedReturnLine>(request.Lines.Count);

        // Bước 1: Xác thực sản phẩm, đơn vị tính và ánh xạ lớp tồn kho BranchStock cho từng dòng
        var resolvedLines = new List<(
            CreateGoodsReceiptReturnLineRequest ReqLine,
            Domain.Entities.Catalog.Product Product,
            BranchStock Stock,
            Guid? ReturnUnitId,
            string ReturnUnitName,
            decimal ReturnRate,
            decimal ReturnBaseQty,
            string BatchLabel)>(request.Lines.Count);

        foreach (var reqLine in request.Lines)
        {
            if (!reqLine.ProductId.HasValue || reqLine.ProductId.Value == Guid.Empty)
                throw new BusinessException("VALIDATION_ERROR", "Thiếu mã sản phẩm cần trả.");

            if (!products.TryGetValue(reqLine.ProductId.Value, out var product))
                throw new NotFoundException("Sản phẩm", reqLine.ProductId.Value);

            if (!product.SellRawByWeight && reqLine.ReturnQty != Math.Truncate(reqLine.ReturnQty))
            {
                throw new BusinessException(
                    "DECIMAL_QTY_NOT_ALLOWED",
                    $"Sản phẩm {product.ProductCode} ({product.Name}) không cho phép nhập số lượng thập phân ({reqLine.ReturnQty:0.###}).");
            }

            var (returnUnitId, returnUnitName, returnRate) = GoodsReceiptCostCalculator.ResolveUnit(
                product,
                reqLine.UnitId,
                reqLine.UnitName);
            if (returnRate <= 0m)
                throw new BusinessException("VALIDATION_ERROR", "Tỷ lệ quy đổi đơn vị tính trả hàng phải lớn hơn 0.");

            BranchStock? stock = null;
            if (reqLine.BranchStockId.HasValue && reqLine.BranchStockId.Value != Guid.Empty)
            {
                if (!stocksById.TryGetValue(reqLine.BranchStockId.Value, out stock))
                {
                    throw new BusinessException(
                        "INSUFFICIENT_STOCK_FOR_RETURN",
                        $"Không tìm thấy lô tồn kho để xuất trả cho sản phẩm {product.ProductCode}.");
                }
            }
            else
            {
                if (product.HasBatches)
                {
                    throw new BusinessException(
                        "BATCH_REQUIRED",
                        $"Sản phẩm {product.ProductCode} ({product.Name}) quản lý theo lô — vui lòng chọn lô cần trả.");
                }

                if (defaultStocksByProduct.TryGetValue(product.Id, out var candidates))
                {
                    stock = candidates
                        .Where(s => s.QuantityOnHand > 0m)
                        .OrderBy(s => s.ExpiryDate ?? DateTime.MaxValue)
                        .ThenBy(s => s.CreatedAt)
                        .FirstOrDefault();
                }

                if (stock == null)
                {
                    throw new BusinessException(
                        "INSUFFICIENT_STOCK_FOR_RETURN",
                        $"Sản phẩm {product.ProductCode} ({product.Name}) không còn tồn kho tại chi nhánh để trả hàng.");
                }
            }

            if (stock.BranchId != effectiveBranchId)
            {
                throw new BusinessException(
                    "BRANCH_MISMATCH",
                    $"Lớp tồn kho của sản phẩm {product.ProductCode} không thuộc chi nhánh xuất trả.");
            }

            if (stock.ProductId != product.Id)
            {
                throw new BusinessException(
                    "VALIDATION_ERROR",
                    $"Lô hàng được chọn không khớp với sản phẩm {product.ProductCode}.");
            }

            var batchLabel = product.HasBatches && !string.IsNullOrWhiteSpace(stock.BatchCode)
                ? $" (lô {stock.BatchCode})"
                : string.Empty;

            resolvedLines.Add((
                reqLine,
                product,
                stock,
                returnUnitId,
                returnUnitName,
                returnRate,
                reqLine.ReturnQty * returnRate,
                batchLabel));
        }

        // Bước 2: Đối chiếu nguồn gốc nhập hàng theo NCC (phải từng nhập COMPLETED từ đúng NCC & không vượt SL đã nhập còn lại của NCC đó)
        var resolvedStockIds = resolvedLines.Select(x => x.Stock.Id).Distinct().ToList();
        var supplierAllowances = await _returnRepo.GetSupplierStockAllowancesAsync(
            effectiveBranchId,
            supplierId,
            resolvedStockIds,
            token) ?? new Dictionary<Guid, SupplierStockAllowance>();

        var shortageMessages = new List<string>();
        string? firstShortageCode = null;

        foreach (var item in resolvedLines)
        {
            if (!supplierAllowances.TryGetValue(item.Stock.Id, out var allowance) || allowance.ImportedBaseQty <= 0m)
            {
                throw new BusinessException(
                    "STOCK_NOT_FROM_SUPPLIER",
                    $"Sản phẩm {item.Product.ProductCode} ({item.Product.Name}){item.BatchLabel} chưa từng được nhập từ nhà cung cấp đang chọn.");
            }

            var cumulativeRequiredBase = requiredBaseByStockId.GetValueOrDefault(item.Stock.Id) + item.ReturnBaseQty;
            requiredBaseByStockId[item.Stock.Id] = cumulativeRequiredBase;

            // Trần 1: Hạn mức đã nhập còn lại từ đúng Nhà cung cấp đang chọn (chống trả vượt phần NCC này giao khi nhiều NCC gộp chung lô HSD)
            var remainingSupplierBase = Math.Max(0m, allowance.ImportedBaseQty - allowance.ReturnedBaseQty);
            // Trần 2: Tồn kho thực tế khả dụng trên BranchStock (có thể vừa bị POS bán giảm ngay lúc đang lập phiếu)
            var availableBaseQty = Math.Max(0m, item.Stock.QuantityOnHand);

                if (cumulativeRequiredBase > availableBaseQty + QtyTolerance
                    || cumulativeRequiredBase > remainingSupplierBase + QtyTolerance)
                {
                    var isLiveStockBottleneck = availableBaseQty <= remainingSupplierBase;
                    if (isLiveStockBottleneck)
                    {
                        firstShortageCode ??= "INSUFFICIENT_STOCK_FOR_RETURN";
                        var availableInUnit = Math.Round(availableBaseQty / item.ReturnRate, 3, MidpointRounding.AwayFromZero);
                        shortageMessages.Add(
                            $"{item.Product.ProductCode}{item.BatchLabel}: tồn khả dụng còn {availableInUnit:0.###} {item.ReturnUnitName}, yêu cầu {item.ReqLine.ReturnQty:0.###} {item.ReturnUnitName}");
                    }
                    else
                    {
                        firstShortageCode ??= "RETURN_QTY_EXCEEDS_SUPPLIER_IMPORT";
                        var remainingSupplierInUnit = Math.Round(remainingSupplierBase / item.ReturnRate, 3, MidpointRounding.AwayFromZero);
                        shortageMessages.Add(
                            $"{item.Product.ProductCode}{item.BatchLabel}: vượt SL đã nhập còn lại từ NCC này (tối đa {remainingSupplierInUnit:0.###} {item.ReturnUnitName})");
                    }
                    continue;
                }

            var unitCost = item.Product.CostPrice is > 0m ? item.Product.CostPrice.Value : allowance.LatestPurchaseUnitCost;
            var referenceBasePrice = allowance.LatestPurchaseUnitCost > 0m ? allowance.LatestPurchaseUnitCost : unitCost;
            var defaultReturnUnitPrice = Math.Round(referenceBasePrice * item.ReturnRate, 4, MidpointRounding.AwayFromZero);
            var returnUnitPrice = item.ReqLine.ReturnUnitPrice ?? defaultReturnUnitPrice;
            if (returnUnitPrice < 0m)
                throw new BusinessException("VALIDATION_ERROR", "Giá trả hàng (số tiền NCC đồng ý bù) không được âm.");

            var lineAmount = Math.Round(item.ReqLine.ReturnQty * returnUnitPrice, 2, MidpointRounding.AwayFromZero);

            stagedLines.Add(new StagedReturnLine(
                null,
                item.Product.Id,
                item.Stock,
                item.Product.HasBatches ? item.Stock.BatchCode : null,
                item.Product.HasBatches ? item.Stock.ExpiryDate : null,
                item.ReturnUnitId,
                item.ReturnUnitName,
                item.ReqLine.ReturnQty,
                item.ReturnRate,
                item.ReturnBaseQty,
                unitCost,
                returnUnitPrice,
                lineAmount));
        }

        if (shortageMessages.Count > 0)
        {
            var code = firstShortageCode ?? "INSUFFICIENT_STOCK_FOR_RETURN";
            var summary = shortageMessages.Count == 1
                ? $"Tồn kho khả dụng không đủ để trả ({shortageMessages[0]})."
                : $"Tồn kho vừa biến động, {shortageMessages.Count} dòng không đủ để trả: {string.Join("; ", shortageMessages)}.";
            throw new BusinessException(code, summary);
        }

        return (effectiveBranchId, supplierId, stocksById, requiredBaseByStockId, stagedLines);
    }

    // ==================== VALIDATION & HELPERS ====================

    private sealed record StagedReturnLine(
        Guid? GoodsReceiptDetailId,
        Guid ProductId,
        BranchStock Stock,
        string? BatchCode,
        DateTime? ExpiryDate,
        Guid? ReturnUnitId,
        string ReturnUnitName,
        decimal ReturnQty,
        decimal ConversionRate,
        decimal ReturnBaseQty,
        decimal UnitCost,
        decimal ReturnUnitPrice,
        decimal LineAmount);

    private static async Task ValidateAsync<T>(IValidator<T> validator, T instance, CancellationToken ct)
    {
        var result = await validator.ValidateAsync(instance, ct);
        if (!result.IsValid)
            throw new BusinessException("VALIDATION_ERROR", result.Errors.First().ErrorMessage);
    }

    private static (decimal RefundAmount, string? RefundMethod) NormalizeAndValidateRefund(
        decimal refundAmount,
        string? rawRefundMethod,
        decimal totalReturnAmount)
    {
        if (refundAmount < 0m || refundAmount > totalReturnAmount)
        {
            throw new BusinessException(
                "VALIDATION_ERROR",
                $"Số tiền nhà cung cấp hoàn ngay phải nằm trong khoảng từ 0 đến tổng giá trị hàng trả ({totalReturnAmount:N2}).");
        }

        if (refundAmount == 0m)
            return (0m, null);

        var normalized = (rawRefundMethod ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized == "BANK") normalized = PaymentBankTransfer;

        if (normalized is not (PaymentCash or PaymentBankTransfer))
        {
            throw new BusinessException(
                "VALIDATION_ERROR",
                "Phương thức nhận tiền hoàn chỉ hỗ trợ CASH hoặc BANK_TRANSFER.");
        }

        return (refundAmount, normalized);
    }

    private static bool IsTransientConcurrencyOrCodeCollision(Exception ex)
    {
        for (var current = ex; current != null; current = current.InnerException)
        {
            if (current.GetType().Name.Contains("Concurrency", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var sqlStateProp = current.GetType().GetProperty("SqlState");
            if (sqlStateProp?.GetValue(current) is string sqlState
                && (sqlState == "40001" || sqlState == "23505"))
            {
                return true;
            }

            var message = current.Message;
            if (!string.IsNullOrEmpty(message)
                && (message.Contains("40001", StringComparison.Ordinal)
                    || message.Contains("could not serialize access", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("IX_GoodsReceiptReturns_TenantId_Code", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private async Task<string> GenerateReturnCodeAsync(DateTime utcNow, int attemptOffset, CancellationToken ct)
    {
        var prefix = $"GRR-{utcNow:yyyyMMdd}-";
        var count = await _returnRepo.CountByCodePrefixAsync(prefix, ct);
        return $"{prefix}{(count + 1 + attemptOffset):D4}";
    }

    private Guid? ResolveCurrentUserId()
        => _tenantContext.CurrentUserId != Guid.Empty ? _tenantContext.CurrentUserId : null;

    private string ResolveActorDisplayName()
        => string.IsNullOrWhiteSpace(_tenantContext.CurrentUserName) ? "Hệ thống" : _tenantContext.CurrentUserName!.Trim();

    private static string? NormalizeOptionalText(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private SupplierDebtHistory BuildDebtEntry(
        Guid branchId,
        Guid supplierId,
        Guid? goodsReceiptId,
        APDocType docType,
        string docNo,
        string description,
        decimal amount,
        int direction,
        decimal balanceAfter,
        string? paymentMethod,
        string actorName,
        DateTime nowUtc) => new()
        {
            TenantId = _tenantContext.CurrentTenantId,
            SupplierId = supplierId,
            BranchId = branchId,
            GoodsReceiptId = goodsReceiptId,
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
        IReadOnlyCollection<GoodsReceiptReturn> returns,
        CancellationToken ct)
    {
        if (_userRepository == null
            || returns.Count == 0
            || !returns.Any(r => r.CreatedBy.HasValue)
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

    private static GoodsReceiptReturnDto MapToDto(GoodsReceiptReturn entity, string? createdByName = null) => new()
    {
        Id = entity.Id,
        Code = entity.Code,
        GoodsReceiptId = entity.GoodsReceiptId,
        GoodsReceiptCode = entity.GoodsReceipt?.Code ?? string.Empty,
        BranchId = entity.BranchId,
        BranchName = entity.Branch?.Name ?? string.Empty,
        SupplierId = entity.SupplierId,
        SupplierCode = entity.Supplier?.Code ?? string.Empty,
        SupplierName = entity.Supplier?.Name ?? string.Empty,
        Status = entity.Status,
        TotalReturnAmount = entity.TotalReturnAmount,
        RefundAmount = entity.RefundAmount,
        RefundMethod = entity.RefundMethod,
        Note = entity.Note,
        RowVersion = entity.RowVersion,
        CreatedBy = entity.CreatedBy,
        CreatedByName = createdByName,
        CreatedAt = entity.CreatedAt,
        UpdatedAt = entity.UpdatedAt,
        Lines = entity.Lines.Where(l => !l.IsDeleted).Select(l => new GoodsReceiptReturnLineDto
        {
            Id = l.Id,
            GoodsReceiptDetailId = l.GoodsReceiptDetailId,
            ProductId = l.ProductId,
            ProductCode = l.Product?.ProductCode ?? string.Empty,
            ProductName = l.Product?.Name ?? string.Empty,
            UnitId = l.UnitId,
            UnitName = l.UnitName,
            ConversionRate = l.ConversionRate,
            BranchStockId = l.BranchStockId,
            BatchCode = l.BatchCode,
            ExpiryDate = l.ExpiryDate,
            ReturnQty = l.ReturnQty,
            UnitCost = l.UnitCost,
            ReturnUnitPrice = l.ReturnUnitPrice,
            LineAmount = l.LineAmount
        }).ToList()
    };
}
