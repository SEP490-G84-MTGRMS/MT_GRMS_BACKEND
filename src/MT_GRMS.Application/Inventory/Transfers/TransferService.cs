using System.Data;
using MT_GRMS.Application.Auth;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.GoodsReceipts;
using MT_GRMS.Application.Inventory;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Transfers;

/// <summary>
/// Application service for single-flow Store-Owner-initiated inter-branch stock transfers (FE-15).
/// Enforces BR-TRF-01..12 with Serializable transactions, POS-aligned FOR UPDATE locking,
/// 1:N cross-branch product auto-cloning, and destination WAC recalculation.
/// </summary>
public sealed class TransferService(
    IRepository<Transfer> transfers,
    IRepository<TransferDetail> details,
    IRepository<BranchStock> stocks,
    IRepository<Branch> branches,
    ITransferRepository transferRepository,
    ITenantContext tenant,
    IUnitOfWork unitOfWork,
    NotificationOutbox? notificationOutbox = null,
    IUserRepository? userRepository = null) : ITransferService
{
    private const int MaxTransientRetries = 3;

    private bool IsOwner => string.Equals(tenant.CurrentRole?.Trim(), SystemRoles.StoreOwner, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public async Task<PagedResult<TransferDto>> GetTransfersAsync(TransferFilterParams filter, CancellationToken ct)
    {
        EnsureAuthorizedTenantCaller();
        ValidateFilterEnums(filter);
        var page = Math.Max(filter.Page, 1);
        var size = Math.Clamp(filter.PageSize, 1, 100);
        Guid? restrictBranchId = BranchScopeGuard.IsBranchScopedEmployee(tenant)
            ? BranchScopeGuard.ResolveEffectiveBranchId(tenant, null)
            : null;

        var (pageSlice, totalItems) = await transferRepository.GetPagedAsync(
            tenant.CurrentTenantId,
            restrictBranchId,
            filter,
            ct);

        var mapped = await MapBatchAsync(pageSlice, ct);
        return new PagedResult<TransferDto>
        {
            Items = mapped,
            Page = page,
            PageSize = size,
            TotalItems = totalItems
        };
    }

    /// <inheritdoc />
    public async Task<TransferDto> GetTransferAsync(Guid id, CancellationToken ct)
    {
        EnsureAuthorizedTenantCaller();
        var transfer = await transferRepository.GetByIdWithDetailsNoTrackingAsync(tenant.CurrentTenantId, id, ct)
            ?? throw new NotFoundException("Phiếu điều chuyển", id);

        ValidateTransferReadAccess(transfer);
        return (await MapBatchAsync([transfer], ct))[0];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TransferStockBatchDto>> GetStockBatchesAsync(Guid branchId, CancellationToken ct)
    {
        EnsureAuthorizedTenantCaller();
        BranchScopeGuard.EnsureCanAccessBranch(tenant, branchId);
        await RequireActiveBranchAsync(branchId, "Chi nhánh nguồn", ct);

        var sellable = await transferRepository.GetSellableStocksWithProductAsync(tenant.CurrentTenantId, branchId, ct);
        var todayVn = BranchStockAvailability.StoreToday;

        return sellable
            .Select(item => new TransferStockBatchDto(
                item.Id,
                item.ProductId,
                item.BatchCode,
                item.ExpiryDate,
                BranchStockAvailability.GetSellableAvailable(item, todayVn),
                item.Product?.SellRawByWeight ?? true))
            .Where(dto => dto.AvailableQuantity > 0m)
            .ToList();
    }

    /// <inheritdoc />
    public async Task<TransferDto> CreateTransferAsync(CreateTransferRequest request, CancellationToken ct)
    {
        EnsureOwnerOnly();
        ValidateCreatePayload(request);

        var createdId = await ExecuteWithTransientRetryAsync(
            attempt => ExecuteCreateCoreAsync(request, attempt, ct),
            ct);

        return await GetTransferAsync(createdId, ct);
    }

    /// <inheritdoc />
    public async Task<TransferDto> DispatchTransferAsync(Guid id, DispatchTransferRequest? request, CancellationToken ct)
    {
        EnsureAuthorizedTenantCaller();

        await ExecuteWithTransientRetryAsync(
            _ => ExecuteDispatchCoreAsync(id, request?.ExpectedRowVersion, ct),
            ct);

        return await GetTransferAsync(id, ct);
    }

    /// <inheritdoc />
    public async Task<TransferDto> ReceiveTransferAsync(Guid id, ReceiveTransferRequest request, CancellationToken ct)
    {
        EnsureAuthorizedTenantCaller();
        if (request.Items is null || request.Items.Count == 0)
        {
            throw new BusinessException("VALIDATION_ERROR", "Thiếu thông tin kiểm đếm mặt hàng nhận.");
        }

        await ExecuteWithTransientRetryAsync(
            _ => ExecuteReceiveCoreAsync(id, request, ct),
            ct);

        return await GetTransferAsync(id, ct);
    }

    /// <inheritdoc />
    public async Task<TransferDto> CancelTransferAsync(Guid id, CancelTransferRequest request, CancellationToken ct)
    {
        EnsureAuthorizedTenantCaller();
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            throw new BusinessException("VALIDATION_ERROR", "Vui lòng nhập lý do hủy phiếu điều chuyển.");
        }

        await ExecuteWithTransientRetryAsync(
            _ => ExecuteCancelCoreAsync(id, request, ct),
            ct);

        return await GetTransferAsync(id, ct);
    }

    /// <inheritdoc />
    public async Task<TransferDto> ReturnTransferAsync(Guid id, ReturnTransferRequest request, CancellationToken ct)
    {
        EnsureAuthorizedTenantCaller();
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            throw new BusinessException("VALIDATION_ERROR", "Vui lòng nhập lý do hoàn trả hàng về chi nhánh nguồn.");
        }

        await ExecuteWithTransientRetryAsync(
            _ => ExecuteReturnCoreAsync(id, request, ct),
            ct);

        return await GetTransferAsync(id, ct);
    }

    // ==================== CORE TRANSACTIONAL OPERATIONS ====================

    private Task<Guid> ExecuteCreateCoreAsync(CreateTransferRequest request, int codeAttemptOffset, CancellationToken ct)
        => unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            await RequireActiveBranchAsync(request.FromBranchId, "Chi nhánh gửi", token);
            await RequireActiveBranchAsync(request.ToBranchId, "Chi nhánh nhận", token);

            var stockIds = request.Items.Select(i => i.SourceBranchStockId).Distinct().ToList();
            var lockedStocks = await transferRepository.GetBranchStocksByIdsForUpdateOrderedAsync(
                tenant.CurrentTenantId,
                stockIds,
                token);
            var stockMap = lockedStocks.ToDictionary(s => s.Id);
            var productMap = await transferRepository.GetProductsWithUnitsNoTrackingAsync(
                tenant.CurrentTenantId,
                lockedStocks.Select(s => s.ProductId).Distinct().ToList(),
                token);

            var nowUtc = DateTime.UtcNow;
            var actorId = ResolveCurrentUserId();
            var code = await GenerateTransferCodeAsync(codeAttemptOffset, token);

            var headerNote = ValidateNoteLength(request.Note, "Ghi chú phiếu chuyển kho");
            var transfer = new Transfer
            {
                TenantId = tenant.CurrentTenantId,
                TransferCode = code,
                FromBranchId = request.FromBranchId,
                ToBranchId = request.ToBranchId,
                Status = TransferStatus.Pending,
                Note = headerNote,
                CreatedBy = actorId,
                CreatedAt = nowUtc
            };

            var builtDetails = await ValidateAndBuildCreateLinesAsync(request, transfer.Id, stockMap, productMap, actorId, nowUtc, token);
            foreach (var line in builtDetails)
            {
                transfer.Details.Add(line);
            }

            await transfers.AddAsync(transfer, token);
            foreach (var line in builtDetails)
            {
                await details.AddAsync(line, token);
            }

            if (notificationOutbox != null)
            {
                await notificationOutbox.EnqueueTransferAsync(
                    transfer,
                    BusinessNotificationTypes.TransferDispatchRequired,
                    "Phiếu điều chuyển chờ xuất kho",
                    transfer.FromBranchId,
                    false,
                    token);
            }

            await unitOfWork.SaveChangesAsync(token);
            return transfer.Id;
        }, ct, IsolationLevel.Serializable);

    private async Task<List<TransferDetail>> ValidateAndBuildCreateLinesAsync(
        CreateTransferRequest request,
        Guid transferId,
        Dictionary<Guid, BranchStock> stockMap,
        Dictionary<Guid, Product> productMap,
        Guid? actorId,
        DateTime nowUtc,
        CancellationToken ct)
    {
        var todayVn = BranchStockAvailability.StoreToday;
        var checkedDestProducts = new HashSet<Guid>();
        var result = new List<TransferDetail>(request.Items.Count);

        foreach (var item in request.Items)
        {
            if (!stockMap.TryGetValue(item.SourceBranchStockId, out var stock) || stock.BranchId != request.FromBranchId)
            {
                throw new BusinessException("BATCH_NOT_FOUND", "Lô tồn kho đã chọn không tồn tại hoặc không thuộc chi nhánh gửi.");
            }

            if (!productMap.TryGetValue(stock.ProductId, out var product)
                || product.BranchId != request.FromBranchId
                || product.Status != ProductStatus.Active)
            {
                throw new BusinessException("PRODUCT_NOT_IN_BRANCH", "Sản phẩm không tồn tại hoặc chưa kích hoạt tại chi nhánh gửi.");
            }

            if (checkedDestProducts.Add(product.Id))
            {
                await CrossBranchProductResolver.ValidateCompatibilityIfExistsAsync(
                    transferRepository,
                    tenant.CurrentTenantId,
                    request.ToBranchId,
                    product,
                    ct);
            }

            var baseQty = ResolveValidatedBaseQuantity(product, item.Quantity, item.Unit);
            EnsureNotExpired(stock, todayVn);

            var available = BranchStockAvailability.GetSellableAvailable(stock, todayVn);
            if (available < baseQty)
            {
                throw new BusinessException(
                    "INSUFFICIENT_STOCK",
                    $"Không đủ tồn khả dụng cho {product.Name} (lô {stock.BatchCode}); còn {available:0.###}, yêu cầu {baseQty:0.###}.");
            }

            ValidateNoteLength(item.Note, "Ghi chú dòng sản phẩm");

            result.Add(new TransferDetail
            {
                TenantId = tenant.CurrentTenantId,
                TransferId = transferId,
                SourceBranchStockId = stock.Id,
                SentQuantity = baseQty,
                ReceivedQuantity = 0.000m,
                UnitCost = Math.Round(Math.Max(0m, product.CostPrice ?? 0m), 4, MidpointRounding.AwayFromZero),
                Note = TrimOrNull(item.Note),
                CreatedBy = actorId,
                CreatedAt = nowUtc
            });
        }

        return result;
    }

    private Task<bool> ExecuteDispatchCoreAsync(Guid id, int? expectedRowVersion, CancellationToken ct)
        => unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var transfer = await LoadTransferForMutationAsync(id, expectedRowVersion, token);
            EnsureCanOperateAtBranch(transfer.FromBranchId);
            EnsureStatus(transfer, TransferStatus.Pending, "Chỉ có thể xuất kho cho phiếu đang ở trạng thái chờ xuất.");

            await RequireActiveBranchAsync(transfer.FromBranchId, "Chi nhánh gửi", token);
            await RequireActiveBranchAsync(transfer.ToBranchId, "Chi nhánh nhận", token);

            var activeLines = transfer.Details.Where(d => !d.IsDeleted).ToList();
            var stockIds = activeLines.Select(l => l.SourceBranchStockId).Distinct().ToList();
            var lockedStocks = await transferRepository.GetBranchStocksByIdsForUpdateOrderedAsync(
                tenant.CurrentTenantId,
                stockIds,
                token);
            var stockMap = lockedStocks.ToDictionary(s => s.Id);
            var productMap = await transferRepository.GetProductsWithUnitsNoTrackingAsync(
                tenant.CurrentTenantId,
                lockedStocks.Select(s => s.ProductId).Distinct().ToList(),
                token);

            var nowUtc = DateTime.UtcNow;
            var todayVn = BranchStockAvailability.StoreToday;

            foreach (var line in activeLines)
            {
                if (!stockMap.TryGetValue(line.SourceBranchStockId, out var stock) || stock.BranchId != transfer.FromBranchId)
                {
                    throw new BusinessException("BATCH_NOT_FOUND", "Lô tồn kho nguồn không còn hợp lệ để xuất chuyển.");
                }

                EnsureNotExpired(stock, todayVn);
                var available = BranchStockAvailability.GetSellableAvailable(stock, todayVn);
                if (available < line.SentQuantity)
                {
                    throw new BusinessException(
                        "INSUFFICIENT_STOCK",
                        $"Không đủ tồn khả dụng tại lô {stock.BatchCode}; còn {available:0.###}, yêu cầu xuất {line.SentQuantity:0.###}.");
                }

                stock.QuantityOnHand -= line.SentQuantity;
                stock.UpdatedAt = nowUtc;
                stocks.Update(stock);

                // BR-TRF-08: Snapshot UnitCost from source product WAC at exact Dispatch moment.
                if (!productMap.TryGetValue(stock.ProductId, out var sourceProduct) || sourceProduct.Status != ProductStatus.Active)
                {
                    throw new BusinessException("PRODUCT_INACTIVE", "Sản phẩm nguồn đã ngừng kinh doanh hoặc bị xóa, không thể xuất chuyển kho.");
                }
                line.UnitCost = Math.Round(Math.Max(0m, sourceProduct.CostPrice ?? 0m), 4, MidpointRounding.AwayFromZero);

                line.UpdatedAt = nowUtc;
                details.Update(line);
            }

            transfer.Status = TransferStatus.InTransit;
            transfer.DispatchedBy = ResolveCurrentUserId();
            transfer.DispatchedAt = nowUtc;
            transfer.UpdatedAt = nowUtc;
            transfers.Update(transfer);

            if (notificationOutbox != null)
            {
                await notificationOutbox.EnqueueTransferAsync(
                    transfer,
                    BusinessNotificationTypes.TransferReceiveRequired,
                    "Phiếu điều chuyển chờ nhận hàng",
                    transfer.ToBranchId,
                    false,
                    token);
            }

            await unitOfWork.SaveChangesAsync(token);
            return true;
        }, ct, IsolationLevel.Serializable);

    private Task<bool> ExecuteReceiveCoreAsync(Guid id, ReceiveTransferRequest request, CancellationToken ct)
        => unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var transfer = await LoadTransferForMutationAsync(id, request.ExpectedRowVersion, token);
            EnsureCanOperateAtBranch(transfer.ToBranchId);
            EnsureStatus(transfer, TransferStatus.InTransit, "Chỉ có thể nhận hàng cho phiếu đang vận chuyển.");

            var linesById = transfer.Details.Where(d => !d.IsDeleted).ToDictionary(d => d.Id);
            ValidateReceiveLines(request, linesById);

            var sourceStockIds = linesById.Values.Select(l => l.SourceBranchStockId).Distinct().ToList();
            var sourceStockMap = await transferRepository.GetStocksWithProductsForProjectionAsync(
                tenant.CurrentTenantId,
                sourceStockIds,
                token);
            var sourceProductMap = await transferRepository.GetProductsWithUnitsNoTrackingAsync(
                tenant.CurrentTenantId,
                sourceStockMap.Values.Select(s => s.ProductId).Distinct().ToList(),
                token);

            var nowUtc = DateTime.UtcNow;
            var actorId = ResolveCurrentUserId();
            await ApplyReceiveLinesAndWacAsync(transfer, request, linesById, sourceStockMap, sourceProductMap, actorId, nowUtc, token);

            var hasDiscrepancy = request.Items.Any(i => i.ReceivedQuantity < linesById[i.DetailId].SentQuantity);
            transfer.Status = TransferStatus.Completed;
            transfer.ReceivedBy = actorId;
            transfer.CompletedAt = nowUtc;
            if (!string.IsNullOrWhiteSpace(request.Note))
            {
                transfer.Note = AppendNote(transfer.Note, request.Note);
            }

            transfer.UpdatedAt = nowUtc;
            transfers.Update(transfer);

            if (hasDiscrepancy && notificationOutbox != null)
            {
                await notificationOutbox.EnqueueTransferAsync(
                    transfer,
                    BusinessNotificationTypes.TransferReceiptDiscrepancy,
                    "Phiếu điều chuyển nhận có chênh lệch",
                    transfer.FromBranchId,
                    true,
                    token);
            }

            await unitOfWork.SaveChangesAsync(token);
            return true;
        }, ct, IsolationLevel.Serializable);

    private async Task ApplyReceiveLinesAndWacAsync(
        Transfer transfer,
        ReceiveTransferRequest request,
        Dictionary<Guid, TransferDetail> linesById,
        Dictionary<Guid, BranchStock> sourceStockMap,
        Dictionary<Guid, Product> sourceProductMap,
        Guid? actorId,
        DateTime nowUtc,
        CancellationToken ct)
    {
        var resolvedDestProducts = new Dictionary<Guid, (Product Product, bool IsNew)>();
        var incomingByDestProduct = new Dictionary<Guid, (Product Product, decimal OldQty, decimal InQty, decimal InValue)>();
        var createdDestStocks = new Dictionary<(Guid DestProductId, DateTime? Expiry), BranchStock>();

        // Sort deterministically by canonical product key (Barcode ?? ProductCode) so concurrent receives
        // from different source branches into the same destination branch always acquire Product locks in the same order.
        var orderedInputs = request.Items
            .OrderBy(i =>
            {
                var srcStockId = linesById[i.DetailId].SourceBranchStockId;
                if (sourceStockMap.TryGetValue(srcStockId, out var st) && sourceProductMap.TryGetValue(st.ProductId, out var prod))
                {
                    return !string.IsNullOrWhiteSpace(prod.Barcode)
                        ? prod.Barcode.Trim().ToUpperInvariant()
                        : prod.ProductCode.Trim().ToUpperInvariant();
                }
                return string.Empty;
            }, StringComparer.Ordinal)
            .ThenBy(i => linesById[i.DetailId].SourceBranchStockId)
            .ToList();

        foreach (var input in orderedInputs)
        {
            var line = linesById[input.DetailId];
            if (!sourceStockMap.TryGetValue(line.SourceBranchStockId, out var sourceStock)
                || !sourceProductMap.TryGetValue(sourceStock.ProductId, out var sourceProduct))
            {
                throw new BusinessException("BATCH_NOT_FOUND", "Không tìm thấy thông tin lô hàng gốc của phiếu chuyển.");
            }

            EnsureFractionalAllowed(sourceProduct, input.ReceivedQuantity);
            line.ReceivedQuantity = Math.Round(input.ReceivedQuantity, 3, MidpointRounding.AwayFromZero);
            line.Note = ResolveReceiveLineNote(line, input, request.Note);
            line.UpdatedAt = nowUtc;

            if (line.ReceivedQuantity <= 0m)
            {
                details.Update(line);
                continue;
            }

            var (destProduct, isNewProduct) = await GetOrResolveDestProductAsync(
                resolvedDestProducts,
                transfer.ToBranchId,
                sourceProduct,
                line.UnitCost,
                actorId,
                nowUtc,
                ct);

            if (!incomingByDestProduct.TryGetValue(destProduct.Id, out var wacBucket))
            {
                var oldQty = isNewProduct
                    ? 0m
                    : await transferRepository.GetTotalStockQuantityByProductAsync(tenant.CurrentTenantId, transfer.ToBranchId, destProduct.Id, ct);
                wacBucket = (destProduct, oldQty, 0m, 0m);
            }

            var destStock = await CreditDestinationStockAsync(
                transfer.ToBranchId,
                destProduct,
                sourceStock.ExpiryDate,
                line.ReceivedQuantity,
                isNewProduct,
                createdDestStocks,
                actorId,
                nowUtc,
                ct);

            line.DestinationBranchStockId = destStock.Id;
            details.Update(line);

            incomingByDestProduct[destProduct.Id] = (
                wacBucket.Product,
                wacBucket.OldQty,
                wacBucket.InQty + line.ReceivedQuantity,
                wacBucket.InValue + (line.ReceivedQuantity * line.UnitCost));
        }

        // BR-TRF-09: Recalculate weighted average CostPrice for every destination product that received stock.
        foreach (var (_, bucket) in incomingByDestProduct)
        {
            bucket.Product.CostPrice = GoodsReceiptCostCalculator.CalculateNewWeightedAverageCost(
                bucket.Product.ProductCode,
                bucket.OldQty,
                bucket.Product.CostPrice,
                bucket.InQty,
                bucket.InValue);
            bucket.Product.UpdatedAt = nowUtc;
        }
    }

    private async Task<(Product Product, bool IsNew)> GetOrResolveDestProductAsync(
        Dictionary<Guid, (Product Product, bool IsNew)> cache,
        Guid toBranchId,
        Product sourceProduct,
        decimal unitCost,
        Guid? actorId,
        DateTime nowUtc,
        CancellationToken ct)
    {
        if (cache.TryGetValue(sourceProduct.Id, out var cached))
        {
            return cached;
        }

        var resolved = await CrossBranchProductResolver.ResolveOrCloneForReceiveAsync(
            transferRepository,
            tenant.CurrentTenantId,
            toBranchId,
            sourceProduct,
            unitCost,
            actorId,
            nowUtc,
            ct);
        cache[sourceProduct.Id] = resolved;
        return resolved;
    }

    private async Task<BranchStock> CreditDestinationStockAsync(
        Guid toBranchId,
        Product destProduct,
        DateTime? rawExpiry,
        decimal receivedQty,
        bool isNewProduct,
        Dictionary<(Guid DestProductId, DateTime? Expiry), BranchStock> createdCache,
        Guid? actorId,
        DateTime nowUtc,
        CancellationToken ct)
    {
        var hasBatches = destProduct.HasBatches && rawExpiry.HasValue;
        DateTime? normalizedExpiry = hasBatches
            ? DateTime.SpecifyKind(rawExpiry!.Value.Date, DateTimeKind.Unspecified)
            : null;
        var cacheKey = (destProduct.Id, normalizedExpiry);

        if (createdCache.TryGetValue(cacheKey, out var newlyCreated))
        {
            newlyCreated.QuantityOnHand += receivedQty;
            newlyCreated.UpdatedAt = nowUtc;
            return newlyCreated;
        }

        BranchStock? existing = null;
        if (!isNewProduct)
        {
            var destStocks = await transferRepository.GetBranchStocksForUpdateAsync(
                tenant.CurrentTenantId,
                toBranchId,
                destProduct.Id,
                ct);
            existing = normalizedExpiry.HasValue
                ? destStocks.FirstOrDefault(s => s.ExpiryDate.HasValue && s.ExpiryDate.Value.Date == normalizedExpiry.Value.Date)
                : destStocks.FirstOrDefault(s => !s.ExpiryDate.HasValue);
        }

        if (existing != null)
        {
            var (normExp, normBatchCode) = BranchStockAvailability.ResolveLotIdentity(hasBatches, normalizedExpiry, existing.Id);
            existing.ExpiryDate = normExp;
            existing.BatchCode = normBatchCode;
            existing.QuantityOnHand += receivedQty;
            existing.UpdatedAt = nowUtc;
            stocks.Update(existing);
            return existing;
        }

        var newStockId = Uuid7.NewGuid();
        var (resolvedExp, resolvedCode) = BranchStockAvailability.ResolveLotIdentity(hasBatches, normalizedExpiry, newStockId);
        var created = new BranchStock
        {
            Id = newStockId,
            TenantId = tenant.CurrentTenantId,
            BranchId = toBranchId,
            ProductId = destProduct.Id,
            BatchCode = resolvedCode,
            ExpiryDate = resolvedExp,
            QuantityOnHand = receivedQty,
            CreatedBy = actorId,
            CreatedAt = nowUtc
        };
        await stocks.AddAsync(created, ct);
        createdCache[cacheKey] = created;
        return created;
    }

    private Task<bool> ExecuteCancelCoreAsync(Guid id, CancelTransferRequest request, CancellationToken ct)
        => unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var transfer = await LoadTransferForMutationAsync(id, request.ExpectedRowVersion, token);
            EnsureCanOperateAtBranch(transfer.FromBranchId);
            EnsureStatus(transfer, TransferStatus.Pending, "Chỉ có thể hủy phiếu trước khi xuất kho.");

            var nowUtc = DateTime.UtcNow;
            transfer.Status = TransferStatus.Cancelled;
            transfer.Note = AppendNote(transfer.Note, $"[Hủy]: {request.Reason.Trim()}");
            transfer.UpdatedAt = nowUtc;
            transfers.Update(transfer);

            await unitOfWork.SaveChangesAsync(token);
            return true;
        }, ct, IsolationLevel.Serializable);

    private Task<bool> ExecuteReturnCoreAsync(Guid id, ReturnTransferRequest request, CancellationToken ct)
        => unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var transfer = await LoadTransferForMutationAsync(id, request.ExpectedRowVersion, token);
            EnsureCanOperateAtBranch(transfer.FromBranchId);
            EnsureStatus(transfer, TransferStatus.InTransit, "Chỉ có thể hoàn trả hàng quay đầu khi phiếu đang vận chuyển.");

            var activeLines = transfer.Details.Where(d => !d.IsDeleted).ToList();
            var stockIds = activeLines.Select(l => l.SourceBranchStockId).Distinct().ToList();
            var lockedStocks = await transferRepository.GetBranchStocksByIdsForUpdateOrderedAsync(
                tenant.CurrentTenantId,
                stockIds,
                token);
            var stockMap = lockedStocks.ToDictionary(s => s.Id);
            var nowUtc = DateTime.UtcNow;

            var returnedBySourceProduct = new Dictionary<Guid, (decimal OldQty, decimal InQty, decimal InValue)>();
            foreach (var line in activeLines)
            {
                if (!stockMap.TryGetValue(line.SourceBranchStockId, out var stock) || stock.BranchId != transfer.FromBranchId)
                {
                    throw new BusinessException("BATCH_NOT_FOUND", "Không tìm thấy lô tồn kho nguồn để hoàn trả hàng.");
                }

                if (!returnedBySourceProduct.TryGetValue(stock.ProductId, out var bucket))
                {
                    var oldQty = await transferRepository.GetTotalStockQuantityByProductAsync(
                        tenant.CurrentTenantId, transfer.FromBranchId, stock.ProductId, token);
                    bucket = (oldQty, 0m, 0m);
                }

                stock.QuantityOnHand += line.SentQuantity;
                stock.UpdatedAt = nowUtc;
                stocks.Update(stock);

                returnedBySourceProduct[stock.ProductId] = (
                    bucket.OldQty,
                    bucket.InQty + line.SentQuantity,
                    bucket.InValue + (line.SentQuantity * line.UnitCost));
            }

            // Recalculate source product WAC if returned stock carries cost back alongside new receipts made during InTransit
            foreach (var (productId, bucket) in returnedBySourceProduct.OrderBy(kv => kv.Key))
            {
                if (bucket.InQty <= 0m || bucket.InValue <= 0m) continue;
                var sourceProd = await transferRepository.GetProductForUpdateAsync(tenant.CurrentTenantId, productId, token);
                if (sourceProd == null) continue;
                sourceProd.CostPrice = GoodsReceiptCostCalculator.CalculateNewWeightedAverageCost(
                    sourceProd.ProductCode,
                    bucket.OldQty,
                    sourceProd.CostPrice,
                    bucket.InQty,
                    bucket.InValue);
                sourceProd.UpdatedAt = nowUtc;
            }

            transfer.Status = TransferStatus.Returned;
            transfer.CompletedAt = nowUtc;
            transfer.Note = AppendNote(transfer.Note, $"[Hoàn trả]: {request.Reason.Trim()}");
            transfer.UpdatedAt = nowUtc;
            transfers.Update(transfer);

            await unitOfWork.SaveChangesAsync(token);
            return true;
        }, ct, IsolationLevel.Serializable);

    // ==================== VALIDATION, AUTH & RETRY HELPERS ====================

    private async Task<T> ExecuteWithTransientRetryAsync<T>(Func<int, Task<T>> action, CancellationToken ct)
    {
        for (var attempt = 0; attempt < MaxTransientRetries; attempt++)
        {
            try
            {
                return await action(attempt);
            }
            catch (Exception ex) when (attempt < MaxTransientRetries - 1 && IsTransientConcurrencyOrCollision(ex))
            {
                await Task.Delay(50 * (attempt + 1), ct);
            }
        }

        return await action(MaxTransientRetries - 1);
    }

    private static bool IsTransientConcurrencyOrCollision(Exception ex)
    {
        for (Exception? current = ex; current != null; current = current.InnerException)
        {
            if (string.Equals(current.GetType().Name, "DbUpdateConcurrencyException", StringComparison.Ordinal))
            {
                return true;
            }

            var sqlStateProp = current.GetType().GetProperty("SqlState");
            if (sqlStateProp?.GetValue(current) is string sqlState
                && sqlState is "40001" or "40P01" or "23505")
            {
                return true;
            }

            var message = current.Message;
            if (!string.IsNullOrEmpty(message)
                && (message.Contains("40001", StringComparison.Ordinal)
                    || message.Contains("40P01", StringComparison.Ordinal)
                    || message.Contains("could not serialize access", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("deadlock detected", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("UX_Transfers_Tenant_Code", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("UX_BranchStocks_UniqueLot", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private async Task<Transfer> LoadTransferForMutationAsync(Guid id, int? expectedRowVersion, CancellationToken ct)
    {
        var transfer = await transferRepository.GetTransferForUpdateAsync(tenant.CurrentTenantId, id, ct)
            ?? throw new NotFoundException("Phiếu điều chuyển", id);

        if (expectedRowVersion is > 0 && transfer.RowVersion != expectedRowVersion.Value)
        {
            throw new BusinessException(
                "CONCURRENCY_CONFLICT",
                "Phiếu điều chuyển đã bị thay đổi bởi người dùng khác. Vui lòng tải lại trang và thử lại.");
        }

        return transfer;
    }

    private void EnsureAuthorizedTenantCaller()
    {
        var isBranchStaff = BranchScopeGuard.IsBranchScopedEmployee(tenant);
        if (string.IsNullOrWhiteSpace(tenant.CurrentTenantId) || (!IsOwner && !isBranchStaff))
        {
            throw new BusinessException("FORBIDDEN", "Tài khoản không có quyền truy cập phân hệ điều chuyển kho.");
        }

        if (isBranchStaff)
        {
            BranchScopeGuard.ResolveEffectiveBranchId(tenant, null);
        }
    }

    private void EnsureOwnerOnly()
    {
        EnsureAuthorizedTenantCaller();
        if (!IsOwner)
        {
            throw new BusinessException("FORBIDDEN", "Chỉ chủ cửa hàng mới được tạo phiếu yêu cầu điều chuyển kho.");
        }
    }

    private void ValidateTransferReadAccess(Transfer transfer)
    {
        if (IsOwner)
        {
            return;
        }

        var assignedBranch = BranchScopeGuard.ResolveEffectiveBranchId(tenant, null);
        if (assignedBranch != transfer.FromBranchId && assignedBranch != transfer.ToBranchId)
        {
            throw new BusinessException("FORBIDDEN", "Nhân viên chỉ được xem phiếu điều chuyển liên quan đến chi nhánh của mình.");
        }
    }

    private void EnsureCanOperateAtBranch(Guid requiredBranchId)
    {
        if (!IsOwner)
        {
            BranchScopeGuard.EnsureCanAccessBranch(tenant, requiredBranchId);
        }
    }

    private async Task RequireActiveBranchAsync(Guid branchId, string label, CancellationToken ct)
    {
        var branch = await branches.GetByIdAsync(branchId, ct);
        if (branch == null || branch.IsDeleted || !string.Equals(branch.TenantId, tenant.CurrentTenantId, StringComparison.Ordinal))
        {
            throw new NotFoundException(label, branchId);
        }

        if (!branch.IsActive)
        {
            throw new BusinessException("BRANCH_INACTIVE", $"{label} ({branch.Name}) đang ngừng hoạt động.");
        }
    }

    private static void ValidateCreatePayload(CreateTransferRequest request)
    {
        if (request.FromBranchId == Guid.Empty || request.ToBranchId == Guid.Empty)
        {
            throw new BusinessException("VALIDATION_ERROR", "Vui lòng chọn đầy đủ chi nhánh gửi và chi nhánh nhận.");
        }

        if (request.FromBranchId == request.ToBranchId)
        {
            throw new BusinessException("SAME_BRANCH_NOT_ALLOWED", "Chi nhánh gửi và chi nhánh nhận phải khác nhau.");
        }

        if (request.Items is null || request.Items.Count == 0)
        {
            throw new BusinessException("VALIDATION_ERROR", "Phiếu điều chuyển phải có ít nhất một lô hàng hóa.");
        }

        if (request.Items.Any(i => i.SourceBranchStockId == Guid.Empty || i.Quantity <= 0m))
        {
            throw new BusinessException("VALIDATION_ERROR", "Mỗi dòng điều chuyển phải chọn lô hợp lệ và có số lượng lớn hơn 0.");
        }

        if (request.Items.Select(i => i.SourceBranchStockId).Distinct().Count() != request.Items.Count)
        {
            throw new BusinessException("DUPLICATE_TRANSFER_LOT", "Mỗi lô tồn kho chỉ được xuất hiện một lần trong cùng phiếu điều chuyển.");
        }
    }

    private static void ValidateReceiveLines(ReceiveTransferRequest request, Dictionary<Guid, TransferDetail> linesById)
    {
        if (request.Items.Count != linesById.Count
            || request.Items.Select(i => i.DetailId).Distinct().Count() != linesById.Count
            || request.Items.Any(i => !linesById.ContainsKey(i.DetailId)))
        {
            throw new BusinessException("VALIDATION_ERROR", "Cần nhập kết quả kiểm đếm cho đầy đủ từng dòng hàng của phiếu.");
        }

        foreach (var item in request.Items)
        {
            var line = linesById[item.DetailId];
            if (item.ReceivedQuantity < 0m || item.ReceivedQuantity > line.SentQuantity)
            {
                throw new BusinessException(
                    "INVALID_RECEIVE_QTY",
                    $"Số lượng nhận ({item.ReceivedQuantity:0.###}) phải nằm trong khoảng [0, {line.SentQuantity:0.###}].");
            }

            if (item.ReceivedQuantity < line.SentQuantity
                && string.IsNullOrWhiteSpace(item.Note)
                && string.IsNullOrWhiteSpace(request.Note))
            {
                throw new BusinessException(
                    "DISCREPANCY_REASON_REQUIRED",
                    "Vui lòng nhập lý do chênh lệch (hỏng/thiếu) khi số lượng nhận nhỏ hơn số lượng xuất.");
            }
        }
    }

    private static decimal ResolveValidatedBaseQuantity(Product product, decimal requestedQuantity, string? requestedUnit)
    {
        var (_, _, conversionRate) = GoodsReceiptCostCalculator.ResolveUnit(product, null, requestedUnit);
        var baseQuantity = Math.Round(requestedQuantity * conversionRate, 3, MidpointRounding.AwayFromZero);
        if (baseQuantity <= 0m)
        {
            throw new BusinessException("VALIDATION_ERROR", "Số lượng quy đổi theo đơn vị cơ bản phải lớn hơn 0.");
        }

        EnsureFractionalAllowed(product, baseQuantity);
        return baseQuantity;
    }

    private static void EnsureFractionalAllowed(Product product, decimal quantity)
    {
        if (!product.SellRawByWeight && quantity != Math.Truncate(quantity))
        {
            throw new BusinessException(
                "DECIMAL_QTY_NOT_ALLOWED",
                $"Sản phẩm {product.ProductCode} ({product.Name}) không cho phép số lượng thập phân ({quantity:0.###}).");
        }
    }

    private static void EnsureNotExpired(BranchStock stock, DateTime todayVn)
    {
        if (stock.ExpiryDate.HasValue && stock.ExpiryDate.Value.Date < todayVn)
        {
            throw new BusinessException("BATCH_EXPIRED", $"Lô {stock.BatchCode} đã hết hạn sử dụng và không thể điều chuyển.");
        }
    }

    private static void EnsureStatus(Transfer transfer, TransferStatus expected, string message)
    {
        if (transfer.Status != expected)
        {
            throw new BusinessException("TRANSFER_INVALID_STATE", message);
        }
    }

    private static void ValidateFilterEnums(TransferFilterParams filter)
    {
        if (filter.Status.HasValue && !Enum.IsDefined(filter.Status.Value))
        {
            throw new BusinessException("INVALID_FILTER", "Giá trị trạng thái lọc không hợp lệ.");
        }

        if (filter.Statuses != null && filter.Statuses.Any(s => !Enum.IsDefined(s)))
        {
            throw new BusinessException("INVALID_FILTER", "Danh sách trạng thái lọc chứa giá trị không hợp lệ.");
        }

        if (!string.IsNullOrWhiteSpace(filter.DateField) &&
            !string.Equals(filter.DateField.Trim(), "transfer", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(filter.DateField.Trim(), "dispatch", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(filter.DateField.Trim(), "receive", StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException("INVALID_FILTER", "Trường lọc thời gian không hợp lệ (chỉ hỗ trợ ngày chuyển hoặc ngày nhận).");
        }

        if (!string.IsNullOrWhiteSpace(filter.ReceiveStatus) &&
            !string.Equals(filter.ReceiveStatus.Trim(), "all", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(filter.ReceiveStatus.Trim(), "match", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(filter.ReceiveStatus.Trim(), "mismatch", StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException("INVALID_FILTER", "Trạng thái tình trạng nhận hàng không hợp lệ.");
        }
    }

    private async Task<string> GenerateTransferCodeAsync(int attemptOffset, CancellationToken ct)
    {
        var todayVn = BranchStockAvailability.StoreToday;
        var prefix = $"TRF-{todayVn:yyyyMMdd}-";
        var count = await transferRepository.CountByCodePrefixAsync(tenant.CurrentTenantId, prefix, ct);
        return $"{prefix}{(count + 1 + attemptOffset):D4}";
    }

    private Guid? ResolveCurrentUserId()
        => tenant.CurrentUserId != Guid.Empty ? tenant.CurrentUserId : null;

    private static string? TrimOrNull(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string AppendNote(string? existing, string addition)
    {
        var trimmedAdd = addition.Trim();
        var combined = string.IsNullOrWhiteSpace(existing) ? trimmedAdd : $"{existing.Trim()} | {trimmedAdd}";
        return combined.Length <= 500 ? combined : combined[..500];
    }

    private static string? ValidateNoteLength(string? value, string fieldLabel)
    {
        var trimmed = TrimOrNull(value);
        if (trimmed != null && trimmed.Length > 500)
        {
            throw new BusinessException("NOTE_TOO_LONG", $"{fieldLabel} không được vượt quá 500 ký tự.");
        }
        return trimmed;
    }

    private static string? ResolveReceiveLineNote(TransferDetail line, ReceiveTransferLineRequest input, string? headerNote)
    {
        if (!string.IsNullOrWhiteSpace(input.Note))
        {
            return ValidateNoteLength(input.Note, "Ghi chú dòng nhận hàng");
        }

        if (input.ReceivedQuantity < line.SentQuantity && !string.IsNullOrWhiteSpace(headerNote))
        {
            return ValidateNoteLength(headerNote, "Ghi chú nhận hàng");
        }

        return line.Note;
    }

    // ==================== BATCH PROJECTION (NO N+1) ====================

    private async Task<List<TransferDto>> MapBatchAsync(IReadOnlyList<Transfer> pageTransfers, CancellationToken ct)
    {
        if (pageTransfers.Count == 0)
        {
            return [];
        }

        var canViewCost = IsOwner;
        var branchIds = pageTransfers.SelectMany(t => new[] { t.FromBranchId, t.ToBranchId }).Distinct().ToHashSet();
        var branchMap = await transferRepository.GetBranchNamesByIdsAsync(tenant.CurrentTenantId, branchIds, ct)
            ?? (await branches.FindAsync(b => branchIds.Contains(b.Id), ct)).ToDictionary(b => b.Id, b => b.Name);

        var allStockIds = pageTransfers
            .SelectMany(t => t.Details.Where(d => !d.IsDeleted))
            .Select(d => d.SourceBranchStockId)
            .Distinct()
            .ToList();
        var stockMap = await transferRepository.GetStocksWithProductsForProjectionAsync(
            tenant.CurrentTenantId,
            allStockIds,
            ct);
        var userNames = await ResolveUserDisplayNamesAsync(pageTransfers, ct);

        return pageTransfers.Select(t => MapSingleTransfer(t, branchMap, stockMap, userNames, canViewCost)).ToList();
    }

    private static TransferDto MapSingleTransfer(
        Transfer transfer,
        Dictionary<Guid, string> branchMap,
        Dictionary<Guid, BranchStock> stockMap,
        Dictionary<Guid, string> userNames,
        bool canViewCost)
    {
        var activeLines = transfer.Details.Where(d => !d.IsDeleted).ToList();
        var lineDtos = activeLines.Select(line =>
        {
            stockMap.TryGetValue(line.SourceBranchStockId, out var stock);
            var product = stock?.Product;
            var unitCost = canViewCost ? line.UnitCost : 0m;
            var lineAmount = canViewCost ? Math.Round(line.SentQuantity * line.UnitCost, 2, MidpointRounding.AwayFromZero) : 0m;

            return new TransferLineDto(
                line.Id,
                line.SourceBranchStockId,
                line.DestinationBranchStockId,
                stock?.ProductId ?? Guid.Empty,
                product?.ProductCode ?? string.Empty,
                product?.Name ?? string.Empty,
                product?.BaseUnit ?? "Cái",
                stock?.BatchCode ?? string.Empty,
                stock?.ExpiryDate,
                line.SentQuantity,
                line.ReceivedQuantity,
                unitCost,
                lineAmount,
                line.Note);
        }).ToList();

        var hasDiscrepancy = transfer.Status == TransferStatus.Completed
            && activeLines.Any(l => l.ReceivedQuantity < l.SentQuantity);
        var totalAmount = canViewCost ? lineDtos.Sum(l => l.LineAmount) : 0m;

        return new TransferDto(
            transfer.Id,
            transfer.TransferCode,
            transfer.FromBranchId,
            branchMap.GetValueOrDefault(transfer.FromBranchId, string.Empty),
            transfer.ToBranchId,
            branchMap.GetValueOrDefault(transfer.ToBranchId, string.Empty),
            transfer.Status.ToString(),
            hasDiscrepancy,
            transfer.RowVersion,
            transfer.CreatedBy,
            ResolveUserName(transfer.CreatedBy, userNames) ?? string.Empty,
            transfer.CreatedAt,
            transfer.DispatchedBy,
            ResolveUserName(transfer.DispatchedBy, userNames),
            transfer.DispatchedAt,
            transfer.ReceivedBy,
            ResolveUserName(transfer.ReceivedBy, userNames),
            transfer.CompletedAt,
            totalAmount,
            transfer.Note,
            lineDtos);
    }

    private async Task<Dictionary<Guid, string>> ResolveUserDisplayNamesAsync(
        IReadOnlyCollection<Transfer> transferList,
        CancellationToken ct)
    {
        if (userRepository == null || transferList.Count == 0 || string.IsNullOrWhiteSpace(tenant.CurrentTenantId))
        {
            return new Dictionary<Guid, string>();
        }

        return await userRepository.GetDisplayNamesByTenantAsync(tenant.CurrentTenantId, ct);
    }

    private static string? ResolveUserName(Guid? userId, Dictionary<Guid, string> userNames)
        => userId.HasValue && userId.Value != Guid.Empty && userNames.TryGetValue(userId.Value, out var name)
            ? name
            : null;
}
