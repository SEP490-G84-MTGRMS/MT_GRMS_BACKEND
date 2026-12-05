using System.ComponentModel.DataAnnotations;

namespace MT_GRMS.Domain.Entities.Finance;

public sealed class TaxFilingConfirmation
{
    [Key]
    public Guid SnapshotId { get; set; }

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required, MaxLength(150)]
    public string ConfirmedBy { get; set; } = string.Empty;

    public DateTime ConfirmedAtUtc { get; set; }
}
