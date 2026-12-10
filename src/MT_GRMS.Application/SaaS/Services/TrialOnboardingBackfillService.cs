using MT_GRMS.Application.SaaS.Repositories;

namespace MT_GRMS.Application.SaaS.Services;

public sealed class TrialOnboardingBackfillService(ITrialOnboardingBackfillRepository repository) : ITrialOnboardingBackfillService
{
    public Task<TrialBackfillReport> DryRunAsync(CancellationToken cancellationToken = default)
        => RunAsync(applyChanges: false, cancellationToken);

    public Task<TrialBackfillReport> ApplyAsync(CancellationToken cancellationToken = default)
        => RunAsync(applyChanges: true, cancellationToken);

    private async Task<TrialBackfillReport> RunAsync(bool applyChanges, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var snapshot = await repository.LoadSnapshotAsync(cancellationToken);

        int trialCount = 0, paidCount = 0, bothCount = 0, reviewCount = 0, noPlanCount = 0;
        var items = new List<TrialBackfillItem>();

        await repository.ExecuteInTransactionIfNeededAsync(applyChanges, _ =>
        {
            foreach (var tenant in snapshot.Tenants)
            {
                var ownerIds = snapshot.OwnersByTenant.TryGetValue(tenant.Id, out var ids) ? ids : new List<string>();
                var maskedOwners = ownerIds.Select(MaskIdentifier).ToList();

                var hasTrialPlanOrStatus =
                    string.Equals(tenant.CurrentPlan, "TRIAL", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(tenant.SubscriptionStatus, "TRIAL", StringComparison.OrdinalIgnoreCase);
                var trialExpiry = tenant.TrialExpiresAt ?? (hasTrialPlanOrStatus ? tenant.SubscriptionExpiresAt : null);
                var hasReliableTrial = tenant.TrialStartedAt.HasValue || trialExpiry.HasValue;

                var hasPaidTx = snapshot.EarliestPaidByTenant.TryGetValue(tenant.Id, out var earliestPaidTx);
                var hasPaidPlan =
                    string.Equals(tenant.CurrentPlan, "STANDARD", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(tenant.CurrentPlan, "PRO", StringComparison.OrdinalIgnoreCase);
                var hasReliablePaid = tenant.FirstPaidAt.HasValue || hasPaidTx || hasPaidPlan;

                if (hasReliableTrial && hasReliablePaid)
                {
                    bothCount++;
                    var startedAt = tenant.TrialStartedAt ?? trialExpiry!.Value.AddHours(-72);
                    var paidAt = tenant.FirstPaidAt ?? (hasPaidTx ? earliestPaidTx : tenant.CreatedAt);
                    if (applyChanges)
                    {
                        tenant.TrialStartedAt ??= startedAt;
                        tenant.TrialExpiresAt ??= trialExpiry;
                        tenant.FirstPaidAt ??= paidAt;
                        foreach (var ownerId in ownerIds)
                        {
                            if (snapshot.UsersById.TryGetValue(ownerId, out var owner) &&
                                (!owner.TrialConsumedAt.HasValue || owner.TrialConsumedAt > startedAt))
                            {
                                owner.TrialConsumedAt = startedAt;
                            }
                        }
                    }
                    items.Add(new TrialBackfillItem(tenant.Id, "TRIAL_AND_PAID", maskedOwners, "Preserved independent Trial and Paid histories."));
                    continue;
                }

                if (hasReliableTrial)
                {
                    trialCount++;
                    var startedAt = tenant.TrialStartedAt ?? trialExpiry!.Value.AddHours(-72);
                    if (applyChanges)
                    {
                        tenant.TrialStartedAt ??= startedAt;
                        tenant.TrialExpiresAt ??= trialExpiry;
                        foreach (var ownerId in ownerIds)
                        {
                            if (snapshot.UsersById.TryGetValue(ownerId, out var owner) &&
                                (!owner.TrialConsumedAt.HasValue || owner.TrialConsumedAt > startedAt))
                            {
                                owner.TrialConsumedAt = startedAt;
                            }
                        }
                    }
                    items.Add(new TrialBackfillItem(tenant.Id, "TRIAL", maskedOwners, "Backfilled Trial timestamps and owner TrialConsumedAt."));
                    continue;
                }

                if (hasReliablePaid)
                {
                    paidCount++;
                    var paidAt = tenant.FirstPaidAt ?? (hasPaidTx ? earliestPaidTx : tenant.CreatedAt);
                    if (applyChanges)
                    {
                        tenant.FirstPaidAt ??= paidAt;
                    }
                    items.Add(new TrialBackfillItem(tenant.Id, "PAID", maskedOwners, "Backfilled FirstPaidAt without fabricating Trial history."));
                    continue;
                }

                if (string.Equals(tenant.SubscriptionStatus, "NO_PLAN", StringComparison.OrdinalIgnoreCase) &&
                    string.IsNullOrWhiteSpace(tenant.CurrentPlan))
                {
                    noPlanCount++;
                    items.Add(new TrialBackfillItem(tenant.Id, "NO_PLAN", maskedOwners, "Clean NO_PLAN tenant."));
                    continue;
                }

                reviewCount++;
                if (applyChanges)
                {
                    tenant.SubscriptionStatus = "REVIEW_REQUIRED";
                }
                items.Add(new TrialBackfillItem(tenant.Id, "REVIEW_REQUIRED", maskedOwners, "Missing or conflicting Trial/Paid evidence; blocked from automatic Trial eligibility."));
            }

            return Task.CompletedTask;
        }, cancellationToken);

        return new TrialBackfillReport(
            IsDryRun: !applyChanges,
            ExecutedAtUtc: now,
            TotalTenants: snapshot.Tenants.Count,
            TrialBackfilledCount: trialCount,
            PaidBackfilledCount: paidCount,
            BothHistoryCount: bothCount,
            ReviewRequiredCount: reviewCount,
            NoPlanCount: noPlanCount,
            Items: items);
    }

    private static string MaskIdentifier(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "***";
        if (id.Length <= 6) return $"{id[0]}***";
        return $"{id[..4]}***{id[^3..]}";
    }
}
