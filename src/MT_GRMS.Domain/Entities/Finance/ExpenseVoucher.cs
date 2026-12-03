using System.ComponentModel.DataAnnotations;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Finance;

/// <summary>
/// Operational expense voucher (FE-07).
/// </summary>
public class ExpenseVoucher : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string VoucherCode { get; set; } = string.Empty;

    public Guid? BranchId { get; set; }

    [Required, MaxLength(200)]
    public string BeneficiaryName { get; set; } = string.Empty; // Người nhận tiền

    [Required, MaxLength(100)]
    public string Category { get; set; } = string.Empty; // Điện, nước, mặt bằng, rác, sửa chữa...

    public decimal Amount { get; set; }
    public ExpenseVoucherStatus Status { get; set; } = ExpenseVoucherStatus.Draft;
    public FinancialNature Nature { get; set; } = FinancialNature.OperatingExpense;

    [MaxLength(100)]
    public string? ReferenceCode { get; set; } // Mã chứng từ tham chiếu (phiếu cọc gốc, đơn nhập, ca trực...)

    public decimal RefundedAmount { get; set; } = 0; // Số tiền cọc đã hoàn trả (đối với phiếu cọc)
    public bool IsSettled { get; set; } = false; // Đã tất toán hoàn toàn hay chưa
    public FinanceAccountType PaymentSourceType { get; set; } = FinanceAccountType.Till;
    public Guid? PaymentSourceAccountId { get; set; }

    /// <summary>
    /// Optional evidence link for a payment made against an immutable finalized tax snapshot.
    /// This link never changes the snapshot lifecycle or asserts settlement outside MT-GRMS.
    /// </summary>
    public Guid? HouseholdTaxSnapshotId { get; set; }

    public bool IsTaxDeductible { get; set; } = false; // Một sổ hai góc nhìn

    [MaxLength(100)]
    public string? InvoiceNumber { get; set; }

    [MaxLength(50)]
    public string? SellerTaxCode { get; set; }

    [MaxLength(500)]
    public string? EvidenceAttachmentUrl { get; set; }

    public bool IsFlaggedAsSuspiciousSplit { get; set; } = false; // Cờ nghi vấn tách bill

    [MaxLength(500)]
    public string? SuspiciousReason { get; set; }

    public Guid? ApprovedByUserId { get; set; }
    public DateTime? ApprovedAtUtc { get; set; }
    public DateTime? PaidAtUtc { get; set; }
    public DateTime ExpenseDate { get; set; } = DateTime.UtcNow; // Kỳ tính P&L dồn tích
    public DateOnly? DueDate { get; set; }

    [MaxLength(1000)]
    public string? Note { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;
}
