using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Application.SaaS.Repositories;

public interface ITenantSubscriptionRepository
{
    Task<Tenant?> FindTenantForActorAsync(
        string tenantId,
        string userId,
        bool requireOwner,
        CancellationToken cancellationToken = default);

    Task<bool> HasSuccessfulTransactionAsync(
        string tenantId,
        string transactionCode,
        CancellationToken cancellationToken = default);

    Task<WalletTransaction?> GetSuccessfulTransactionAsync(
        string tenantId,
        string transactionCode,
        CancellationToken cancellationToken = default);

    Task<SubscriptionPlan?> FindPlanAsync(
        string targetCode,
        string? rawPlanCode,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WalletTransaction>> GetSubscriptionTransactionsAsync(
        string tenantId,
        CancellationToken cancellationToken = default);

    void AddPlan(SubscriptionPlan plan);
    void AddWalletTransaction(WalletTransaction transaction);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);

    Task<T> ExecuteSerializableAsync<T>(
        Func<CancellationToken, Task<T>> action,
        Func<T> onConcurrencyConflict,
        CancellationToken cancellationToken = default);
}
