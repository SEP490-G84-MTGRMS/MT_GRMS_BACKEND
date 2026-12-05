using System.ComponentModel.DataAnnotations;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Finance;

/// <summary>
/// Immutable ledger entry in Cashbook (Append-Only).
/// </summary>
public class CashbookEntry : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string EntryCode { get; set; } = string.Empty;

    public Guid AccountId { get; set; }
    public FinanceAccountType AccountType { get; set; }
    public Guid? BranchId { get; set; }
    public CashbookEntryType EntryType { get; set; }
    public decimal Amount { get; set; }
    public decimal BalanceAfter { get; set; }

    [Required, MaxLength(50)]
    public string SourceType { get; set; } = string.Empty; // POS, EXPENSE, DEBT, CASH_DROP, BANK_DEPOSIT, SALARY, EQUITY, ADJUSTMENT...

    [Required, MaxLength(50)]
    public string CategoryCode { get; set; } = "REVIEW_REQUIRED";

    public FinancialNature FinancialNature { get; set; } = FinancialNature.Suspense;
    public CashbookTaxTreatment TaxTreatment { get; set; } = CashbookTaxTreatment.ReviewRequired;

    [MaxLength(500)]
    public string? TaxTreatmentReason { get; set; }

    public Guid? SourceId { get; set; }

    [Required, MaxLength(100)]
    public string ReferenceCode { get; set; } = string.Empty;

    public Guid? ReversedEntryId { get; set; }

    [Required, MaxLength(128)]
    public string AuditHash { get; set; } = string.Empty;

    public int AuditSchemaVersion { get; set; } = 2;

    [Required, MaxLength(500)]
    public string Description { get; set; } = string.Empty;

    public DateTime OccurredAtUtc { get; set; } = DateTime.UtcNow;

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;
}
