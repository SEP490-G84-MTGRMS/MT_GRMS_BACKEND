using System.ComponentModel.DataAnnotations;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Inventory;

/// <summary>A branch demand that may be fulfilled by one or more physical transfers.</summary>
public sealed class TransferRequest : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string RequestCode { get; set; } = string.Empty;

    public Guid ToBranchId { get; set; }
    public TransferRequestStatus Status { get; set; } = TransferRequestStatus.Open;
    public TransferPriority Priority { get; set; } = TransferPriority.Urgent;
    public Guid? RelatedOrderId { get; set; }
    public DateTime? RequiredAt { get; set; }

    [MaxLength(1000)]
    public string? Note { get; set; }

    public DateTime? CompletedAt { get; set; }
    public DateTime? CancelledAt { get; set; }

    [MaxLength(500)]
    public string? CancelReason { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    public ICollection<TransferRequestDetail> Details { get; set; } = new List<TransferRequestDetail>();
    public ICollection<Transfer> Transfers { get; set; } = new List<Transfer>();
}
