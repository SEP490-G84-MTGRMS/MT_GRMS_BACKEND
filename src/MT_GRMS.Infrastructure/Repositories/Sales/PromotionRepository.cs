using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Promotions;
using MT_GRMS.Application.Promotions.Dtos;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public class PromotionRepository : GenericRepository<Promotion>, IPromotionRepository
{
    public PromotionRepository(AppDbContext context) : base(context)
    {
    }

    public async Task<Promotion?> GetByIdWithConditionsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.Promotions
            .Include(p => p.Conditions)
                .ThenInclude(c => c.Product)
            .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, cancellationToken);
    }

    public async Task<bool> ExistsByCodeAsync(string code, CancellationToken cancellationToken = default)
    {
        return await _context.Promotions
            .AnyAsync(p => p.PromotionCode == code && !p.IsDeleted, cancellationToken);
    }

    /// <summary>Truy vấn danh sách chương trình khuyến mãi có lọc theo từ khóa, loại, trạng thái và phân trang tại DB.</summary>
    public async Task<(IReadOnlyList<Promotion> Items, int TotalCount)> GetPagedListAsync(PromotionFilterQuery query, CancellationToken cancellationToken = default)
    {
        var dbQuery = _context.Promotions
            .AsNoTracking()
            .Include(p => p.Conditions)
                .ThenInclude(c => c.Product)
            .Where(p => !p.IsDeleted && p.Type != "VOUCHER");

        if (!string.IsNullOrWhiteSpace(query.SearchTerm))
        {
            var term = query.SearchTerm.Trim().ToLower();
            dbQuery = dbQuery.Where(p => p.PromotionCode.ToLower().Contains(term) || p.PromotionName.ToLower().Contains(term));
        }

        if (!string.IsNullOrWhiteSpace(query.Type) && !string.Equals(query.Type, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            dbQuery = dbQuery.Where(p => p.Type == query.Type.ToUpper());
        }

        var now = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(query.Status) && !string.Equals(query.Status, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            switch (query.Status.ToUpper())
            {
                case "ACTIVE":
                    dbQuery = dbQuery.Where(p => p.IsActive && p.StartDate <= now && p.EndDate >= now);
                    break;
                case "UPCOMING":
                    dbQuery = dbQuery.Where(p => p.IsActive && p.StartDate > now && p.EndDate >= now);
                    break;
                case "EXPIRED":
                    dbQuery = dbQuery.Where(p => p.EndDate < now);
                    break;
                case "PAUSED":
                    dbQuery = dbQuery.Where(p => !p.IsActive && p.EndDate >= now);
                    break;
            }
        }

        var totalCount = await dbQuery.CountAsync(cancellationToken);
        var pageIndex = Math.Max(1, query.PageIndex);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        var items = await dbQuery
            .OrderByDescending(p => p.CreatedAt)
            .Skip((pageIndex - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    /// <summary>Lấy các chương trình khuyến mãi tự động đang hiệu lực theo ngày nghiệp vụ Việt Nam (UTC+7) và chi nhánh.</summary>
    public async Task<IReadOnlyList<Promotion>> GetActivePromotionsAsync(DateTime atUtc, string? branchId = null, CancellationToken cancellationToken = default)
    {
        // Quy đổi ngày nghiệp vụ Việt Nam (UTC+7) sang khoảng [đầu ngày, cuối ngày] theo UTC để tránh kích hoạt sớm 24h
        var vnToday = atUtc.AddHours(7).Date;
        var startOfVnDayUtc = DateTime.SpecifyKind(vnToday.AddHours(-7), DateTimeKind.Utc);
        var endOfVnDayUtc = startOfVnDayUtc.AddDays(1).AddTicks(-1);
        var query = _context.Promotions
            .AsNoTracking()
            .Include(p => p.Conditions)
                .ThenInclude(c => c.Product)
                    .ThenInclude(prod => prod!.Units)
            .Where(p => !p.IsDeleted && p.IsActive && p.StartDate <= endOfVnDayUtc && p.EndDate >= startOfVnDayUtc && p.Type != "VOUCHER");

        if (!string.IsNullOrWhiteSpace(branchId) && !string.Equals(branchId, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            var cleanBranchId = branchId.Trim();
            var candidates = await query.ToListAsync(cancellationToken);

            string? branchCode = null;
            string? branchName = null;
            if (Guid.TryParse(cleanBranchId, out var parsedBranchGuid))
            {
                var br = await _context.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == parsedBranchGuid && !b.IsDeleted, cancellationToken);
                if (br != null)
                {
                    branchCode = br.BranchCode;
                    branchName = br.Name;
                }
            }
            else
            {
                var br = await _context.Branches.AsNoTracking().FirstOrDefaultAsync(b => (b.BranchCode == cleanBranchId || b.Name == cleanBranchId) && !b.IsDeleted, cancellationToken);
                if (br != null)
                {
                    branchCode = br.BranchCode;
                    branchName = br.Name;
                }
            }

            return candidates.Where(p =>
            {
                if (string.IsNullOrWhiteSpace(p.TargetBranches) || p.TargetBranches.Trim().Equals("ALL", StringComparison.OrdinalIgnoreCase))
                    return true;

                var tokens = p.TargetBranches.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                return tokens.Any(t =>
                    t.Equals(cleanBranchId, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrEmpty(branchCode) && t.Equals(branchCode, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(branchName) && t.Equals(branchName, StringComparison.OrdinalIgnoreCase))
                );
            }).ToList();
        }

        return await query.ToListAsync(cancellationToken);
    }

    /// <summary>Thay thế toàn bộ điều kiện áp dụng (PromotionConditions) của một chương trình khuyến mãi.</summary>
    public async Task ReplaceConditionsAsync(Guid promotionId, IEnumerable<PromotionCondition> conditions, CancellationToken cancellationToken = default)
    {
        var existing = await _context.PromotionConditions
            .Where(c => c.PromotionId == promotionId)
            .ToListAsync(cancellationToken);

        if (existing.Count > 0)
        {
            _context.PromotionConditions.RemoveRange(existing);
        }

        await _context.PromotionConditions.AddRangeAsync(conditions, cancellationToken);
    }

    /// <summary>Truy vấn danh sách đợt phát hành voucher có lọc và phân trang tại DB.</summary>
    public async Task<(IReadOnlyList<Promotion> Batches, int TotalCount)> GetPagedVoucherBatchesAsync(int pageIndex, int pageSize, string? searchTerm = null, string? status = null, CancellationToken cancellationToken = default)
    {
        var query = _context.Promotions
            .AsNoTracking()
            .Where(p => !p.IsDeleted && p.Type == "VOUCHER");

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            var term = searchTerm.Trim().ToLower();
            query = query.Where(p => p.PromotionCode.ToLower().Contains(term) || p.PromotionName.ToLower().Contains(term));
        }

        var now = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(status) && !string.Equals(status, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            switch (status.ToUpper())
            {
                case "ACTIVE":
                    query = query.Where(p => p.IsActive && p.StartDate <= now && p.EndDate >= now && (!p.UsageLimit.HasValue || p.UsedCount < p.UsageLimit.Value));
                    break;
                case "EXPIRED":
                    query = query.Where(p => p.EndDate < now);
                    break;
                case "PAUSED":
                    query = query.Where(p => !p.IsActive);
                    break;
                case "DEPLETED":
                    query = query.Where(p => p.UsageLimit.HasValue && p.UsedCount >= p.UsageLimit.Value);
                    break;
            }
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var safePageIndex = Math.Max(1, pageIndex);
        var safePageSize = Math.Clamp(pageSize, 1, 100);

        var items = await query
            .OrderByDescending(p => p.CreatedAt)
            .Skip((safePageIndex - 1) * safePageSize)
            .Take(safePageSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    public async Task AddVoucherCodesAsync(IEnumerable<VoucherCode> codes, CancellationToken cancellationToken = default)
    {
        await _context.VoucherCodes.AddRangeAsync(codes, cancellationToken);
    }

    public async Task<bool> VoucherCodeExistsAsync(string code, CancellationToken cancellationToken = default)
    {
        return await _context.VoucherCodes
            .AnyAsync(v => v.Code == code && !v.IsDeleted, cancellationToken);
    }

    public async Task<HashSet<string>> GetExistingVoucherCodesAsync(IEnumerable<string> codes, CancellationToken cancellationToken = default)
    {
        var codeList = codes.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (codeList.Count == 0)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        var existing = await _context.VoucherCodes
            .AsNoTracking()
            .Where(v => !v.IsDeleted && codeList.Contains(v.Code))
            .Select(v => v.Code)
            .ToListAsync(cancellationToken);

        return new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
    }

    public async Task<VoucherCode?> GetVoucherCodeAsync(string code, CancellationToken cancellationToken = default)
    {
        return await _context.VoucherCodes
            .Include(v => v.Promotion)
            .FirstOrDefaultAsync(v => v.Code == code && !v.IsDeleted, cancellationToken);
    }

    /// <summary>Truy vấn danh sách mã voucher thuộc một đợt phát hành theo trạng thái và phân trang.</summary>
    public async Task<(IReadOnlyList<VoucherCode> Codes, int TotalCount)> GetPagedVoucherCodesAsync(Guid promotionId, int pageIndex, int pageSize, string? status = null, CancellationToken cancellationToken = default)
    {
        var query = _context.VoucherCodes
            .AsNoTracking()
            .Where(v => v.PromotionId == promotionId && !v.IsDeleted);

        if (!string.IsNullOrWhiteSpace(status) && !string.Equals(status, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(v => v.Status == status.ToUpper());
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var safePageIndex = Math.Max(1, pageIndex);
        var safePageSize = Math.Clamp(pageSize, 1, 200);

        var items = await query
            .OrderByDescending(v => v.CreatedAt)
            .Skip((safePageIndex - 1) * safePageSize)
            .Take(safePageSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    /// <summary>
    /// Đổi mã voucher nguyên tử (UNUSED -> USED) kèm xác thực đợt voucher đang hoạt động, còn hiệu lực ngày VN và đúng khách hàng.
    /// Trên DB quan hệ dùng ExecuteUpdateAsync có điều kiện WHERE Status='UNUSED' để chống dùng trùng đồng thời.
    /// </summary>
    public async Task<bool> RedeemVoucherCodeAtomicAsync(string code, Guid orderId, string orderCode, Guid? customerId, string? customerName, string? customerPhone, CancellationToken cancellationToken = default)
    {
        var normalizedCode = code.Trim().ToUpper();
        var voucher = await _context.VoucherCodes
            .Include(v => v.Promotion)
            .FirstOrDefaultAsync(v => v.Code == normalizedCode && v.Status == "UNUSED" && !v.IsDeleted, cancellationToken);

        if (voucher == null) return false;

        var promo = voucher.Promotion;
        if (promo != null)
        {
            if (!promo.IsActive || promo.IsDeleted) return false;

            var vnToday = DateTime.UtcNow.AddHours(7).Date;
            var startOfVnDayUtc = DateTime.SpecifyKind(vnToday.AddHours(-7), DateTimeKind.Utc);
            var endOfVnDayUtc = startOfVnDayUtc.AddDays(1).AddTicks(-1);
            if (promo.StartDate > endOfVnDayUtc) return false;
            if (promo.EndDate > DateTime.MinValue && promo.EndDate < startOfVnDayUtc) return false;
        }

        if (voucher.CustomerId.HasValue && (!customerId.HasValue || voucher.CustomerId.Value != customerId.Value))
            return false;

        var usedAtUtc = DateTime.UtcNow;

        if (_context.Database.IsRelational())
        {
            var affected = await _context.VoucherCodes
                .Where(v => v.Id == voucher.Id && v.Status == "UNUSED" && !v.IsDeleted)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(v => v.Status, "USED")
                    .SetProperty(v => v.OrderId, orderId)
                    .SetProperty(v => v.OrderCode, orderCode)
                    .SetProperty(v => v.CustomerId, customerId)
                    .SetProperty(v => v.CustomerName, customerName)
                    .SetProperty(v => v.CustomerPhone, customerPhone)
                    .SetProperty(v => v.UsedAt, usedAtUtc)
                    .SetProperty(v => v.UpdatedAt, usedAtUtc),
                    cancellationToken);

            if (affected != 1) return false;

            if (promo != null)
            {
                await _context.Promotions
                    .Where(p => p.Id == promo.Id && !p.IsDeleted)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(p => p.UsedCount, p => p.UsedCount + 1)
                        .SetProperty(p => p.UpdatedAt, usedAtUtc),
                        cancellationToken);
            }

            return true;
        }

        voucher.Status = "USED";
        voucher.OrderId = orderId;
        voucher.OrderCode = orderCode;
        voucher.CustomerId = customerId;
        voucher.CustomerName = customerName;
        voucher.CustomerPhone = customerPhone;
        voucher.UsedAt = usedAtUtc;

        if (promo != null)
        {
            promo.UsedCount += 1;
            promo.UpdatedAt = usedAtUtc;
        }

        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>Ghi nhận lượt dùng và cộng dồn ngân sách đã chi cho khuyến mãi / đợt voucher khi chốt đơn POS.</summary>
    public async Task RecordPromotionUsageAsync(
        Guid? promotionId,
        decimal promoBudgetConsumed,
        string? voucherCode,
        decimal voucherDiscountAmount,
        string? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        bool changed = false;

        if (promotionId.HasValue && promotionId.Value != Guid.Empty)
        {
            var promoQuery = _context.Promotions.Where(p => p.Id == promotionId.Value && !p.IsDeleted);
            if (!string.IsNullOrWhiteSpace(tenantId))
            {
                promoQuery = promoQuery.Where(p => p.TenantId == tenantId);
            }

            var promo = await promoQuery.FirstOrDefaultAsync(cancellationToken);
            if (promo != null)
            {
                promo.UsedCount += 1;
                promo.TotalDiscountGiven += Math.Max(0m, promoBudgetConsumed);
                promo.UpdatedAt = DateTime.UtcNow;
                changed = true;
            }
        }

        if (!string.IsNullOrWhiteSpace(voucherCode) && voucherDiscountAmount > 0m)
        {
            var normalizedCode = voucherCode.Trim().ToUpper();
            var voucherQuery = _context.VoucherCodes
                .Include(v => v.Promotion)
                .Where(v => v.Code == normalizedCode && !v.IsDeleted);
            if (!string.IsNullOrWhiteSpace(tenantId))
            {
                voucherQuery = voucherQuery.Where(v => v.TenantId == tenantId);
            }

            var voucher = await voucherQuery.FirstOrDefaultAsync(cancellationToken);
            if (voucher?.Promotion != null)
            {
                voucher.Promotion.TotalDiscountGiven += Math.Max(0m, voucherDiscountAmount);
                voucher.Promotion.UpdatedAt = DateTime.UtcNow;
                changed = true;
            }
        }

        if (changed)
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>Hoàn trả lượt dùng, ngân sách khuyến mãi và mở lại mã voucher khi hủy đơn hàng chờ thanh toán.</summary>
    public async Task RestoreOrderPromotionsOnCancelAsync(
        Guid? promotionId,
        decimal promoBudgetConsumed,
        string? voucherCode,
        decimal voucherDiscountAmount,
        string? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        bool changed = false;

        if (promotionId.HasValue && promotionId.Value != Guid.Empty)
        {
            var promoQuery = _context.Promotions.Where(p => p.Id == promotionId.Value && !p.IsDeleted);
            if (!string.IsNullOrWhiteSpace(tenantId))
            {
                promoQuery = promoQuery.Where(p => p.TenantId == tenantId);
            }

            var promo = await promoQuery.FirstOrDefaultAsync(cancellationToken);
            if (promo != null)
            {
                promo.UsedCount = Math.Max(0, promo.UsedCount - 1);
                promo.TotalDiscountGiven = Math.Max(0m, promo.TotalDiscountGiven - Math.Max(0m, promoBudgetConsumed));
                promo.UpdatedAt = DateTime.UtcNow;
                changed = true;
            }
        }

        if (!string.IsNullOrWhiteSpace(voucherCode))
        {
            var normalizedCode = voucherCode.Trim().ToUpper();
            var voucherQuery = _context.VoucherCodes
                .Include(v => v.Promotion)
                .Where(v => v.Code == normalizedCode && v.Status == "USED" && !v.IsDeleted);
            if (!string.IsNullOrWhiteSpace(tenantId))
            {
                voucherQuery = voucherQuery.Where(v => v.TenantId == tenantId);
            }

            var voucher = await voucherQuery.FirstOrDefaultAsync(cancellationToken);
            if (voucher != null)
            {
                voucher.Status = "UNUSED";
                voucher.OrderId = null;
                voucher.OrderCode = null;
                voucher.CustomerId = null;
                voucher.CustomerName = null;
                voucher.CustomerPhone = null;
                voucher.UsedAt = null;

                if (voucher.Promotion != null)
                {
                    voucher.Promotion.UsedCount = Math.Max(0, voucher.Promotion.UsedCount - 1);
                    voucher.Promotion.TotalDiscountGiven = Math.Max(0m, voucher.Promotion.TotalDiscountGiven - Math.Max(0m, voucherDiscountAmount));
                    voucher.Promotion.UpdatedAt = DateTime.UtcNow;
                }
                changed = true;
            }
        }

        if (changed)
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>Lấy đơn giá bán chuẩn của tập sản phẩm để tính giá trị quà tặng (BUY_X_GET_Y) trừ vào ngân sách khuyến mãi.</summary>
    public async Task<Dictionary<Guid, decimal>> GetProductSellingPricesAsync(
        IEnumerable<Guid> productIds,
        CancellationToken cancellationToken = default)
    {
        var ids = productIds.Where(id => id != Guid.Empty).Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, decimal>();

        var products = await _context.Products
            .AsNoTracking()
            .Include(p => p.Units)
            .Where(p => ids.Contains(p.Id) && !p.IsDeleted)
            .ToListAsync(cancellationToken);

        return products.ToDictionary(p => p.Id, p => p.GetBaseSellingPrice());
    }

    /// <summary>Đọc cấu hình tích điểm thành viên trực tiếp từ bản ghi Tenant.</summary>
    public async Task<LoyaltyConfigDto?> GetLoyaltySettingAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        var tenant = await _context.Tenants
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == tenantId && !t.IsDeleted, cancellationToken);

        if (tenant == null)
        {
            return null;
        }

        return new LoyaltyConfigDto(
            IsEnabled: tenant.LoyaltyIsEnabled,
            EarningRateAmount: tenant.LoyaltyEarningRateAmount,
            EarningPoints: tenant.LoyaltyEarningPoints,
            RedemptionRatePoints: tenant.LoyaltyRedemptionRatePoints,
            RedemptionRateAmount: tenant.LoyaltyRedemptionRateAmount,
            MinRedemptionPoints: tenant.LoyaltyMinRedemptionPoints,
            AllowPointsWithPromotions: tenant.LoyaltyAllowPointsWithPromotions,
            MaxRedemptionPercent: tenant.LoyaltyMaxRedemptionPercent
        );
    }

    /// <summary>Lưu cấu hình tích điểm thành viên trực tiếp lên bản ghi Tenant.</summary>
    public async Task SaveLoyaltySettingAsync(string tenantId, LoyaltyConfigDto config, CancellationToken cancellationToken = default)
    {
        var tenant = await _context.Tenants
            .FirstOrDefaultAsync(t => t.Id == tenantId && !t.IsDeleted, cancellationToken);

        if (tenant == null)
        {
            throw new InvalidOperationException($"Không tìm thấy gian hàng '{tenantId}' để cập nhật cấu hình tích điểm.");
        }

        tenant.LoyaltyIsEnabled = config.IsEnabled;
        tenant.LoyaltyEarningRateAmount = config.EarningRateAmount;
        tenant.LoyaltyEarningPoints = config.EarningPoints;
        tenant.LoyaltyRedemptionRatePoints = config.RedemptionRatePoints;
        tenant.LoyaltyRedemptionRateAmount = config.RedemptionRateAmount;
        tenant.LoyaltyMinRedemptionPoints = config.MinRedemptionPoints;
        tenant.LoyaltyMaxRedemptionPercent = config.MaxRedemptionPercent;
        tenant.LoyaltyAllowPointsWithPromotions = config.AllowPointsWithPromotions;
        tenant.UpdatedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync(cancellationToken);
    }
}

