using MT_GRMS.Application.Common;
using MT_GRMS.Application.Notifications.Dtos;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.System;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Notifications;

public class NotificationService : INotificationService
{
    private const int MaxTitleLength = 255;
    private const int MaxMessageLength = 1000;

    private readonly INotificationRepository _notificationRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext _tenantContext;

    public NotificationService(
        INotificationRepository notificationRepository,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext)
    {
        _notificationRepository = notificationRepository;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
    }

    public async Task CreateAndPushAsync(
        string tenantId,
        IEnumerable<string> recipientUserIds,
        string type,
        string title,
        string message,
        string? actionUrl = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            return;
        }

        List<string> distinctUsers = recipientUserIds
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Select(u => u.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (distinctUsers.Count == 0)
        {
            return;
        }

        string safeTitle = title.Length > MaxTitleLength ? title[..MaxTitleLength] : title;
        string safeMessage = message.Length > MaxMessageLength ? message[..MaxMessageLength] : message;
        DateTime nowUtc = DateTime.UtcNow;

        List<Notification> entities = distinctUsers.Select(userId => new Notification
        {
            Id = Uuid7.NewGuid(),
            TenantId = tenantId,
            RecipientUserId = userId,
            Type = type,
            Title = safeTitle,
            Message = safeMessage,
            ActionUrl = actionUrl,
            IsRead = false,
            CreatedAt = nowUtc,
        }).ToList();

        try
        {
            await _notificationRepository.AddRangeAsync(entities, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Bỏ qua lỗi ghi thông báo để không ảnh hưởng giao dịch nghiệp vụ chính.
        }
    }

    public async Task NotifyTenantOwnersAsync(
        string tenantId,
        string type,
        string title,
        string message,
        string? actionUrl = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            return;
        }

        try
        {
            IReadOnlyList<string> ownerIds = await _notificationRepository.GetOwnerUserIdsByTenantAsync(
                tenantId,
                cancellationToken);
            if (ownerIds.Count == 0)
            {
                return;
            }

            await CreateAndPushAsync(tenantId, ownerIds, type, title, message, actionUrl, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Bỏ qua lỗi ghi thông báo để không ảnh hưởng giao dịch nghiệp vụ chính.
        }
    }

    public async Task<NotificationListResponse> GetMyNotificationsAsync(
        int limit = 20,
        bool unreadOnly = false,
        CancellationToken cancellationToken = default)
    {
        string? tenantId = _tenantContext.CurrentTenantId;
        string? userId = _tenantContext.CurrentRawUserId;
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(userId))
        {
            return new NotificationListResponse(Array.Empty<NotificationDto>(), 0);
        }

        int safeLimit = Math.Clamp(limit, 1, 100);
        IReadOnlyList<Notification> items = await _notificationRepository.GetByRecipientAsync(
            tenantId,
            userId,
            safeLimit,
            unreadOnly,
            cancellationToken);
        int unreadCount = await _notificationRepository.CountUnreadAsync(tenantId, userId, cancellationToken);

        List<NotificationDto> dtos = items.Select(NotificationDto.FromEntity).ToList();
        return new NotificationListResponse(dtos, unreadCount);
    }

    public async Task<bool> MarkAsReadAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        string? tenantId = _tenantContext.CurrentTenantId;
        string? userId = _tenantContext.CurrentRawUserId;
        Notification? notification = await _notificationRepository.GetByIdIgnoringFilterAsync(id, cancellationToken);

        if (notification == null || notification.IsDeleted)
        {
            throw new NotFoundException($"Không tìm thấy thông báo với ID: {id}");
        }

        if (!string.Equals(notification.TenantId, tenantId, StringComparison.Ordinal) ||
            !string.Equals(notification.RecipientUserId, userId, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("Bạn không có quyền thao tác trên thông báo này.");
        }

        if (!notification.IsRead)
        {
            notification.IsRead = true;
            notification.ReadAtUtc = DateTime.UtcNow;
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return true;
    }

    public async Task<int> MarkAllAsReadAsync(CancellationToken cancellationToken = default)
    {
        string? tenantId = _tenantContext.CurrentTenantId;
        string? userId = _tenantContext.CurrentRawUserId;
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(userId))
        {
            return 0;
        }

        int updated = await _notificationRepository.MarkAllAsReadAsync(
            tenantId,
            userId,
            DateTime.UtcNow,
            cancellationToken);
        if (updated > 0)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return updated;
    }
}
