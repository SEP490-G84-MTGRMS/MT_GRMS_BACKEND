using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.SaaS.Repositories;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public sealed class TrialOnboardingBackfillRepository(AppDbContext db) : ITrialOnboardingBackfillRepository
{
    public async Task<TrialBackfillSnapshot> LoadSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var tenants = await db.Tenants
            .IgnoreQueryFilters()
            .OrderBy(t => t.CreatedAt)
            .ThenBy(t => t.Id)
            .ToListAsync(cancellationToken);

        var paidByTenant = await db.WalletTransactions
            .IgnoreQueryFilters()
            .Where(w => w.Type == "PURCHASE_PLAN" && w.Status == "SUCCESS" && !w.IsDeleted)
            .GroupBy(w => w.TenantId)
            .Select(g => new { TenantId = g.Key, EarliestPaidAt = g.Min(x => x.CreatedAt) })
            .ToDictionaryAsync(x => x.TenantId, x => x.EarliestPaidAt, cancellationToken);

        var ownerLinks = await db.TenantUsers
            .IgnoreQueryFilters()
            .Where(tu => tu.IsActive &&
                         (tu.Role == UserRoleNames.StoreOwner || tu.Role == "StoreOwner"))
            .ToListAsync(cancellationToken);

        var ownersByTenant = ownerLinks
            .GroupBy(x => x.TenantId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.UserId).Distinct().OrderBy(id => id).ToList());

        var allOwnerIds = ownerLinks.Select(x => x.UserId).Distinct().ToList();
        var usersById = await db.Users
            .IgnoreQueryFilters()
            .Where(u => allOwnerIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, cancellationToken);

        return new TrialBackfillSnapshot(tenants, paidByTenant, ownersByTenant, usersById);
    }

    public async Task ExecuteInTransactionIfNeededAsync(
        bool applyChanges,
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = applyChanges && db.Database.IsRelational() && db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;

        await action(cancellationToken);

        if (applyChanges)
        {
            await db.SaveChangesAsync(cancellationToken);
            if (transaction != null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
    }
}
