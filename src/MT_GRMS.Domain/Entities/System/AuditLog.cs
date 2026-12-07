using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Identity;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Domain.Entities.System;

/// <summary>
/// Bảng AuditLogs (Nhật ký kiểm toán thao tác hệ thống)
/// </summary>
public class AuditLog : IAuditableEntity, ISoftDeletable
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [MaxLength(50)]
    public string? TenantId { get; set; }

    public Guid? BranchId { get; set; }

    [MaxLength(50)]
    public string? ActorId { get; set; }

    [MaxLength(150)]
    public string? ActorName { get; set; }

    [MaxLength(50)]
    public string? ActorRole { get; set; }

    [Required, MaxLength(50)]
    public string Module { get; set; } = "SYSTEM";

    [Required, MaxLength(20)]
    public string Scope { get; set; } = "TENANT";

    [Required, MaxLength(100)]
    public string ActionType { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string TargetEntity { get; set; } = string.Empty;

    [MaxLength(100)]
    public string? TargetId { get; set; }

    [MaxLength(500)]
    public string? Description { get; set; }

    public string? OldValuesJson { get; set; }
    public string? NewValuesJson { get; set; }

    [MaxLength(100)]
    public string? IpAddress { get; set; }

    [MaxLength(500)]
    public string? UserAgent { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigations
    [ForeignKey(nameof(TenantId))]
    public Tenant? Tenant { get; set; }

    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    [ForeignKey(nameof(ActorId))]
    public User? Actor { get; set; }
}
