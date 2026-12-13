using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentValidation;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Application.Promotions.Dtos;
using MT_GRMS.Application.Promotions.Validators;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Promotions;

/// <summary>
/// Dịch vụ quản lý Khuyến mãi, Đợt Voucher và Thẩm định giảm giá tự động cho giỏ hàng POS (theo nguyên tắc Best-Offer không cộng dồn).
/// </summary>
public class PromotionService : IPromotionService
{
    private readonly IPromotionRepository _promotionRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext _tenantContext;
    private readonly INotificationService? _notificationService;

    public PromotionService(
        IPromotionRepository promotionRepository,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext,
        INotificationService? notificationService = null)
    {
        _promotionRepository = promotionRepository;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
        _notificationService = notificationService;
    }

    #region 1. Promotions Management
    /// <summary>Lấy danh sách chương trình khuyến mãi có phân trang và lọc theo loại/trạng thái/chi nhánh.</summary>
    public async Task<PagedResult<PromotionResponse>> GetPagedPromotionsAsync(PromotionFilterQuery query, CancellationToken cancellationToken = default)
    {
        var (items, totalCount) = await _promotionRepository.GetPagedListAsync(query, cancellationToken);
        var dtos = items.Select(MapToResponse).ToList();
        return new PagedResult<PromotionResponse> { Items = dtos, Page = query.PageIndex, PageSize = query.PageSize, TotalItems = totalCount };
    }

    /// <summary>Lấy chi tiết một chương trình khuyến mãi kèm danh sách điều kiện sản phẩm.</summary>
    public async Task<PromotionResponse> GetPromotionByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var promo = await _promotionRepository.GetByIdWithConditionsAsync(id, cancellationToken);
        if (promo == null)
            throw new NotFoundException("Chương trình khuyến mại", id);

        return MapToResponse(promo);
    }

    /// <summary>Tạo mới chương trình khuyến mãi (kiểm tra trùng mã theo Tenant, chuẩn hóa ngày hiệu lực sang UTC).</summary>
    public async Task<PromotionResponse> CreatePromotionAsync(PromotionCreateRequest request, CancellationToken cancellationToken = default)
    {
        await ValidateRequestAsync(new PromotionCreateRequestValidator(), request, cancellationToken);

        var normalizedCode = request.PromotionCode.Trim().ToUpperInvariant();
        if (await _promotionRepository.ExistsByCodeAsync(normalizedCode, cancellationToken))
        {
            throw new BusinessException("DUPLICATE_CODE", $"Mã khuyến mại '{normalizedCode}' đã tồn tại trong hệ thống.");
        }

        var promo = new Promotion
        {
            TenantId = _tenantContext.CurrentTenantId,
            PromotionCode = normalizedCode,
            PromotionName = request.PromotionName.Trim(),
            Type = request.Type.Trim().ToUpperInvariant(),
            DiscountValue = request.DiscountValue,
            MinOrderValue = request.MinOrderValue,
            MaxDiscountAmount = request.MaxDiscountAmount,
            UsageLimit = request.UsageLimit,
            StartDate = NormalizeToUtc(request.StartDate),
            EndDate = NormalizeToUtc(request.EndDate),
            IsActive = request.IsActive,
            Description = request.Description,
            TargetBranches = string.IsNullOrWhiteSpace(request.TargetBranches) ? "ALL" : request.TargetBranches,
            BudgetLimit = request.BudgetLimit,
        };

        foreach (var condition in BuildPromotionConditions(promo.Id, request.Conditions))
        {
            promo.Conditions.Add(condition);
        }

        await _promotionRepository.AddAsync(promo, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToResponse(promo);
    }

    /// <summary>Cập nhật thông tin và thay thế toàn bộ danh sách điều kiện sản phẩm của chương trình khuyến mãi.</summary>
    public async Task<PromotionResponse> UpdatePromotionAsync(Guid id, PromotionUpdateRequest request, CancellationToken cancellationToken = default)
    {
        await ValidateRequestAsync(new PromotionUpdateRequestValidator(), request, cancellationToken);

        var promo = await _promotionRepository.GetByIdWithConditionsAsync(id, cancellationToken);
        if (promo == null)
        {
            throw new NotFoundException("Chương trình khuyến mại", id);
        }

        promo.PromotionName = request.PromotionName.Trim();
        promo.Type = request.Type.Trim().ToUpperInvariant();
        promo.DiscountValue = request.DiscountValue;
        promo.MinOrderValue = request.MinOrderValue;
        promo.MaxDiscountAmount = request.MaxDiscountAmount;
        promo.UsageLimit = request.UsageLimit;
        promo.StartDate = NormalizeToUtc(request.StartDate);
        promo.EndDate = NormalizeToUtc(request.EndDate);
        promo.IsActive = request.IsActive;
        promo.Description = request.Description;
        promo.TargetBranches = string.IsNullOrWhiteSpace(request.TargetBranches) ? "ALL" : request.TargetBranches;
        promo.BudgetLimit = request.BudgetLimit;

        var newConditions = BuildPromotionConditions(promo.Id, request.Conditions);
        await _promotionRepository.ReplaceConditionsAsync(promo.Id, newConditions, cancellationToken);

        _promotionRepository.Update(promo);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var updated = await _promotionRepository.GetByIdWithConditionsAsync(id, cancellationToken);
        return MapToResponse(updated ?? promo);
    }

    /// <summary>Dựng danh sách điều kiện sản phẩm hợp lệ cho CTKM (dùng chung khi tạo mới và cập nhật).</summary>
    private List<PromotionCondition> BuildPromotionConditions(Guid promotionId, IReadOnlyList<PromotionConditionDto>? inputs)
    {
        var list = new List<PromotionCondition>();
        if (inputs == null || inputs.Count == 0)
        {
            return list;
        }

        foreach (var cond in inputs)
        {
            if (cond.ProductId == Guid.Empty)
            {
                continue;
            }
            list.Add(new PromotionCondition
            {
                TenantId = _tenantContext.CurrentTenantId,
                PromotionId = promotionId,
                ProductId = cond.ProductId,
                ProductRole = string.IsNullOrWhiteSpace(cond.ProductRole) ? "BUY" : cond.ProductRole.ToUpperInvariant(),
                MinQty = cond.MinQty <= 0 ? 1 : cond.MinQty,
                DiscountValue = cond.DiscountValue,
                Note = cond.Note
            });
        }

        return list;
    }

    /// <summary>Bật/tắt trạng thái kích hoạt của chương trình khuyến mãi hoặc đợt voucher.</summary>
    public async Task<bool> TogglePromotionStatusAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var promo = await _promotionRepository.GetByIdAsync(id, cancellationToken);
        if (promo == null)
            throw new NotFoundException("Chương trình khuyến mại", id);

        promo.IsActive = !promo.IsActive;
        NormalizeTimestampsForSave(promo);
        _promotionRepository.Update(promo);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return promo.IsActive;
    }

    /// <summary>Xóa mềm chương trình khuyến mãi/đợt voucher (chặn xóa khi chương trình đang chạy và chưa hết hạn/hết lượt).</summary>
    public async Task<bool> DeletePromotionAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var promo = await _promotionRepository.GetByIdAsync(id, cancellationToken);
        if (promo == null)
            throw new NotFoundException("Chương trình khuyến mại", id);

        var now = DateTime.UtcNow;
        var endUtc = ToUtcKind(promo.EndDate);
        var isDepleted = promo.UsageLimit.HasValue && promo.UsedCount >= promo.UsageLimit.Value;
        if (promo.IsActive && endUtc >= now && !isDepleted)
            throw new BusinessException("PROMOTION_IS_RUNNING", "Không thể xóa voucher/khuyến mãi đang kích hoạt hoặc trong thời gian áp dụng. Hãy tạm dừng chương trình trước khi xóa.");

        promo.IsDeleted = true;
        NormalizeTimestampsForSave(promo);
        _promotionRepository.Update(promo);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }
    #endregion

    #region 2. POS Cart Evaluation (Auto Discount & Buy X Get Y)
    /// <summary>
    /// Thẩm định giỏ hàng POS và chọn ưu đãi tự động tối ưu theo nguyên tắc Best-Offer không cộng dồn:
    /// - Kiểm tra hiệu lực theo ngày VN (UTC+7), phạm vi chi nhánh, giới hạn lượt dùng (UsageLimit) và ngân sách còn lại (BudgetLimit - TotalDiscountGiven).
    /// - So sánh giá trị quy đổi (ComparisonValue) giữa 3 nhóm: Giảm hóa đơn (ORDER_DISCOUNT), Mua X tặng Y (BUY_X_GET_Y quy đổi theo đơn giá quà) và Giảm theo sản phẩm (PRODUCT_DISCOUNT) -> chọn duy nhất 1 chương trình có lợi nhất.
    /// - Nếu có mã Voucher và thỏa allowWithPromotions: trừ thêm voucher trên phần còn lại, đảm bảo tổng giảm không vượt quá SubTotal (FinalAmount = max(0, SubTotal - TotalDiscountAmount)).
    /// </summary>
    public async Task<EvaluateCartResponse> EvaluateCartAsync(EvaluateCartRequest request, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var activePromos = await _promotionRepository.GetActivePromotionsAsync(now, request.BranchId, cancellationToken);

        decimal totalDiscount = 0.00m;
        var appliedPromos = new List<string>();
        var giftItems = new List<CartGiftItemDto>();
        var itemDiscounts = new List<CartItemDiscountDto>();
        Guid? winningPromoId = null;

        // Tập hợp các sản phẩm quà tặng tiềm năng để tra cứu đơn giá bán phục vụ quy đổi Best-Offer & BudgetLimit
        var potentialGiftProductIds = new HashSet<Guid>();
        foreach (var p in activePromos.Where(p => p.Type == "BUY_X_GET_Y"))
        {
            foreach (var c in p.Conditions.Where(c => c.ProductRole == "GIFT" && c.ProductId != Guid.Empty))
            {
                potentialGiftProductIds.Add(c.ProductId);
            }
            foreach (var tier in ParseTiersFromDescription(p.Description))
            {
                if (tier.GiftProductId.HasValue && tier.GiftProductId.Value != Guid.Empty)
                {
                    potentialGiftProductIds.Add(tier.GiftProductId.Value);
                }
            }
        }

        var giftPriceLookup = (potentialGiftProductIds.Count > 0
            ? await _promotionRepository.GetProductSellingPricesAsync(potentialGiftProductIds, cancellationToken)
            : null) ?? new Dictionary<Guid, decimal>();

        var promoCandidates = new List<(
            Guid PromoId,
            decimal ComparisonValue,
            decimal MonetaryDiscount,
            string Label,
            List<CartItemDiscountDto> Items,
            List<CartGiftItemDto> Gifts)>();

        foreach (var promo in activePromos)
        {
            // Kiểm tra ngân sách khuyến mại còn lại nếu có
            decimal? remainingBudget = null;
            if (promo.BudgetLimit.HasValue)
            {
                remainingBudget = promo.BudgetLimit.Value - promo.TotalDiscountGiven;
                if (remainingBudget <= 0m)
                    continue;
            }

            // Kiểm tra giới hạn số lượt dùng nếu có
            if (promo.UsageLimit.HasValue && promo.UsedCount >= promo.UsageLimit.Value)
                continue;

            // 1. ORDER_DISCOUNT hoặc PERCENT / FIXED_AMOUNT (hỗ trợ đa bậc [TIERS_JSON])
            if (promo.Type is "ORDER_DISCOUNT" or "PERCENT" or "FIXED_AMOUNT")
            {
                decimal candidateDiscount = EvaluateOrderDiscountPromotion(promo, request.SubTotal);
                if (remainingBudget.HasValue)
                {
                    candidateDiscount = Math.Min(candidateDiscount, remainingBudget.Value);
                }
                candidateDiscount = Math.Min(candidateDiscount, Math.Max(0m, request.SubTotal));

                if (candidateDiscount > 0m)
                {
                    promoCandidates.Add((
                        promo.Id,
                        candidateDiscount,
                        candidateDiscount,
                        $"{promo.PromotionName} (-{candidateDiscount:N0} đ)",
                        new List<CartItemDiscountDto>(),
                        new List<CartGiftItemDto>()
                    ));
                }
            }
            // 2. BUY_X_GET_Y (Mua X tặng Y — hỗ trợ cả [TIERS_JSON] và PromotionConditions, tham gia Best-Offer)
            else if (promo.Type == "BUY_X_GET_Y")
            {
                var (candidateGifts, totalGiftValue) = EvaluateBuyXGetYPromotion(
                    promo,
                    request.Items,
                    giftPriceLookup,
                    remainingBudget);

                if (candidateGifts.Count > 0)
                {
                    // Nếu sản phẩm tặng chưa khai báo giá bán (VD trong test đơn giản), dùng 0.01m để vẫn được chọn khi không có KM tiền tốt hơn
                    decimal comparisonVal = totalGiftValue > 0m ? totalGiftValue : 0.01m;
                    var giftSummary = string.Join(", ", candidateGifts.Select(g => $"{g.Quantity:0.##} {g.UnitName ?? "SP"} {g.ProductName}".Trim()));
                    promoCandidates.Add((
                        promo.Id,
                        comparisonVal,
                        0m,
                        $"{promo.PromotionName} (Tặng: {giftSummary})",
                        new List<CartItemDiscountDto>(),
                        candidateGifts
                    ));
                }
            }
            // 3. PRODUCT_DISCOUNT (Giảm giá theo từng sản phẩm/mặt hàng)
            else if (promo.Type == "PRODUCT_DISCOUNT" && promo.Conditions.Count > 0)
            {
                var discountConds = promo.Conditions.Where(c => c.ProductRole is "DISCOUNT" or "BUY").ToList();
                decimal promoItemDiscountTotal = 0m;
                var candidateItems = new List<CartItemDiscountDto>();

                foreach (var cond in discountConds)
                {
                    var matchingCartItems = request.Items.Where(i => i.ProductId == cond.ProductId).ToList();
                    var totalBoughtBaseQty = matchingCartItems.Sum(i => GetCartItemBaseQty(i));
                    if (matchingCartItems.Count == 0 || totalBoughtBaseQty < cond.MinQty)
                        continue;

                    decimal discountPerItem = cond.DiscountValue ?? promo.DiscountValue;
                    decimal lineDiscount = 0m;

                    foreach (var cartItem in matchingCartItems)
                    {
                        decimal itemLineDiscount = 0m;
                        if (cond.Note == "PERCENT" || (cond.Note != "FIXED_AMOUNT" && discountPerItem <= 100m))
                        {
                            itemLineDiscount = Math.Round(cartItem.UnitPrice * (discountPerItem / 100.00m) * cartItem.Quantity, 2);
                        }
                        else
                        {
                            var rate = cartItem.ConversionRate > 0m ? cartItem.ConversionRate : 1.00m;
                            itemLineDiscount = discountPerItem * cartItem.Quantity * rate;
                        }
                        lineDiscount += itemLineDiscount;
                    }

                    if (promo.MaxDiscountAmount.HasValue && lineDiscount > promo.MaxDiscountAmount.Value)
                    {
                        lineDiscount = promo.MaxDiscountAmount.Value;
                    }

                    lineDiscount = Math.Min(lineDiscount, Math.Max(0, request.SubTotal - promoItemDiscountTotal));
                    if (lineDiscount > 0)
                    {
                        promoItemDiscountTotal += lineDiscount;
                        candidateItems.Add(new CartItemDiscountDto(cond.ProductId, lineDiscount));
                    }
                }

                if (remainingBudget.HasValue)
                {
                    promoItemDiscountTotal = Math.Min(promoItemDiscountTotal, remainingBudget.Value);
                }
                promoItemDiscountTotal = Math.Min(promoItemDiscountTotal, Math.Max(0m, request.SubTotal));

                if (promoItemDiscountTotal > 0)
                {
                    promoCandidates.Add((
                        promo.Id,
                        promoItemDiscountTotal,
                        promoItemDiscountTotal,
                        $"{promo.PromotionName} (-{promoItemDiscountTotal:N0} đ)",
                        candidateItems,
                        new List<CartGiftItemDto>()
                    ));
                }
            }
        }

        // Giải quyết xung đột toàn cục (Best-Offer không cộng dồn): chọn 1 chương trình KM tự động có giá trị ưu đãi cao nhất
        var bestOffer = promoCandidates
            .OrderByDescending(c => c.ComparisonValue)
            .ThenByDescending(c => c.MonetaryDiscount)
            .FirstOrDefault();

        if (bestOffer.ComparisonValue > 0m)
        {
            winningPromoId = bestOffer.PromoId;
            totalDiscount += bestOffer.MonetaryDiscount;
            appliedPromos.Insert(0, bestOffer.Label);
            if (bestOffer.Items.Count > 0)
            {
                itemDiscounts.AddRange(bestOffer.Items);
            }
            if (bestOffer.Gifts.Count > 0)
            {
                giftItems.AddRange(bestOffer.Gifts);
            }
        }

        // 4. Thẩm định Voucher Coupon nếu có nhập mã (kiểm tra điều kiện MinOrderValue trên tổng tiền hàng SubTotal)
        ValidateVoucherResponse? voucherResult = null;
        if (!string.IsNullOrWhiteSpace(request.CouponCode))
        {
            voucherResult = await ValidateVoucherAsync(new ValidateVoucherRequest(
                request.CouponCode,
                request.SubTotal,
                request.CustomerId,
                HasOtherPromotions: totalDiscount > 0m || giftItems.Count > 0,
                BranchId: request.BranchId
            ), cancellationToken);

            if (voucherResult.IsValid && voucherResult.DiscountAmount > 0)
            {
                var effectiveVoucherDiscount = Math.Min(voucherResult.DiscountAmount, Math.Max(0, request.SubTotal - totalDiscount));
                totalDiscount += effectiveVoucherDiscount;
                appliedPromos.Add($"Voucher [{voucherResult.Code}] (-{effectiveVoucherDiscount:N0} đ)");
            }
        }

        totalDiscount = Math.Min(totalDiscount, request.SubTotal);
        decimal finalAmount = Math.Max(0, request.SubTotal - totalDiscount);

        return new EvaluateCartResponse(
            SubTotal: request.SubTotal,
            TotalDiscountAmount: totalDiscount,
            FinalAmount: finalAmount,
            AppliedPromotions: appliedPromos,
            GiftItems: giftItems,
            VoucherResult: voucherResult,
            ItemDiscounts: itemDiscounts,
            AppliedPromotionId: winningPromoId
        );
    }

    private static readonly Regex TiersJsonRegex = new(@"\[TIERS_JSON\]([\s\S]*?)\[/TIERS_JSON\]", RegexOptions.Compiled);
    private static readonly Regex ConfigJsonRegex = new(@"\[CONFIG_JSON\]([\s\S]*?)\[/CONFIG_JSON\]", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions TiersJsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Đọc cờ cho phép gộp voucher với CTKM khác từ thẻ [CONFIG_JSON] trong mô tả (mặc định true).</summary>
    private static bool ParseAllowWithPromotions(string? description)
    {
        if (string.IsNullOrWhiteSpace(description) || !description.Contains("[CONFIG_JSON]", StringComparison.Ordinal))
            return true;

        var match = ConfigJsonRegex.Match(description);
        if (!match.Success || string.IsNullOrWhiteSpace(match.Groups[1].Value))
            return true;

        try
        {
            using var doc = JsonDocument.Parse(match.Groups[1].Value);
            if (doc.RootElement.TryGetProperty("allowWithPromotions", out var prop))
            {
                return prop.GetBoolean();
            }
        }
        catch
        {
            // fallback cho phép gộp mặc định
        }

        return true;
    }

    /// <summary>Loại bỏ các thẻ kỹ thuật [CONFIG_JSON] và [TIERS_JSON] để trả mô tả thuần cho người dùng.</summary>
    private static string? StripMetadataFromDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description)) return null;
        var clean = ConfigJsonRegex.Replace(description, string.Empty);
        clean = TiersJsonRegex.Replace(clean, string.Empty).Trim();
        return string.IsNullOrWhiteSpace(clean) ? null : clean;
    }

    /// <summary>Cấu trúc JSON mô tả 1 bậc thang ưu đãi lưu trong thẻ [TIERS_JSON] của trường Description.</summary>
    private sealed class PromotionTierMetadata
    {
        /// <summary>Giá trị hóa đơn tối thiểu để đạt bậc giảm hóa đơn.</summary>
        public decimal? MinOrderValue { get; set; }
        /// <summary>Kiểu giảm giá bậc thang (PERCENT hoặc FIXED_AMOUNT).</summary>
        public string? DiscountType { get; set; }
        /// <summary>Giá trị giảm (% hoặc số tiền VNĐ) của bậc.</summary>
        public decimal DiscountValue { get; set; }
        /// <summary>Trần giảm tối đa (VNĐ) khi bậc áp dụng theo phần trăm.</summary>
        public decimal? MaxDiscount { get; set; }
        /// <summary>Số lượng mua tối thiểu (theo ĐVT gốc) cho bậc Mua X tặng Y.</summary>
        public decimal? RequiredQty { get; set; }
        /// <summary>ID sản phẩm điều kiện mua (null = tính tổng mọi sản phẩm trong giỏ).</summary>
        public Guid? BuyProductId { get; set; }
        /// <summary>Tên đơn vị tính áp dụng của sản phẩm mua (nếu giới hạn ĐVT).</summary>
        public string? BuyUnit { get; set; }
        /// <summary>ID sản phẩm quà tặng.</summary>
        public Guid? GiftProductId { get; set; }
        /// <summary>Tên sản phẩm quà tặng hiển thị trên POS/hóa đơn.</summary>
        public string? GiftProductName { get; set; }
        /// <summary>Đơn vị tính của quà tặng.</summary>
        public string? GiftUnit { get; set; }
        /// <summary>Số lượng quà tặng cho mỗi suất đạt điều kiện.</summary>
        public decimal? GiftQty { get; set; }
    }

    /// <summary>Giải mã danh sách bậc thang ưu đãi từ thẻ [TIERS_JSON] trong mô tả chương trình.</summary>
    private static List<PromotionTierMetadata> ParseTiersFromDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description) || !description.Contains("[TIERS_JSON]", StringComparison.Ordinal))
            return new List<PromotionTierMetadata>();

        var match = TiersJsonRegex.Match(description);
        if (!match.Success || string.IsNullOrWhiteSpace(match.Groups[1].Value))
            return new List<PromotionTierMetadata>();

        try
        {
            return JsonSerializer.Deserialize<List<PromotionTierMetadata>>(match.Groups[1].Value, TiersJsonOptions)
                   ?? new List<PromotionTierMetadata>();
        }
        catch
        {
            return new List<PromotionTierMetadata>();
        }
    }

    /// <summary>Tra cứu đơn giá bán của sản phẩm quà tặng (theo thứ tự: ĐVT khớp trên Product -> giá ĐVT cơ bản -> bảng giá DB -> đơn giá trong giỏ) để quy đổi so sánh Best-Offer và trừ ngân sách.</summary>
    private static decimal ResolveGiftUnitPrice(
        Guid giftProductId,
        Product? navProduct,
        List<CartItemDto> cartItems,
        Dictionary<Guid, decimal>? giftPriceLookup,
        string? giftUnitName = null,
        string? giftProductName = null)
    {
        if (navProduct?.Units != null && !string.IsNullOrWhiteSpace(giftUnitName))
        {
            var matchedUnit = navProduct.Units.FirstOrDefault(
                u => !u.IsDeleted && string.Equals(u.UnitName, giftUnitName.Trim(), StringComparison.OrdinalIgnoreCase));
            if (matchedUnit != null && matchedUnit.Price > 0m)
                return matchedUnit.Price;
        }

        var navBasePrice = navProduct?.GetBaseSellingPrice() ?? 0m;
        if (navBasePrice > 0m)
            return navBasePrice;

        if (giftProductId != Guid.Empty && giftPriceLookup != null && giftPriceLookup.TryGetValue(giftProductId, out var dbPrice) && dbPrice > 0m)
            return dbPrice;

        var inCart = giftProductId != Guid.Empty
            ? cartItems.FirstOrDefault(i => i.ProductId == giftProductId)
            : (!string.IsNullOrWhiteSpace(giftProductName)
                ? cartItems.FirstOrDefault(i => string.Equals(i.ProductName, giftProductName.Trim(), StringComparison.OrdinalIgnoreCase))
                : null);
        if (inCart != null && inCart.UnitPrice > 0m)
            return inCart.UnitPrice;

        return 0m;
    }

    /// <summary>Quy đổi số lượng 1 dòng giỏ hàng về ĐVT cơ bản: BaseQty = Quantity * ConversionRate (tối thiểu hệ số 1).</summary>
    private static decimal GetCartItemBaseQty(CartItemDto item)
    {
        return item.Quantity * (item.ConversionRate > 0m ? item.ConversionRate : 1.00m);
    }

    /// <summary>
    /// Tính quà tặng và giá trị quy đổi cho CTKM Mua X tặng Y (hỗ trợ cả bậc thang [TIERS_JSON] và bảng PromotionConditions).
    /// Công thức: số suất quà = floor(tổng BaseQty mua / MinQty) * GiftQty; giá trị quy đổi = số lượng quà * đơn giá bán (bị chặn bởi remainingBudget nếu có).
    /// </summary>
    private static (List<CartGiftItemDto> Gifts, decimal TotalGiftValue) EvaluateBuyXGetYPromotion(
        Promotion promo,
        List<CartItemDto> cartItems,
        Dictionary<Guid, decimal> giftPriceLookup,
        decimal? remainingBudget)
    {
        var gifts = new List<CartGiftItemDto>();
        decimal totalGiftValue = 0m;
        decimal? budgetLeft = remainingBudget;

        var tiers = ParseTiersFromDescription(promo.Description);
        var validGiftTiers = tiers
            .Where(t => (t.RequiredQty ?? 0m) > 0m && ((t.GiftProductId.HasValue && t.GiftProductId.Value != Guid.Empty) || !string.IsNullOrWhiteSpace(t.GiftProductName)))
            .ToList();

        if (validGiftTiers.Count > 0)
        {
            // Chọn bậc cao nhất đạt điều kiện mua trong danh sách bậc thang [TIERS_JSON]
            var qualifyingTier = validGiftTiers
                .Select(t =>
                {
                    decimal reqQty = Math.Max(1m, t.RequiredQty ?? 1m);
                    decimal boughtQty = (t.BuyProductId.HasValue && t.BuyProductId.Value != Guid.Empty)
                        ? cartItems
                            .Where(i => i.ProductId == t.BuyProductId.Value &&
                                        (string.IsNullOrWhiteSpace(t.BuyUnit) || string.Equals(i.Unit, t.BuyUnit, StringComparison.OrdinalIgnoreCase)))
                            .Sum(i => GetCartItemBaseQty(i))
                        : cartItems.Sum(i => GetCartItemBaseQty(i));
                    int mult = boughtQty >= reqQty ? (int)(boughtQty / reqQty) : 0;
                    return (Tier: t, ReqQty: reqQty, Multiple: mult);
                })
                .Where(x => x.Multiple > 0)
                .OrderByDescending(x => x.ReqQty)
                .ThenByDescending(x => (x.Tier.GiftQty ?? 1m) * x.Multiple)
                .FirstOrDefault();

            if (qualifyingTier.Multiple > 0 && qualifyingTier.Tier != null)
            {
                var t = qualifyingTier.Tier;
                var giftProdId = t.GiftProductId ?? Guid.Empty;
                var condMatch = promo.Conditions.FirstOrDefault(c => c.ProductRole == "GIFT" && (giftProdId == Guid.Empty || c.ProductId == giftProdId));
                if (giftProdId == Guid.Empty && condMatch != null)
                {
                    giftProdId = condMatch.ProductId;
                }
                decimal unitPrice = ResolveGiftUnitPrice(giftProdId, condMatch?.Product, cartItems, giftPriceLookup, t.GiftUnit, t.GiftProductName);
                decimal rawGiftQty = qualifyingTier.Multiple * Math.Max(1m, t.GiftQty ?? 1m);

                if (budgetLeft.HasValue && unitPrice > 0m)
                {
                    decimal affordable = Math.Floor(budgetLeft.Value / unitPrice);
                    rawGiftQty = Math.Min(rawGiftQty, Math.Max(0m, affordable));
                }

                if (rawGiftQty > 0m)
                {
                    decimal eqVal = unitPrice * rawGiftQty;
                    var giftName = !string.IsNullOrWhiteSpace(t.GiftProductName)
                        ? t.GiftProductName!
                        : (condMatch?.Product?.Name ?? "Quà tặng khuyến mãi");
                    gifts.Add(new CartGiftItemDto(
                        giftProdId,
                        giftName,
                        rawGiftQty,
                        $"{promo.PromotionName} (Mua đủ tặng {rawGiftQty:0.##} {t.GiftUnit ?? "sản phẩm"})",
                        promo.Id,
                        t.GiftUnit,
                        eqVal
                    ));
                    totalGiftValue += eqVal;
                }
                return (gifts, totalGiftValue);
            }

            return (gifts, 0m);
        }

        // Nhánh chuẩn theo PromotionConditions (BUY + GIFT, hoặc fallback tổng SL giỏ nếu chỉ lưu GIFT)
        if (promo.Conditions.Count > 0)
        {
            var buyConditions = promo.Conditions.Where(c => c.ProductRole == "BUY").ToList();
            var giftConditions = promo.Conditions.Where(c => c.ProductRole == "GIFT").ToList();

            if (giftConditions.Count > 0)
            {
                bool isEligible = true;
                int minMultiple = int.MaxValue;

                if (buyConditions.Count > 0)
                {
                    foreach (var buyCond in buyConditions)
                    {
                        var matchingCartItems = cartItems.Where(i => i.ProductId == buyCond.ProductId).ToList();
                        var boughtQty = matchingCartItems.Sum(i => GetCartItemBaseQty(i));
                        var reqMin = Math.Max(1m, buyCond.MinQty);
                        if (matchingCartItems.Count == 0 || boughtQty < reqMin)
                        {
                            isEligible = false;
                            break;
                        }

                        int multiple = (int)(boughtQty / reqMin);
                        if (multiple < minMultiple) minMultiple = multiple;
                    }
                }
                else
                {
                    var totalCartQty = cartItems.Sum(i => GetCartItemBaseQty(i));
                    var reqMin = Math.Max(1m, giftConditions.Min(g => g.MinQty));
                    if (totalCartQty >= reqMin)
                    {
                        minMultiple = (int)(totalCartQty / reqMin);
                    }
                    else
                    {
                        isEligible = false;
                    }
                }

                if (isEligible && minMultiple > 0 && minMultiple != int.MaxValue)
                {
                    foreach (var giftCond in giftConditions)
                    {
                        decimal unitPrice = ResolveGiftUnitPrice(giftCond.ProductId, giftCond.Product, cartItems, giftPriceLookup);
                        decimal baseGiftQty = buyConditions.Count > 0 ? Math.Max(1m, giftCond.MinQty) : 1m;
                        decimal giftQty = minMultiple * baseGiftQty;

                        if (budgetLeft.HasValue && unitPrice > 0m)
                        {
                            decimal affordable = Math.Floor(budgetLeft.Value / unitPrice);
                            giftQty = Math.Min(giftQty, Math.Max(0m, affordable));
                        }

                        if (giftQty <= 0m) continue;

                        decimal eqVal = unitPrice * giftQty;
                        if (budgetLeft.HasValue)
                        {
                            budgetLeft = Math.Max(0m, budgetLeft.Value - eqVal);
                        }

                        string? unitName = null;
                        if (!string.IsNullOrWhiteSpace(giftCond.Note) && giftCond.Note.StartsWith("ĐVT:", StringComparison.OrdinalIgnoreCase))
                        {
                            unitName = giftCond.Note.Substring(4).Trim();
                        }

                        gifts.Add(new CartGiftItemDto(
                            giftCond.ProductId,
                            giftCond.Product?.Name ?? "Quà tặng khuyến mãi",
                            giftQty,
                            $"{promo.PromotionName} (Mua đủ tặng {giftQty:0.##} sản phẩm)",
                            promo.Id,
                            unitName ?? giftCond.Product?.BaseUnit,
                            eqVal
                        ));
                        totalGiftValue += eqVal;
                    }
                }
            }
        }

        return (gifts, totalGiftValue);
    }

    /// <summary>
    /// Tính số tiền giảm giá cấp hóa đơn cho CTKM ORDER_DISCOUNT / PERCENT / FIXED_AMOUNT.
    /// Nếu có bậc thang [TIERS_JSON]: chọn bậc có MinOrderValue cao nhất thỏa MinOrderValue &lt;= subTotal;
    /// Công thức giảm %: min(round(subTotal * DiscountValue / 100, 2), MaxDiscountAmount); giảm cố định: DiscountValue.
    /// </summary>
    private static decimal EvaluateOrderDiscountPromotion(Promotion promo, decimal subTotal)
    {
        var tiers = ParseTiersFromDescription(promo.Description);
        if (tiers.Count > 0)
        {
            var qualifyingTiers = tiers
                .Where(t => (t.MinOrderValue ?? 0m) <= subTotal && t.DiscountValue > 0m)
                .Select(t =>
                {
                    bool isPercent = string.Equals(t.DiscountType, "PERCENT", StringComparison.OrdinalIgnoreCase)
                        || (string.IsNullOrWhiteSpace(t.DiscountType) && t.DiscountValue <= 100m);
                    decimal disc = isPercent
                        ? Math.Round(subTotal * (t.DiscountValue / 100.00m), 2)
                        : t.DiscountValue;
                    var maxCap = t.MaxDiscount ?? promo.MaxDiscountAmount;
                    if (maxCap.HasValue && maxCap.Value > 0m && disc > maxCap.Value)
                    {
                        disc = maxCap.Value;
                    }
                    return (MinOrder: t.MinOrderValue ?? 0m, Discount: disc);
                })
                .OrderByDescending(x => x.MinOrder)
                .ThenByDescending(x => x.Discount)
                .ToList();

            if (qualifyingTiers.Count > 0)
            {
                return qualifyingTiers[0].Discount;
            }
            return 0m;
        }

        if (subTotal < promo.MinOrderValue)
            return 0m;

        if (promo.Type == "PERCENT" || (promo.Type == "ORDER_DISCOUNT" && promo.DiscountValue <= 100m))
        {
            decimal discount = Math.Round(subTotal * (promo.DiscountValue / 100.00m), 2);
            if (promo.MaxDiscountAmount.HasValue && discount > promo.MaxDiscountAmount.Value)
            {
                discount = promo.MaxDiscountAmount.Value;
            }
            return discount;
        }

        return promo.DiscountValue;
    }
    #endregion

    #region 3. Voucher Batches & Coupon Codes
    /// <summary>Lấy danh sách các đợt phát hành voucher có phân trang và lọc theo từ khóa/trạng thái.</summary>
    public async Task<PagedResult<VoucherBatchResponse>> GetPagedVoucherBatchesAsync(int pageIndex, int pageSize, string? searchTerm = null, string? status = null, CancellationToken cancellationToken = default)
    {
        var (batches, totalCount) = await _promotionRepository.GetPagedVoucherBatchesAsync(pageIndex, pageSize, searchTerm, status, cancellationToken);
        var dtos = batches.Select(MapToVoucherBatchResponse).ToList();
        return new PagedResult<VoucherBatchResponse> { Items = dtos, Page = pageIndex, PageSize = pageSize, TotalItems = totalCount };
    }

    /// <summary>Lấy chi tiết một đợt phát hành voucher theo ID.</summary>
    public async Task<VoucherBatchResponse> GetVoucherBatchByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var batch = await _promotionRepository.GetByIdAsync(id, cancellationToken);
        if (batch == null || batch.Type != "VOUCHER")
            throw new NotFoundException("Đợt phát hành voucher", id);

        return MapToVoucherBatchResponse(batch);
    }

    /// <summary>Tạo mới đợt phát hành voucher (lưu cấu hình discountType/allowWithPromotions và tự động sinh sẵn TotalQuantity mã UNUSED).</summary>
    public async Task<VoucherBatchResponse> CreateVoucherBatchAsync(VoucherBatchCreateRequest request, CancellationToken cancellationToken = default)
    {
        await ValidateRequestAsync(new VoucherBatchCreateRequestValidator(), request, cancellationToken);

        var normalizedBatchCode = request.BatchCode.Trim().ToUpperInvariant();
        if (await _promotionRepository.ExistsByCodeAsync(normalizedBatchCode, cancellationToken))
        {
            throw new BusinessException("DUPLICATE_CODE", $"Mã đợt voucher '{normalizedBatchCode}' đã tồn tại.");
        }

        string normalizedDiscountType = string.Equals(request.DiscountType?.Trim(), "PERCENT", StringComparison.OrdinalIgnoreCase)
            ? "PERCENT"
            : "FIXED_AMOUNT";
        string? finalDescription = BuildVoucherDescription(request.Description, normalizedDiscountType, request.AllowWithPromotions);

        var batch = new Promotion
        {
            TenantId = _tenantContext.CurrentTenantId,
            PromotionCode = normalizedBatchCode,
            PromotionName = request.Name.Trim(),
            Type = "VOUCHER",
            DiscountValue = request.DiscountValue,
            MinOrderValue = request.MinOrderValue,
            MaxDiscountAmount = request.MaxDiscountAmount,
            UsageLimit = request.TotalQuantity,
            UsedCount = 0,
            StartDate = NormalizeToUtc(request.StartDate),
            EndDate = NormalizeToUtc(request.EndDate),
            IsActive = true,
            Description = finalDescription,
            TargetBranches = string.IsNullOrWhiteSpace(request.TargetBranches) ? "ALL" : request.TargetBranches.Trim(),
            VoucherPrefix = request.Prefix.Trim().ToUpper(),
            TotalVoucherQuantity = 0
        };

        await _promotionRepository.AddAsync(batch, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        // Tự động sinh mã voucher ngay khi tạo đợt nếu có TotalQuantity
        if (request.TotalQuantity > 0)
        {
            await GenerateVoucherCodesAsync(batch.Id, new GenerateVoucherCodesRequest(request.TotalQuantity, request.Prefix), cancellationToken);
        }

        return MapToVoucherBatchResponse(batch);
    }

    /// <summary>Cập nhật thông tin đợt phát hành voucher (tên, mức giảm, hạn dùng, phạm vi chi nhánh và quy tắc gộp KM).</summary>
    public async Task<VoucherBatchResponse> UpdateVoucherBatchAsync(Guid id, VoucherBatchUpdateRequest request, CancellationToken cancellationToken = default)
    {
        await ValidateRequestAsync(new VoucherBatchUpdateRequestValidator(), request, cancellationToken);

        var batch = await _promotionRepository.GetByIdAsync(id, cancellationToken);
        if (batch == null || batch.Type != "VOUCHER")
            throw new NotFoundException("Đợt phát hành voucher", id);

        string normalizedDiscountType = string.Equals(request.DiscountType?.Trim(), "PERCENT", StringComparison.OrdinalIgnoreCase)
            ? "PERCENT"
            : "FIXED_AMOUNT";
        string? finalDescription = BuildVoucherDescription(request.Description, normalizedDiscountType, request.AllowWithPromotions);

        batch.PromotionName = request.Name.Trim();
        batch.DiscountValue = request.DiscountValue;
        batch.MinOrderValue = request.MinOrderValue;
        batch.MaxDiscountAmount = request.MaxDiscountAmount;
        batch.StartDate = NormalizeToUtc(request.StartDate);
        batch.EndDate = NormalizeToUtc(request.EndDate);
        batch.Description = finalDescription;
        batch.TargetBranches = string.IsNullOrWhiteSpace(request.TargetBranches) ? "ALL" : request.TargetBranches.Trim();
        batch.UpdatedAt = DateTime.UtcNow;

        _promotionRepository.Update(batch);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToVoucherBatchResponse(batch);
    }

    /// <summary>Sinh bổ sung hàng loạt mã voucher ngẫu nhiên không trùng (Prefix-XXXXXX) và đồng bộ tăng UsageLimit nếu vượt tổng cũ.</summary>
    public async Task<int> GenerateVoucherCodesAsync(Guid batchId, GenerateVoucherCodesRequest request, CancellationToken cancellationToken = default)
    {
        await ValidateRequestAsync(new GenerateVoucherCodesRequestValidator(), request, cancellationToken);

        var batch = await _promotionRepository.GetByIdAsync(batchId, cancellationToken);
        if (batch == null || batch.Type != "VOUCHER")
            throw new NotFoundException("Đợt phát hành voucher", batchId);

        string prefix;
        if (!string.IsNullOrWhiteSpace(request.Prefix))
        {
            prefix = request.Prefix.Trim().ToUpper();
        }
        else if (!string.IsNullOrWhiteSpace(batch.VoucherPrefix))
        {
            prefix = batch.VoucherPrefix;
        }
        else
        {
            prefix = "VC";
        }

        var newCodes = new List<VoucherCode>(request.Quantity);
        var seenCandidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        int targetQuantity = request.Quantity;
        int round = 0;
        const int maxRounds = 5;

        // Sinh theo lô và kiểm tra trùng trong 1 truy vấn SQL mỗi vòng thay vì N+1 query từng mã
        while (newCodes.Count < targetQuantity && round < maxRounds)
        {
            round++;
            int needed = targetQuantity - newCodes.Count;
            int batchCandidateCount = Math.Min(needed + Math.Max(10, needed / 5), needed * 3);
            var roundCandidates = new List<string>(batchCandidateCount);

            int guard = 0;
            while (roundCandidates.Count < batchCandidateCount && guard < batchCandidateCount * 4)
            {
                guard++;
                var fullCode = $"{prefix}-{GenerateRandomAlphanumeric(6)}";
                if (seenCandidates.Add(fullCode))
                {
                    roundCandidates.Add(fullCode);
                }
            }

            if (roundCandidates.Count == 0)
            {
                break;
            }

            var existingInDb = await _promotionRepository.GetExistingVoucherCodesAsync(roundCandidates, cancellationToken);
            foreach (var candidate in roundCandidates)
            {
                if (newCodes.Count >= targetQuantity)
                {
                    break;
                }
                if (!existingInDb.Contains(candidate))
                {
                    newCodes.Add(new VoucherCode
                    {
                        TenantId = _tenantContext.CurrentTenantId,
                        PromotionId = batch.Id,
                        Code = candidate,
                        Status = "UNUSED",
                    });
                }
            }
        }

        if (newCodes.Count > 0)
        {
            await _promotionRepository.AddVoucherCodesAsync(newCodes, cancellationToken);
            batch.TotalVoucherQuantity += newCodes.Count;
            // Khi sinh bổ sung thêm mã vượt hạn mức cũ, đồng bộ tăng UsageLimit để đợt không bị kẹt trạng thái hết lượt
            if (batch.UsageLimit.HasValue && batch.TotalVoucherQuantity > batch.UsageLimit.Value)
            {
                batch.UsageLimit = batch.TotalVoucherQuantity;
            }
            NormalizeTimestampsForSave(batch);
            _promotionRepository.Update(batch);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return newCodes.Count;
    }

    /// <summary>Lấy danh sách mã voucher trong một đợt phát hành theo phân trang và trạng thái.</summary>
    public async Task<PagedResult<VoucherCodeDto>> GetVoucherCodesAsync(Guid batchId, int pageIndex, int pageSize, string? status = null, CancellationToken cancellationToken = default)
    {
        var (codes, totalCount) = await _promotionRepository.GetPagedVoucherCodesAsync(batchId, pageIndex, pageSize, status, cancellationToken);
        var dtos = codes.Select(c => new VoucherCodeDto(
            c.Id,
            c.PromotionId,
            c.Code,
            c.Status,
            c.CustomerId,
            c.CustomerName,
            c.CustomerPhone,
            c.OrderId,
            c.OrderCode,
            c.UsedAt,
            c.CreatedAt
        )).ToList();

        return new PagedResult<VoucherCodeDto> { Items = dtos, Page = pageIndex, PageSize = pageSize, TotalItems = totalCount };
    }

    /// <summary>
    /// Kiểm tra hợp lệ mã voucher theo trạng thái, hiệu lực ngày VN (UTC+7), khách hàng, giá trị đơn tối thiểu và quy tắc cộng dồn.
    /// </summary>
    public async Task<ValidateVoucherResponse> ValidateVoucherAsync(ValidateVoucherRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Code))
            return new ValidateVoucherResponse(false, "Mã voucher không được để trống", 0);

        if (request.CartTotal < 0m)
            return new ValidateVoucherResponse(false, "Tổng giá trị đơn hàng không được âm", 0);

        var codeEntity = await _promotionRepository.GetVoucherCodeAsync(request.Code.Trim().ToUpper(), cancellationToken);
        if (codeEntity == null)
            return new ValidateVoucherResponse(false, "Mã voucher không tồn tại", 0);

        if (codeEntity.Status != "UNUSED")
            return new ValidateVoucherResponse(false, $"Mã voucher đã ở trạng thái '{codeEntity.Status}' (không khả dụng)", 0, codeEntity.Code);

        var promo = codeEntity.Promotion;
        if (promo == null || !promo.IsActive || promo.IsDeleted)
            return new ValidateVoucherResponse(false, "Chương trình ưu đãi của voucher này đã bị ngưng", 0, codeEntity.Code);

        var now = DateTime.UtcNow;
        var vnToday = now.AddHours(7).Date;
        var startOfVnDayUtc = DateTime.SpecifyKind(vnToday.AddHours(-7), DateTimeKind.Utc);
        var endOfVnDayUtc = startOfVnDayUtc.AddDays(1).AddTicks(-1);
        if (promo.StartDate > endOfVnDayUtc)
            return new ValidateVoucherResponse(false, $"Voucher chỉ có hiệu lực từ ngày {promo.StartDate.AddHours(7):dd/MM/yyyy}", 0, codeEntity.Code);

        if (promo.EndDate > DateTime.MinValue && promo.EndDate < startOfVnDayUtc)
            return new ValidateVoucherResponse(false, $"Voucher đã hết hạn từ ngày {promo.EndDate.AddHours(7):dd/MM/yyyy}", 0, codeEntity.Code);

        if (!IsBranchAllowedForPromotion(promo.TargetBranches, request.BranchId))
            return new ValidateVoucherResponse(false, "Mã voucher này không áp dụng tại chi nhánh hiện tại", 0, codeEntity.Code);

        if (codeEntity.CustomerId.HasValue)
        {
            if (string.IsNullOrWhiteSpace(request.CustomerId) ||
                !Guid.TryParse(request.CustomerId, out var parsedCustId) ||
                parsedCustId != codeEntity.CustomerId.Value)
            {
                return new ValidateVoucherResponse(false, "Voucher này được cấp riêng cho khách hàng khác", 0, codeEntity.Code);
            }
        }

        if (request.CartTotal < promo.MinOrderValue)
            return new ValidateVoucherResponse(false, $"Đơn hàng chưa đạt giá trị tối thiểu {promo.MinOrderValue:N0} đ để dùng voucher này", 0, codeEntity.Code);

        bool allowWithPromotions = ParseAllowWithPromotions(promo.Description);
        string discountType = ResolveVoucherDiscountType(promo);
        if (!allowWithPromotions && request.HasOtherPromotions)
        {
            return new ValidateVoucherResponse(
                IsValid: false,
                Message: "Voucher này không áp dụng đồng thời với chương trình khuyến mãi khác",
                DiscountAmount: 0,
                Code: codeEntity.Code,
                PromotionId: promo.Id,
                PromotionName: promo.PromotionName,
                DiscountType: discountType,
                DiscountValue: promo.DiscountValue,
                AllowWithPromotions: false
            );
        }

        // Tính toán số tiền chiết khấu
        decimal discount = 0;

        if (discountType == "PERCENT")
        {
            discount = Math.Round(request.CartTotal * (promo.DiscountValue / 100.00m), 2);
            if (promo.MaxDiscountAmount.HasValue && discount > promo.MaxDiscountAmount.Value)
            {
                discount = promo.MaxDiscountAmount.Value;
            }
        }
        else
        {
            discount = promo.DiscountValue;
        }

        discount = Math.Min(discount, request.CartTotal);

        return new ValidateVoucherResponse(
            IsValid: true,
            Message: "Mã voucher hợp lệ",
            DiscountAmount: discount,
            Code: codeEntity.Code,
            PromotionId: promo.Id,
            PromotionName: promo.PromotionName,
            DiscountType: discountType,
            DiscountValue: promo.DiscountValue,
            AllowWithPromotions: allowWithPromotions
        );
    }

    /// <summary>Tiêu hao mã voucher nguyên tử trong DB (chống dùng trùng khi đua lệnh) và gửi cảnh báo Chủ cửa hàng nếu còn &lt;= 5 lượt.</summary>
    public async Task<RedeemVoucherResponse> RedeemVoucherAsync(RedeemVoucherRequest request, CancellationToken cancellationToken = default)
    {
        await ValidateRequestAsync(new RedeemVoucherRequestValidator(), request, cancellationToken);

        var success = await _promotionRepository.RedeemVoucherCodeAtomicAsync(
            request.Code.Trim().ToUpper(),
            request.OrderId,
            request.OrderCode,
            request.CustomerId,
            request.CustomerName,
            request.CustomerPhone,
            cancellationToken
        );

        if (!success)
        {
            return new RedeemVoucherResponse(false, "Không thể đổi mã voucher (mã không tồn tại hoặc đã được sử dụng bởi giao dịch khác)", request.Code);
        }

        // Lưu ý: RedeemVoucherCodeAtomicAsync đã tăng voucher.Promotion.UsedCount nguyên tử trong DB, không cộng lặp tại đây
        var voucher = await _promotionRepository.GetVoucherCodeAsync(request.Code.Trim().ToUpperInvariant(), cancellationToken);
        if (voucher?.Promotion != null && voucher.Promotion.UsageLimit.HasValue && _notificationService != null)
        {
            var remainingUses = voucher.Promotion.UsageLimit.Value - voucher.Promotion.UsedCount;
            if (remainingUses <= 5)
            {
                try
                {
                    string statusMsg;
                    if (remainingUses <= 0)
                    {
                        statusMsg = $"đã HẾT LƯỢT sử dụng (0/{voucher.Promotion.UsageLimit.Value})";
                    }
                    else
                    {
                        statusMsg = $"sắp hết lượt sử dụng (chỉ còn {remainingUses}/{voucher.Promotion.UsageLimit.Value} lượt)";
                    }

                    await _notificationService.NotifyTenantOwnersAsync(
                        voucher.Promotion.TenantId,
                        "VOUCHER_DEPLETED",
                        $"🟡 Cảnh báo: Voucher sắp hết lượt dùng ({voucher.Promotion.PromotionCode})",
                        $"Chương trình '{voucher.Promotion.PromotionName}' ({voucher.Promotion.PromotionCode}) {statusMsg}. Vui lòng kiểm tra và bổ sung hạn mức nếu cần.",
                        "/promotions/vouchers",
                        cancellationToken);
                }
                catch
                {
                    // Không làm gián đoạn luồng đổi voucher
                }
            }
        }

        return new RedeemVoucherResponse(true, "Đổi mã voucher thành công", request.Code, DateTime.UtcNow);
    }
    #endregion

    #region Helpers & Mappers
    /// <summary>Chuẩn hóa mốc thời gian đầu vào sang UTC (giờ Unspecified từ client VN được trừ 7 giờ sang UTC).</summary>
    private static DateTime NormalizeToUtc(DateTime dt)
    {
        if (dt.Kind == DateTimeKind.Utc) return dt;
        if (dt.Kind == DateTimeKind.Local) return dt.ToUniversalTime();
        // Unspecified wall-clock from Vietnam client (UTC+7) -> convert cleanly to UTC
        return DateTime.SpecifyKind(dt.AddHours(-7), DateTimeKind.Utc);
    }

    /// <summary>Đảm bảo DateTime có Kind = Utc trước khi lưu xuống PostgreSQL (timestamptz).</summary>
    private static DateTime ToUtcKind(DateTime dt)
    {
        if (dt.Kind == DateTimeKind.Utc) return dt;
        if (dt.Kind == DateTimeKind.Local) return dt.ToUniversalTime();
        return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
    }

    /// <summary>Gắn Kind = Utc cho toàn bộ cột thời gian của Promotion trước khi gọi Update.</summary>
    private static void NormalizeTimestampsForSave(Promotion promo)
    {
        promo.StartDate = ToUtcKind(promo.StartDate);
        promo.EndDate = ToUtcKind(promo.EndDate);
        if (promo.CreatedAt != default)
        {
            promo.CreatedAt = ToUtcKind(promo.CreatedAt);
        }
    }

    /// <summary>Ghép mô tả thuần với thẻ cấu hình [CONFIG_JSON] chứa allowWithPromotions và discountType.</summary>
    private static string? BuildVoucherDescription(string? rawDescription, string discountType, bool? allowWithPromotions)
    {
        string? cleanDesc = StripMetadataFromDescription(rawDescription);
        bool allowFlag = allowWithPromotions ?? true;
        var configJson = $"[CONFIG_JSON]{{\"allowWithPromotions\":{allowFlag.ToString().ToLowerInvariant()},\"discountType\":\"{discountType}\"}}[/CONFIG_JSON]";
        return string.IsNullOrWhiteSpace(cleanDesc)
            ? configJson
            : $"{cleanDesc}\n{configJson}";
    }

    /// <summary>Xác định kiểu giảm giá (PERCENT hoặc FIXED_AMOUNT) của đợt voucher từ thẻ [CONFIG_JSON] (fallback theo DiscountValue).</summary>
    private static string ResolveVoucherDiscountType(Promotion p)
    {
        if (!string.IsNullOrWhiteSpace(p.Description))
        {
            var match = ConfigJsonRegex.Match(p.Description);
            if (match.Success)
            {
                try
                {
                    using var doc = JsonDocument.Parse(match.Groups[1].Value);
                    if (doc.RootElement.TryGetProperty("discountType", out var prop))
                    {
                        var val = (prop.GetString() ?? string.Empty).Trim().ToUpperInvariant();
                        if (val is "PERCENT" or "FIXED_AMOUNT")
                        {
                            return val;
                        }
                    }
                }
                catch
                {
                    // Fallback về heuristic theo DiscountValue nếu JSON cấu hình lỗi
                }
            }
        }
        return p.DiscountValue <= 100 && p.MaxDiscountAmount.HasValue ? "PERCENT" : "FIXED_AMOUNT";
    }

    /// <summary>Ánh xạ entity Promotion sang DTO PromotionResponse.</summary>
    private static PromotionResponse MapToResponse(Promotion p)
    {
        return new PromotionResponse(
            p.Id,
            p.PromotionCode,
            p.PromotionName,
            p.Type,
            p.DiscountValue,
            p.MinOrderValue,
            p.MaxDiscountAmount,
            p.UsageLimit,
            p.UsedCount,
            ToUtcKind(p.StartDate),
            ToUtcKind(p.EndDate),
            p.IsActive,
            p.Description,
            p.TargetBranches,
            p.BudgetLimit,
            p.TotalDiscountGiven,
            ToUtcKind(p.CreatedAt),
            p.Conditions.Select(c => new PromotionConditionDto(
                c.Id,
                c.ProductId,
                c.Product?.Name,
                c.ProductRole,
                c.MinQty,
                c.DiscountValue,
                c.Note
            )).ToList()
        );
    }

    /// <summary>Ánh xạ entity Promotion (loại VOUCHER) sang DTO VoucherBatchResponse kèm tính trạng thái ACTIVE/PAUSED/EXPIRED/DEPLETED.</summary>
    private static VoucherBatchResponse MapToVoucherBatchResponse(Promotion p)
    {
        var now = DateTime.UtcNow;
        var endUtc = ToUtcKind(p.EndDate);
        string status;
        if (!p.IsActive)
        {
            status = "PAUSED";
        }
        else if (now > endUtc)
        {
            status = "EXPIRED";
        }
        else if (p.UsageLimit.HasValue && p.UsedCount >= p.UsageLimit.Value)
        {
            status = "DEPLETED";
        }
        else
        {
            status = "ACTIVE";
        }

        string discountType = ResolveVoucherDiscountType(p);
        bool allowWithPromotions = ParseAllowWithPromotions(p.Description);

        return new VoucherBatchResponse(
            p.Id,
            p.PromotionCode,
            p.PromotionName,
            discountType,
            p.DiscountValue,
            p.MinOrderValue,
            p.MaxDiscountAmount,
            p.TotalVoucherQuantity > 0 ? p.TotalVoucherQuantity : (p.UsageLimit ?? 0),
            p.UsedCount,
            ToUtcKind(p.StartDate),
            endUtc,
            status,
            p.VoucherPrefix ?? "VC",
            StripMetadataFromDescription(p.Description),
            ToUtcKind(p.CreatedAt),
            allowWithPromotions,
            string.IsNullOrWhiteSpace(p.TargetBranches) ? "ALL" : p.TargetBranches
        );
    }

    /// <summary>Kiểm tra chi nhánh hiện tại có nằm trong phạm vi TargetBranches của chương trình/voucher hay không ("ALL" = toàn hệ thống).</summary>
    internal static bool IsBranchAllowedForPromotion(
        string? targetBranches,
        string? branchId,
        string? branchCode = null,
        string? branchName = null)
    {
        if (string.IsNullOrWhiteSpace(targetBranches)
            || string.Equals(targetBranches.Trim(), "ALL", StringComparison.OrdinalIgnoreCase))
            return true;

        if (string.IsNullOrWhiteSpace(branchId)
            || string.Equals(branchId.Trim(), "ALL", StringComparison.OrdinalIgnoreCase))
            return true;

        var cleanId = branchId.Trim();
        var cleanCode = branchCode?.Trim();
        var cleanName = branchName?.Trim();

        foreach (var rawToken in targetBranches.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (string.Equals(rawToken, "ALL", StringComparison.OrdinalIgnoreCase)
                || string.Equals(rawToken, cleanId, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(cleanCode) && string.Equals(rawToken, cleanCode, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrEmpty(cleanName) && string.Equals(rawToken, cleanName, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Chạy FluentValidation cho request và ném BusinessException (VALIDATION_ERROR) với lỗi đầu tiên nếu không hợp lệ.</summary>
    private static async Task ValidateRequestAsync<TRequest>(
        IValidator<TRequest> validator,
        TRequest request,
        CancellationToken cancellationToken)
    {
        var validationResult = await validator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            throw new BusinessException("VALIDATION_ERROR", validationResult.Errors[0].ErrorMessage);
        }
    }

    /// <summary>Sinh chuỗi mã ngẫu nhiên an toàn mật mã (loại bỏ ký tự dễ nhầm O/0/I/1) cho hậu tố mã voucher.</summary>
    private static string GenerateRandomAlphanumeric(int length)
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        Span<byte> randomBytes = stackalloc byte[length];
        RandomNumberGenerator.Fill(randomBytes);

        var result = new char[length];
        for (int i = 0; i < length; i++)
        {
            result[i] = chars[randomBytes[i] % chars.Length];
        }
        return new string(result);
    }
    #endregion
}
