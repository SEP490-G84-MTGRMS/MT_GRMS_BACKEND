using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Api.Controllers;

public record BranchAddonPurchaseRequest(int ExtraBranches, Guid RequestId);
public record BranchAddonQuote(int ExtraBranches, decimal Subtotal, decimal Vat, decimal Total, DateTime ExpiresAt);

[ApiController]
[Route("api/tenant/branch-addon")]
[Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
public class TenantBranchAddonController(AppDbContext context) : BaseApiController
{
    private const decimal DefaultPricePerBranchMonth = 80000m;
    private string? TenantId => User.FindFirst("tenant_id")?.Value;

    private async Task<(Tenant? Tenant, BranchAddonQuote? Quote)> CreateQuoteAsync(int extraBranches, CancellationToken cancellationToken)
    {
        if (extraBranches < 1 || extraBranches > 100 || string.IsNullOrWhiteSpace(TenantId))
        {
            return (null, null);
        }

        var tenant = await context.Tenants.SingleOrDefaultAsync(t => t.Id == TenantId, cancellationToken);
        if (tenant == null)
        {
            return (null, null);
        }

        if (!tenant.SubscriptionExpiresAt.HasValue || tenant.SubscriptionExpiresAt.Value <= DateTime.UtcNow)
        {
            return (tenant, null);
        }

        if (tenant.SubscriptionStatus != "ACTIVE" || tenant.CurrentPlan != "PRO")
        {
            return (tenant, null);
        }

        var expiry = tenant.SubscriptionExpiresAt.Value;
        var platformSetting = await context.PlatformSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        var pricePerBranchMonth = DefaultPricePerBranchMonth;
        if (platformSetting != null)
        {
            pricePerBranchMonth = platformSetting.BranchAddonPriceMonthly;
        }

        var remainingDays = (decimal)(expiry - DateTime.UtcNow).TotalDays;
        var subtotal = Math.Round(extraBranches * pricePerBranchMonth * remainingDays / 30m, 0, MidpointRounding.AwayFromZero);
        var vat = Math.Round(subtotal * 0.1m, 0, MidpointRounding.AwayFromZero);
        var quote = new BranchAddonQuote(extraBranches, subtotal, vat, subtotal + vat, expiry);

        return (tenant, quote);
    }

    [HttpGet("quote")]
    public async Task<IActionResult> Quote([FromQuery] int extraBranches, CancellationToken cancellationToken)
    {
        var (_, quote) = await CreateQuoteAsync(extraBranches, cancellationToken);
        if (quote == null)
        {
            return BadRequest(ApiResponse<object>.Fail(
                "INVALID_BRANCH_ADDON",
                "Chỉ Gói Pro còn hiệu lực mới được mua thêm chi nhánh."));
        }

        return Ok(ApiResponse<BranchAddonQuote>.Ok(quote));
    }

    [HttpPost("purchase")]
    public async Task<IActionResult> Purchase([FromBody] BranchAddonPurchaseRequest request, CancellationToken cancellationToken)
    {
        if (request.RequestId == Guid.Empty || request.ExtraBranches < 1 || request.ExtraBranches > 100 || string.IsNullOrWhiteSpace(TenantId))
        {
            return BadRequest();
        }

        var code = $"BRA-{request.RequestId:N}";
        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

        var alreadyProcessed = await context.WalletTransactions.AsNoTracking()
            .AnyAsync(x => x.TenantId == TenantId && x.TransactionCode == code && x.Status == "SUCCESS", cancellationToken);
        if (alreadyProcessed)
        {
            return Ok(ApiResponse<object>.Ok(new { alreadyProcessed = true }));
        }

        var (tenant, quote) = await CreateQuoteAsync(request.ExtraBranches, cancellationToken);
        if (tenant == null || quote == null)
        {
            return BadRequest(ApiResponse<object>.Fail("INVALID_BRANCH_ADDON", "Gói Pro không còn hiệu lực."));
        }

        if (tenant.WalletBalance < quote.Total)
        {
            return BadRequest(ApiResponse<object>.Fail("INSUFFICIENT_WALLET_BALANCE", "Số dư ví không đủ."));
        }

        var balanceBefore = tenant.WalletBalance;
        tenant.WalletBalance -= quote.Total;
        tenant.ExtraBranches += request.ExtraBranches;

        context.WalletTransactions.Add(new WalletTransaction
        {
            TenantId = tenant.Id,
            TransactionCode = code,
            Type = "PURCHASE_ADDON",
            Amount = quote.Total,
            BalanceBefore = balanceBefore,
            BalanceAfter = tenant.WalletBalance,
            PaymentMethod = "WALLET",
            Status = "SUCCESS",
            Description = $"Mua thêm {request.ExtraBranches} chi nhánh đến {quote.ExpiresAt:yyyy-MM-dd}"
        });

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Subscription,
            ActionType: "BRANCH_ADDON_PURCHASED",
            TargetEntity: "Tenant",
            TargetId: tenant.Id,
            Description: $"Mua thêm {request.ExtraBranches} chi nhánh ({quote.Total:N0} đ)",
            Scope: AuditScopes.Tenant,
            NewValues: new { addedBranches = request.ExtraBranches, quote.Total, totalExtraBranches = tenant.ExtraBranches }), cancellationToken);

        return Ok(ApiResponse<BranchAddonQuote>.Ok(quote));
    }
}
