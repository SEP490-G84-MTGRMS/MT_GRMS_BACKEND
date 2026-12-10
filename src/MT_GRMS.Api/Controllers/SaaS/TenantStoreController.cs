using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Admin.Dtos;
using MT_GRMS.Application.Admin.Services;
using MT_GRMS.Application.Admin.Validators;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Api.Filters;
using MT_GRMS.Application.SaaS.Services;

namespace MT_GRMS.Api.Controllers;

[ApiController]
[Route("api/tenant")]
[Authorize]
public class TenantStoreController : BaseApiController
{
    private static readonly UpdateStoreInfoRequestValidator StoreInfoValidator = new();
    private readonly ITenantService _tenantService;
    private readonly ISubscriptionPlanService _planService;
    private readonly AppDbContext _context;
    private readonly ITenantSubscriptionService _subscriptions;

    public TenantStoreController(
        ITenantService tenantService,
        ISubscriptionPlanService planService,
        AppDbContext context,
        ITenantSubscriptionService subscriptions)
    {
        _tenantService = tenantService;
        _planService = planService;
        _context = context;
        _subscriptions = subscriptions;
    }

    private TenantSubscriptionService.Actor GetSubscriptionActor() => new(
        User.FindFirst("tenant_id")?.Value,
        User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value);

    private async Task<Tenant?> ResolveCurrentTenantAsync(CancellationToken cancellationToken)
    {
        var (tenantId, userId) = GetSubscriptionActor();
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(userId) || tenantId == "DEFAULT") return null;

        var hasMembership = await _context.TenantUsers.AnyAsync(x =>
            x.TenantId == tenantId && x.UserId == userId && x.IsActive, cancellationToken);
        if (!hasMembership) return null;
        return await _context.Tenants.Include(t => t.SubscriptionPlan)
            .FirstOrDefaultAsync(t => t.Id == tenantId, cancellationToken);
    }

    private IActionResult SubscriptionResponse(TenantSubscriptionService.OperationResult result)
    {
        if (result.StatusCode == 200) return Ok(result.Body);
        if (result.StatusCode == 400) return BadRequest(result.Body);
        if (result.StatusCode == 403) return Forbid();
        if (result.StatusCode == 404) return NotFound(result.Body);
        if (result.StatusCode == 409) return Conflict(result.Body);
        return StatusCode(result.StatusCode, result.Body);
    }

    [HttpGet("subscriptions/staff-addon/quote")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<IActionResult> GetStaffAddonQuote(CancellationToken cancellationToken)
    {
        return SubscriptionResponse(await _subscriptions.GetStaffAddonQuoteAsync(GetSubscriptionActor(), cancellationToken));
    }

    [HttpPost("subscriptions/staff-addon/purchase")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<IActionResult> PurchaseStaffAddon(StaffAddonPurchaseRequest request, CancellationToken cancellationToken)
    {
        return SubscriptionResponse(await _subscriptions.PurchaseStaffAddonAsync(GetSubscriptionActor(), request, cancellationToken));
    }

    /// <summary>
    /// Lấy thông tin chi tiết gian hàng và gói cước hiện tại của khách thuê đang đăng nhập
    /// </summary>
    [HttpGet("store-info")]
    public async Task<IActionResult> GetStoreInfo(CancellationToken cancellationToken)
    {
        var tenant = await ResolveCurrentTenantAsync(cancellationToken);
        if (tenant == null)
        {
            return NotFound(ApiResponse<TenantDetailResponse>.Fail("TENANT_NOT_FOUND", "Không tìm thấy thông tin gian hàng trong hệ thống."));
        }

        var detail = await _tenantService.GetByIdAsync(tenant.Id, cancellationToken);
        return Ok(ApiResponse<TenantDetailResponse>.Ok(detail));
    }

    /// <summary>
    /// Cập nhật thông tin gian hàng của khách thuê (Tên chuỗi, MST, Hotline, Địa chỉ, Thành phố)
    /// </summary>
    [HttpPut("store-info")]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public async Task<IActionResult> UpdateStoreInfo([FromBody] UpdateTenantRequest request, CancellationToken cancellationToken)
    {
        var tenant = await ResolveCurrentTenantAsync(cancellationToken);
        if (tenant == null)
        {
            return NotFound(ApiResponse<TenantDetailResponse>.Fail("TENANT_NOT_FOUND", "Không tìm thấy thông tin gian hàng để cập nhật."));
        }

        var validation = StoreInfoValidator.Validate(request);
        if (!validation.IsValid)
        {
            var errors = string.Join(" ", validation.Errors.Select(error => error.ErrorMessage));
            return BadRequest(ApiResponse<TenantDetailResponse>.Fail("VALIDATION_ERROR", errors));
        }

        var updated = await _tenantService.UpdateTenantAsync(tenant.Id, request, cancellationToken);
        return Ok(ApiResponse<TenantDetailResponse>.Ok(updated, "Cập nhật thông tin gian hàng thành công."));
    }

    /// <summary>
    /// Lấy danh sách các gói cước dịch vụ đang kích hoạt để chủ cửa hàng xem, so sánh và đặt mua
    /// </summary>
    [HttpGet("pricing-plans")]
    public async Task<IActionResult> GetPricingPlans(CancellationToken cancellationToken)
    {
        var allPlans = await _planService.GetPlansAsync(new PlanFilterRequest(), cancellationToken);
        var activePlans = allPlans
            .Where(p => string.Equals(p.Status, "ACTIVE", StringComparison.OrdinalIgnoreCase))
            .ToList();

        // Chỉ khởi tạo gói mặc định nếu mã gói đó hoàn toàn chưa tồn tại trong danh mục (không hồi sinh gói đã bị Admin chuyển sang INACTIVE)
        if (!allPlans.Any(p => string.Equals(p.Code, "TRIAL", StringComparison.OrdinalIgnoreCase)))
        {
            activePlans.Insert(0, new PlanSummaryResponse(
                Id: "plan_trial",
                Code: "TRIAL",
                Name: "Gói Dùng Thử (Trải Nghiệm)",
                Description: "Trải nghiệm toàn diện các tính năng cao cấp của MT-GRMS hoàn toàn miễn phí trong 3 ngày.",
                MonthlyPrice: 0m,
                YearlyPrice: 0m,
                Status: "ACTIVE",
                ActiveTenantCount: 0,
                Quotas: new PlanQuotaDto(MaxBranches: 1, MaxEmployees: 5, MaxStorageGb: 5, BackupFrequency: "Daily"),
                Features: new PlanFeatureDto(FefoExpiryAlert: true, MultiUnitConversion: true, VietQrDynamic: true, DebtZaloBook: false, BarcodeScanning: true, FinancialReporting: false),
                CreatedAt: DateTime.UtcNow,
                UpdatedAt: null
            ));
        }

        if (!allPlans.Any(p => string.Equals(p.Code, "STANDARD", StringComparison.OrdinalIgnoreCase)))
        {
            activePlans.Add(new PlanSummaryResponse(
                Id: "plan_standard",
                Code: "STANDARD",
                Name: "Gói Thường (Cửa Hàng Độc Lập)",
                Description: "Dành cho tiệm tạp hóa, siêu thị mini độc lập.",
                MonthlyPrice: 100000m,
                YearlyPrice: 1200000m,
                Status: "ACTIVE",
                ActiveTenantCount: 0,
                Quotas: new PlanQuotaDto(MaxBranches: 1, MaxEmployees: 1, MaxStorageGb: 2, BackupFrequency: "Daily"),
                Features: new PlanFeatureDto(FefoExpiryAlert: true, MultiUnitConversion: true, VietQrDynamic: true, DebtZaloBook: false, BarcodeScanning: true, FinancialReporting: false),
                CreatedAt: DateTime.UtcNow,
                UpdatedAt: null
            ));
        }

        if (!allPlans.Any(p => string.Equals(p.Code, "PRO", StringComparison.OrdinalIgnoreCase)))
        {
            activePlans.Add(new PlanSummaryResponse(
                Id: "plan_pro",
                Code: "PRO",
                Name: "Gói Pro (Chuỗi Cửa Hàng)",
                Description: "Dành cho chuỗi siêu thị bán lẻ, chuyên môn hóa quy trình và điều chuyển kho chuỗi.",
                MonthlyPrice: 250000m,
                YearlyPrice: 3000000m,
                Status: "ACTIVE",
                ActiveTenantCount: 0,
                Quotas: new PlanQuotaDto(MaxBranches: 2, MaxEmployees: 100, MaxStorageGb: 2, BackupFrequency: "Hourly"),
                Features: new PlanFeatureDto(FefoExpiryAlert: true, MultiUnitConversion: true, VietQrDynamic: true, DebtZaloBook: true, BarcodeScanning: true, FinancialReporting: true),
                CreatedAt: DateTime.UtcNow,
                UpdatedAt: null
            ));
        }

        activePlans = activePlans
            .OrderBy(p => string.Equals(p.Code, "TRIAL", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(p => p.MonthlyPrice)
            .ThenBy(p => p.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Ok(ApiResponse<IReadOnlyList<PlanSummaryResponse>>.Ok(activePlans));
    }

    /// <summary>
    /// Đặt mua hoặc nâng cấp / gia hạn gói dịch vụ SaaS cho gian hàng
    /// </summary>
    [HttpPost("subscriptions/pro-quote")]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public async Task<IActionResult> QuoteProUpgrade(PurchaseSubscriptionRequest request, CancellationToken cancellationToken)
    {
        return SubscriptionResponse(await _subscriptions.QuoteProUpgradeAsync(GetSubscriptionActor(), request, cancellationToken));
    }

    [HttpPost("subscriptions/purchase")]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public async Task<IActionResult> PurchaseSubscription([FromBody] PurchaseSubscriptionRequest request, CancellationToken cancellationToken)
    {
        return SubscriptionResponse(await _subscriptions.PurchaseSubscriptionAsync(GetSubscriptionActor(), request, cancellationToken));
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> TrialActivationLocks = new();

    /// <summary>
    /// Kích hoạt gói dùng thử 3 ngày miễn phí cho gian hàng
    /// </summary>
    [HttpPost("subscriptions/trial")]
    [RequireIdempotency(useProblemDetails: true)]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public async Task<IActionResult> ActivateTrialSubscription(CancellationToken cancellationToken)
    {
        var tenantId = User.FindFirst("tenant_id")?.Value;
        var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
            ?? User.FindFirst("sub")?.Value;
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(userId) || tenantId == "DEFAULT")
        {
            return ProblemResult(StatusCodes.Status403Forbidden, "FORBIDDEN", "Không có quyền truy cập", "Phiên đăng nhập không hợp lệ cho gian hàng.");
        }

        var hasMembership = await _context.TenantUsers.AsNoTracking().AnyAsync(x =>
            x.TenantId == tenantId && x.UserId == userId && x.IsActive &&
            (x.Role == MT_GRMS.Domain.Enums.UserRoleNames.StoreOwner || x.Role == "StoreOwner" || x.Role == "ADMIN"),
            cancellationToken);
        if (!hasMembership)
        {
            return ProblemResult(StatusCodes.Status403Forbidden, "FORBIDDEN", "Không có quyền truy cập", "Tài khoản không phải chủ sở hữu đang hoạt động của gian hàng.");
        }

        var lockGate = TrialActivationLocks.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));
        await lockGate.WaitAsync(cancellationToken);
        try
        {
            await using var transaction = _context.Database.IsRelational()
                ? await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken)
                : null;

            var utcNow = DateTime.UtcNow;
            var tenant = await _context.Tenants.Include(t => t.SubscriptionPlan)
                .SingleOrDefaultAsync(t => t.Id == tenantId && !t.IsDeleted, cancellationToken);
            var user = await _context.Users
                .SingleOrDefaultAsync(x => x.Id == userId && !x.IsDeleted, cancellationToken);

            if (tenant == null || user == null || !user.IsEmailVerified)
            {
                return ProblemResult(StatusCodes.Status403Forbidden, "FORBIDDEN", "Không đủ điều kiện xác thực", "Tài khoản chưa xác thực email hoặc gian hàng không tồn tại.");
            }

            if (tenant.TrialStartedAt.HasValue)
            {
                if (tenant.TrialExpiresAt > utcNow)
                    return Ok(ApiResponse<object>.Ok(ToTrialStatus(tenant, user)));
                return ProblemResult(StatusCodes.Status409Conflict, "TRIAL_ALREADY_USED", "Đã hết lượt dùng thử", "Gian hàng đã sử dụng gói dùng thử.");
            }

            if (user.TrialConsumedAt.HasValue)
                return ProblemResult(StatusCodes.Status409Conflict, "TRIAL_ALREADY_USED", "Đã hết lượt dùng thử", "Tài khoản đã sử dụng gói dùng thử.");

            if (tenant.FirstPaidAt.HasValue || !string.Equals(tenant.SubscriptionStatus, "NO_PLAN", StringComparison.OrdinalIgnoreCase))
                return ProblemResult(StatusCodes.Status409Conflict, "TRIAL_NOT_ELIGIBLE", "Không đủ điều kiện dùng thử", "Gian hàng không đủ điều kiện dùng thử.");

            var idempotencyKey = Request?.Headers["Idempotency-Key"].FirstOrDefault() ?? $"trial_{Guid.NewGuid():N}";
            var startedAt = utcNow;
            var expiresAt = startedAt.AddHours(72);

            if (_context.Database.IsRelational())
            {
                var updatedUsers = await _context.Users
                    .Where(u => u.Id == userId && !u.IsDeleted && u.IsEmailVerified && u.TrialConsumedAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.TrialConsumedAt, startedAt), cancellationToken);
                if (updatedUsers != 1)
                {
                    if (transaction != null) await transaction.RollbackAsync(cancellationToken);
                    return ProblemResult(StatusCodes.Status409Conflict, "TRIAL_ALREADY_USED", "Đã hết lượt dùng thử", "Tài khoản đã sử dụng gói dùng thử.");
                }

                var updatedTenants = await _context.Tenants
                    .Where(t => t.Id == tenantId && !t.IsDeleted && t.TrialStartedAt == null && t.FirstPaidAt == null && t.SubscriptionStatus == "NO_PLAN")
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(t => t.TrialStartedAt, startedAt)
                        .SetProperty(t => t.TrialExpiresAt, expiresAt)
                        .SetProperty(t => t.SubscriptionExpiresAt, expiresAt)
                        .SetProperty(t => t.CurrentPlan, "TRIAL")
                        .SetProperty(t => t.SubscriptionStatus, "TRIAL")
                        .SetProperty(t => t.HasStaffManagementAddon, true), cancellationToken);
                if (updatedTenants != 1)
                {
                    if (transaction != null) await transaction.RollbackAsync(cancellationToken);
                    return ProblemResult(StatusCodes.Status409Conflict, "TRIAL_NOT_ELIGIBLE", "Không đủ điều kiện dùng thử", "Gian hàng không đủ điều kiện dùng thử.");
                }

                await _context.Entry(user).ReloadAsync(cancellationToken);
                await _context.Entry(tenant).ReloadAsync(cancellationToken);
            }
            else
            {
                user.TrialConsumedAt = startedAt;
                tenant.TrialStartedAt = startedAt;
                tenant.TrialExpiresAt = expiresAt;
                tenant.SubscriptionExpiresAt = expiresAt;
                tenant.CurrentPlan = "TRIAL";
                tenant.SubscriptionStatus = "TRIAL";
                tenant.HasStaffManagementAddon = true;
            }

            _context.AuditLogs.Add(new MT_GRMS.Domain.Entities.System.AuditLog
            {
                TenantId = tenant.Id,
                ActorId = user.Id,
                ActorName = user.FullName,
                ActorRole = MT_GRMS.Domain.Enums.UserRoleNames.StoreOwner,
                Module = MT_GRMS.Application.Common.Interfaces.AuditModules.Subscription,
                Scope = MT_GRMS.Application.Common.Interfaces.AuditScopes.Platform,
                ActionType = "TRIAL_ACTIVATED",
                TargetEntity = "Tenant",
                TargetId = tenant.Id,
                Description = $"Kích hoạt gói dùng thử 3 ngày cho cửa hàng {tenant.Name}",
                IpAddress = HttpContext?.Connection?.RemoteIpAddress?.ToString(),
                NewValuesJson = System.Text.Json.JsonSerializer.Serialize(new
                {
                    idempotencyKey,
                    trialStartedAt = startedAt,
                    trialExpiresAt = expiresAt
                })
            });

            await _context.SaveChangesAsync(cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return Ok(ApiResponse<object>.Ok(ToTrialStatus(tenant, user), "Kích hoạt dùng thử 3 ngày thành công."));
        }
        finally
        {
            lockGate.Release();
        }
    }

    [HttpGet("subscriptions/trial-status")]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public Task<IActionResult> GetTrialStatus(CancellationToken cancellationToken)
        => BuildSubscriptionAccessStatusAsync(cancellationToken);

    [HttpGet("subscriptions/access-status")]
    [Authorize]
    public Task<IActionResult> GetSubscriptionAccessStatus(CancellationToken cancellationToken)
        => BuildSubscriptionAccessStatusAsync(cancellationToken);

    private async Task<IActionResult> BuildSubscriptionAccessStatusAsync(CancellationToken cancellationToken)
    {
        var tenant = await ResolveCurrentTenantAsync(cancellationToken);
        var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
            ?? User.FindFirst("sub")?.Value;
        if (tenant == null || string.IsNullOrWhiteSpace(userId))
        {
            return ProblemResult(StatusCodes.Status403Forbidden, "FORBIDDEN", "Không có quyền truy cập", "Không xác minh được gian hàng hợp lệ.");
        }
        var user = await _context.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == userId, cancellationToken);
        if (user == null)
        {
            return ProblemResult(StatusCodes.Status403Forbidden, "FORBIDDEN", "Không có quyền truy cập", "Không tìm thấy tài khoản.");
        }
        return Ok(ApiResponse<object>.Ok(ToTrialStatus(tenant, user)));
    }

    private ObjectResult ProblemResult(int statusCode, string code, string title, string detail)
    {
        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Instance = HttpContext?.Request?.Path.Value
        };
        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString("N");
        return new ObjectResult(problem) { StatusCode = statusCode };
    }

    private static object ToTrialStatus(Tenant tenant, MT_GRMS.Domain.Entities.Identity.User user)
    {
        var now = DateTime.UtcNow;
        var hasPaidRecord = tenant.FirstPaidAt.HasValue
            || string.Equals(tenant.SubscriptionStatus, "ACTIVE", StringComparison.OrdinalIgnoreCase);
        var isPaidExpired = hasPaidRecord
            && tenant.SubscriptionExpiresAt.HasValue
            && tenant.SubscriptionExpiresAt.Value <= now;
        var isExplicitExpired = string.Equals(tenant.SubscriptionStatus, "EXPIRED", StringComparison.OrdinalIgnoreCase);

        DateTime? trialExpiry = tenant.TrialExpiresAt;
        if (!trialExpiry.HasValue && string.Equals(tenant.SubscriptionStatus, "TRIAL", StringComparison.OrdinalIgnoreCase))
        {
            trialExpiry = tenant.SubscriptionExpiresAt;
        }

        var isTrialExpired = !hasPaidRecord && trialExpiry.HasValue && trialExpiry.Value <= now;
        var isExpired = isExplicitExpired || isPaidExpired || isTrialExpired;
        var isNoPlan = string.Equals(tenant.SubscriptionStatus, "NO_PLAN", StringComparison.OrdinalIgnoreCase);

        string state;
        if (isExpired)
        {
            state = "EXPIRED";
        }
        else if (hasPaidRecord)
        {
            state = "PAID";
        }
        else if (tenant.TrialStartedAt.HasValue)
        {
            state = "ACTIVE";
        }
        else if (!user.TrialConsumedAt.HasValue && isNoPlan)
        {
            state = "ELIGIBLE";
        }
        else
        {
            state = "REVIEW_REQUIRED";
        }

        var isLocked = state == "EXPIRED" || state == "ELIGIBLE" || state == "REVIEW_REQUIRED";

        string destination;
        if (state == "ACTIVE" || state == "PAID")
        {
            destination = "DASHBOARD";
        }
        else if (state == "ELIGIBLE")
        {
            destination = "CONFIRM";
        }
        else
        {
            destination = "SUBSCRIPTIONS";
        }

        return new
        {
            state,
            planCode = tenant.CurrentPlan,
            subscriptionStatus = tenant.SubscriptionStatus,
            subscriptionExpiresAt = tenant.SubscriptionExpiresAt,
            trialStartedAt = tenant.TrialStartedAt,
            trialExpiresAt = tenant.TrialExpiresAt,
            isExpired,
            isNoPlan,
            isLocked,
            destination
        };
    }

    /// <summary>
    /// Lấy danh sách lịch sử mua hàng, đăng ký và gia hạn các gói dịch vụ của gian hàng
    /// </summary>
    [HttpGet("subscriptions/history")]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public async Task<IActionResult> GetSubscriptionOrderHistory(CancellationToken cancellationToken)
    {
        return SubscriptionResponse(await _subscriptions.GetSubscriptionOrderHistoryAsync(GetSubscriptionActor(), cancellationToken));
    }

}

