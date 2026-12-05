using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Finance;

public class BusinessDayClosing : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid BranchId { get; set; }
    public DateOnly BusinessDate { get; set; }
    public TimeSpan BusinessDayStartTime { get; set; }
    public BusinessDayClosingStatus Status { get; set; } = BusinessDayClosingStatus.Closing;
    public int Version { get; set; } = 1;
    public bool IsActive { get; set; } = true;
    public Guid? SupersedesClosingId { get; set; }

    [Required, MaxLength(120)]
    public string PreviewToken { get; set; } = string.Empty;

    public int TotalShifts { get; set; }
    public int TotalOrders { get; set; }
    public decimal TotalCashSales { get; set; }
    public decimal TotalBankSales { get; set; }
    public decimal OwnerShiftlessCashSales { get; set; }
    public decimal OwnerShiftlessBankSales { get; set; }
    public decimal TotalCashIn { get; set; }
    public decimal TotalCashOut { get; set; }
    public decimal TotalRetainedFloat { get; set; }
    public decimal TotalDroppedToSafe { get; set; }
    public decimal TotalDiscrepancy { get; set; }
    public Guid ClosedByUserId { get; set; }
    public DateTime? ClosedAtUtc { get; set; }

    [MaxLength(1000)]
    public string? Note { get; set; }

    public DateTime? ReopenedAtUtc { get; set; }
    public Guid? ReopenedByUserId { get; set; }

    [MaxLength(500)]
    public string? ReopenReason { get; set; }

    [Required, MaxLength(100)]
    public string ReferenceCode { get; set; } = string.Empty;

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    [ForeignKey(nameof(SupersedesClosingId))]
    public BusinessDayClosing? SupersedesClosing { get; set; }
}
