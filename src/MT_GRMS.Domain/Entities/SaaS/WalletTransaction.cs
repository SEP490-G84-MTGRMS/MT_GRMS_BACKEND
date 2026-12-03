using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.SaaS;

/// <summary>
/// Sổ cái lịch sử biến động số dư ví của Gian hàng (Tenant Wallet Ledger)
/// </summary>
public class WalletTransaction : IAuditableEntity, ISoftDeletable
{
    [Key, MaxLength(50)]
    public string Id { get; set; } = Uuid7.NewString();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string TransactionCode { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string Type { get; set; } = "TOPUP"; // TOPUP, PURCHASE_PLAN, PURCHASE_ADDON, REFUND

    public decimal Amount { get; set; }
    public decimal BalanceBefore { get; set; }
    public decimal BalanceAfter { get; set; }

    [Required, MaxLength(500)]
    public string Description { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string PaymentMethod { get; set; } = "VietQR"; // VietQR, WALLET, BANK_TRANSFER

    [Required, MaxLength(30)]
    public string Status { get; set; } = "SUCCESS"; // SUCCESS, PENDING, FAILED

    [MaxLength(150)]
    public string? ReferenceCode { get; set; } // Mã tham chiếu từ ngân hàng hoặc SePay

    public string? Metadata { get; set; }

    [MaxLength(100)]
    public string? OrderCode { get; set; }

    public decimal? RequestedAmount { get; set; }

    [MaxLength(500)]
    public string? TransferContent { get; set; }

    public string? TopupDetails { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public long? SepayTransactionId { get; set; }

    [MaxLength(100)]
    public string? ReconciliationOrderCode { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigation
    [ForeignKey(nameof(TenantId))]
    public Tenant? Tenant { get; set; }
}
