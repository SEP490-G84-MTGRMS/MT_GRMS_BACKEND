namespace MT_GRMS.Application.Promotions.Dtos;

public record LoyaltyConfigDto(
    bool IsEnabled,
    decimal EarningRateAmount,
    int EarningPoints,
    int RedemptionRatePoints,
    decimal RedemptionRateAmount,
    int MinRedemptionPoints,
    bool AllowPointsWithPromotions,
    int PointsExpiryMonths = 12,
    int MaxRedemptionPercent = 50
);

public record UpdateLoyaltyConfigRequest(
    bool IsEnabled,
    decimal EarningRateAmount,
    int EarningPoints,
    int RedemptionRatePoints,
    decimal RedemptionRateAmount,
    int MinRedemptionPoints,
    bool AllowPointsWithPromotions,
    int PointsExpiryMonths = 12,
    int MaxRedemptionPercent = 50
);
