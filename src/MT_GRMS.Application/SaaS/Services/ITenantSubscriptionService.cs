using MT_GRMS.Application.Admin.Dtos;

namespace MT_GRMS.Application.SaaS.Services;

public interface ITenantSubscriptionService
{
    Task<TenantSubscriptionService.OperationResult> GetStaffAddonQuoteAsync(
        TenantSubscriptionService.Actor actor,
        CancellationToken cancellationToken);

    Task<TenantSubscriptionService.OperationResult> PurchaseStaffAddonAsync(
        TenantSubscriptionService.Actor actor,
        StaffAddonPurchaseRequest request,
        CancellationToken cancellationToken);

    Task<TenantSubscriptionService.OperationResult> QuoteProUpgradeAsync(
        TenantSubscriptionService.Actor actor,
        PurchaseSubscriptionRequest request,
        CancellationToken cancellationToken);

    Task<TenantSubscriptionService.OperationResult> PurchaseSubscriptionAsync(
        TenantSubscriptionService.Actor actor,
        PurchaseSubscriptionRequest request,
        CancellationToken cancellationToken);

    Task<TenantSubscriptionService.OperationResult> GetSubscriptionOrderHistoryAsync(
        TenantSubscriptionService.Actor actor,
        CancellationToken cancellationToken);
}
