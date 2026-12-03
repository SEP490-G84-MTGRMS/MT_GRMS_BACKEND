using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Finance;

/// <summary>
/// Chi tiết phiếu thu/chi tiền mặt tại quầy trong ca làm việc.
/// </summary>
public class ShiftCashMovement : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid ShiftId { get; set; }
    public CashMovementType MovementType { get; set; } // IN hoặc OUT
    public CashMovementCategory Category { get; set; } // EXPENSE, CASH_DRAW, CASH_DEPOSIT, DEBT_COLLECT
    public decimal Amount { get; set; }

    [Required, MaxLength(500)]
    public string Reason { get; set; } = string.Empty;

    [MaxLength(150)]
    public string? CreatedByName { get; set; }

    public DateTime OccurredAtUtc { get; set; } = DateTime.UtcNow;
    public CashMovementStatus Status { get; set; } = CashMovementStatus.Recorded;

    [MaxLength(150)]
    public string? ApprovedBy { get; set; }

    public DateTime? ApprovedAtUtc { get; set; }

    [MaxLength(500)]
    public string? RejectionReason { get; set; }

    public bool IsConfirmedByOwner { get; set; } = false;
    public DateTime? ConfirmedByOwnerAtUtc { get; set; }
    public Guid? PostedCashbookEntryId { get; set; }
    public DateTime? PostedAtUtc { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigation
    [ForeignKey(nameof(ShiftId))]
    public ShiftZReport? Shift { get; set; }
}
