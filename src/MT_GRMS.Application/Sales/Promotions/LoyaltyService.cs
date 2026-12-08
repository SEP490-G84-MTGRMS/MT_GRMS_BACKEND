using MT_GRMS.Application.Common;
using MT_GRMS.Application.Promotions.Dtos;
using MT_GRMS.Application.Promotions.Validators;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Promotions;

/// <summary>
/// Service quản lý cấu hình tích điểm &amp; tiêu điểm thành viên (lưu trên bảng Tenants).
/// </summary>
public class LoyaltyService : ILoyaltyService
{
    private readonly IPromotionRepository _promotionRepository;
    private readonly ITenantContext _tenantContext;

    public LoyaltyService(IPromotionRepository promotionRepository, ITenantContext tenantContext)
    {
        _promotionRepository = promotionRepository;
        _tenantContext = tenantContext;
    }

    /// <summary>Lấy cấu hình tích điểm &amp; tiêu điểm hiện hành của gian hàng (trả mặc định nếu chưa cấu hình).</summary>
    public async Task<LoyaltyConfigDto> GetConfigAsync(CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.CurrentTenantId;
        var setting = await _promotionRepository.GetLoyaltySettingAsync(tenantId, cancellationToken);

        if (setting == null)
        {
            return new LoyaltyConfigDto(
                IsEnabled: true,
                EarningRateAmount: 10000m,
                EarningPoints: 1,
                RedemptionRatePoints: 1,
                RedemptionRateAmount: 1000m,
                MinRedemptionPoints: 20,
                AllowPointsWithPromotions: true,
                PointsExpiryMonths: 12,
                MaxRedemptionPercent: 50
            );
        }

        int maxRedemptionPercent = setting.MaxRedemptionPercent > 0 ? setting.MaxRedemptionPercent : 50;

        return new LoyaltyConfigDto(
            setting.IsEnabled,
            setting.EarningRateAmount,
            setting.EarningPoints,
            setting.RedemptionRatePoints,
            setting.RedemptionRateAmount,
            setting.MinRedemptionPoints,
            setting.AllowPointsWithPromotions,
            setting.PointsExpiryMonths,
            maxRedemptionPercent
        );
    }

    /// <summary>Kiểm tra hợp lệ và cập nhật cấu hình tích điểm &amp; tiêu điểm cho gian hàng.</summary>
    public async Task<LoyaltyConfigDto> UpdateConfigAsync(UpdateLoyaltyConfigRequest request, CancellationToken cancellationToken = default)
    {
        var validator = new UpdateLoyaltyConfigRequestValidator();
        var validationResult = await validator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            throw new BusinessException("VALIDATION_ERROR", validationResult.Errors[0].ErrorMessage);
        }

        var tenantId = _tenantContext.CurrentTenantId;
        var config = new LoyaltyConfigDto(
            IsEnabled: request.IsEnabled,
            EarningRateAmount: request.EarningRateAmount,
            EarningPoints: request.EarningPoints,
            RedemptionRatePoints: request.RedemptionRatePoints,
            RedemptionRateAmount: request.RedemptionRateAmount,
            MinRedemptionPoints: request.MinRedemptionPoints,
            AllowPointsWithPromotions: request.AllowPointsWithPromotions,
            PointsExpiryMonths: request.PointsExpiryMonths,
            MaxRedemptionPercent: request.MaxRedemptionPercent
        );

        await _promotionRepository.SaveLoyaltySettingAsync(tenantId, config, cancellationToken);

        return config;
    }
}

