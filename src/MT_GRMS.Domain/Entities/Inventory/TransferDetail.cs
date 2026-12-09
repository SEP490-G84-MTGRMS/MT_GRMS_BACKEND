using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.Inventory;

/// <summary>
/// Minimal 3NF line item for inter-branch stock transfer.
/// Product, batch code, expiry date, and base unit are derived directly from SourceBranchStock / DestinationBranchStock.
/// </summary>
[Table("TransferDetails")]
public class TransferDetail : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid TransferId { get; set; }
    public Guid SourceBranchStockId { get; set; }
    public Guid? DestinationBranchStockId { get; set; }

    [Column(TypeName = "decimal(18,3)")]
    public decimal SentQuantity { get; set; } = 0.000m;

    [Column(TypeName = "decimal(18,3)")]
    public decimal ReceivedQuantity { get; set; } = 0.000m;

    [Column(TypeName = "decimal(18,4)")]
    public decimal UnitCost { get; set; } = 0.0000m;

    [MaxLength(500)]
    public string? Note { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    [ForeignKey(nameof(TransferId))]
    public Transfer? Transfer { get; set; }

    [ForeignKey(nameof(SourceBranchStockId))]
    public BranchStock? SourceBranchStock { get; set; }

    [ForeignKey(nameof(DestinationBranchStockId))]
    public BranchStock? DestinationBranchStock { get; set; }
}
