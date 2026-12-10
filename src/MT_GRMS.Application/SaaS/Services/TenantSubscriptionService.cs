using System.Text.Json;
using MT_GRMS.Application.Admin.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.SaaS.Repositories;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Application.SaaS.Services;

public sealed class TenantSubscriptionService(ITenantSubscriptionRepository repository) : ITenantSubscriptionService
{
    private const decimal StaffAddonMonthlyPrice = 30000m;

    public readonly record struct Actor(string? TenantId, string? UserId);

    public readonly record struct OperationResult(int StatusCode, object? Body);

    private static OperationResult Ok<T>(ApiResponse<T> body) => new(200, body);
    private static OperationResult BadRequest<T>(ApiResponse<T> body) => new(400, body);
    private static OperationResult Forbid() => new(403, null);
    private static OperationResult NotFound<T>(ApiResponse<T> body) => new(404, body);
    private static OperationResult Conflict<T>(ApiResponse<T> body) => new(409, body);

    private Task<Tenant?> FindTenantAsync(Actor actor, CancellationToken cancellationToken, bool requireOwner = false)
    {
        var (tenantId, userId) = actor;
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(userId) || tenantId == "DEFAULT")
            return Task.FromResult<Tenant?>(null);

        return repository.FindTenantForActorAsync(tenantId, userId, requireOwner, cancellationToken);
    }

    public async Task<OperationResult> GetStaffAddonQuoteAsync(Actor actor, CancellationToken cancellationToken)
    {
        var tenant = await FindTenantAsync(actor, cancellationToken, requireOwner: true);
        if (tenant == null)
        {
            return Forbid();
        }

        var now = DateTime.UtcNow;
        if (!tenant.CanPurchaseStaffManagementAddon(now))
        {
            return StaffAddonUnavailable();
        }

        var quote = CreateStaffAddonQuote(tenant.SubscriptionExpiresAt!.Value, now);
        return Ok(ApiResponse<StaffAddonQuote>.Ok(quote));
    }

    public Task<OperationResult> PurchaseStaffAddonAsync(Actor actor, StaffAddonPurchaseRequest request, CancellationToken cancellationToken)
    {
        if (request.RequestId == Guid.Empty || request.Total <= 0 || request.ExpiresAt == default)
            return Task.FromResult(BadRequest(ApiResponse<object>.Fail("INVALID_STAFF_ADDON_PURCHASE", "Yêu cầu mua tiện ích không hợp lệ.")));

        return repository.ExecuteSerializableAsync(async ct =>
        {
            var tenant = await FindTenantAsync(actor, ct, requireOwner: true);
            if (tenant == null) return Forbid();

            var code = $"STAFF-{request.RequestId:N}";
            var alreadyPurchased = await repository.HasSuccessfulTransactionAsync(tenant.Id, code, ct);
            if (alreadyPurchased)
                return Ok(ApiResponse<StaffAddonPurchaseResponse>.Ok(new(tenant.WalletBalance)));

            var now = DateTime.UtcNow;
            if (!tenant.CanPurchaseStaffManagementAddon(now)) return StaffAddonUnavailable();

            var quote = CreateStaffAddonQuote(tenant.SubscriptionExpiresAt!.Value, now);
            if (quote.Total != request.Total || quote.ExpiresAt != request.ExpiresAt)
                return Conflict(ApiResponse<object>.Fail("STAFF_ADDON_QUOTE_CHANGED", "Báo giá đã thay đổi. Vui lòng xem lại báo giá.", 409));
            if (tenant.WalletBalance < quote.Total)
                return BadRequest(ApiResponse<object>.Fail("INSUFFICIENT_WALLET_BALANCE", "Số dư Ví gian hàng không đủ. Vui lòng nạp thêm tiền."));

            var balanceBefore = tenant.WalletBalance;
            tenant.WalletBalance -= quote.Total;
            tenant.HasStaffManagementAddon = true;
            repository.AddWalletTransaction(new WalletTransaction
            {
                TenantId = tenant.Id,
                TransactionCode = code,
                Type = "PURCHASE_ADDON",
                Amount = quote.Total,
                BalanceBefore = balanceBefore,
                BalanceAfter = tenant.WalletBalance,
                PaymentMethod = "WALLET",
                Status = "SUCCESS",
                Description = $"Mua thêm Quản lý nhân viên đến {quote.ExpiresAt:dd/MM/yyyy}",
                CreatedAt = now,
                Metadata = JsonSerializer.Serialize(new PaidPeriod("STAFF", now, quote.ExpiresAt, quote.Total))
            });

            await repository.SaveChangesAsync(ct);
            return Ok(ApiResponse<StaffAddonPurchaseResponse>.Ok(new(tenant.WalletBalance)));
        }, StaffAddonPurchaseConflict, cancellationToken);
    }

    private static StaffAddonQuote CreateStaffAddonQuote(DateTime expiry, DateTime now)
    {
        var days = (decimal)Math.Ceiling((expiry - now).TotalDays);
        var subtotal = StaffAddonMonthlyPrice * days / 30m;
        var vat = Math.Round(subtotal * 0.1m, 0, MidpointRounding.AwayFromZero);
        return new StaffAddonQuote(subtotal, vat, subtotal + vat, expiry);
    }

    private static OperationResult StaffAddonUnavailable() => BadRequest(ApiResponse<object>.Fail(
        "STAFF_ADDON_UNAVAILABLE", "Chỉ Gói Thường còn hiệu lực và chưa có tiện ích Quản lý nhân viên mới có thể mua thêm."));

    private static OperationResult StaffAddonPurchaseConflict() => Conflict(ApiResponse<object>.Fail(
        "STAFF_ADDON_PURCHASE_CONFLICT", "Ví hoặc gói dịch vụ vừa thay đổi. Vui lòng thử xác nhận lại.", 409));

    public Task<OperationResult> QuoteProUpgradeAsync(Actor actor, PurchaseSubscriptionRequest request, CancellationToken cancellationToken)
        => ProcessSubscriptionCoreAsync(actor, request with { PlanCode = "PRO" }, preview: true, cancellationToken);

    public Task<OperationResult> PurchaseSubscriptionAsync(
        Actor actor,
        PurchaseSubscriptionRequest request,
        CancellationToken cancellationToken)
        => repository.ExecuteSerializableAsync(
            ct => ProcessSubscriptionCoreAsync(actor, request, preview: false, ct),
            UpgradeQuoteChanged,
            cancellationToken);

    private static OperationResult UpgradeQuoteChanged() => Conflict(ApiResponse<object>.Fail(
        "SUBSCRIPTION_QUOTE_CHANGED", "Báo giá đã thay đổi. Vui lòng xem lại trước khi thanh toán.", 409));

    private async Task<OperationResult> ProcessSubscriptionCoreAsync(
        Actor actor,
        PurchaseSubscriptionRequest request,
        bool preview,
        CancellationToken cancellationToken)
    {
        var tenant = await FindTenantAsync(actor, cancellationToken);
        if (tenant == null)
        {
            return NotFound(ApiResponse<PurchaseSubscriptionResponse>.Fail("TENANT_NOT_FOUND", "Không tìm thấy thông tin gian hàng trong hệ thống."));
        }

        // 1. Chống trừ tiền trùng khi người dùng bấm thanh toán lại cùng RequestId
        var idempotencyCode = !preview && request.RequestId.HasValue ? $"SUB-{request.RequestId.Value:N}" : null;
        if (idempotencyCode != null)
        {
            var completed = await repository.GetSuccessfulTransactionAsync(tenant.Id, idempotencyCode, cancellationToken);
            if (completed != null && tenant.SubscriptionExpiresAt.HasValue)
            {
                var period = ReadPaidPeriod(completed);
                var expiry = period?.End ?? tenant.SubscriptionExpiresAt.Value;
                var existingDays = (int)Math.Max(0, Math.Ceiling((expiry - DateTime.UtcNow).TotalDays));
                var existingPlanCode = period?.Code ?? tenant.CurrentPlan ?? "STANDARD";
                var existingPlanName = existingPlanCode == "PRO"
                    ? "Gói Pro"
                    : (tenant.SubscriptionPlan?.PlanName ?? tenant.CurrentPlan ?? "Gói dịch vụ");

                var existingResponse = new PurchaseSubscriptionResponse(
                    existingPlanCode,
                    existingPlanName,
                    expiry,
                    existingDays,
                    completed.Amount,
                    completed.PaymentMethod,
                    "Giao dịch đã được xử lý trước đó.");
                return Ok(ApiResponse<PurchaseSubscriptionResponse>.Ok(existingResponse, "Giao dịch đã được xử lý trước đó."));
            }
        }

        // 2. Kiểm tra dữ liệu đầu vào
        var targetCode = (request.PlanCode ?? "").Trim().ToUpperInvariant();
        var currentPlanCode = (tenant.CurrentPlan ?? "").Trim().ToUpperInvariant();

        if (string.IsNullOrWhiteSpace(targetCode))
        {
            return BadRequest(ApiResponse<PurchaseSubscriptionResponse>.Fail("INVALID_PLAN_CODE", "Mã gói dịch vụ không hợp lệ."));
        }

        if (targetCode.Contains("TRIAL")
            || request.Months == 0
            || string.Equals(request.PaymentMethod, "TRIAL", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(ApiResponse<PurchaseSubscriptionResponse>.Fail("TRIAL_ENDPOINT_REQUIRED", "Vui lòng dùng chức năng Bắt đầu dùng thử."));
        }

        if (targetCode == "STANDARD"
            && currentPlanCode == "PRO"
            && !string.Equals(tenant.SubscriptionStatus, "NO_PLAN", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(ApiResponse<PurchaseSubscriptionResponse>.Fail(
                "DOWNGRADE_NOT_ALLOWED",
                "Gian hàng đang sử dụng Gói Pro, không hỗ trợ hạ cấp xuống Gói Thường."));
        }

        var isWalletPayment = string.Equals(request.PaymentMethod, "WALLET", StringComparison.OrdinalIgnoreCase)
            || request.PaymentMethod?.Contains("Ví", StringComparison.OrdinalIgnoreCase) == true;
        if (!isWalletPayment)
        {
            return BadRequest(ApiResponse<PurchaseSubscriptionResponse>.Fail(
                "INVALID_SUBSCRIPTION_PAYMENT", "Vui lòng thanh toán bằng Ví gian hàng."));
        }

        if (request.ExtraBranches < 0)
        {
            return BadRequest(ApiResponse<PurchaseSubscriptionResponse>.Fail(
                "INVALID_PLAN_ADDON", "Số chi nhánh mua thêm không được âm."));
        }

        // 3. Lấy thông tin gói dịch vụ
        var plan = await repository.FindPlanAsync(targetCode, request.PlanCode, cancellationToken);

        if (plan != null && !plan.IsActive)
        {
            return BadRequest(ApiResponse<PurchaseSubscriptionResponse>.Fail(
                "PLAN_INACTIVE", "Gói dịch vụ này hiện đang tạm ngừng mở bán."));
        }

        if (plan == null)
        {
            if (targetCode != "STANDARD" && targetCode != "PRO")
            {
                return BadRequest(ApiResponse<PurchaseSubscriptionResponse>.Fail(
                    "INVALID_PLAN_CODE", "Mã gói dịch vụ không hợp lệ hoặc không tồn tại."));
            }

            plan = CreateDefaultPlan(targetCode);
            if (!preview)
            {
                repository.AddPlan(plan);
            }
        }

        if (plan.PlanCode == "STANDARD" && request.ExtraBranches > 0)
        {
            return BadRequest(ApiResponse<PurchaseSubscriptionResponse>.Fail(
                "INVALID_PLAN_ADDON",
                "Gói Thường cố định 1 chi nhánh và không hỗ trợ mua thêm chi nhánh. Vui lòng nâng cấp lên Gói Pro để mở rộng chuỗi cửa hàng."));
        }

        // 4. Tính giá thẳng theo chu kỳ + tiện ích + VAT 10%
        var now = DateTime.UtcNow;
        var months = request.Months < 0 ? 12 : request.Months;
        var isUpgrade = targetCode == "PRO"
            && currentPlanCode == "STANDARD"
            && tenant.SubscriptionStatus == "ACTIVE"
            && tenant.SubscriptionExpiresAt > now;

        var branchAddonPerMonth = plan.PlanCode == "PRO" ? request.ExtraBranches * 80000m : 0m;
        var staffAddonPerMonth = plan.PlanCode == "STANDARD" && request.HasStaffManagementAddon ? StaffAddonMonthlyPrice : 0m;

        var subtotal = (plan.PriceMonthly + branchAddonPerMonth + staffAddonPerMonth) * months;
        var grandTotal = subtotal + Math.Round(subtotal * 0.1m, 0);

        var bonusMonths = GetBonusMonths(months);
        var totalMonthsAdded = months + bonusMonths;

        // 5. Xác định ngày bắt đầu hạn mới: gia hạn cùng gói còn hạn thì cộng tiếp, còn lại tính từ hôm nay
        var baseDate = now;
        if (tenant.SubscriptionExpiresAt.HasValue
            && tenant.SubscriptionExpiresAt.Value > now
            && currentPlanCode == targetCode
            && tenant.SubscriptionStatus == "ACTIVE")
        {
            baseDate = tenant.SubscriptionExpiresAt.Value;
        }
        var newExpiresAt = baseDate.AddMonths(totalMonthsAdded);

        // Nếu chỉ xem báo giá (/pro-quote) thì trả kết quả luôn không trừ tiền
        if (preview)
        {
            var quote = new ProUpgradeQuote(now, baseDate, newExpiresAt, 0m, 0m, grandTotal, 0m, grandTotal);
            return Ok(ApiResponse<ProUpgradeQuote>.Ok(quote));
        }

        // 6. Kiểm tra và trừ số dư ví
        var balanceBefore = tenant.WalletBalance;
        if (balanceBefore < grandTotal)
        {
            return BadRequest(ApiResponse<PurchaseSubscriptionResponse>.Fail(
                "INSUFFICIENT_WALLET_BALANCE",
                $"Số dư ví không đủ (hiện có {balanceBefore:N0} đ, cần {grandTotal:N0} đ). Vui lòng nạp thêm tiền."));
        }

        tenant.WalletBalance -= grandTotal;

        string txType;
        string txDescription;
        string responseMessage;
        if (isUpgrade)
        {
            txType = "UPGRADE_PLAN";
            txDescription = $"Nâng cấp {plan.PlanName} ({months} tháng)";
            responseMessage = $"Nâng cấp thành công {plan.PlanName} ({totalMonthsAdded} tháng).";
        }
        else
        {
            txType = "PURCHASE_PLAN";
            txDescription = $"Thanh toán gói dịch vụ {plan.PlanName} ({months} tháng)";
            responseMessage = $"Gia hạn thành công {plan.PlanName} thêm {totalMonthsAdded} tháng.";
        }

        repository.AddWalletTransaction(new WalletTransaction
        {
            TenantId = tenant.Id,
            TransactionCode = idempotencyCode ?? $"SUB-{now:yyyyMMdd}-{Guid.NewGuid():N}",
            Type = txType,
            Amount = grandTotal,
            BalanceBefore = balanceBefore,
            BalanceAfter = tenant.WalletBalance,
            Description = txDescription,
            PaymentMethod = "WALLET",
            Status = "SUCCESS",
            CreatedAt = now,
            Metadata = JsonSerializer.Serialize(new PaidPeriod(targetCode, baseDate, newExpiresAt, 0m))
        });

        // 7. Cập nhật trạng thái gói cho gian hàng
        var keepExistingStandardStaffAddon = currentPlanCode == "STANDARD"
            && tenant.HasStaffManagementAddon
            && baseDate > now;

        tenant.CurrentPlan = plan.PlanCode;
        tenant.SubscriptionPlan = plan;
        if (!tenant.FirstPaidAt.HasValue)
        {
            tenant.FirstPaidAt = now;
        }
        tenant.SubscriptionExpiresAt = newExpiresAt;
        tenant.SubscriptionStatus = "ACTIVE";
        tenant.Status = "ACTIVE";

        if (plan.PlanCode == "STANDARD")
        {
            tenant.HasStaffManagementAddon = request.HasStaffManagementAddon || keepExistingStandardStaffAddon;
        }
        else
        {
            tenant.HasStaffManagementAddon = true;
            tenant.ExtraBranches += request.ExtraBranches;
        }

        await repository.SaveChangesAsync(cancellationToken);

        var daysRemaining = (int)Math.Max(0, Math.Ceiling((newExpiresAt - DateTime.UtcNow).TotalDays));
        var response = new PurchaseSubscriptionResponse(
            PlanCode: plan.PlanCode,
            PlanName: plan.PlanName,
            SubscriptionExpiresAt: newExpiresAt,
            DaysRemaining: daysRemaining,
            TotalAmount: grandTotal,
            PaymentMethod: request.PaymentMethod ?? "Wallet",
            Message: responseMessage
        );

        return Ok(ApiResponse<PurchaseSubscriptionResponse>.Ok(response, "Thanh toán và gia hạn gói dịch vụ thành công."));
    }

    private static SubscriptionPlan CreateDefaultPlan(string targetCode)
    {
        if (targetCode == "PRO")
        {
            return new SubscriptionPlan
            {
                Id = "plan_pro",
                PlanCode = "PRO",
                PlanName = "Gói Pro (Chuỗi Cửa Hàng)",
                PriceMonthly = 250000.00m,
                PriceYearly = 3000000.00m,
                MaxBranches = 2,
                MaxStaff = 100,
                EnabledModulesJson = "[\"Catalog\",\"Pos\",\"Inventory\",\"Supplier\",\"Finance\",\"HR\",\"Tax\",\"MultiBranch\"]",
                IsActive = true
            };
        }

        return new SubscriptionPlan
        {
            Id = "plan_standard",
            PlanCode = "STANDARD",
            PlanName = "Gói Thường (Cửa Hàng Độc Lập)",
            PriceMonthly = 100000.00m,
            PriceYearly = 1200000.00m,
            MaxBranches = 1,
            MaxStaff = 1,
            EnabledModulesJson = "[\"Catalog\",\"Pos\",\"Inventory\",\"Finance\"]",
            IsActive = true
        };
    }

    private static int GetBonusMonths(int months)
    {
        if (months >= 24) return 3;
        if (months >= 12) return 1;
        return 0;
    }

    private sealed record PaidPeriod(string Code, DateTime Start, DateTime End, decimal Credit);

    private static PaidPeriod? ReadPaidPeriod(WalletTransaction payment)
    {
        if (string.IsNullOrEmpty(payment.Metadata)) return null;
        try { return JsonSerializer.Deserialize<PaidPeriod>(payment.Metadata); }
        catch (JsonException) { return null; }
    }

    public async Task<OperationResult> GetSubscriptionOrderHistoryAsync(Actor actor, CancellationToken cancellationToken)
    {
        var tenant = await FindTenantAsync(actor, cancellationToken);
        if (tenant == null)
        {
            return NotFound(ApiResponse<IReadOnlyList<SubscriptionOrderHistoryDto>>.Fail("TENANT_NOT_FOUND", "Không tìm thấy thông tin gian hàng trong hệ thống."));
        }

        var list = new List<SubscriptionOrderHistoryDto>();

        // 1. Lấy các giao dịch mua gói / nâng cấp / tiện ích từ WalletTransactions
        var paidOrders = await repository.GetSubscriptionTransactionsAsync(tenant.Id, cancellationToken);

        var latestUpgradeAt = paidOrders
            .FirstOrDefault(w => w.Type == "UPGRADE_PLAN" && w.Status == "SUCCESS")
            ?.CreatedAt;

        foreach (var order in paidOrders)
        {
            var period = ReadPaidPeriod(order);
            var startDate = period != null ? period.Start : order.CreatedAt;
            var endDate = period != null
                ? period.End
                : (tenant.SubscriptionExpiresAt ?? order.CreatedAt.AddYears(1));

            var isReplacedByPro = latestUpgradeAt.HasValue
                && order.Type != "UPGRADE_PLAN"
                && order.CreatedAt < latestUpgradeAt.Value
                && endDate > latestUpgradeAt.Value;

            string statusText;
            if (isReplacedByPro)
            {
                statusText = "Đã chuyển sang Pro";
            }
            else if (endDate >= DateTime.UtcNow)
            {
                statusText = "Đang hiệu lực";
            }
            else
            {
                statusText = "Hết hạn";
            }

            var paymentLabel = order.PaymentMethod == "WALLET" ? "Ví MT-GRMS" : order.PaymentMethod;

            list.Add(new SubscriptionOrderHistoryDto(
                Code: order.TransactionCode,
                PlanName: order.Description.Replace("Thanh toán gói dịch vụ ", ""),
                StartDate: startDate.ToString("dd/MM/yyyy"),
                EndDate: endDate.ToString("dd/MM/yyyy"),
                TotalAmount: order.Amount,
                PaymentMethod: paymentLabel,
                Status: statusText,
                CreatedAt: order.CreatedAt
            ));
        }

        // 2. Chỉ bổ sung bản ghi gói dùng thử nếu tenant thực sự có dấu Trial
        if (tenant.TrialStartedAt.HasValue || string.Equals(tenant.CurrentPlan, "TRIAL", StringComparison.OrdinalIgnoreCase))
        {
            var initPlanName = tenant.SubscriptionPlan?.PlanName ?? "Gói Dùng Thử Trải Nghiệm";
            var initEndDate = tenant.TrialExpiresAt ?? tenant.SubscriptionExpiresAt ?? tenant.CreatedAt.AddHours(72);
            var isInitActive = list.Count == 0 && initEndDate >= DateTime.UtcNow;

            list.Add(new SubscriptionOrderHistoryDto(
                Code: $"SUB-{tenant.CreatedAt:yyyyMMdd}-001",
                PlanName: initPlanName,
                StartDate: (tenant.TrialStartedAt ?? tenant.CreatedAt).ToString("dd/MM/yyyy"),
                EndDate: initEndDate.ToString("dd/MM/yyyy"),
                TotalAmount: 0m,
                PaymentMethod: "Gói hệ thống cấp",
                Status: isInitActive ? "Đang hiệu lực" : "Hết hạn",
                CreatedAt: tenant.TrialStartedAt ?? tenant.CreatedAt
            ));
        }

        return Ok(ApiResponse<IReadOnlyList<SubscriptionOrderHistoryDto>>.Ok(list));
    }
}
