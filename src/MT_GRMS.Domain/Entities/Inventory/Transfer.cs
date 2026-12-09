using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Inventory;

/// <summary>
/// Minimal 3NF header for inter-branch stock transfers initiated by Store Owner.
/// </summary>
[Table("Transfers")]
public class Transfer : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string TransferCode { get; set; } = string.Empty;

    public Guid FromBranchId { get; set; }
    public Guid ToBranchId { get; set; }
    public TransferStatus Status { get; set; } = TransferStatus.Pending;

    public Guid? DispatchedBy { get; set; }
    public DateTime? DispatchedAt { get; set; }
    public Guid? ReceivedBy { get; set; }
    public DateTime? CompletedAt { get; set; }

    [MaxLength(500)]
    public string? Note { get; set; }

    [ConcurrencyCheck]
    public int RowVersion { get; set; } = 1;

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    [ForeignKey(nameof(FromBranchId))]
    public Branch? FromBranch { get; set; }

    [ForeignKey(nameof(ToBranchId))]
    public Branch? ToBranch { get; set; }

    public ICollection<TransferDetail> Details { get; set; } = new List<TransferDetail>();
}
