using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Application.Notifications.Dtos;
using MT_GRMS.Application.Tax;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Entities.Identity;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.System;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using MT_GRMS.Infrastructure.Workers;

namespace MT_GRMS.UnitTests;

public class BusinessNotificationWorkerTests
{
    [Fact]
    public async Task RoutesToReceivingBranchAndFallsBackToOwnerWhenBranchHasNoStaff()
    {
        var name = Guid.NewGuid().ToString();
        var dispatcher = new TestDispatcher();
        await using var provider = new ServiceCollection()
            .AddDbContext<AppDbContext>(options => options.UseInMemoryDatabase(name))
            .AddScoped<IUnitOfWork, UnitOfWork>()
            .AddSingleton<INotificationRealtimeDispatcher>(dispatcher)
            .BuildServiceProvider();
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        const string tenant = "tenant-notifications";
        const string otherTenant = "tenant-other";
        var receivingBranch = new Branch { TenantId = tenant, Name = "Receiving", IsActive = true };
        var emptyBranch = new Branch { TenantId = tenant, Name = "Empty", IsActive = true };
        var unrelatedBranch = new Branch { TenantId = tenant, Name = "Other", IsActive = true };
        db.Branches.AddRange(receivingBranch, emptyBranch, unrelatedBranch);
        AddMember("owner", tenant, "STORE_OWNER");
        AddMember("receiver", tenant, "EMPLOYEE", receivingBranch.Id);
        AddMember("other-branch", tenant, "STAFF", unrelatedBranch.Id);
        AddMember("other-tenant", otherTenant, "STAFF", receivingBranch.Id);
        AddMember("inactive", tenant, "STAFF", receivingBranch.Id, active: false);

        var outbox = new NotificationOutbox(new GenericRepository<OutboxMessage>(db));
        await outbox.EnqueueAsync(tenant, Guid.NewGuid(), CreateNotice(receivingBranch.Id), CancellationToken.None);
        await outbox.EnqueueAsync(tenant, Guid.NewGuid(), CreateNotice(emptyBranch.Id), CancellationToken.None);
        await db.SaveChangesAsync();

        using var worker = new BusinessNotificationWorker(
            provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<BusinessNotificationWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            await dispatcher.Delivered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        var notices = await db.Notifications.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        Assert.Equal(2, notices.Count);
        Assert.All(notices, notice => Assert.Equal(tenant, notice.TenantId));
        Assert.Equal("/employee/transfers/example", Assert.Single(notices, notice => notice.RecipientUserId == "receiver").ActionUrl);
        Assert.Equal("/store-owner/transfers/example", Assert.Single(notices, notice => notice.RecipientUserId == "owner").ActionUrl);
        Assert.All(await db.OutboxMessages.IgnoreQueryFilters().AsNoTracking().ToListAsync(),
            message => Assert.Equal("PROCESSED", message.Status));

        void AddMember(string userId, string tenantId, string role, Guid? branchId = null, bool active = true)
        {
            db.Users.Add(new User { Id = userId, UserName = userId, NormalizedEmail = userId });
            db.TenantUsers.Add(new TenantUser { TenantId = tenantId, UserId = userId, Role = role, IsActive = active });
            if (branchId is Guid id)
                db.Employees.Add(new Employee { TenantId = tenantId, BranchId = id, UserId = userId, EmployeeCode = userId });
        }
    }

    private static BusinessNotification CreateNotice(Guid branchId) => new(
        BusinessNotificationTypes.TransferReceiveRequired, "Chờ nhận hàng", "Phiếu điều chuyển",
        "/store-owner/transfers/example", branchId, "/employee/transfers/example", IncludeOwners: false);

    private sealed class TestDispatcher(int expectedCount = 2) : INotificationRealtimeDispatcher
    {
        private int _count;
        public TaskCompletionSource Delivered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task PushToUsersAsync(string tenantId, IEnumerable<string> recipientUserIds,
            IReadOnlyDictionary<string, NotificationDto> userNotifications, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _count) == expectedCount) Delivered.TrySetResult();
            return Task.CompletedTask;
        }
    }
}
