using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Inventory;

/// <summary>Append-only audit trail for every transfer state transition.</summary>
public sealed class TransferStatusHistory : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid TransferId { get; set; }
    public TransferStatus? FromStatus { get; set; }
    public TransferStatus ToStatus { get; set; }
    public Guid ActorUserId { get; set; }
    public Guid? ActorBranchId { get; set; }

    [Required, MaxLength(50)]
    public string ActorRole { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string Action { get; set; } = string.Empty;

    [MaxLength(500)]
    public string? Reason { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    [ForeignKey(nameof(TransferId))]
    public Transfer? Transfer { get; set; }
}
