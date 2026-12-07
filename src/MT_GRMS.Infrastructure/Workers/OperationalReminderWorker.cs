using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Application.Reports;
using MT_GRMS.Application.Tax;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;

namespace MT_GRMS.Infrastructure.Workers;

public sealed class OperationalReminderWorker(
    IServiceScopeFactory scopes, IConfiguration settings, ILogger<OperationalReminderWorker> logger,
    TimeProvider? timeProvider = null) : BackgroundService
{
    private const long SchedulerLockId = 0x4D5447524D531019;
    private const int DefaultTaxReminderDaysBefore = 14;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            do
            {
                List<string> candidateTenantIds;
                using (var tenantScope = scopes.CreateScope())
                {
                    var db = tenantScope.ServiceProvider.GetRequiredService<AppDbContext>();
                    candidateTenantIds = await db.Tenants
                        .IgnoreQueryFilters()
                        .AsNoTracking()
                        .Where(t => !t.IsDeleted && t.Status == "ACTIVE")
                        .Select(t => t.Id)
                        .ToListAsync(stoppingToken);
                }

                var configuredTenantIds = settings.GetSection("Notifications:OperatingRules")
                    .GetChildren()
                    .Select(c => c.Key);

                var tenantIds = candidateTenantIds
                    .Concat(configuredTenantIds)
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                foreach (var tenantId in tenantIds)
                {
                    try { await EvaluateAsync(tenantId, stoppingToken); }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        logger.LogError(ex, "Unable to evaluate operational notifications for tenant {TenantId}.", tenantId);
                    }
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful host shutdown
        }
    }

    private async Task EvaluateAsync(string tenantId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var services = scope.ServiceProvider;
        var tenant = services.GetRequiredService<ITenantContext>();
        tenant.SetContext(tenantId, Guid.Empty, null);
        tenant.SetRole(SystemRoles.StoreOwner);
        var db = services.GetRequiredService<AppDbContext>();
        if (!await db.Tenants.IgnoreQueryFilters().AsNoTracking().AnyAsync(item => item.Id == tenantId && !item.IsDeleted && item.Status == "ACTIVE", ct)) return;

        var rules = settings.GetSection($"Notifications:OperatingRules:{tenantId}");
        var outbox = services.GetRequiredService<NotificationOutbox>();
        var zone = HouseholdTaxService.GetVietnamTimeZone();
        var utcNow = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utcNow, zone));
        await services.GetRequiredService<IUnitOfWork>().ExecuteInTransactionAsync(async token =>
        {
            if (db.Database.IsNpgsql() && !await db.Database.SqlQuery<bool>(
                    $"SELECT pg_try_advisory_xact_lock({SchedulerLockId}) AS \"Value\"").SingleAsync(token)) return;

            if (decimal.TryParse(rules["WeeklyRevenueDropPercent"], NumberStyles.Number, CultureInfo.InvariantCulture, out var threshold)
                && threshold is > 0 and <= 100 && outbox.IsEnabled(BusinessNotificationTypes.WeeklyRevenueDrop))
            {
                await QueueRevenueAlertAsync(db, services.GetRequiredService<IStoreOwnerDashboardRepository>(), outbox,
                    tenantId, today, zone, threshold, token);
            }

            var rawTaxDays = rules["TaxReminderDaysBefore"] ?? settings["Notifications:Defaults:TaxReminderDaysBefore"];
            var daysBefore = int.TryParse(rawTaxDays, out var parsedDays)
                ? parsedDays
                : DefaultTaxReminderDaysBefore;

            if (daysBefore is >= 0 and <= 30 && outbox.IsEnabled(BusinessNotificationTypes.TaxFilingReminder))
            {
                await QueueTaxRemindersAsync(db, outbox, tenantId, today, daysBefore, token);
            }

            await db.SaveChangesAsync(token);
        }, ct);
    }

    private static async Task QueueRevenueAlertAsync(AppDbContext db, IStoreOwnerDashboardRepository dashboardRepo, NotificationOutbox outbox,
        string tenantId, DateOnly today, TimeZoneInfo zone, decimal threshold, CancellationToken ct)
    {
        var daysSinceMonday = ((int)today.DayOfWeek + 6) % 7;
        var weekEnd = today.AddDays(-daysSinceMonday);
        var sourceId = new Guid(weekEnd.DayNumber, 0, 0, new byte[8]);
        if (await AlreadyQueuedAsync(db, tenantId, BusinessNotificationTypes.WeeklyRevenueDrop, sourceId, ct)) return;

        DateTime StartUtc(DateOnly date) => TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), zone);
        var start = StartUtc(weekEnd.AddDays(-7));
        var previousNet = await dashboardRepo.GetNetRevenueAsync(null, StartUtc(weekEnd.AddDays(-14)), start, ct);
        if (previousNet <= 0) return;

        var currentNet = Math.Max(0, await dashboardRepo.GetNetRevenueAsync(null, start, StartUtc(weekEnd), ct));
        var decrease = 100m * (previousNet - currentNet) / previousNet;
        if (decrease < threshold) return;

        await outbox.EnqueueAsync(tenantId, sourceId, new BusinessNotification(BusinessNotificationTypes.WeeklyRevenueDrop,
            "Doanh thu tuần giảm qua ngưỡng", $"Doanh thu thuần tuần {weekEnd.AddDays(-7):dd/MM}–{weekEnd.AddDays(-1):dd/MM/yyyy} giảm {decrease:N1}% so với tuần trước.",
            "/store-owner/dashboard#pnl"), ct);
    }

    private static async Task QueueTaxRemindersAsync(AppDbContext db, NotificationOutbox outbox, string tenantId,
        DateOnly today, int daysBefore, CancellationToken ct)
    {
        var years = new[] { today.Year - 1, today.Year };
        var submittedKeys = (await db.TaxPeriodFilings.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.TenantId == tenantId && !row.IsDeleted && years.Contains(row.Year) && row.Status == TaxFilingStatus.Submitted)
            .Select(row => new { row.Year, row.Quarter })
            .ToListAsync(ct))
            .Select(x => (x.Year, x.Quarter))
            .ToHashSet();

        foreach (var year in years)
        {
            var isGroup2 = await IsGroup2TaxpayerAsync(db, tenantId, year, ct);
            int[] applicableQuarters = isGroup2 ? [1, 2, 3, 4] : [0];

            foreach (var quarter in applicableQuarters)
            {
                if (submittedKeys.Contains((year, quarter))) continue;

                var deadline = HouseholdTaxService.GetFilingDeadlineLocal(year, quarter);
                if (deadline < today || deadline > today.AddDays(daysBefore)) continue;

                var sourceId = new Guid(year, (short)quarter, 0, new byte[8]);
                if (await AlreadyQueuedAsync(db, tenantId, BusinessNotificationTypes.TaxFilingReminder, sourceId, ct)) continue;

                var periodText = quarter == 0 ? $"cả năm {year}" : $"quý {quarter}/{year}";
                await outbox.EnqueueAsync(tenantId, sourceId, new BusinessNotification(
                    BusinessNotificationTypes.TaxFilingReminder,
                    "Kỳ kê khai thuế sắp đến hạn",
                    $"Kỳ thuế {periodText} có hạn nộp dự kiến {deadline:dd/MM/yyyy}. Hãy kiểm tra và đánh dấu đã nộp sau khi kê khai.",
                    $"/store-owner/tax?year={year}&quarter={quarter}",
                    TaxFilingPeriod: new TaxPeriodReminderSource(year, quarter)), ct);
            }
        }
    }

    internal static async Task<bool> IsGroup2TaxpayerAsync(
        AppDbContext db,
        string tenantId,
        int year,
        CancellationToken ct)
    {
        var zone = HouseholdTaxService.GetVietnamTimeZone();
        var startVn = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var endVn = new DateTime(year + 1, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var fromUtc = TimeZoneInfo.ConvertTimeToUtc(startVn, zone);
        var toUtc = TimeZoneInfo.ConvertTimeToUtc(endVn, zone);

        var validBranchIds = await db.Branches
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(b => b.TenantId == tenantId && !b.IsDeleted)
            .Select(b => b.Id)
            .ToListAsync(ct);

        var posNet = validBranchIds.Count == 0
            ? 0m
            : await db.Orders
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(o => o.TenantId == tenantId && !o.IsDeleted && validBranchIds.Contains(o.BranchId))
                .WhereBillableForRevenue(fromUtc, toUtc)
                .SumAsync(o => (decimal?)(o.TotalAmount - o.DiscountAmount - o.ReturnedAmount), ct) ?? 0m;

        var offPos = await db.CashbookEntries
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(e => e.TenantId == tenantId &&
                        !e.IsDeleted &&
                        e.OccurredAtUtc >= fromUtc &&
                        e.OccurredAtUtc < toUtc &&
                        e.SourceType == CashbookSourceTypes.Manual &&
                        e.EntryType == CashbookEntryType.Receipt &&
                        e.IsTaxApplicable &&
                        (!e.BranchId.HasValue || validBranchIds.Contains(e.BranchId.Value)) &&
                        !db.CashbookEntries.IgnoreQueryFilters().Any(r =>
                            r.TenantId == tenantId &&
                            !r.IsDeleted &&
                            (r.ReversedEntryId == e.Id || (r.ReversedEntryId == null && r.SourceId == e.Id)) &&
                            (r.SourceType == CashbookSourceTypes.Compensating ||
                             r.SourceType == CashbookSourceTypes.Reversal ||
                             r.SourceType == CashbookSourceTypes.ExpenseReversal)))
            .SumAsync(e => (decimal?)e.Amount, ct) ?? 0m;

        var startYearDate = new DateOnly(year, 1, 1);
        var endYearDate = new DateOnly(year + 1, 1, 1);
        var adjustments = validBranchIds.Count == 0
            ? []
            : await db.EInvoices
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(e => e.TenantId == tenantId &&
                            !e.IsDeleted &&
                            e.Nature == EInvoiceNature.Adjusted &&
                            e.SubmissionStatus == EInvoiceSubmissionStatus.Submitted &&
                            e.OriginalInvoiceId.HasValue &&
                            e.OriginalInvoice != null &&
                            !e.OriginalInvoice.IsDeleted &&
                            e.OriginalInvoice.InvoiceDate >= startYearDate &&
                            e.OriginalInvoice.InvoiceDate < endYearDate &&
                            e.AdjustmentType.HasValue &&
                            validBranchIds.Contains(e.BranchId))
                .Select(e => new { e.AdjustmentType, e.Amount })
                .ToListAsync(ct);

        var adjDelta = adjustments.Sum(a => a.AdjustmentType switch
        {
            EInvoiceAdjustmentType.Increase => a.Amount,
            EInvoiceAdjustmentType.Decrease => -a.Amount,
            _ => 0m
        });

        var annualRevenue = Math.Max(0m, posNet + offPos + adjDelta);
        return annualRevenue > HouseholdTaxService.ExemptionThresholdVnd;
    }

    private static Task<bool> AlreadyQueuedAsync(AppDbContext db, string tenantId, string type, Guid sourceId, CancellationToken ct)
    {
        var key = NotificationOutbox.BuildKey(type, sourceId);
        return db.OutboxMessages.IgnoreQueryFilters().AnyAsync(row => row.TenantId == tenantId && row.IdempotencyKey == key, ct);
    }
}
