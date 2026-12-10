using System.Data;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.SaaS.Repositories;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Infrastructure.Persistence;
using Npgsql;

namespace MT_GRMS.Infrastructure.Repositories;

public sealed class TenantSubscriptionRepository(AppDbContext context) : ITenantSubscriptionRepository
{
    public async Task<Tenant?> FindTenantForActorAsync(
        string tenantId,
        string userId,
        bool requireOwner,
        CancellationToken cancellationToken = default)
    {
        var hasMembership = await context.TenantUsers.AnyAsync(x =>
            x.TenantId == tenantId && x.UserId == userId && x.IsActive &&
            (!requireOwner || x.Role == SystemRoles.StoreOwner || x.Role == "StoreOwner"), cancellationToken);

        if (!hasMembership)
        {
            return null;
        }

        return await context.Tenants
            .Include(t => t.SubscriptionPlan)
            .FirstOrDefaultAsync(t => t.Id == tenantId, cancellationToken);
    }

    public Task<bool> HasSuccessfulTransactionAsync(
        string tenantId,
        string transactionCode,
        CancellationToken cancellationToken = default)
        => context.WalletTransactions.AsNoTracking().AnyAsync(
            x => x.TenantId == tenantId && x.TransactionCode == transactionCode && x.Status == "SUCCESS",
            cancellationToken);

    public Task<WalletTransaction?> GetSuccessfulTransactionAsync(
        string tenantId,
        string transactionCode,
        CancellationToken cancellationToken = default)
        => context.WalletTransactions.AsNoTracking().SingleOrDefaultAsync(
            tx => tx.TenantId == tenantId && tx.TransactionCode == transactionCode && tx.Status == "SUCCESS",
            cancellationToken);

    public Task<SubscriptionPlan?> FindPlanAsync(
        string targetCode,
        string? rawPlanCode,
        CancellationToken cancellationToken = default)
        => context.SubscriptionPlans.FirstOrDefaultAsync(
            p => (p.PlanCode == targetCode || p.Id == rawPlanCode) && !p.IsDeleted,
            cancellationToken);

    public async Task<IReadOnlyList<WalletTransaction>> GetSubscriptionTransactionsAsync(
        string tenantId,
        CancellationToken cancellationToken = default)
        => await context.WalletTransactions
            .Where(w => w.TenantId == tenantId
                && (w.Type == "PURCHASE_PLAN" || w.Type == "UPGRADE_PLAN" || w.Type == "PURCHASE_ADDON"))
            .OrderByDescending(w => w.CreatedAt)
            .ThenByDescending(w => w.TransactionCode)
            .ToListAsync(cancellationToken);

    public void AddPlan(SubscriptionPlan plan)
        => context.SubscriptionPlans.Add(plan);

    public void AddWalletTransaction(WalletTransaction transaction)
        => context.WalletTransactions.Add(transaction);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default)
        => context.SaveChangesAsync(cancellationToken);

    public async Task<T> ExecuteSerializableAsync<T>(
        Func<CancellationToken, Task<T>> action,
        Func<T> onConcurrencyConflict,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var transaction = context.Database.IsRelational()
                ? await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
                : null;

            var result = await action(cancellationToken);

            if (transaction != null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            return result;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.SerializationFailure)
        {
            return onConcurrencyConflict();
        }
        catch (DbUpdateConcurrencyException)
        {
            return onConcurrencyConflict();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.UniqueViolation })
        {
            return onConcurrencyConflict();
        }
    }
}
