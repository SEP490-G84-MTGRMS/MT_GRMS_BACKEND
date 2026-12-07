using Moq;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Application.Notifications.Dtos;
using MT_GRMS.Domain.Entities.System;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.UnitTests;

public class NotificationServiceTests
{
    private readonly Mock<INotificationRepository> _repositoryMock = new();
    private readonly Mock<IUnitOfWork> _unitOfWorkMock = new();
    private readonly Mock<ITenantContext> _tenantContextMock = new();

    private NotificationService CreateService()
    {
        return new NotificationService(
            _repositoryMock.Object,
            _unitOfWorkMock.Object,
            _tenantContextMock.Object);
    }

    [Fact]
    public async Task CreateAndPushAsync_DeduplicatesRecipients_TruncatesFields_AndSavesWithoutSignalR()
    {
        List<Notification> captured = new();
        _repositoryMock
            .Setup(r => r.AddRangeAsync(It.IsAny<IEnumerable<Notification>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<Notification>, CancellationToken>((items, _) => captured.AddRange(items))
            .Returns(Task.CompletedTask);

        NotificationService service = CreateService();
        string longTitle = new('A', 300);
        string longMessage = new('B', 1200);

        await service.CreateAndPushAsync(
            "tenant-1",
            new[] { "user-1", " user-1 ", "", "user-2" },
            NotificationTypes.ScheduleSwapped,
            longTitle,
            longMessage,
            NotificationRoutes.EmployeeAttendance);

        Assert.Equal(2, captured.Count);
        Assert.All(captured, item =>
        {
            Assert.NotEqual(Guid.Empty, item.Id);
            Assert.Equal("tenant-1", item.TenantId);
            Assert.Equal(255, item.Title.Length);
            Assert.Equal(1000, item.Message.Length);
            Assert.False(item.IsRead);
            Assert.Equal(NotificationRoutes.EmployeeAttendance, item.ActionUrl);
        });
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateAndPushAsync_WhenPersistenceFails_SwallowsException()
    {
        _repositoryMock
            .Setup(r => r.AddRangeAsync(It.IsAny<IEnumerable<Notification>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("DB unavailable"));

        NotificationService service = CreateService();

        Exception? ex = await Record.ExceptionAsync(() => service.CreateAndPushAsync(
            "tenant-1",
            new[] { "user-1" },
            NotificationTypes.PayslipPaid,
            "Title",
            "Message"));

        Assert.Null(ex);
    }

    [Fact]
    public async Task GetMyNotificationsAsync_ClampsLimitAndPassesUnreadOnly()
    {
        _tenantContextMock.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");
        _tenantContextMock.SetupGet(t => t.CurrentRawUserId).Returns("user-1");

        Notification entity = new()
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-1",
            RecipientUserId = "user-1",
            Type = NotificationTypes.RequestSubmitted,
            Title = "Đơn mới",
            Message = "Nội dung",
            IsRead = false,
            CreatedAt = DateTime.UtcNow,
        };

        _repositoryMock
            .Setup(r => r.GetByRecipientAsync("tenant-1", "user-1", 100, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Notification> { entity });
        _repositoryMock
            .Setup(r => r.CountUnreadAsync("tenant-1", "user-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        NotificationService service = CreateService();
        NotificationListResponse result = await service.GetMyNotificationsAsync(limit: 500, unreadOnly: true);

        Assert.Single(result.Items);
        Assert.Equal(1, result.UnreadCount);
        _repositoryMock.Verify(
            r => r.GetByRecipientAsync("tenant-1", "user-1", 100, true, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task MarkAsReadAsync_WhenOwnedByDifferentUser_ThrowsUnauthorizedAccessException()
    {
        Guid id = Guid.NewGuid();
        _tenantContextMock.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");
        _tenantContextMock.SetupGet(t => t.CurrentRawUserId).Returns("user-1");

        _repositoryMock
            .Setup(r => r.GetByIdIgnoringFilterAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Notification
            {
                Id = id,
                TenantId = "tenant-1",
                RecipientUserId = "user-2",
                IsDeleted = false,
            });

        NotificationService service = CreateService();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.MarkAsReadAsync(id));
    }

    [Fact]
    public async Task MarkAsReadAsync_WhenNotFound_ThrowsNotFoundException()
    {
        Guid id = Guid.NewGuid();
        _tenantContextMock.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");
        _tenantContextMock.SetupGet(t => t.CurrentRawUserId).Returns("user-1");

        _repositoryMock
            .Setup(r => r.GetByIdIgnoringFilterAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Notification?)null);

        NotificationService service = CreateService();

        await Assert.ThrowsAsync<NotFoundException>(() => service.MarkAsReadAsync(id));
    }
}
