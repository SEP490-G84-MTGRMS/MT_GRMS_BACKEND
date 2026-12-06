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

namespace MT_GRMS.Infrastructure.Workers;

public sealed class OperationalReminderWorker(
    IServiceScopeFactory scopes, IConfiguration settings, ILogger<OperationalReminderWorker> logger,
    TimeProvider? timeProvider = null) : BackgroundService
{
    private const long SchedulerLockId = 0x4D5447524D531019;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            do
            {
                var tenants = settings.GetSection("Notifications:OperatingRules").GetChildren();
                foreach (var rules in tenants)
                {
                    try { await EvaluateAsync(rules, stoppingToken); }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        logger.LogError(ex, "Unable to evaluate operational notifications for tenant {TenantId}.", rules.Key);
                    }
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful host shutdown
        }
    }

    private async Task EvaluateAsync(IConfigurationSection rules, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var services = scope.ServiceProvider;
        var tenant = services.GetRequiredService<ITenantContext>();
        tenant.SetContext(rules.Key, Guid.Empty, null);
        tenant.SetRole(SystemRoles.StoreOwner);
        var db = services.GetRequiredService<AppDbContext>();
        if (!await db.Tenants.AsNoTracking().AnyAsync(item => item.Id == rules.Key && !item.IsDeleted && item.Status == "ACTIVE", ct)) return;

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
                await QueueRevenueAlertAsync(db, services.GetRequiredService<IPnLReportRepository>(), outbox,
                    rules.Key, today, zone, threshold, token);
            }

            if (int.TryParse(rules["TaxReminderDaysBefore"], out var daysBefore) && daysBefore is >= 0 and <= 30
                && outbox.IsEnabled(BusinessNotificationTypes.TaxFilingReminder))
            {
                await QueueTaxRemindersAsync(db, outbox, rules.Key, today, daysBefore, token);
            }

            await db.SaveChangesAsync(token);
        }, ct);
    }

    private static async Task QueueRevenueAlertAsync(AppDbContext db, IPnLReportRepository reports, NotificationOutbox outbox,
        string tenantId, DateOnly today, TimeZoneInfo zone, decimal threshold, CancellationToken ct)
    {
        var daysSinceMonday = ((int)today.DayOfWeek + 6) % 7;
        var weekEnd = today.AddDays(-daysSinceMonday);
        var sourceId = new Guid(weekEnd.DayNumber, 0, 0, new byte[8]);
        if (await AlreadyQueuedAsync(db, tenantId, BusinessNotificationTypes.WeeklyRevenueDrop, sourceId, ct)) return;

        DateTime StartUtc(DateOnly date) => TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), zone);
        var start = StartUtc(weekEnd.AddDays(-7));
        var previous = await reports.GetRevenueAsync(null, StartUtc(weekEnd.AddDays(-14)), start.AddTicks(-1), ct);
        var previousNet = previous.GrossRevenue - previous.Discounts - previous.SalesReturns;
        if (previousNet <= 0) return;

        var current = await reports.GetRevenueAsync(null, start, StartUtc(weekEnd).AddTicks(-1), ct);
        var currentNet = Math.Max(0, current.GrossRevenue - current.Discounts - current.SalesReturns);
        var decrease = 100m * (previousNet - currentNet) / previousNet;
        if (decrease < threshold) return;

        await outbox.EnqueueAsync(tenantId, sourceId, new BusinessNotification(BusinessNotificationTypes.WeeklyRevenueDrop,
            "Doanh thu tuần giảm qua ngưỡng", $"Doanh thu thuần tuần {weekEnd.AddDays(-7):dd/MM}–{weekEnd.AddDays(-1):dd/MM/yyyy} giảm {decrease:N1}% so với tuần trước.",
            FormattableString.Invariant($"/store-owner/finance?tab=pnl&startDate={weekEnd.AddDays(-7):yyyy-MM-dd}&endDate={weekEnd.AddDays(-1):yyyy-MM-dd}")), ct);
    }

    private static async Task QueueTaxRemindersAsync(AppDbContext db, NotificationOutbox outbox, string tenantId,
        DateOnly today, int daysBefore, CancellationToken ct)
    {
        var years = new[] { today.Year - 1, today.Year };
        var submittedKeys = (await db.TaxPeriodFilings.AsNoTracking()
            .Where(row => row.TenantId == tenantId && years.Contains(row.Year) && row.Status == TaxFilingStatus.Submitted)
            .Select(row => new { row.Year, row.Quarter })
            .ToListAsync(ct))
            .Select(x => (x.Year, x.Quarter))
            .ToHashSet();

        foreach (var year in years)
        {
            for (var quarter = 0; quarter <= 4; quarter++)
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

    private static Task<bool> AlreadyQueuedAsync(AppDbContext db, string tenantId, string type, Guid sourceId, CancellationToken ct)
    {
        var key = NotificationOutbox.BuildKey(type, sourceId);
        return db.OutboxMessages.IgnoreQueryFilters().AnyAsync(row => row.TenantId == tenantId && row.IdempotencyKey == key, ct);
    }
}
