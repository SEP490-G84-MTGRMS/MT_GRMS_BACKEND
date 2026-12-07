using FluentValidation;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Debt.Dtos;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Debt;

/// <summary>
/// Phần 2 của CustomerDebtService: Quản lý hồ sơ khách hàng (danh sách, chi tiết, tạo, sửa, KPI).
/// </summary>
public partial class CustomerDebtService
{
    public async Task<List<CustomerResponse>> GetCustomersAsync(CustomerListQuery query, CancellationToken ct = default)
    {
        var tenantId = _tenantContext.CurrentTenantId;
        var isOwner = IsOwnerCaller();

        string? normalizedTier = null;
        if (!string.IsNullOrWhiteSpace(query.Tier) && !query.Tier.Equals("ALL", StringComparison.OrdinalIgnoreCase))
        {
            normalizedTier = CustomerValidationRules.CanonicalTiers.TryGetValue(query.Tier.Trim(), out var canonical)
                ? canonical
                : query.Tier.Trim();
        }

        string? normalizedDebtStatus = null;
        if (isOwner && !string.IsNullOrWhiteSpace(query.DebtStatus))
        {
            var statusUpper = query.DebtStatus.Trim().ToUpperInvariant();
            normalizedDebtStatus = statusUpper switch
            {
                "ALL" => null,
                "DEBT" => "DEBT",
                "NO_DEBT" => "NO_DEBT",
                _ => throw new BusinessException("INVALID_FILTER", "Trạng thái công nợ lọc không hợp lệ.")
            };
        }

        var customers = await _debtRepo.QueryCustomersAsync(
            tenantId, query.Search, normalizedTier, normalizedDebtStatus, includeDebtOrderSearch: isOwner, ct);

        if (!isOwner)
            return customers.Select(c => CustomerDebtMapper.ToCustomerResponse(c, includeDebt: false)).ToList();

        var debtStats = await _debtRepo.GetDebtOrderStatsAsync(tenantId, customers.Select(c => c.Id).ToList(), ct);
        return customers.Select(c =>
        {
            var stat = debtStats.GetValueOrDefault(c.Id);
            return CustomerDebtMapper.ToCustomerResponse(
                c,
                includeDebt: true,
                debtOrderCount: stat?.OrderCount ?? 0,
                totalDebtPurchased: stat?.TotalDebtPurchased ?? 0m);
        }).ToList();
    }

    public async Task<CustomerResponse> GetCustomerByIdAsync(Guid id, CancellationToken ct = default)
    {
        var tenantId = _tenantContext.CurrentTenantId;
        var customer = await _debtRepo.GetByIdReadOnlyAsync(id, ct);
        if (customer == null || customer.TenantId != tenantId)
            throw new NotFoundException("Khách hàng không tồn tại.");

        if (!IsOwnerCaller())
        {
            return CustomerDebtMapper.ToCustomerResponse(
                customer,
                includeDebt: false,
                invoices: [],
                payments: []);
        }

        var invoices = await _debtRepo.GetRecentDebtInvoicesAsync(tenantId, id, limit: 10, ct);
        var payments = await _debtRepo.GetRecentDebtPaymentsAsync(tenantId, id, limit: 10, ct);
        var stats = await _debtRepo.GetDebtOrderStatsAsync(tenantId, [id], ct);
        var stat = stats.GetValueOrDefault(id);

        return CustomerDebtMapper.ToCustomerResponse(
            customer,
            includeDebt: true,
            invoices: invoices,
            payments: payments,
            debtOrderCount: stat?.OrderCount ?? 0,
            totalDebtPurchased: stat?.TotalDebtPurchased ?? 0m);
    }

    public async Task<CustomerResponse> CreateCustomerAsync(CreateCustomerRequest request, CancellationToken ct = default)
    {
        await _createValidator.ValidateAndThrowAsync(request, ct);

        var tenantId = _tenantContext.CurrentTenantId;
        var isOwner = IsOwnerCaller();
        var requestedTier = request.MembershipTier?.Trim();
        if (!isOwner && !string.IsNullOrWhiteSpace(requestedTier) &&
            !requestedTier.Equals("Standard", StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Chỉ chủ cửa hàng mới có quyền gán hạng thành viên cho khách hàng.");
        }

        var tier = !isOwner || string.IsNullOrWhiteSpace(requestedTier)
            ? "Standard"
            : CustomerValidationRules.CanonicalTiers[requestedTier];

        var phone = request.PhoneNumber.Trim();
        if (await _debtRepo.ExistsByPhoneAsync(tenantId, phone, ct))
            throw new BusinessException("PHONE_EXISTS", "Số điện thoại này đã được sử dụng cho một khách hàng khác.");

        var customer = new Customer
        {
            TenantId = tenantId,
            CustomerCode = "KH" + DateTime.UtcNow.ToString("yyMMddHHmmss") + Random.Shared.Next(10, 99),
            Name = request.FullName.Trim(),
            Phone = phone,
            Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim(),
            Address = string.IsNullOrWhiteSpace(request.Address) ? null : request.Address.Trim(),
            MembershipTier = tier,
            TotalDebt = 0m
        };

        await _debtRepo.AddAsync(customer, ct);
        await _unitOfWork.SaveChangesAsync(ct);
        return CustomerDebtMapper.ToCustomerResponse(customer);
    }

    public async Task<CustomerResponse> UpdateCustomerAsync(Guid id, UpdateCustomerRequest request, CancellationToken ct = default)
    {
        TenantRoleGuard.RequireStoreOwner(_tenantContext, "cập nhật hồ sơ khách hàng");
        await _updateValidator.ValidateAndThrowAsync(request, ct);

        var customer = await _debtRepo.GetByIdForUpdateAsync(_tenantContext.CurrentTenantId, id, ct)
            ?? throw new NotFoundException("Khách hàng không tồn tại.");

        if (request.FullName != null)
            customer.Name = request.FullName.Trim();
        if (request.Email != null)
            customer.Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();
        if (request.Address != null)
            customer.Address = string.IsNullOrWhiteSpace(request.Address) ? null : request.Address.Trim();
        if (!string.IsNullOrWhiteSpace(request.MembershipTier))
            customer.MembershipTier = CustomerValidationRules.CanonicalTiers[request.MembershipTier.Trim()];

        customer.UpdatedAt = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync(ct);
        return CustomerDebtMapper.ToCustomerResponse(customer);
    }

    public Task<CustomerKpiSummaryResponse> GetDebtsSummaryAsync(CancellationToken ct = default)
    {
        TenantRoleGuard.RequireStoreOwner(_tenantContext, "thống kê công nợ khách hàng");
        return _debtRepo.GetKpiSummaryAsync(_tenantContext.CurrentTenantId, ct);
    }

    private bool IsOwnerCaller() =>
        string.Equals((_tenantContext.CurrentRole ?? string.Empty).Trim(), SystemRoles.StoreOwner, StringComparison.OrdinalIgnoreCase);
}
