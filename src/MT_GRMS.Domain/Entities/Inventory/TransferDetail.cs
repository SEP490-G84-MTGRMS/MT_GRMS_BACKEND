using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Inventory;

/// <summary>
/// Bảng TransferDetails (Chi tiết mặt hàng điều chuyển kho)
/// </summary>
public class TransferDetail : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid TransferId { get; set; }
    public Guid ProductId { get; set; }
    public decimal SentQuantity { get; set; } = 0.00m;
    public decimal ReceivedQuantity { get; set; } = 0.00m;
    public decimal DamagedQuantity { get; set; } = 0.00m;

    [Required, MaxLength(50)]
    public string PackagingUnit { get; set; } = string.Empty;

    [MaxLength(100)]
    public string? BatchNumber { get; set; }

    public Guid? BranchStockId { get; set; }
    public DateTime? ExpiryDate { get; set; }
    public decimal UnitPrice { get; set; } = 0.00m;
    public decimal Amount { get; set; } = 0.00m;
    public TransferDetailStatus LineStatus { get; set; } = TransferDetailStatus.Pending;

    [MaxLength(500)]
    public string? DiscrepancyReason { get; set; }

    [MaxLength(500)]
    public string? Note { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Backward compatibility aliases & computed status
    [NotMapped]
    public TransferDetailStatus Status { get => LineStatus; set => LineStatus = value; }

    // Navigations
    [ForeignKey(nameof(TransferId))]
    public Transfer? Transfer { get; set; }

    [ForeignKey(nameof(ProductId))]
    public Product? Product { get; set; }
}
