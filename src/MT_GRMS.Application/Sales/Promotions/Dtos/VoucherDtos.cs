using System.Text.Json.Serialization;

namespace MT_GRMS.Application.Promotions.Dtos;

public record VoucherBatchCreateRequest(
    string BatchCode,
    string Name,
    string DiscountType, // FIXED_AMOUNT, PERCENT
    decimal DiscountValue,
    decimal MinOrderValue,
    decimal? MaxDiscountAmount,
    int TotalQuantity,
    DateTime StartDate,
    DateTime EndDate,
    string Prefix,
    string? Description = null,
    bool? AllowWithPromotions = true,
    string TargetBranches = "ALL"
);

public record VoucherBatchUpdateRequest(
    string Name,
    string DiscountType,
    decimal DiscountValue,
    decimal MinOrderValue,
    decimal? MaxDiscountAmount,
    DateTime StartDate,
    DateTime EndDate,
    string? Description = null,
    bool? AllowWithPromotions = true,
    string TargetBranches = "ALL"
);

public record VoucherBatchResponse(
    Guid Id,
    string BatchCode,
    string Name,
    string DiscountType,
    decimal DiscountValue,
    decimal MinOrderValue,
    decimal? MaxDiscountAmount,
    int TotalQuantity,
    int UsedQuantity,
    DateTime StartDate,
    DateTime EndDate,
    string Status, // ACTIVE, EXPIRED, PAUSED, DEPLETED
    string Prefix,
    string? Description,
    DateTime CreatedAt,
    bool AllowWithPromotions = true,
    string TargetBranches = "ALL"
);

public record GenerateVoucherCodesRequest(
    int Quantity,
    string? Prefix = null
);

public record VoucherCodeDto(
    Guid Id,
    Guid PromotionId,
    string Code,
    string Status, // UNUSED, USED, EXPIRED, LOCKED
    Guid? CustomerId,
    string? CustomerName,
    string? CustomerPhone,
    Guid? OrderId,
    string? OrderCode,
    DateTime? UsedAt,
    DateTime CreatedAt
);

public record ValidateVoucherRequest
{
    public string Code { get; init; } = string.Empty;
    public decimal CartTotal { get; init; }
    public string? CustomerId { get; init; }
    public bool HasOtherPromotions { get; init; }
    public string? BranchId { get; init; }

    public ValidateVoucherRequest() { }

    [JsonConstructor]
    public ValidateVoucherRequest(
        string Code,
        decimal CartTotal,
        string? CustomerId = null,
        bool HasOtherPromotions = false,
        string? BranchId = null)
    {
        this.Code = Code;
        this.CartTotal = CartTotal;
        this.CustomerId = CustomerId;
        this.HasOtherPromotions = HasOtherPromotions;
        this.BranchId = BranchId;
    }

    public ValidateVoucherRequest(
        string code,
        decimal cartTotal,
        Guid? customerId,
        bool hasOtherPromotions = false,
        string? branchId = null)
        : this(code, cartTotal, customerId?.ToString(), hasOtherPromotions, branchId)
    {
    }
}

public record ValidateVoucherResponse(
    bool IsValid,
    string Message,
    decimal DiscountAmount,
    string? Code = null,
    Guid? PromotionId = null,
    string? PromotionName = null,
    string? DiscountType = null,
    decimal? DiscountValue = null,
    bool AllowWithPromotions = true
);

public record RedeemVoucherRequest(
    string Code,
    Guid OrderId,
    string OrderCode,
    Guid? CustomerId = null,
    string? CustomerName = null,
    string? CustomerPhone = null
);

public record RedeemVoucherResponse(
    bool Success,
    string Message,
    string Code,
    DateTime? RedeemedAt = null
);


