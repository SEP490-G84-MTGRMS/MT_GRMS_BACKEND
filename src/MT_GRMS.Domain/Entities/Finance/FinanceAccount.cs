using System.ComponentModel.DataAnnotations;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Finance;

/// <summary>
/// Consolidated financial account for cash drawers (tills), branch safes, and bank accounts.
/// </summary>
public class FinanceAccount : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid? BranchId { get; set; }

    /// <summary>Tài khoản ngân hàng vật lý mà sổ chi nhánh này đại diện.</summary>
    public Guid? PaymentAccountId { get; set; }

    public FinanceAccountType AccountType { get; set; }

    [Required, MaxLength(150)]
    public string AccountName { get; set; } = string.Empty;

    public decimal CurrentBalance { get; set; }

    [MaxLength(100)]
    public string? BankName { get; set; }

    [MaxLength(50)]
    public string? AccountNumber { get; set; }

    [MaxLength(150)]
    public string? AccountHolderName { get; set; }

    [MaxLength(50)]
    public string? BankCode { get; set; }

    [Required, MaxLength(10)]
    public string Currency { get; set; } = "VND";

    public bool IsDefaultForVietQr { get; set; }
    public string? SepayApiKeyEncrypted { get; set; }
    public string? SepayWebhookSecret { get; set; }

    [Required, MaxLength(50)]
    public string SepayConnectionStatus { get; set; } = "NotConfigured";

    public DateTime? SepayLastVerifiedAtUtc { get; set; }

    [MaxLength(500)]
    public string? SepayLastError { get; set; }

    public Guid? ActiveShiftId { get; set; }
    public Guid? ManagerUserId { get; set; }
    public bool IsActive { get; set; } = true;
    public byte[]? RowVersion { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;
}
