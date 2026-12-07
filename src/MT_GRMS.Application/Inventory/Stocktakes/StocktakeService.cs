using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Auth;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Stocktakes.Dtos;
using MT_GRMS.Domain.Entities.Inventory;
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
        var effectiveQuery = EnforceBranchScopeForEmployee(query);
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

    public async Task<StocktakeDetailDto> CreateAsync(
        CreateStocktakeCommand command,
        CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.CurrentTenantId ?? string.Empty;
        var branchId = ResolveBranchIdForCreate(command.BranchId);

        if (branchId == Guid.Empty)
            throw new BusinessException(
                IsEmployeeRole()
                    ? "Tài khoản chưa được gán chi nhánh — không thể lập phiếu kiểm kê."
                    : "Vui lòng chọn chi nhánh thực hiện kiểm kê.");

        var scope = string.IsNullOrWhiteSpace(command.Scope) ? "LOT" : command.Scope.Trim().ToUpperInvariant();
        if (scope is not ("ALL" or "CATEGORY" or "PRODUCT" or "LOT"))
            throw new BusinessException("INVALID_SCOPE", $"Phạm vi kiểm kê '{command.Scope}' không hợp lệ. Chỉ chấp nhận ALL, CATEGORY, PRODUCT hoặc LOT.");

        var reasonType = string.IsNullOrWhiteSpace(command.ReasonType) ? "PERIODIC" : command.ReasonType.Trim().ToUpperInvariant();
        if (reasonType == "CUSTOMER_RETURN")
            throw new BusinessException("Phiếu kiểm kê hàng lỗi đổi/trả chỉ được tạo tự động từ giao dịch đổi/trả.");

        var scopedBranchStockIds = scope == "ALL" ? null : command.BranchStockIds;
        var stocks = await _repository.GetBranchStocksForScopeAsync(
            tenantId,
            branchId,
            scope,
            scopedBranchStockIds,
            command.CategoryId,
            cancellationToken);

        if (!stocks.Any() && (command.Lines == null || !command.Lines.Any()))
            throw new BusinessException("Không tìm thấy lô hàng hoặc tồn kho nào thuộc phạm vi kiểm kê đã chọn.");

        var inputLookup = (command.Lines ?? new List<StocktakeLineInputDto>())
            .GroupBy(x => x.BranchStockId ?? x.ProductId)
            .ToDictionary(g => g.Key, g => g.First());

        var lines = new List<StocktakeDetail>();
        var stocksById = new Dictionary<Guid, BranchStock>();
        var staleConflicts = new List<string>();
        foreach (var stock in stocks)
        {
            stocksById[stock.Id] = stock;
            inputLookup.TryGetValue(stock.Id, out var input);
            if (input == null)
            {
                inputLookup.TryGetValue(stock.ProductId, out input);
            }

            var systemQty = stock.QuantityOnHand;
            var actualQty = input != null ? input.ActualQty : systemQty;
            ValidateNonNegativeActualQty(actualQty);

            if (input?.ExpectedSystemQty.HasValue == true && input.ExpectedSystemQty.Value != systemQty)
            {
                staleConflicts.Add(FormatStaleLotDetail(stock.BatchCode, stock.Id, stock.Product?.Name, systemQty, input.ExpectedSystemQty.Value));
            }

            var varianceQty = actualQty - systemQty;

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
                VarianceQty = varianceQty,
                Note = input?.Note
            });
        }

        if (command.Lines != null)
        {
            foreach (var input in command.Lines)
            {
                if (input.BranchStockId.HasValue
                    && !stocksById.ContainsKey(input.BranchStockId.Value)
                    && input.ExpectedSystemQty.HasValue)
                {
                    staleConflicts.Add(FormatStaleLotDetail(null, input.BranchStockId.Value, null, 0m, input.ExpectedSystemQty.Value));
                }
            }
        }

        if (staleConflicts.Count > 0)
        {
            throw new BusinessException("STOCKTAKE_STALE_SNAPSHOT", BuildStaleSnapshotMessage(staleConflicts));
        }

        var code = await _repository.GenerateCodeAsync(tenantId, cancellationToken);
        var createdByName = await ResolveActorDisplayNameAsync(command.CreatedByName, "Nhân viên kiểm kê", cancellationToken);
        var now = DateTime.UtcNow;

        var stocktake = new Stocktake
        {
            TenantId = tenantId,
            Code = code,
            BranchId = branchId,
            Scope = scope,
            ReasonType = reasonType,
            Status = command.CompleteImmediately ? "COMPLETED" : "DRAFT",
            CreatedBy = _tenantContext.CurrentUserId != Guid.Empty ? _tenantContext.CurrentUserId : null,
            CreatedByName = createdByName,
            StartedAt = now,
            CompletedAt = command.CompleteImmediately ? now : null,
            Note = command.Note,
            Lines = lines
        };

        await _repository.AddAsync(stocktake, cancellationToken);

        if (command.CompleteImmediately)
        {
            await ApplyStockBalanceAsync(tenantId, stocktake, stocksById, cancellationToken);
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
        var entity = await _repository.GetByIdAsync(tenantId, id, cancellationToken);
        if (entity == null)
            throw new NotFoundException($"Không tìm thấy phiếu kiểm kê với ID {id}.");

        EnsureEmployeeCanAccessBranch(entity.BranchId);

        if (entity.Status != "DRAFT")
            throw new BusinessException($"Chỉ được sửa phiếu kiểm kê ở trạng thái DRAFT (hiện tại: {entity.Status}).");

        if (entity.ReasonType == "CUSTOMER_RETURN" && !string.IsNullOrWhiteSpace(command.ReasonType) &&
            !string.Equals(command.ReasonType.Trim(), "CUSTOMER_RETURN", StringComparison.OrdinalIgnoreCase))
            throw new BusinessException("Không thể đổi loại phiếu kiểm kê phát sinh từ hàng lỗi đổi/trả.");

        if (!string.IsNullOrWhiteSpace(command.ReasonType))
            entity.ReasonType = command.ReasonType.Trim().ToUpperInvariant();

        if (command.Note != null)
            entity.Note = command.Note;

        if (command.Lines != null && command.Lines.Any())
        {
            var matchedLineIds = new HashSet<Guid>();
            var staleConflicts = new List<string>();

            foreach (var input in command.Lines)
            {
                ValidateNonNegativeActualQty(input.ActualQty);

                // Match theo line Id hoặc BranchStockId (lô). Không fallback ProductId — 1 SP có thể nhiều lô.
                var line = entity.Lines.FirstOrDefault(l =>
                    (input.Id.HasValue && l.Id == input.Id.Value) ||
                    (input.BranchStockId.HasValue && l.BranchStockId == input.BranchStockId.Value));

                if (line == null)
                {
                    if (entity.ReasonType == "CUSTOMER_RETURN" || !input.BranchStockId.HasValue)
                        continue;

                    var stock = await _repository.GetBranchStockByIdAsync(tenantId, input.BranchStockId.Value, cancellationToken);
                    if (stock == null || stock.BranchId != entity.BranchId)
                    {
                        if (input.ExpectedSystemQty.HasValue)
                        {
                            staleConflicts.Add(FormatStaleLotDetail(null, input.BranchStockId.Value, null, 0m, input.ExpectedSystemQty.Value));
                        }
                        continue;
                    }

                    if (input.ExpectedSystemQty.HasValue && input.ExpectedSystemQty.Value != stock.QuantityOnHand)
                    {
                        staleConflicts.Add(FormatStaleLotDetail(stock.BatchCode, stock.Id, stock.Product?.Name, stock.QuantityOnHand, input.ExpectedSystemQty.Value));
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
                    matchedLineIds.Add(newLine.Id);
                    continue;
                }

                matchedLineIds.Add(line.Id);

                if (entity.ReasonType == "CUSTOMER_RETURN" && input.ActualQty != line.ActualQty)
                    throw new BusinessException("Số lượng trên phiếu kiểm kê hàng lỗi đổi/trả không được chỉnh sửa; chỉ được cập nhật ghi chú.");

                // Cho phép đồng bộ lại SystemQty khi người dùng đã bấm "Cập nhật tồn mới nhất" và khớp DB hiện tại.
                if (entity.ReasonType != "CUSTOMER_RETURN"
                    && line.BranchStockId.HasValue
                    && input.ExpectedSystemQty.HasValue
                    && input.ExpectedSystemQty.Value != line.SystemQty)
                {
                    var latestStock = await _repository.GetBranchStockByIdAsync(tenantId, line.BranchStockId.Value, cancellationToken);
                    var currentOnHand = latestStock?.QuantityOnHand ?? 0m;
                    if (latestStock == null || currentOnHand != input.ExpectedSystemQty.Value)
                    {
                        staleConflicts.Add(FormatStaleLotDetail(
                            line.BatchCode ?? latestStock?.BatchCode,
                            line.BranchStockId.Value,
                            line.Product?.Name ?? latestStock?.Product?.Name,
                            currentOnHand,
                            input.ExpectedSystemQty.Value));
                        continue;
                    }

                    line.SystemQty = currentOnHand;
                }

                line.ActualQty = input.ActualQty;
                line.VarianceQty = input.ActualQty - line.SystemQty;
                line.Note = input.Note;
                line.UpdatedAt = DateTime.UtcNow;
            }

            if (staleConflicts.Count > 0)
            {
                throw new BusinessException("STOCKTAKE_STALE_SNAPSHOT", BuildStaleSnapshotMessage(staleConflicts));
            }

            if (entity.ReasonType != "CUSTOMER_RETURN")
            {
                var toRemove = entity.Lines.Where(l => !matchedLineIds.Contains(l.Id)).ToList();
                foreach (var rem in toRemove)
                {
                    entity.Lines.Remove(rem);
                }
            }
        }

        entity.UpdatedAt = DateTime.UtcNow;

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

        if (entity.Status != "DRAFT")
            throw new BusinessException($"Chỉ có thể hoàn thành phiếu kiểm kê từ trạng thái DRAFT (hiện tại: {entity.Status}).");

        await CompleteEntityAsync(tenantId, entity, cancellationToken);

        await _repository.UpdateAsync(entity, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return await GetByIdAsync(entity.Id, cancellationToken);
    }

    private async Task CompleteEntityAsync(
        string tenantId,
        Stocktake entity,
        CancellationToken cancellationToken)
    {
        await ApplyStockBalanceAsync(tenantId, entity, preloadedStocks: null, cancellationToken);

        var now = DateTime.UtcNow;
        entity.Status = "COMPLETED";
        entity.CompletedAt = now;
        entity.UpdatedAt = now;
    }

    private async Task ApplyStockBalanceAsync(
        string tenantId,
        Stocktake entity,
        Dictionary<Guid, BranchStock>? preloadedStocks,
        CancellationToken cancellationToken)
    {
        // Hàng trả lỗi đổi/trả (CUSTOMER_RETURN) không cộng vào BranchStocks.QuantityOnHand nên không cân bằng lại.
        if (entity.ReasonType == "CUSTOMER_RETURN")
            return;

        var pendingUpdates = new List<(BranchStock Stock, decimal TargetQty)>();
        var staleConflicts = new List<string>();

        foreach (var line in entity.Lines)
        {
            ValidateNonNegativeActualQty(line.ActualQty);
            if (!line.BranchStockId.HasValue) continue;

            BranchStock? stock = null;
            if (preloadedStocks == null || !preloadedStocks.TryGetValue(line.BranchStockId.Value, out stock))
            {
                stock = await _repository.GetBranchStockByIdAsync(tenantId, line.BranchStockId.Value, cancellationToken);
            }

            if (stock == null)
            {
                if (line.SystemQty != 0m)
                {
                    staleConflicts.Add(FormatStaleLotDetail(line.BatchCode, line.BranchStockId.Value, line.Product?.Name, 0m, line.SystemQty));
                }
                continue;
            }

            if (stock.QuantityOnHand != line.SystemQty)
            {
                staleConflicts.Add(FormatStaleLotDetail(
                    line.BatchCode ?? stock.BatchCode,
                    line.BranchStockId.Value,
                    line.Product?.Name ?? stock.Product?.Name,
                    stock.QuantityOnHand,
                    line.SystemQty));
                continue;
            }

            pendingUpdates.Add((stock, Math.Max(0m, line.ActualQty)));
        }

        if (staleConflicts.Count > 0)
        {
            throw new BusinessException("STOCKTAKE_STALE_SNAPSHOT", BuildStaleSnapshotMessage(staleConflicts));
        }

        var now = DateTime.UtcNow;
        foreach (var (stock, targetQty) in pendingUpdates)
        {
            stock.QuantityOnHand = targetQty;
            stock.UpdatedAt = now;
        }
    }

    private static string FormatStaleLotDetail(
        string? batchCode,
        Guid branchStockId,
        string? productName,
        decimal currentOnHand,
        decimal snapshotQty)
    {
        var lotLabel = string.IsNullOrWhiteSpace(batchCode) ? branchStockId.ToString() : batchCode.Trim();
        var namePrefix = string.IsNullOrWhiteSpace(productName) ? string.Empty : $"{productName.Trim()} - ";
        return $"{namePrefix}lô {lotLabel} (snapshot: {snapshotQty:0.###} → hiện tại: {currentOnHand:0.###})";
    }

    private static string BuildStaleSnapshotMessage(IReadOnlyList<string> staleConflicts)
    {
        if (staleConflicts.Count == 1)
        {
            return $"Tồn kho của {staleConflicts[0]} đã thay đổi sau khi lập phiếu. Vui lòng cập nhật tồn mới nhất và kiểm tra lại số thực tế trước khi hoàn thành.";
        }

        var preview = string.Join("; ", staleConflicts.Take(3));
        var suffix = staleConflicts.Count > 3 ? $" và {staleConflicts.Count - 3} lô khác" : string.Empty;
        return $"Tồn kho đã thay đổi sau khi lập phiếu ở {staleConflicts.Count} lô: {preview}{suffix}. Vui lòng cập nhật tồn mới nhất trước khi hoàn thành.";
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

    /// <summary>
    /// Employee: BranchId luôn lấy từ token/tenant context — không tin giá trị frontend gửi lên.
    /// Store Owner / Admin: dùng BranchId từ command.
    /// </summary>
    private Guid ResolveBranchIdForCreate(Guid requestedBranchId)
    {
        if (IsEmployeeRole())
        {
            if (_tenantContext.CurrentBranchId.HasValue && _tenantContext.CurrentBranchId.Value != Guid.Empty)
            {
                if (requestedBranchId != Guid.Empty && requestedBranchId != _tenantContext.CurrentBranchId.Value)
                    throw new BusinessException("Nhân viên chỉ được lập phiếu kiểm kê cho chi nhánh được phân công.");

                return _tenantContext.CurrentBranchId.Value;
            }

            throw new BusinessException("Tài khoản nhân viên chưa được gán chi nhánh — không thể lập phiếu kiểm kê.");
        }

        return requestedBranchId;
    }

    private void EnsureEmployeeCanAccessBranch(Guid stocktakeBranchId)
    {
        if (!IsEmployeeRole()) return;

        if (!_tenantContext.CurrentBranchId.HasValue || _tenantContext.CurrentBranchId.Value == Guid.Empty)
            throw new BusinessException("Tài khoản nhân viên chưa được gán chi nhánh.");

        if (stocktakeBranchId != _tenantContext.CurrentBranchId.Value)
            throw new BusinessException("Bạn không có quyền xem hoặc chỉnh sửa phiếu kiểm kê của chi nhánh khác.");
    }

    private StocktakeFilterQuery EnforceBranchScopeForEmployee(StocktakeFilterQuery query)
    {
        var effectiveBranchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, query.BranchId);
        return query with { BranchId = effectiveBranchId };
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
        {
            return providedName!.Trim();
        }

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
