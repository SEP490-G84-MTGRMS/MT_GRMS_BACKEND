using System.ComponentModel.DataAnnotations;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.System;

/// <summary>Deduplicates requests across all modules before the business record exists.</summary>
public class IdempotencyRecord : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid? UserId { get; set; }

    [Required, MaxLength(150)]
    public string Key { get; set; } = string.Empty;

    [Required, MaxLength(200)]
    public string Endpoint { get; set; } = string.Empty;

    [Required, MaxLength(128)]
    public string PayloadHash { get; set; } = string.Empty;

    public string ResponseJson { get; set; } = string.Empty;
    public int StatusCode { get; set; } = 200;

    [Required, MaxLength(30)]
    public string Status { get; set; } = "PENDING";

    public DateTime ExpiresAtUtc { get; set; } = DateTime.UtcNow.AddHours(24);

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;
}
