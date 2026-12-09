using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Stocktakes;
using MT_GRMS.Application.Stocktakes.Dtos;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public class StocktakeRepository : GenericRepository<Stocktake>, IStocktakeRepository
{
    private readonly AppDbContext _appContext;

    public StocktakeRepository(AppDbContext context) : base(context)
    {
        _appContext = context;
    }

    public async Task<PagedResult<StocktakeListItemDto>> GetPagedAsync(
        string tenantId,
        StocktakeFilterQuery query,
        CancellationToken cancellationToken = default)
    {
        var dbQuery = _appContext.Stocktakes.AsNoTracking()
            .Include(s => s.Branch)
            .Include(s => s.Lines)
            .Where(s => s.TenantId == tenantId && !s.IsDeleted);

        if (query.BranchId.HasValue && query.BranchId.Value != Guid.Empty)
        {
            dbQuery = dbQuery.Where(s => s.BranchId == query.BranchId.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.Status) && !query.Status.Equals("ALL", StringComparison.OrdinalIgnoreCase))
        {
            if (StocktakeStatusExtensions.TryParseApiStatus(query.Status, out var statusFilter))
            {
                dbQuery = dbQuery.Where(s => s.Status == statusFilter);
            }
            else
            {
                dbQuery = dbQuery.Where(_ => false);
            }
        }

        if (!string.IsNullOrWhiteSpace(query.ReasonType) && !query.ReasonType.Equals("ALL", StringComparison.OrdinalIgnoreCase))
        {
            if (StocktakeReasonTypeExtensions.TryParseApiReason(query.ReasonType, out var reasonFilter))
            {
                dbQuery = dbQuery.Where(s => s.ReasonType == reasonFilter);
            }
            else
            {
                dbQuery = dbQuery.Where(_ => false);
            }
        }

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim().ToLower();
            var matchingUserGuids = await FindMatchingUserGuidsAsync(tenantId, kw, cancellationToken);
            dbQuery = dbQuery.Where(s =>
                s.Code.ToLower().Contains(kw) ||
                (s.CreatedBy.HasValue && matchingUserGuids.Contains(s.CreatedBy.Value)) ||
                (s.CreatedByName != null && s.CreatedByName.ToLower().Contains(kw)) ||
                (s.Branch != null && s.Branch.Name.ToLower().Contains(kw)) ||
                (s.Note != null && s.Note.ToLower().Contains(kw)));
        }

        var totalItems = await dbQuery.CountAsync(cancellationToken);

        var entities = await dbQuery
            .OrderByDescending(s => s.CreatedAt)
            .Skip((query.PageIndex - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        var userNames = await ResolveStocktakeUserNamesAsync(tenantId, entities, cancellationToken);

        var items = entities.Select(s => new StocktakeListItemDto(
            Id: s.Id,
            Code: s.Code,
            BranchId: s.BranchId,
            BranchCode: s.Branch?.BranchCode ?? string.Empty,
            BranchName: s.Branch?.Name ?? "Chi nhánh",
            Scope: s.Scope,
            ReasonType: s.ReasonType.ToApiString(),
            Status: s.Status.ToApiString(),
            CreatedByName: ResolveStocktakeDisplayName(s.CreatedByName, s.CreatedBy, userNames),
            StartedAt: s.StartedAt,
            CompletedAt: s.CompletedAt,
            TotalLines: s.Lines.Count,
            DiscrepancyLines: s.Lines.Count(l => l.VarianceQty != 0),
            Note: s.Note,
            TotalSystemQty: s.Lines.Sum(l => l.SystemQty),
            TotalActualQty: s.Lines.Sum(l => l.ActualQty),
            TotalVarianceQty: s.Lines.Sum(l => l.VarianceQty),
            TotalVarianceValue: s.Lines.Sum(l => l.VarianceQty * l.UnitCost)
        )).ToList();

        return new PagedResult<StocktakeListItemDto>
        {
            Items = items,
            TotalItems = totalItems,
            Page = query.PageIndex,
            PageSize = query.PageSize
        };
    }

    public async Task<Stocktake?> GetByIdAsync(
        string tenantId,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        return await _appContext.Stocktakes
            .Include(s => s.Branch)
            .Include(s => s.Lines)
                .ThenInclude(l => l.Product)
                    .ThenInclude(p => p!.Category)
            .FirstOrDefaultAsync(s => s.TenantId == tenantId && s.Id == id && !s.IsDeleted, cancellationToken);
    }

    public async Task<StocktakeDetailDto?> GetDetailDtoByIdAsync(
        string tenantId,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var entity = await GetByIdAsync(tenantId, id, cancellationToken);
        if (entity == null) return null;

        var stockIds = entity.Lines.Where(l => l.BranchStockId.HasValue).Select(l => l.BranchStockId!.Value).Distinct().ToList();
        var currentStocks = stockIds.Count == 0
            ? new Dictionary<Guid, BranchStock>()
            : await _appContext.BranchStocks.AsNoTracking()
                .Where(bs => stockIds.Contains(bs.Id))
                .ToDictionaryAsync(bs => bs.Id, cancellationToken);

        var lineDtos = entity.Lines.Select(l =>
        {
            BranchStock? currentStock = null;
            if (l.BranchStockId.HasValue)
            {
                currentStocks.TryGetValue(l.BranchStockId.Value, out currentStock);
            }

            return new StocktakeLineDto(
                Id: l.Id,
                ProductId: l.ProductId,
                Sku: l.Product?.ProductCode ?? string.Empty,
                ProductName: l.Product?.Name ?? "Sản phẩm",
                CategoryName: l.Product?.Category?.Name ?? "Chung",
                Unit: l.Product?.BaseUnit ?? "Cái",
                HasBatches: l.Product?.HasBatches ?? !string.IsNullOrWhiteSpace(l.BatchCode),
                BranchStockId: l.BranchStockId,
                BatchCode: l.BatchCode,
                ExpiryDate: l.ExpiryDate,
                UnitCost: l.UnitCost,
                SystemQty: l.SystemQty,
                CurrentOnHandQty: currentStock?.QuantityOnHand ?? l.SystemQty,
                ActualQty: l.ActualQty,
                VarianceQty: l.VarianceQty,
                Note: l.Note
            );
        }).ToList();

        var userNames = await ResolveStocktakeUserNamesAsync(tenantId, [entity], cancellationToken);

        return new StocktakeDetailDto(
            Id: entity.Id,
            Code: entity.Code,
            BranchId: entity.BranchId,
            BranchCode: entity.Branch?.BranchCode ?? string.Empty,
            BranchName: entity.Branch?.Name ?? "Chi nhánh",
            Scope: entity.Scope,
            ReasonType: entity.ReasonType.ToApiString(),
            Status: entity.Status.ToApiString(),
            CreatedByName: ResolveStocktakeDisplayName(entity.CreatedByName, entity.CreatedBy, userNames),
            StartedAt: entity.StartedAt,
            CompletedAt: entity.CompletedAt,
            Note: entity.Note,
            Lines: lineDtos
        );
    }

    private async Task<List<Guid>> FindMatchingUserGuidsAsync(
        string tenantId,
        string normalizedKeyword,
        CancellationToken cancellationToken)
    {
        var tenantUserIds = await _appContext.TenantUsers.AsNoTracking()
            .Where(tu => tu.TenantId == tenantId)
            .Select(tu => tu.UserId)
            .Distinct()
            .ToListAsync(cancellationToken);

        if (tenantUserIds.Count == 0)
            return new List<Guid>();

        var matchedIds = await _appContext.Users.AsNoTracking()
            .Where(u => tenantUserIds.Contains(u.Id) && (
                (u.FullName != null && u.FullName.ToLower().Contains(normalizedKeyword)) ||
                (u.UserName != null && u.UserName.ToLower().Contains(normalizedKeyword)) ||
                (u.Email != null && u.Email.ToLower().Contains(normalizedKeyword))))
            .Select(u => u.Id)
            .ToListAsync(cancellationToken);

        return matchedIds
            .Select(TenantContext.ResolveDeterministicGuid)
            .Where(g => g != Guid.Empty)
            .Distinct()
            .ToList();
    }

    private async Task<Dictionary<string, string>> ResolveStocktakeUserNamesAsync(
        string tenantId,
        IEnumerable<Stocktake> stocktakes,
        CancellationToken cancellationToken)
    {
        var rawIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targetGuids = new HashSet<Guid>();
        foreach (var s in stocktakes)
        {
            if (s.CreatedBy.HasValue && s.CreatedBy.Value != Guid.Empty)
            {
                targetGuids.Add(s.CreatedBy.Value);
                rawIds.Add(s.CreatedBy.Value.ToString());
            }

            if (!string.IsNullOrWhiteSpace(s.CreatedByName))
            {
                var trimmed = s.CreatedByName.Trim();
                if (Guid.TryParse(trimmed, out var parsedGuid) && parsedGuid != Guid.Empty)
                {
                    targetGuids.Add(parsedGuid);
                    rawIds.Add(trimmed);
                }
                else if (trimmed.StartsWith("usr_", StringComparison.OrdinalIgnoreCase)
                    || trimmed.StartsWith("user-", StringComparison.OrdinalIgnoreCase))
                {
                    rawIds.Add(trimmed);
                }
            }
        }

        if (rawIds.Count == 0 && targetGuids.Count == 0)
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var resolvedGuids = new HashSet<Guid>();

        // Bước 1: Tra trực tiếp theo khóa chính Users.Id (hỗ trợ UUID chuẩn và raw string ID)
        if (rawIds.Count > 0)
        {
            var idList = rawIds.ToList();
            var directUsers = await _appContext.Users.AsNoTracking()
                .Where(u => idList.Contains(u.Id))
                .Select(u => new { u.Id, u.FullName, u.UserName, u.Email })
                .ToListAsync(cancellationToken);

            foreach (var u in directUsers)
            {
                var display = FormatUserDisplayName(u.FullName, u.UserName, u.Email);
                if (string.IsNullOrWhiteSpace(display)) continue;

                map[u.Id] = display;
                var deterministic = TenantContext.ResolveDeterministicGuid(u.Id);
                if (deterministic != Guid.Empty)
                {
                    map[deterministic.ToString()] = display;
                    resolvedGuids.Add(deterministic);
                }
            }
        }

        // Bước 2: Với tài khoản có Users.Id không phải UUID (VD: "demo-owner-pro"),
        // tra gọn user thuộc tenant rồi khớp qua TenantContext.ResolveDeterministicGuid
        if (targetGuids.Any(g => !resolvedGuids.Contains(g)) && !string.IsNullOrWhiteSpace(tenantId))
        {
            var tenantUserIds = await _appContext.TenantUsers.AsNoTracking()
                .Where(tu => tu.TenantId == tenantId)
                .Select(tu => tu.UserId)
                .Distinct()
                .ToListAsync(cancellationToken);

            if (tenantUserIds.Count > 0)
            {
                var tenantUsers = await _appContext.Users.AsNoTracking()
                    .Where(u => tenantUserIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.FullName, u.UserName, u.Email })
                    .ToListAsync(cancellationToken);

                foreach (var u in tenantUsers)
                {
                    var deterministic = TenantContext.ResolveDeterministicGuid(u.Id);
                    if (deterministic == Guid.Empty || !targetGuids.Contains(deterministic) || resolvedGuids.Contains(deterministic))
                        continue;

                    var display = FormatUserDisplayName(u.FullName, u.UserName, u.Email);
                    if (string.IsNullOrWhiteSpace(display)) continue;

                    map[u.Id] = display;
                    map[deterministic.ToString()] = display;
                    resolvedGuids.Add(deterministic);
                }
            }
        }

        return map;
    }

    private static string? FormatUserDisplayName(string? fullName, string? userName, string? email)
    {
        if (!string.IsNullOrWhiteSpace(fullName)) return fullName.Trim();
        if (!string.IsNullOrWhiteSpace(userName)) return userName.Trim();
        if (!string.IsNullOrWhiteSpace(email)) return email.Trim();
        return null;
    }

    private static string? ResolveStocktakeDisplayName(string? storedName, Guid? userId, Dictionary<string, string> userNames)
    {
        // Ưu tiên tên hiện tại từ bảng Users theo CreatedBy (UserId) để tự đồng bộ khi người dùng đổi tên
        if (userId.HasValue && userId.Value != Guid.Empty && userNames.TryGetValue(userId.Value.ToString(), out var byId))
            return byId;

        if (!string.IsNullOrWhiteSpace(storedName) && userNames.TryGetValue(storedName.Trim(), out var byStored))
            return byStored;

        return storedName;
    }

    public new async Task<Stocktake> AddAsync(
        Stocktake entity,
        CancellationToken cancellationToken = default)
    {
        await _appContext.Stocktakes.AddAsync(entity, cancellationToken);
        return entity;
    }

    public Task UpdateAsync(
        Stocktake entity,
        CancellationToken cancellationToken = default)
    {
        _appContext.Stocktakes.Update(entity);
        return Task.CompletedTask;
    }

    public async Task<string> GenerateCodeAsync(
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        var today = DateTime.UtcNow.ToString("yyyyMMdd");
        var count = await _appContext.Stocktakes
            .IgnoreQueryFilters()
            .CountAsync(s => s.TenantId == tenantId && s.Code.StartsWith($"KK-{today}"), cancellationToken);

        return $"KK-{today}-{(count + 1):D3}";
    }

    public async Task<List<BranchStock>> GetBranchStocksForScopeAsync(
        string tenantId,
        Guid branchId,
        string scope,
        List<Guid>? branchStockIds,
        Guid? categoryId,
        CancellationToken cancellationToken = default)
    {
        var hasExplicitStocks = branchStockIds != null && branchStockIds.Any();
        var query = _appContext.BranchStocks
            .Include(bs => bs.Product)
            .Where(bs => bs.TenantId == tenantId && bs.BranchId == branchId && !bs.IsDeleted);

        if (hasExplicitStocks)
        {
            // Giữ cả lô vừa bán hết về 0 để service phát hiện STOCKTAKE_STALE_SNAPSHOT thay vì âm thầm bỏ qua.
            query = query.Where(bs => branchStockIds!.Contains(bs.Id));
        }
        else
        {
            query = query.Where(bs => bs.QuantityOnHand > 0);
        }

        return await query
            .OrderBy(bs => bs.ExpiryDate ?? DateTime.MaxValue)
            .ToListAsync(cancellationToken);
    }

    public async Task<BranchStock?> GetBranchStockByIdAsync(
        string tenantId,
        Guid branchStockId,
        CancellationToken cancellationToken = default)
    {
        return await _appContext.BranchStocks
            .Include(bs => bs.Product)
            .FirstOrDefaultAsync(bs => bs.TenantId == tenantId && bs.Id == branchStockId && !bs.IsDeleted, cancellationToken);
    }

    public async Task<BranchStock?> GetBranchStockByLotAsync(
        string tenantId,
        Guid branchId,
        Guid productId,
        DateTime? expiryDate,
        CancellationToken cancellationToken = default)
    {
        if (expiryDate.HasValue)
        {
            var dayStart = DateTime.SpecifyKind(expiryDate.Value.Date, DateTimeKind.Unspecified);
            var dayEnd = dayStart.AddDays(1);
            return await _appContext.BranchStocks
                .Include(bs => bs.Product)
                .FirstOrDefaultAsync(
                    bs => bs.TenantId == tenantId
                        && bs.BranchId == branchId
                        && bs.ProductId == productId
                        && !bs.IsDeleted
                        && bs.ExpiryDate >= dayStart
                        && bs.ExpiryDate < dayEnd,
                    cancellationToken);
        }

        return await _appContext.BranchStocks
            .Include(bs => bs.Product)
            .FirstOrDefaultAsync(
                bs => bs.TenantId == tenantId
                    && bs.BranchId == branchId
                    && bs.ProductId == productId
                    && !bs.IsDeleted
                    && bs.ExpiryDate == null,
                cancellationToken);
    }

    public async Task<Product?> GetProductByIdAsync(
        string tenantId,
        Guid productId,
        CancellationToken cancellationToken = default)
    {
        return await _appContext.Products
            .FirstOrDefaultAsync(p => p.TenantId == tenantId && p.Id == productId && !p.IsDeleted, cancellationToken);
    }

    public async Task AddBranchStocksAsync(
        IEnumerable<BranchStock> stocks,
        CancellationToken cancellationToken = default)
    {
        await _appContext.BranchStocks.AddRangeAsync(stocks, cancellationToken);
    }
}
