using MT_GRMS.Domain.Entities.Identity;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Application.SaaS.Repositories;

public sealed record TrialBackfillSnapshot(
    IReadOnlyList<Tenant> Tenants,
    IReadOnlyDictionary<string, DateTime> EarliestPaidByTenant,
    IReadOnlyDictionary<string, List<string>> OwnersByTenant,
    IReadOnlyDictionary<string, User> UsersById);

public interface ITrialOnboardingBackfillRepository
{
    Task<TrialBackfillSnapshot> LoadSnapshotAsync(CancellationToken cancellationToken = default);

    Task ExecuteInTransactionIfNeededAsync(
        bool applyChanges,
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken = default);
}
