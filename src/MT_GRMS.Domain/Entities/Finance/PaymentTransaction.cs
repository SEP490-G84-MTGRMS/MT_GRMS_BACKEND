using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.Finance;

/// <summary>
/// Lưu vết giao dịch thanh toán ngân hàng qua SePay / VietQR để chống tấn công lặp lại (Idempotency) và đối soát
/// </summary>
public class PaymentTransaction : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid? OrderId { get; set; }
    public Guid? BranchId { get; set; }
    public Guid? PaymentAccountId { get; set; }
    public Guid? FinanceAccountId { get; set; }

    [Required, MaxLength(100)]
    public string BankTransactionId { get; set; } = string.Empty; // ID giao dịch SePay / Số GD Ngân hàng (Chỉ mục Unique)

    [Required, MaxLength(50)]
    public string Gateway { get; set; } = string.Empty; // MBBank, Vietcombank, VietQR...

    public decimal AmountIn { get; set; }
    public decimal? Accumulated { get; set; }

    [Required, MaxLength(500)]
    public string TransactionContent { get; set; } = string.Empty;

    [MaxLength(100)]
    public string? ReferenceNumber { get; set; }

    public DateTime TransactionDate { get; set; }
    public bool VerifiedBySepayApi { get; set; } = false;
    public string? RawPayloadJson { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    [ForeignKey(nameof(FinanceAccountId))]
    public FinanceAccount? FinanceAccount { get; set; }
}
