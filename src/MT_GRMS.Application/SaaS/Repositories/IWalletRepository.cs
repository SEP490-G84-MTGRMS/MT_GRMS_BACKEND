using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Application.SaaS.Repositories;

public interface IWalletRepository
{
    Task<Tenant?> FindTenantAsync(string tenantId, CancellationToken cancellationToken = default);
    Task<Tenant?> FindTenantByIdAsync(string tenantId, CancellationToken cancellationToken = default);
    Task<Tenant?> FindTenantByTopupCodeAsync(string rawCode, string normalizedCode, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Tenant>> GetTenantsWithEmptyCodeAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Tenant>> GetAllTenantsAsync(CancellationToken cancellationToken = default);

    Task<WalletTransaction?> GetLatestSuccessfulTopupSinceAsync(
        string tenantId,
        DateTime sinceUtc,
        CancellationToken cancellationToken = default);

    Task<WalletTransaction?> GetTopupOrderByCodeAsync(
        string tenantId,
        string orderCode,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WalletTransaction>> GetSuccessfulTransactionsAsync(
        string tenantId,
        string? type = null,
        CancellationToken cancellationToken = default);

    Task<WalletTransaction?> FindExistingSepayTopupIgnoringFiltersAsync(
        string reference,
        long? sepayId,
        CancellationToken cancellationToken = default);

    Task<WalletTransaction?> FindTopupOrderForWebhookAsync(
        string rawCode,
        string normalizedCode,
        string transferContent,
        CancellationToken cancellationToken = default);

    void AddTransaction(WalletTransaction transaction);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);

    Task<T> ExecuteSerializedWebhookAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken = default);
}
