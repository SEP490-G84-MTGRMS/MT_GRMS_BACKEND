using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Application.Reports;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Entities.System;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using MT_GRMS.Infrastructure.Workers;

namespace MT_GRMS.UnitTests;

public class OperationalReminderTests
{
    private const string TenantId = "tenant-rules";

    [Fact]
    public async Task QueuesDebtAlertOnlyWhenDebtCrossesTenantThreshold()
    {
        var settings = CreateSettings();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var outbox = new NotificationOutbox(new GenericRepository<OutboxMessage>(db), settings);
        var customer = new Customer { TenantId = TenantId, CustomerCode = "KH01", TotalDebt = 110m };
        await outbox.EnqueueDebtThresholdAsync(customer, Guid.NewGuid(), 20m, CancellationToken.None);
        customer.TotalDebt = 120m;
        await outbox.EnqueueDebtThresholdAsync(customer, Guid.NewGuid(), 10m, CancellationToken.None);
        customer.TenantId = "unconfigured";
        await outbox.EnqueueDebtThresholdAsync(customer, Guid.NewGuid(), 30m, CancellationToken.None);
        await db.SaveChangesAsync();

        var message = await db.OutboxMessages.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(TenantId, message.TenantId);
        var payload = JsonSerializer.Deserialize<BusinessNotification>(message.PayloadJson);
        Assert.Equal(BusinessNotificationTypes.CustomerDebtLimitExceeded, payload?.Type);
    }

    [Fact]
    public async Task QueuesWeeklyDropAndUnsubmittedQuarterReminderOncePerPeriod()
    {
        var settings = CreateSettings();
        var databaseName = Guid.NewGuid().ToString();
        await using var services = new ServiceCollection()
            .AddDbContext<AppDbContext>(options => options.UseInMemoryDatabase(databaseName))
            .AddScoped<ITenantContext, TenantContext>()
            .AddScoped<IUnitOfWork, UnitOfWork>()
            .AddScoped<IRepository<OutboxMessage>, GenericRepository<OutboxMessage>>()
            .AddScoped<IPnLReportRepository, PnLReportRepository>()
            .AddScoped<NotificationOutbox>()
            .AddSingleton<IConfiguration>(settings)
            .BuildServiceProvider();
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Tenants.Add(new Tenant { Id = TenantId, Status = "ACTIVE" });
        // Q1, Q2, Q4 đã nộp -> chỉ còn Q3 chưa nộp sát hạn 02/11/2026 (vì 31/10 là T7)
        db.TaxPeriodFilings.AddRange(
            new TaxPeriodFiling { TenantId = TenantId, Year = 2026, Quarter = 1, Status = TaxFilingStatus.Submitted },
            new TaxPeriodFiling { TenantId = TenantId, Year = 2026, Quarter = 2, Status = TaxFilingStatus.Submitted },
            new TaxPeriodFiling { TenantId = TenantId, Year = 2026, Quarter = 4, Status = TaxFilingStatus.Submitted });
        db.Orders.AddRange(
            new Order { TenantId = TenantId, Status = "Completed", PaymentStatus = "PAID", TotalAmount = 100m, CreatedAt = new DateTime(2026, 10, 7, 8, 0, 0, DateTimeKind.Utc) },
            new Order { TenantId = TenantId, Status = "Completed", PaymentStatus = "PAID", TotalAmount = 80m, CreatedAt = new DateTime(2026, 10, 14, 8, 0, 0, DateTimeKind.Utc) });
        await db.SaveChangesAsync();

        await RunWorkerAsync();
        await RunWorkerAsync();
        var messages = await db.OutboxMessages.IgnoreQueryFilters().ToListAsync();
        var payloads = messages.Select(message => JsonSerializer.Deserialize<BusinessNotification>(message.PayloadJson)!).ToList();
        Assert.Equal(2, payloads.Count);
        var reminder = Assert.Single(payloads, item => item.Type == BusinessNotificationTypes.TaxFilingReminder);
        Assert.Equal(new TaxPeriodReminderSource(2026, 3), reminder.TaxFilingPeriod);
        Assert.Single(payloads, item => item.Type == BusinessNotificationTypes.WeeklyRevenueDrop);

        async Task RunWorkerAsync()
        {
            using var worker = new OperationalReminderWorker(services.GetRequiredService<IServiceScopeFactory>(), settings,
                NullLogger<OperationalReminderWorker>.Instance, new FixedClock());
            await worker.StartAsync(CancellationToken.None);
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private static IConfiguration CreateSettings() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        [$"Notifications:OperatingRules:{TenantId}:CustomerDebtLimit"] = "100",
        [$"Notifications:OperatingRules:{TenantId}:WeeklyRevenueDropPercent"] = "15",
        [$"Notifications:OperatingRules:{TenantId}:TaxReminderDaysBefore"] = "14"
    }).Build();

    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _now;
        public FixedClock() : this(new DateTimeOffset(2026, 10, 20, 8, 0, 0, TimeSpan.Zero)) { }
        public FixedClock(DateTimeOffset now) => _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
    }
}
