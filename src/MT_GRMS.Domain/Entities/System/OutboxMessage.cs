using System.ComponentModel.DataAnnotations;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.System;

/// <summary>
/// Outbox event để BackgroundService xử lý sau khi transaction commit.
/// </summary>
public class OutboxMessage : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string Type { get; set; } = string.Empty;

    [Required]
    public string PayloadJson { get; set; } = "{}";

    [Required, MaxLength(120)]
    public string IdempotencyKey { get; set; } = string.Empty;

    /// <summary>PENDING | PROCESSING | PROCESSED | FAILED | DEAD</summary>
    [Required, MaxLength(30)]
    public string Status { get; set; } = "PENDING";

    public int AttemptCount { get; set; }
    public DateTime? NextAttemptAtUtc { get; set; }
    public DateTime? ProcessedAtUtc { get; set; }
    public DateTime? LockedUntilUtc { get; set; }

    [MaxLength(100)]
    public string? LockedBy { get; set; }

    [MaxLength(2000)]
    public string? LastError { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;
}
