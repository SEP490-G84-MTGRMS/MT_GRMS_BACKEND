using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Auth;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Inventory;
using MT_GRMS.Application.Stocktakes.Dtos;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Stocktakes;

public class StocktakeService : IStocktakeService
{
    private readonly IStocktakeRepository _repository;
    private readonly ITenantContext _tenantContext;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserRepository? _userRepository;

    public StocktakeService(
        IStocktakeRepository repository,
        ITenantContext tenantContext,
        IUnitOfWork unitOfWork,
        IUserRepository? userRepository = null)
    {
        _repository = repository;
        _tenantContext = tenantContext;
        _unitOfWork = unitOfWork;
        _userRepository = userRepository;
    }

    public async Task<PagedResult<StocktakeListItemDto>> GetPagedAsync(
        StocktakeFilterQuery query,
        CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.CurrentTenantId ?? string.Empty;
        var effectiveBranchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, query.BranchId);
        var effectiveQuery = query with { BranchId = effectiveBranchId };

        return await _repository.GetPagedAsync(tenantId, effectiveQuery, cancellationToken);
    }

    public async Task<StocktakeDetailDto> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.CurrentTenantId ?? string.Empty;
        var detail = await _repository.GetDetailDtoByIdAsync(tenantId, id, cancellationToken);
        if (detail == null)
            throw new NotFoundException($"Không tìm thấy phiếu kiểm kê với ID {id}.");

        EnsureEmployeeCanAccessBranch(detail.BranchId);
        return detail;
    }

    private static StocktakeReasonType ParseManualReasonType(string? rawReasonType)
    {
        if (string.IsNullOrWhiteSpace(rawReasonType))
        {
            return StocktakeReasonType.Periodic;
        }

        if (!StocktakeReasonTypeExtensions.TryParseApiReason(rawReasonType, out var parsed))
        {
            throw new BusinessException("INVALID_STOCKTAKE_REASON", "Loại phiếu kiểm kê không hợp lệ.");
        }

        if (parsed == StocktakeReasonType.CustomerReturn)
        {
            throw new BusinessException("Phiếu kiểm kê hàng lỗi đổi/trả chỉ được tạo tự động từ giao dịch đổi/trả.");
        }

        return parsed;
    }

    public async Task<StocktakeDetailDto> CreateAsync(
        CreateStocktakeCommand command,
        CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.CurrentTenantId ?? string.Empty;

        // Bước 1: Kiểm tra chi nhánh, phạm vi và lý do kiểm kê
        var branchId = ResolveBranchIdForCreate(command.BranchId);
        if (branchId == Guid.Empty)
        {
            throw new BusinessException(
                IsEmployeeRole()
                    ? "Tài khoản chưa được gán chi nhánh — không thể lập phiếu kiểm kê."
                    : "Vui lòng chọn chi nhánh thực hiện kiểm kê.");
        }

        var reasonType = ParseManualReasonType(command.ReasonType);

        var inputLines = command.Lines ?? new List<StocktakeLineInputDto>();
        var onlyNewLotInputs = (command.BranchStockIds == null || command.BranchStockIds.Count == 0)
            && inputLines.Count > 0
            && inputLines.All(IsNewLotInput);

        // Bước 2: Lấy danh sách tồn kho trong DB của chi nhánh (hỗ trợ cả SP có lô HSD lẫn SP không theo lô)
        var stocks = onlyNewLotInputs
            ? new List<BranchStock>()
            : await _repository.GetBranchStocksForScopeAsync(
                tenantId, branchId, "LOT", command.BranchStockIds, null, cancellationToken);

        if (stocks.Count == 0 && inputLines.Count == 0)
        {
            throw new BusinessException("Không tìm thấy lô hàng hoặc tồn kho nào thuộc phạm vi kiểm kê đã chọn.");
        }

        // Bước 3: Đối chiếu từng dòng người dùng nhập với tồn kho hiện tại trong DB
        var lines = new List<StocktakeDetail>();
        var stocksById = new Dictionary<Guid, BranchStock>();
        var staleConflicts = new List<string>();

        foreach (var stock in stocks)
        {
            stocksById[stock.Id] = stock;
            var input = FindInputForStock(inputLines, stock);

            var systemQty = stock.QuantityOnHand;
            var actualQty = input != null ? input.ActualQty : systemQty;
            ValidateNonNegativeActualQty(actualQty);

            // Nếu POS vừa bán/nhập làm tồn DB khác số người kiểm nhìn thấy -> ghi nhận lỗi
            if (input?.ExpectedSystemQty.HasValue == true && input.ExpectedSystemQty.Value != systemQty)
            {
                staleConflicts.Add(FormatStaleLot(stock.BatchCode, stock.Id, stock.Product?.Name, systemQty, input.ExpectedSystemQty.Value));
            }

            lines.Add(new StocktakeDetail
            {
                TenantId = tenantId,
                ProductId = stock.ProductId,
                BranchStockId = stock.Id,
                BatchCode = stock.BatchCode,
                ExpiryDate = stock.ExpiryDate,
                UnitCost = stock.Product?.CostPrice ?? 0m,
                SystemQty = systemQty,
                ActualQty = actualQty,
                VarianceQty = actualQty - systemQty,
                Note = input?.Note
            });
        }

        // Kiểm tra thêm trường hợp lô người dùng chọn không còn trong kết quả DB + xử lý các dòng lô tách mới (ExpiryDate mới)
        foreach (var input in inputLines)
        {
            if (input.BranchStockId.HasValue
                && !stocksById.ContainsKey(input.BranchStockId.Value)
                && input.ExpectedSystemQty.HasValue)
            {
                staleConflicts.Add(FormatStaleLot(null, input.BranchStockId.Value, null, 0m, input.ExpectedSystemQty.Value));
                continue;
            }

            if (!IsNewLotInput(input))
                continue;

            ValidateNonNegativeActualQty(input.ActualQty);
            var normalizedExpiry = NormalizeExpiryDate(input.ExpiryDate)!.Value;
            var existingLotStock = await _repository.GetBranchStockByLotAsync(
                tenantId, branchId, input.ProductId, normalizedExpiry, cancellationToken);

            if (existingLotStock != null)
            {
                if (stocksById.ContainsKey(existingLotStock.Id))
                {
                    throw new BusinessException(
                        "DUPLICATE_STOCKTAKE_LOT",
                        $"Lô hạn sử dụng {normalizedExpiry:dd/MM/yyyy} đã có trên phiếu kiểm kê. Vui lòng gộp lô thay vì tạo trùng.");
                }

                if (input.ExpectedSystemQty.HasValue && input.ExpectedSystemQty.Value != existingLotStock.QuantityOnHand)
                {
                    staleConflicts.Add(FormatStaleLot(
                        existingLotStock.BatchCode,
                        existingLotStock.Id,
                        existingLotStock.Product?.Name,
                        existingLotStock.QuantityOnHand,
                        input.ExpectedSystemQty.Value));
                }

                stocksById[existingLotStock.Id] = existingLotStock;
                lines.Add(new StocktakeDetail
                {
                    TenantId = tenantId,
                    ProductId = existingLotStock.ProductId,
                    BranchStockId = existingLotStock.Id,
                    BatchCode = existingLotStock.BatchCode,
                    ExpiryDate = existingLotStock.ExpiryDate ?? normalizedExpiry,
                    UnitCost = existingLotStock.Product?.CostPrice ?? 0m,
                    SystemQty = existingLotStock.QuantityOnHand,
                    ActualQty = input.ActualQty,
                    VarianceQty = input.ActualQty - existingLotStock.QuantityOnHand,
                    Note = input.Note
                });
            }
            else
            {
                var knownProduct = stocks.FirstOrDefault(s => s.ProductId == input.ProductId)?.Product
                    ?? await _repository.GetProductByIdAsync(tenantId, input.ProductId, cancellationToken);
                if (knownProduct == null)
                {
                    throw new BusinessException("PRODUCT_NOT_FOUND", "Không tìm thấy sản phẩm cho dòng lô tách mới.");
                }

                lines.Add(new StocktakeDetail
                {
                    TenantId = tenantId,
                    ProductId = input.ProductId,
                    BranchStockId = null,
                    BatchCode = normalizedExpiry.ToString("yyyyMMdd"),
                    ExpiryDate = normalizedExpiry,
                    UnitCost = knownProduct.CostPrice ?? 0m,
                    SystemQty = 0m,
                    ActualQty = input.ActualQty,
                    VarianceQty = input.ActualQty,
                    Note = input.Note
                });
            }
        }

        EnsureNoDuplicateDatedLots(lines);
        ThrowIfStale(staleConflicts);

        // Bước 4: Tạo phiếu kiểm kê; nếu "Hoàn tất ngay" thì cân bằng tồn kho luôn
        var now = DateTime.UtcNow;
        var createdByUserId = _tenantContext.CurrentUserId != Guid.Empty
            ? _tenantContext.CurrentUserId
            : TenantContext.ResolveDeterministicGuid(_tenantContext.CurrentRawUserId);
        var stocktake = new Stocktake
        {
            TenantId = tenantId,
            Code = await _repository.GenerateCodeAsync(tenantId, cancellationToken),
            BranchId = branchId,
            Scope = "LOT",
            ReasonType = reasonType,
            Status = command.CompleteImmediately ? StocktakeStatus.Completed : StocktakeStatus.Draft,
            CreatedBy = createdByUserId != Guid.Empty ? createdByUserId : null,
            // Lưu theo CreatedBy (UserId) và resolve động tên từ bảng Users khi đọc; chỉ dùng CreatedByName làm fallback khi không có UserId
            CreatedByName = createdByUserId != Guid.Empty
                ? null
                : await ResolveActorDisplayNameAsync(command.CreatedByName, "Nhân viên kiểm kê", cancellationToken),
            StartedAt = now,
            CompletedAt = command.CompleteImmediately ? now : null,
            Note = command.Note,
            Lines = lines
        };

        await _repository.AddAsync(stocktake, cancellationToken);

        if (command.CompleteImmediately)
        {
            await BalanceStockAsync(tenantId, stocktake, stocksById, cancellationToken);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return await GetByIdAsync(stocktake.Id, cancellationToken);
    }

    public async Task<StocktakeDetailDto> UpdateAsync(
        Guid id,
        UpdateStocktakeCommand command,
        CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.CurrentTenantId ?? string.Empty;

        // Bước 1: Tìm phiếu, kiểm tra quyền chi nhánh và trạng thái phải là DRAFT
        var entity = await _repository.GetByIdAsync(tenantId, id, cancellationToken);
        if (entity == null)
            throw new NotFoundException($"Không tìm thấy phiếu kiểm kê với ID {id}.");

        EnsureEmployeeCanAccessBranch(entity.BranchId);

        if (entity.Status != StocktakeStatus.Draft)
            throw new BusinessException($"Chỉ được sửa phiếu kiểm kê ở trạng thái DRAFT (hiện tại: {entity.Status.ToApiString()}).");

        var isCustomerReturn = entity.ReasonType == StocktakeReasonType.CustomerReturn;
        if (isCustomerReturn && !string.IsNullOrWhiteSpace(command.ReasonType)
            && (!StocktakeReasonTypeExtensions.TryParseApiReason(command.ReasonType, out var requestedReason)
                || requestedReason != StocktakeReasonType.CustomerReturn))
        {
            throw new BusinessException("Không thể đổi loại phiếu kiểm kê phát sinh từ hàng lỗi đổi/trả.");
        }

        if (!string.IsNullOrWhiteSpace(command.ReasonType))
        {
            entity.ReasonType = isCustomerReturn
                ? StocktakeReasonType.CustomerReturn
                : ParseManualReasonType(command.ReasonType);
        }

        if (command.Note != null)
            entity.Note = command.Note;

        // Bước 2: Cập nhật danh sách dòng kiểm kê (thêm mới / sửa / xóa dòng bỏ đi)
        if (command.Lines != null && command.Lines.Count > 0)
        {
            await SyncDraftLinesAsync(tenantId, entity, command.Lines, isCustomerReturn, cancellationToken);
        }

        entity.UpdatedAt = DateTime.UtcNow;

        // Bước 3: Nếu bấm "Hoàn tất" thì cân bằng kho và chuyển trạng thái sang COMPLETED
        if (command.CompleteImmediately)
        {
            await CompleteEntityAsync(tenantId, entity, cancellationToken);
        }

        await _repository.UpdateAsync(entity, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return await GetByIdAsync(entity.Id, cancellationToken);
    }

    public async Task<StocktakeDetailDto> CompleteAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.CurrentTenantId ?? string.Empty;
        var entity = await _repository.GetByIdAsync(tenantId, id, cancellationToken);
        if (entity == null)
            throw new NotFoundException($"Không tìm thấy phiếu kiểm kê với ID {id}.");

        EnsureEmployeeCanAccessBranch(entity.BranchId);

        if (entity.Status != StocktakeStatus.Draft)
            throw new BusinessException($"Chỉ có thể hoàn thành phiếu kiểm kê từ trạng thái DRAFT (hiện tại: {entity.Status.ToApiString()}).");

        await CompleteEntityAsync(tenantId, entity, cancellationToken);

        await _repository.UpdateAsync(entity, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return await GetByIdAsync(entity.Id, cancellationToken);
    }

    private async Task SyncDraftLinesAsync(
        string tenantId,
        Stocktake entity,
        List<StocktakeLineInputDto> inputs,
        bool isCustomerReturn,
        CancellationToken cancellationToken)
    {
        var keptLineIds = new HashSet<Guid>();
        var staleConflicts = new List<string>();

        foreach (var input in inputs)
        {
            ValidateNonNegativeActualQty(input.ActualQty);

            // Tìm dòng đã có trên phiếu theo Line Id, BranchStockId, hoặc cặp (ProductId, ExpiryDate) với dòng lô mới tách
            var normalizedInputExpiry = NormalizeExpiryDate(input.ExpiryDate);
            var existingLine = entity.Lines.FirstOrDefault(l =>
                (input.Id.HasValue && l.Id == input.Id.Value) ||
                (input.BranchStockId.HasValue && l.BranchStockId == input.BranchStockId.Value) ||
                (!input.Id.HasValue && !input.BranchStockId.HasValue && normalizedInputExpiry.HasValue
                    && !l.BranchStockId.HasValue
                    && l.ProductId == input.ProductId
                    && l.ExpiryDate.HasValue
                    && l.ExpiryDate.Value.Date == normalizedInputExpiry.Value.Date));

            if (existingLine == null)
            {
                // Dòng mới thêm vào phiếu nháp
                if (isCustomerReturn)
                    continue;

                if (!input.BranchStockId.HasValue)
                {
                    if (!normalizedInputExpiry.HasValue)
                        continue;

                    var matchedLot = await _repository.GetBranchStockByLotAsync(
                        tenantId, entity.BranchId, input.ProductId, normalizedInputExpiry.Value, cancellationToken);

                    if (matchedLot != null)
                    {
                        if (entity.Lines.Any(l => l.BranchStockId == matchedLot.Id && keptLineIds.Contains(l.Id)))
                        {
                            throw new BusinessException(
                                "DUPLICATE_STOCKTAKE_LOT",
                                $"Lô hạn sử dụng {normalizedInputExpiry.Value:dd/MM/yyyy} đã có trên phiếu kiểm kê. Vui lòng gộp lô thay vì tạo trùng.");
                        }

                        if (input.ExpectedSystemQty.HasValue && input.ExpectedSystemQty.Value != matchedLot.QuantityOnHand)
                        {
                            staleConflicts.Add(FormatStaleLot(
                                matchedLot.BatchCode,
                                matchedLot.Id,
                                matchedLot.Product?.Name,
                                matchedLot.QuantityOnHand,
                                input.ExpectedSystemQty.Value));
                            continue;
                        }

                        var reusedLine = new StocktakeDetail
                        {
                            TenantId = tenantId,
                            StocktakeId = entity.Id,
                            ProductId = matchedLot.ProductId,
                            BranchStockId = matchedLot.Id,
                            BatchCode = matchedLot.BatchCode,
                            ExpiryDate = matchedLot.ExpiryDate ?? normalizedInputExpiry.Value,
                            UnitCost = matchedLot.Product?.CostPrice ?? 0m,
                            SystemQty = matchedLot.QuantityOnHand,
                            ActualQty = input.ActualQty,
                            VarianceQty = input.ActualQty - matchedLot.QuantityOnHand,
                            Note = input.Note
                        };
                        entity.Lines.Add(reusedLine);
                        keptLineIds.Add(reusedLine.Id);
                    }
                    else
                    {
                        var knownProduct = entity.Lines.FirstOrDefault(l => l.ProductId == input.ProductId)?.Product
                            ?? await _repository.GetProductByIdAsync(tenantId, input.ProductId, cancellationToken);
                        if (knownProduct == null)
                            throw new BusinessException("PRODUCT_NOT_FOUND", "Không tìm thấy sản phẩm cho dòng lô tách mới.");

                        var splitLine = new StocktakeDetail
                        {
                            TenantId = tenantId,
                            StocktakeId = entity.Id,
                            ProductId = input.ProductId,
                            BranchStockId = null,
                            BatchCode = normalizedInputExpiry.Value.ToString("yyyyMMdd"),
                            ExpiryDate = normalizedInputExpiry.Value,
                            UnitCost = knownProduct.CostPrice ?? 0m,
                            SystemQty = 0m,
                            ActualQty = input.ActualQty,
                            VarianceQty = input.ActualQty,
                            Note = input.Note
                        };
                        entity.Lines.Add(splitLine);
                        keptLineIds.Add(splitLine.Id);
                    }
                    continue;
                }

                var stock = await _repository.GetBranchStockByIdAsync(tenantId, input.BranchStockId.Value, cancellationToken);
                if (stock == null || stock.BranchId != entity.BranchId)
                {
                    if (input.ExpectedSystemQty.HasValue)
                        staleConflicts.Add(FormatStaleLot(null, input.BranchStockId.Value, null, 0m, input.ExpectedSystemQty.Value));
                    continue;
                }

                if (input.ExpectedSystemQty.HasValue && input.ExpectedSystemQty.Value != stock.QuantityOnHand)
                {
                    staleConflicts.Add(FormatStaleLot(stock.BatchCode, stock.Id, stock.Product?.Name, stock.QuantityOnHand, input.ExpectedSystemQty.Value));
                    continue;
                }

                var newLine = new StocktakeDetail
                {
                    TenantId = tenantId,
                    StocktakeId = entity.Id,
                    ProductId = stock.ProductId,
                    BranchStockId = stock.Id,
                    BatchCode = stock.BatchCode,
                    ExpiryDate = stock.ExpiryDate,
                    UnitCost = stock.Product?.CostPrice ?? 0m,
                    SystemQty = stock.QuantityOnHand,
                    ActualQty = input.ActualQty,
                    VarianceQty = input.ActualQty - stock.QuantityOnHand,
                    Note = input.Note
                };
                entity.Lines.Add(newLine);
                keptLineIds.Add(newLine.Id);
            }
            else
            {
                // Dòng đã có trên phiếu nháp
                keptLineIds.Add(existingLine.Id);

                if (isCustomerReturn && input.ActualQty != existingLine.ActualQty)
                    throw new BusinessException("Số lượng trên phiếu kiểm kê hàng lỗi đổi/trả không được chỉnh sửa; chỉ được cập nhật ghi chú.");

                // Nếu người dùng vừa bấm "Cập nhật tồn mới nhất" -> kiểm tra lại DB rồi mới đồng bộ SystemQty
                if (!isCustomerReturn
                    && existingLine.BranchStockId.HasValue
                    && input.ExpectedSystemQty.HasValue
                    && input.ExpectedSystemQty.Value != existingLine.SystemQty)
                {
                    var latestStock = await _repository.GetBranchStockByIdAsync(tenantId, existingLine.BranchStockId.Value, cancellationToken);
                    var currentOnHand = latestStock?.QuantityOnHand ?? 0m;

                    if (latestStock == null || currentOnHand != input.ExpectedSystemQty.Value)
                    {
                        staleConflicts.Add(FormatStaleLot(
                            existingLine.BatchCode ?? latestStock?.BatchCode,
                            existingLine.BranchStockId.Value,
                            existingLine.Product?.Name ?? latestStock?.Product?.Name,
                            currentOnHand,
                            input.ExpectedSystemQty.Value));
                        continue;
                    }

                    existingLine.SystemQty = currentOnHand;
                }

                if (!isCustomerReturn)
                {
                    if (!existingLine.BranchStockId.HasValue && normalizedInputExpiry.HasValue)
                    {
                        existingLine.ExpiryDate = normalizedInputExpiry.Value;
                        existingLine.BatchCode = normalizedInputExpiry.Value.ToString("yyyyMMdd");
                    }

                    existingLine.ActualQty = input.ActualQty;
                    existingLine.VarianceQty = input.ActualQty - existingLine.SystemQty;
                }
                existingLine.Note = input.Note;
                existingLine.UpdatedAt = DateTime.UtcNow;
            }
        }

        ThrowIfStale(staleConflicts);

        if (!isCustomerReturn)
        {
            var removedLines = entity.Lines.Where(l => !keptLineIds.Contains(l.Id)).ToList();
            foreach (var rem in removedLines)
            {
                entity.Lines.Remove(rem);
            }
        }

        EnsureNoDuplicateDatedLots(entity.Lines);
    }

    private async Task CompleteEntityAsync(
        string tenantId,
        Stocktake entity,
        CancellationToken cancellationToken)
    {
        if (entity.ReasonType == StocktakeReasonType.CustomerReturn && !IsOwnerOrAdminCaller())
        {
            throw new UnauthorizedAccessException(
                "Chỉ Chủ cửa hàng mới có quyền xác nhận hoàn thành phiếu kiểm kê hàng lỗi đổi/trả.");
        }

        await BalanceStockAsync(tenantId, entity, preloadedStocks: null, cancellationToken);

        var now = DateTime.UtcNow;
        entity.Status = StocktakeStatus.Completed;
        entity.CompletedAt = now;
        entity.UpdatedAt = now;
    }

    private bool IsOwnerOrAdminCaller()
    {
        var role = _tenantContext.CurrentRole;
        return string.Equals(role, "STORE_OWNER", StringComparison.OrdinalIgnoreCase)
            || string.Equals(role, "ADMIN", StringComparison.OrdinalIgnoreCase)
            || string.Equals(role, "SUPER_ADMIN", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Cân bằng tồn kho theo 2 vòng lặp rõ ràng:
    /// - Vòng 1: Kiểm tra TOÀN BỘ lô. Nếu có bất kỳ lô nào bị POS làm thay đổi tồn -> chặn cả phiếu, không sửa dở dang.
    /// - Vòng 2: Tất cả đã khớp -> gán QuantityOnHand = ActualQty.
    /// </summary>
    private async Task BalanceStockAsync(
        string tenantId,
        Stocktake entity,
        Dictionary<Guid, BranchStock>? preloadedStocks,
        CancellationToken cancellationToken)
    {
        // Hàng đổi/trả lỗi không cộng vào tồn bán nên không cân bằng kho
        if (entity.ReasonType == StocktakeReasonType.CustomerReturn)
            return;

        EnsureNoDuplicateDatedLots(entity.Lines);

        var stocksToUpdate = new List<(StocktakeDetail Line, BranchStock Stock, decimal TargetQty)>();
        var newStocksToCreate = new List<(StocktakeDetail Line, BranchStock Stock, Product? Product)>();
        var targetedStockIds = new HashSet<Guid>();
        var staleConflicts = new List<string>();
        var now = DateTime.UtcNow;

        // Vòng 1: Kiểm tra tất cả các lô trước
        foreach (var line in entity.Lines)
        {
            ValidateNonNegativeActualQty(line.ActualQty);
            if (!line.BranchStockId.HasValue)
            {
                if (!line.ExpiryDate.HasValue)
                    continue;

                var normalizedExpiry = NormalizeExpiryDate(line.ExpiryDate)!.Value;
                var existingLot = await _repository.GetBranchStockByLotAsync(
                    tenantId, entity.BranchId, line.ProductId, normalizedExpiry, cancellationToken);

                if (existingLot != null)
                {
                    if (!targetedStockIds.Add(existingLot.Id))
                    {
                        throw new BusinessException(
                            "DUPLICATE_STOCKTAKE_LOT",
                            $"Lô hạn sử dụng {normalizedExpiry:dd/MM/yyyy} bị trùng lặp trên phiếu kiểm kê. Vui lòng gộp lô trước khi hoàn thành.");
                    }

                    if (existingLot.QuantityOnHand != line.SystemQty)
                    {
                        staleConflicts.Add(FormatStaleLot(
                            line.BatchCode ?? existingLot.BatchCode,
                            existingLot.Id,
                            line.Product?.Name ?? existingLot.Product?.Name,
                            existingLot.QuantityOnHand,
                            line.SystemQty));
                        continue;
                    }

                    stocksToUpdate.Add((line, existingLot, Math.Max(0m, line.ActualQty)));
                }
                else if (line.ActualQty > 0m)
                {
                    var product = line.Product
                        ?? preloadedStocks?.Values.FirstOrDefault(s => s.ProductId == line.ProductId)?.Product
                        ?? await _repository.GetProductByIdAsync(tenantId, line.ProductId, cancellationToken);

                    var newStockId = Domain.Common.Uuid7.NewGuid();
                    var (normExp, normBatchCode) = BranchStockAvailability.ResolveLotIdentity(true, normalizedExpiry, newStockId);
                    var createdStock = new BranchStock
                    {
                        Id = newStockId,
                        TenantId = tenantId,
                        BranchId = entity.BranchId,
                        ProductId = line.ProductId,
                        BatchCode = normBatchCode,
                        ExpiryDate = normExp,
                        QuantityOnHand = line.ActualQty,
                        CreatedBy = entity.CreatedBy,
                        CreatedAt = now,
                        UpdatedAt = now
                    };
                    newStocksToCreate.Add((line, createdStock, product));
                }
                continue;
            }

            BranchStock? stock = null;
            if (preloadedStocks == null || !preloadedStocks.TryGetValue(line.BranchStockId.Value, out stock))
            {
                stock = await _repository.GetBranchStockByIdAsync(tenantId, line.BranchStockId.Value, cancellationToken);
            }

            if (stock == null)
            {
                if (line.SystemQty != 0m)
                    staleConflicts.Add(FormatStaleLot(line.BatchCode, line.BranchStockId.Value, line.Product?.Name, 0m, line.SystemQty));
                continue;
            }

            if (stock.QuantityOnHand != line.SystemQty)
            {
                staleConflicts.Add(FormatStaleLot(
                    line.BatchCode ?? stock.BatchCode,
                    line.BranchStockId.Value,
                    line.Product?.Name ?? stock.Product?.Name,
                    stock.QuantityOnHand,
                    line.SystemQty));
                continue;
            }

            if (!targetedStockIds.Add(stock.Id))
            {
                throw new BusinessException(
                    "DUPLICATE_STOCKTAKE_LOT",
                    $"Lô {stock.BatchCode ?? stock.Id.ToString("N")[..8]} bị trùng lặp trên phiếu kiểm kê. Vui lòng gộp lô trước khi hoàn thành.");
            }
            stocksToUpdate.Add((line, stock, Math.Max(0m, line.ActualQty)));
        }

        ThrowIfStale(staleConflicts);

        // Vòng 2: Tất cả đã khớp -> cập nhật tồn kho & thêm các lô mới tách (AppDbContext tự tăng RowVersion++ chống xung đột POS)
        foreach (var (line, stock, targetQty) in stocksToUpdate)
        {
            stock.QuantityOnHand = targetQty;
            stock.UpdatedAt = now;
            if (!line.BranchStockId.HasValue)
            {
                line.BranchStockId = stock.Id;
                line.BatchCode = stock.BatchCode;
            }
        }

        if (newStocksToCreate.Count > 0)
        {
            foreach (var (line, createdStock, product) in newStocksToCreate)
            {
                line.BranchStockId = createdStock.Id;
                line.BatchCode = createdStock.BatchCode;
                line.ExpiryDate = createdStock.ExpiryDate;
                if (product != null && !product.HasBatches)
                {
                    product.HasBatches = true;
                    product.UpdatedAt = now;
                }
            }
            await _repository.AddBranchStocksAsync(newStocksToCreate.Select(x => x.Stock), cancellationToken);
        }
    }

    private static StocktakeLineInputDto? FindInputForStock(
        List<StocktakeLineInputDto> inputs,
        BranchStock stock)
    {
        foreach (var item in inputs)
        {
            if (item.BranchStockId == stock.Id)
                return item;
        }
        foreach (var item in inputs)
        {
            if (!item.BranchStockId.HasValue && !item.ExpiryDate.HasValue && item.ProductId == stock.ProductId)
                return item;
        }
        return null;
    }

    private static bool IsNewLotInput(StocktakeLineInputDto input)
        => !input.BranchStockId.HasValue && input.ExpiryDate.HasValue;

    private static DateTime? NormalizeExpiryDate(DateTime? value)
        => value.HasValue ? DateTime.SpecifyKind(value.Value.Date, DateTimeKind.Unspecified) : null;

    private static void EnsureNoDuplicateDatedLots(IEnumerable<StocktakeDetail> lines)
    {
        var seen = new HashSet<(Guid ProductId, DateTime ExpiryDate)>();
        foreach (var line in lines)
        {
            if (!line.ExpiryDate.HasValue)
                continue;

            var key = (line.ProductId, ExpiryDate: line.ExpiryDate.Value.Date);
            if (!seen.Add(key))
            {
                throw new BusinessException(
                    "DUPLICATE_STOCKTAKE_LOT",
                    $"Lô hạn sử dụng {key.ExpiryDate:dd/MM/yyyy} bị trùng lặp trên phiếu kiểm kê. Vui lòng gộp lô trước khi lưu.");
            }
        }
    }

    private static string FormatStaleLot(
        string? batchCode,
        Guid branchStockId,
        string? productName,
        decimal currentOnHand,
        decimal snapshotQty)
    {
        var trimmed = (batchCode ?? string.Empty).Trim();
        var isInternalUid = string.IsNullOrEmpty(trimmed) || Guid.TryParseExact(trimmed, "N", out _);
        var namePrefix = string.IsNullOrWhiteSpace(productName) ? string.Empty : $"{productName.Trim()} - ";
        var lotPart = isInternalUid ? "tồn không theo lô" : $"lô {trimmed}";
        return $"{namePrefix}{lotPart} (snapshot: {snapshotQty:0.###} → hiện tại: {currentOnHand:0.###})";
    }

    private static void ThrowIfStale(List<string> staleConflicts)
    {
        if (staleConflicts.Count == 0)
            return;

        if (staleConflicts.Count == 1)
        {
            throw new BusinessException(
                "STOCKTAKE_STALE_SNAPSHOT",
                $"Tồn kho của {staleConflicts[0]} đã thay đổi sau khi lập phiếu. Vui lòng cập nhật tồn mới nhất và kiểm tra lại số thực tế trước khi hoàn thành.");
        }

        var preview = string.Join("; ", staleConflicts.Take(3));
        var extra = staleConflicts.Count > 3 ? $" và {staleConflicts.Count - 3} lô khác" : string.Empty;
        throw new BusinessException(
            "STOCKTAKE_STALE_SNAPSHOT",
            $"Tồn kho đã thay đổi sau khi lập phiếu ở {staleConflicts.Count} lô: {preview}{extra}. Vui lòng cập nhật tồn mới nhất trước khi hoàn thành.");
    }

    private static void ValidateNonNegativeActualQty(decimal actualQty)
    {
        if (actualQty < 0)
            throw new BusinessException("Số lượng thực tế kiểm kê không được nhỏ hơn 0.");
    }

    private bool IsEmployeeRole()
    {
        var role = (_tenantContext.CurrentRole ?? string.Empty).Trim().ToUpperInvariant();
        return role == "EMPLOYEE" || role == "STAFF" || role == "CASHIER";
    }

    private Guid ResolveBranchIdForCreate(Guid requestedBranchId)
    {
        if (!IsEmployeeRole())
            return requestedBranchId;

        if (!_tenantContext.CurrentBranchId.HasValue || _tenantContext.CurrentBranchId.Value == Guid.Empty)
            throw new BusinessException("Tài khoản nhân viên chưa được gán chi nhánh — không thể lập phiếu kiểm kê.");

        if (requestedBranchId != Guid.Empty && requestedBranchId != _tenantContext.CurrentBranchId.Value)
            throw new BusinessException("Nhân viên chỉ được lập phiếu kiểm kê cho chi nhánh được phân công.");

        return _tenantContext.CurrentBranchId.Value;
    }

    private void EnsureEmployeeCanAccessBranch(Guid stocktakeBranchId)
    {
        if (!IsEmployeeRole())
            return;

        if (!_tenantContext.CurrentBranchId.HasValue || _tenantContext.CurrentBranchId.Value == Guid.Empty)
            throw new BusinessException("Tài khoản nhân viên chưa được gán chi nhánh.");

        if (stocktakeBranchId != _tenantContext.CurrentBranchId.Value)
            throw new BusinessException("Bạn không có quyền xem hoặc chỉnh sửa phiếu kiểm kê của chi nhánh khác.");
    }

    private static bool IsGenericOrIdName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        var trimmed = value.Trim();
        if (Guid.TryParse(trimmed, out _)) return true;
        if (trimmed.StartsWith("usr_", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("user-", StringComparison.OrdinalIgnoreCase))
            return true;
        return string.Equals(trimmed, "Nhân viên kiểm kê", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "Chủ cửa hàng (Store Owner)", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "Hệ thống", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string> ResolveActorDisplayNameAsync(string? providedName, string fallback, CancellationToken cancellationToken)
    {
        if (!IsGenericOrIdName(providedName))
            return providedName!.Trim();

        if (_userRepository != null)
        {
            var rawId = _tenantContext.CurrentRawUserId?.Trim();
            if (!string.IsNullOrWhiteSpace(rawId))
            {
                var user = await _userRepository.GetByIdAsync(rawId, cancellationToken);
                if (!string.IsNullOrWhiteSpace(user?.FullName))
                    return user.FullName.Trim();
            }

            if (_tenantContext.CurrentUserId != Guid.Empty)
            {
                var guidId = _tenantContext.CurrentUserId.ToString();
                if (!string.Equals(guidId, rawId, StringComparison.OrdinalIgnoreCase))
                {
                    var user = await _userRepository.GetByIdAsync(guidId, cancellationToken);
                    if (!string.IsNullOrWhiteSpace(user?.FullName))
                        return user.FullName.Trim();
                }
            }
        }

        var ctxName = _tenantContext.CurrentUserName?.Trim();
        if (!string.IsNullOrWhiteSpace(ctxName) && !Guid.TryParse(ctxName, out _))
            return ctxName;

        return !string.IsNullOrWhiteSpace(providedName) ? providedName.Trim() : fallback;
    }
}
