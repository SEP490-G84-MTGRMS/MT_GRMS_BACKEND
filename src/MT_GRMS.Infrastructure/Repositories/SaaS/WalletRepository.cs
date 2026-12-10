using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.SaaS.Repositories;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public sealed class WalletRepository(AppDbContext context) : IWalletRepository
{
    public Task<Tenant?> FindTenantAsync(string tenantId, CancellationToken cancellationToken = default)
        => context.Tenants.FirstOrDefaultAsync(
            t => tenantId != "" && tenantId != "DEFAULT"
                && (t.Id == tenantId || t.Subdomain == tenantId || t.Code == tenantId),
            cancellationToken);

    public async Task<Tenant?> FindTenantByIdAsync(string tenantId, CancellationToken cancellationToken = default)
        => await context.Tenants.FindAsync(new object[] { tenantId }, cancellationToken);

    public Task<Tenant?> FindTenantByTopupCodeAsync(
        string rawCode,
        string normalizedCode,
        CancellationToken cancellationToken = default)
        => context.Tenants.SingleOrDefaultAsync(
            t => t.Code != "" && (t.Code.ToUpper() == rawCode
                || t.Code.Replace("-", "").Replace("_", "").ToUpper() == normalizedCode),
            cancellationToken);

    public async Task<IReadOnlyList<Tenant>> GetTenantsWithEmptyCodeAsync(CancellationToken cancellationToken = default)
        => await context.Tenants
            .Where(t => t.Code == "")
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Tenant>> GetAllTenantsAsync(CancellationToken cancellationToken = default)
        => await context.Tenants.ToListAsync(cancellationToken);

    public Task<WalletTransaction?> GetLatestSuccessfulTopupSinceAsync(
        string tenantId,
        DateTime sinceUtc,
        CancellationToken cancellationToken = default)
        => context.WalletTransactions.AsNoTracking()
            .Where(t => t.TenantId == tenantId
                && t.Type == "TOPUP"
                && t.Status == "SUCCESS"
                && (t.CompletedAt ?? t.CreatedAt) >= sinceUtc)
            .OrderByDescending(t => t.CompletedAt ?? t.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<WalletTransaction?> GetTopupOrderByCodeAsync(
        string tenantId,
        string orderCode,
        CancellationToken cancellationToken = default)
        => context.WalletTransactions.AsNoTracking()
            .SingleOrDefaultAsync(t => t.TenantId == tenantId
                && t.Type == "TOPUP"
                && t.OrderCode != null
                && t.OrderCode == orderCode, cancellationToken);

    public async Task<IReadOnlyList<WalletTransaction>> GetSuccessfulTransactionsAsync(
        string tenantId,
        string? type = null,
        CancellationToken cancellationToken = default)
    {
        var query = context.WalletTransactions
            .Where(t => t.TenantId == tenantId && t.Status == "SUCCESS");

        if (!string.IsNullOrWhiteSpace(type) && type != "ALL")
        {
            query = query.Where(t => t.Type == type);
        }

        return await query
            .OrderByDescending(t => t.CompletedAt ?? t.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    public Task<WalletTransaction?> FindExistingSepayTopupIgnoringFiltersAsync(
        string reference,
        long? sepayId,
        CancellationToken cancellationToken = default)
        => context.WalletTransactions.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(t => t.Type == "TOPUP"
                && (t.Status == "SUCCESS" || t.Status == "REVIEW")
                && (t.ReferenceCode == reference || (sepayId != null && t.SepayTransactionId == sepayId)),
                cancellationToken);

    public Task<WalletTransaction?> FindTopupOrderForWebhookAsync(
        string rawCode,
        string normalizedCode,
        string transferContent,
        CancellationToken cancellationToken = default)
        => context.WalletTransactions
            .SingleOrDefaultAsync(t => t.Type == "TOPUP" && t.OrderCode != null
                && (t.OrderCode == rawCode || t.OrderCode == normalizedCode || t.TransferContent == transferContent),
                cancellationToken);

    public void AddTransaction(WalletTransaction transaction)
        => context.WalletTransactions.Add(transaction);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default)
        => context.SaveChangesAsync(cancellationToken);

    public Task<T> ExecuteSerializedWebhookAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken = default)
    {
        var strategy = context.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(async () =>
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    if (!context.Database.IsRelational())
                    {
                        return await action(cancellationToken);
                    }

                    // Serialize webhook decisions across API instances. Other wallet writers
                    // are protected by the concurrency token on Tenant.WalletBalance.
                    context.ChangeTracker.Clear();
                    await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
                    await context.Database.ExecuteSqlRawAsync(
                        "SELECT pg_advisory_xact_lock(164711, 1)", cancellationToken);
                    var result = await action(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return result;
                }
                catch (DbUpdateConcurrencyException) when (attempt < 2 && context.Database.IsRelational())
                {
                    // Retry the entire operation with the newly committed balance.
                }
            }
        });
    }
}
