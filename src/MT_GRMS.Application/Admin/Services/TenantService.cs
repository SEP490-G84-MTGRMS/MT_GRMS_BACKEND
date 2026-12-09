using MT_GRMS.Application.Admin.Validators;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Application.Admin.Dtos;
using MT_GRMS.Application.Admin.Repositories;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Application.Admin.Services;

public class TenantService : ITenantService
{
    private readonly ITenantRepository _tenantRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ISubscriptionPlanRepository? _planRepository;

    public TenantService(
        ITenantRepository tenantRepository,
        IUnitOfWork unitOfWork,
        ISubscriptionPlanRepository? planRepository = null)
    {
        _tenantRepository = tenantRepository;
        _unitOfWork = unitOfWork;
        _planRepository = planRepository;
    }

    public async Task<PagedResult<TenantSummaryResponse>> GetTenantsAsync(TenantFilterRequest filter, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, filter.Page);
        var pageSize = Math.Clamp(filter.PageSize, 1, 100);

        var (items, totalCount) = await _tenantRepository.GetPagedAsync(
            keyword: filter.Keyword,
            status: filter.Status,
            planCode: filter.PlanCode,
            page: page,
            pageSize: pageSize,
            cancellationToken: cancellationToken
        );

        var now = DateTime.UtcNow;
        var dtos = new List<TenantSummaryResponse>();

        foreach (var t in items)
        {
            var owner = t.TenantUsers.FirstOrDefault(tu => tu.Role == "STORE_OWNER" || tu.Role == "TENANT_ADMIN")?.User
                        ?? t.TenantUsers.FirstOrDefault()?.User;

            string ownerName;
            if (owner != null && !string.IsNullOrWhiteSpace(owner.FullName))
            {
                ownerName = owner.FullName;
            }
            else if (owner != null && !string.IsNullOrWhiteSpace(owner.UserName))
            {
                ownerName = owner.UserName;
            }
            else
            {
                ownerName = t.Name;
            }

            var ownerEmail = owner?.Email ?? string.Empty;

            string ownerPhone;
            if (owner != null && !string.IsNullOrWhiteSpace(owner.Phone))
            {
                ownerPhone = owner.Phone;
            }
            else
            {
                ownerPhone = t.Hotline ?? string.Empty;
            }

            var (status, graceDaysRemaining, daysUntilExpiry) = ComputeStatus(t, now);
            var isNoPlan = string.Equals(t.SubscriptionStatus, "NO_PLAN", StringComparison.OrdinalIgnoreCase);

            string planLabel;
            if (isNoPlan)
            {
                planLabel = "Chưa kích hoạt";
            }
            else if (t.SubscriptionPlan != null && !string.IsNullOrWhiteSpace(t.SubscriptionPlan.PlanName))
            {
                planLabel = t.SubscriptionPlan.PlanName;
            }
            else if (!string.IsNullOrWhiteSpace(t.CurrentPlan))
            {
                planLabel = t.CurrentPlan;
            }
            else
            {
                planLabel = "Chưa kích hoạt";
            }

            dtos.Add(new TenantSummaryResponse(
                Id: t.Id,
                Subdomain: t.Subdomain,
                Name: t.Name,
                TaxCode: t.TaxCode,
                City: t.City,
                OwnerName: ownerName,
                OwnerEmail: ownerEmail,
                OwnerPhone: ownerPhone,
                Plan: planLabel,
                BranchCount: t.Branches.Count,
                MaxBranches: t.SubscriptionPlan?.MaxBranches ?? 1,
                StaffCount: t.TenantUsers.Count,
                MaxStaff: t.SubscriptionPlan?.MaxStaff ?? 5,
                ExpiryDate: t.SubscriptionExpiresAt,
                Status: status,
                LockType: t.LockType,
                GraceDaysRemaining: graceDaysRemaining,
                DaysUntilExpiry: daysUntilExpiry
            ));
        }

        return new PagedResult<TenantSummaryResponse>
        {
            Items = dtos,
            TotalItems = totalCount,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<TenantDetailResponse> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        var t = await _tenantRepository.GetByIdWithDetailsAsync(id, cancellationToken);
        if (t == null)
        {
            throw new KeyNotFoundException($"Không tìm thấy khách thuê với mã định danh '{id}'.");
        }

        var now = DateTime.UtcNow;
        var (status, _, _) = ComputeStatus(t, now);
        var isNoPlan = string.Equals(t.SubscriptionStatus, "NO_PLAN", StringComparison.OrdinalIgnoreCase);

        string? currentPlan;
        string planName;
        if (isNoPlan)
        {
            currentPlan = null;
            planName = "Chưa kích hoạt";
        }
        else
        {
            currentPlan = t.CurrentPlan;
            if (t.SubscriptionPlan != null && !string.IsNullOrWhiteSpace(t.SubscriptionPlan.PlanName))
            {
                planName = t.SubscriptionPlan.PlanName;
            }
            else if (string.Equals(t.CurrentPlan, "TRIAL", StringComparison.OrdinalIgnoreCase))
            {
                planName = "Gói Dùng Thử (Trải Nghiệm)";
            }
            else if (string.Equals(t.CurrentPlan, "STANDARD", StringComparison.OrdinalIgnoreCase))
            {
                planName = "Gói Thường (Cửa Hàng Độc Lập)";
            }
            else if (string.Equals(t.CurrentPlan, "PRO", StringComparison.OrdinalIgnoreCase))
            {
                planName = "Gói Pro (Chuỗi Cửa Hàng)";
            }
            else if (!string.IsNullOrWhiteSpace(t.CurrentPlan))
            {
                planName = t.CurrentPlan;
            }
            else
            {
                planName = "Chưa kích hoạt";
            }
        }

        int baseMaxBranches;
        if (t.SubscriptionPlan != null)
        {
            baseMaxBranches = t.SubscriptionPlan.MaxBranches;
        }
        else if (string.Equals(t.CurrentPlan, "PRO", StringComparison.OrdinalIgnoreCase))
        {
            baseMaxBranches = 2;
        }
        else
        {
            baseMaxBranches = 1;
        }
        var maxBranches = baseMaxBranches + t.ExtraBranches;

        return new TenantDetailResponse(
            Id: t.Id,
            Subdomain: t.Subdomain,
            Name: t.Name,
            Code: t.Code,
            TaxCode: t.TaxCode,
            Hotline: t.Hotline,
            Address: t.Address,
            City: t.City,
            Status: status,
            CurrentPlan: currentPlan,
            PlanName: planName,
            SubscriptionExpiresAt: t.SubscriptionExpiresAt,
            GracePeriodExpiresAt: t.GracePeriodExpiresAt,
            LockType: t.LockType,
            LockReason: t.LockReason,
            LockedAt: t.LockedAt,
            LockedBy: t.LockedBy,
            BranchCount: t.Branches.Count,
            MaxBranches: maxBranches,
            StaffCount: t.TenantUsers.Count,
            MaxStaff: t.SubscriptionPlan?.MaxStaff ?? 5,
            Branches: new List<TenantDetailBranchSummaryDto>(),
            CreatedAt: t.CreatedAt,
            UpdatedAt: t.UpdatedAt,
            WalletBalance: t.WalletBalance,
            StaffManagementLocked: Tenant.RequiresStaffManagementAddon(t.CurrentPlan, t.HasStaffManagementAddon),
            CanPurchaseStaffManagementAddon: t.CanPurchaseStaffManagementAddon(now)
        );
    }

    public async Task<TenantDetailResponse> UpdateTenantAsync(string id, UpdateTenantRequest request, CancellationToken cancellationToken = default)
    {
        var tenant = await _tenantRepository.GetByIdAsync(id, cancellationToken);
        if (tenant == null)
        {
            throw new KeyNotFoundException($"Không tìm thấy khách thuê với mã định danh '{id}'.");
        }

        var validation = new UpdateStoreInfoRequestValidator().Validate(request);
        if (!validation.IsValid)
            throw new BusinessException("VALIDATION_ERROR", validation.Errors[0].ErrorMessage);

        tenant.Name = request.Name.Trim();
        tenant.TaxCode = request.TaxCode?.Trim();
        tenant.Hotline = request.Hotline?.Trim();
        tenant.Address = request.Address?.Trim();
        tenant.City = request.City?.Trim();

        _tenantRepository.Update(tenant);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return await GetByIdAsync(id, cancellationToken);
    }

    public async Task LockTenantAsync(string id, LockTenantRequest request, string lockedBy, CancellationToken cancellationToken = default)
    {
        var tenant = await _tenantRepository.GetByIdAsync(id, cancellationToken);
        if (tenant == null)
        {
            throw new KeyNotFoundException($"Không tìm thấy khách thuê với mã định danh '{id}'.");
        }

        var lockType = request.LockType.Trim().ToUpperInvariant();
        if (lockType != "SOFT" && lockType != "HARD")
        {
            throw new ArgumentException("Loại khóa chỉ chấp nhận SOFT (khóa tính năng ghi/chỉ cho đọc) hoặc HARD (khóa hoàn toàn).", nameof(request.LockType));
        }

        tenant.LockType = lockType;
        tenant.LockReason = request.Reason.Trim();
        tenant.LockedAt = DateTime.UtcNow;
        tenant.LockedBy = lockedBy;
        tenant.Status = "LOCKED";

        _tenantRepository.Update(tenant);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    public async Task UnlockTenantAsync(string id, CancellationToken cancellationToken = default)
    {
        var tenant = await _tenantRepository.GetByIdAsync(id, cancellationToken);
        if (tenant == null)
        {
            throw new KeyNotFoundException($"Không tìm thấy khách thuê với mã định danh '{id}'.");
        }

        tenant.LockType = null;
        tenant.LockReason = null;
        tenant.LockedAt = null;
        tenant.LockedBy = null;

        var now = DateTime.UtcNow;
        if (tenant.SubscriptionExpiresAt != null && tenant.SubscriptionExpiresAt <= now)
        {
            if (tenant.GracePeriodExpiresAt != null && tenant.GracePeriodExpiresAt >= now)
            {
                tenant.Status = "GRACE_PERIOD";
            }
            else
            {
                tenant.Status = "EXPIRED";
            }
        }
        else
        {
            tenant.Status = "ACTIVE";
        }

        _tenantRepository.Update(tenant);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    public async Task ExtendGracePeriodAsync(string id, ExtendGraceRequest request, CancellationToken cancellationToken = default)
    {
        if (request.AdditionalDays <= 0)
        {
            throw new ArgumentException("Số ngày gia hạn phải lớn hơn 0.", nameof(request.AdditionalDays));
        }

        var tenant = await _tenantRepository.GetByIdAsync(id, cancellationToken);
        if (tenant == null)
        {
            throw new KeyNotFoundException($"Không tìm thấy khách thuê với mã định danh '{id}'.");
        }

        var now = DateTime.UtcNow;

        if (!string.IsNullOrWhiteSpace(request.PlanCode))
        {
            var requestedCode = request.PlanCode.Trim().ToUpperInvariant();
            SubscriptionPlan? targetPlan = null;
            if (_planRepository != null)
            {
                targetPlan = await _planRepository.GetByCodeAsync(requestedCode, cancellationToken);
                if (targetPlan == null)
                {
                    throw new ArgumentException($"Không tìm thấy gói dịch vụ '{requestedCode}'.", nameof(request.PlanCode));
                }
            }

            var isSamePlan = string.Equals(tenant.CurrentPlan, requestedCode, StringComparison.OrdinalIgnoreCase);
            if (isSamePlan && tenant.SubscriptionExpiresAt != null && tenant.SubscriptionExpiresAt > now)
            {
                tenant.SubscriptionExpiresAt = tenant.SubscriptionExpiresAt.Value.AddDays(request.AdditionalDays);
            }
            else
            {
                tenant.SubscriptionExpiresAt = now.AddDays(request.AdditionalDays);
            }

            tenant.CurrentPlan = targetPlan != null ? targetPlan.PlanCode : requestedCode;
            tenant.SubscriptionStatus = "ACTIVE";
            if (tenant.CurrentPlan == "PRO")
            {
                tenant.HasStaffManagementAddon = true;
            }

            tenant.GracePeriodExpiresAt = null;
            tenant.LockType = null;
            tenant.LockReason = null;
            tenant.LockedAt = null;
            tenant.LockedBy = null;
            tenant.Status = "ACTIVE";
        }
        else
        {
            DateTime baseDate;
            if (tenant.GracePeriodExpiresAt != null && tenant.GracePeriodExpiresAt > now)
            {
                baseDate = tenant.GracePeriodExpiresAt.Value;
            }
            else
            {
                baseDate = now;
            }

            tenant.GracePeriodExpiresAt = baseDate.AddDays(request.AdditionalDays);
            if (tenant.LockType == null)
            {
                tenant.Status = "GRACE_PERIOD";
            }
        }

        _tenantRepository.Update(tenant);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    private static (string Status, int? GraceDaysRemaining, int? DaysUntilExpiry) ComputeStatus(Tenant t, DateTime now)
    {
        int? graceDays = null;
        int? daysUntilExpiry = null;

        if (t.GracePeriodExpiresAt != null && t.GracePeriodExpiresAt > now)
        {
            graceDays = (int)Math.Ceiling((t.GracePeriodExpiresAt.Value - now).TotalDays);
        }

        if (t.SubscriptionExpiresAt != null && t.SubscriptionExpiresAt > now)
        {
            daysUntilExpiry = (int)Math.Ceiling((t.SubscriptionExpiresAt.Value - now).TotalDays);
        }

        if (t.LockType != null || t.Status == "LOCKED")
        {
            return ("LOCKED", graceDays, daysUntilExpiry);
        }

        if (t.Status == "GRACE_PERIOD" || (t.SubscriptionExpiresAt != null && t.SubscriptionExpiresAt <= now && (t.GracePeriodExpiresAt == null || t.GracePeriodExpiresAt >= now)))
        {
            return ("GRACE", graceDays, daysUntilExpiry);
        }

        if (daysUntilExpiry.HasValue && daysUntilExpiry <= 7)
        {
            return ("EXPIRING", graceDays, daysUntilExpiry);
        }

        if (string.Equals(t.Status, "NO_PLAN", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.Status, "PENDING", StringComparison.OrdinalIgnoreCase))
        {
            return ("PENDING", graceDays, daysUntilExpiry);
        }

        return (t.Status, graceDays, daysUntilExpiry);
    }
}
