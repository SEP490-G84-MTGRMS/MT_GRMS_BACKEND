using System.ComponentModel.DataAnnotations;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.System;

/// <summary>
/// Bảng Notifications: Lưu trữ thông báo In-App cô lập theo Tenant và User nhận.
/// </summary>
public class Notification : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string RecipientUserId { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string Type { get; set; } = string.Empty;

    [Required, MaxLength(255)]
    public string Title { get; set; } = string.Empty;

    [Required, MaxLength(1000)]
    public string Message { get; set; } = string.Empty;

    [MaxLength(500)]
    public string? ActionUrl { get; set; }

    public bool IsRead { get; set; } = false;
    public DateTime? ReadAtUtc { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;
}
