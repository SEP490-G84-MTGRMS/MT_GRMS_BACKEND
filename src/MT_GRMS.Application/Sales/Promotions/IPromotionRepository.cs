using MT_GRMS.Application.Common;
using MT_GRMS.Application.Promotions.Dtos;
using MT_GRMS.Domain.Entities.Sales;

namespace MT_GRMS.Application.Promotions;

public interface IPromotionRepository : IRepository<Promotion>
{
    Task<Promotion?> GetByIdWithConditionsAsync(Guid id, CancellationToken cancellationToken = default);
    Task<bool> ExistsByCodeAsync(string code, CancellationToken cancellationToken = default);
    Task<(IReadOnlyList<Promotion> Items, int TotalCount)> GetPagedListAsync(PromotionFilterQuery query, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Promotion>> GetActivePromotionsAsync(DateTime atUtc, string? branchId = null, CancellationToken cancellationToken = default);
    
    Task ReplaceConditionsAsync(Guid promotionId, IEnumerable<PromotionCondition> conditions, CancellationToken cancellationToken = default);

    Task<(IReadOnlyList<Promotion> Batches, int TotalCount)> GetPagedVoucherBatchesAsync(int pageIndex, int pageSize, string? searchTerm = null, string? status = null, CancellationToken cancellationToken = default);
    Task AddVoucherCodesAsync(IEnumerable<VoucherCode> codes, CancellationToken cancellationToken = default);
    Task<bool> VoucherCodeExistsAsync(string code, CancellationToken cancellationToken = default);

    /// <summary>Kiểm tra hàng loạt các mã voucher đã tồn tại trong 1 truy vấn duy nhất (tránh N+1 khi sinh mã).</summary>
    async Task<HashSet<string>> GetExistingVoucherCodesAsync(IEnumerable<string> codes, CancellationToken cancellationToken = default)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var code in codes)
        {
            if (await VoucherCodeExistsAsync(code, cancellationToken))
            {
                existing.Add(code);
            }
        }
        return existing;
    }

    Task<VoucherCode?> GetVoucherCodeAsync(string code, CancellationToken cancellationToken = default);
    Task<(IReadOnlyList<VoucherCode> Codes, int TotalCount)> GetPagedVoucherCodesAsync(Guid promotionId, int pageIndex, int pageSize, string? status = null, CancellationToken cancellationToken = default);
    Task<bool> RedeemVoucherCodeAtomicAsync(string code, Guid orderId, string orderCode, Guid? customerId, string? customerName, string? customerPhone, CancellationToken cancellationToken = default);

    Task RecordPromotionUsageAsync(
        Guid? promotionId,
        decimal promoBudgetConsumed,
        string? voucherCode,
        decimal voucherDiscountAmount,
        string? tenantId = null,
        CancellationToken cancellationToken = default) => Task.CompletedTask;

    Task RestoreOrderPromotionsOnCancelAsync(
        Guid? promotionId,
        decimal promoBudgetConsumed,
        string? voucherCode,
        decimal voucherDiscountAmount,
        string? tenantId = null,
        CancellationToken cancellationToken = default) => Task.CompletedTask;

    Task<Dictionary<Guid, decimal>> GetProductSellingPricesAsync(
        IEnumerable<Guid> productIds,
        CancellationToken cancellationToken = default) => Task.FromResult(new Dictionary<Guid, decimal>());

    /// <summary>Lấy cấu hình tích điểm thành viên được lưu trực tiếp trên bảng Tenants.</summary>
    Task<LoyaltyConfigDto?> GetLoyaltySettingAsync(string tenantId, CancellationToken cancellationToken = default);

    /// <summary>Cập nhật cấu hình tích điểm thành viên trực tiếp trên bảng Tenants.</summary>
    Task SaveLoyaltySettingAsync(string tenantId, LoyaltyConfigDto config, CancellationToken cancellationToken = default);
}

