using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Finance;

/// <summary>
/// Bảng hóa đơn điện tử bán hàng HKD (mẫu template_code = 2 chuẩn SePay Sandbox &amp; NĐ 70/2025).
/// Hỗ trợ quan hệ 1 Order — 0..N EInvoices (hóa đơn gốc + các hóa đơn điều chỉnh -DC1, -DC2).
/// Khi SubmissionStatus = Submitted thì bản ghi bất biến; mọi thay đổi phải tạo hóa đơn điều chỉnh.
/// </summary>
[Table("EInvoices")]
public class EInvoice : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required]
    public Guid BranchId { get; set; }

    public Guid? OrderId { get; set; }

    public Guid? OriginalInvoiceId { get; set; }

    [Required, MaxLength(80)]
    public string ReferenceCode { get; set; } = string.Empty;

    [Required, MaxLength(10)]
    public string InvoiceSymbol { get; set; } = "2C26MMT";

    [MaxLength(20)]
    public string? InvoiceNumber { get; set; }

    [Required]
    public DateOnly InvoiceDate { get; set; }

    [Required]
    public EInvoiceNature Nature { get; set; } = EInvoiceNature.Original;

    public EInvoiceAdjustmentType? AdjustmentType { get; set; }

    [Required, Column(TypeName = "decimal(18,2)")]
    public decimal Amount { get; set; }

    [Required]
    public bool VatTaxable { get; set; } = true;

    [Required, MaxLength(10)]
    public string PaymentMethod { get; set; } = "TM";

    [Required]
    public EInvoiceBuyerType BuyerType { get; set; } = EInvoiceBuyerType.Personal;

    [MaxLength(200)]
    public string? BuyerName { get; set; }

    [MaxLength(200)]
    public string? BuyerLegalName { get; set; }

    [MaxLength(20)]
    public string? BuyerTaxCode { get; set; }

    [MaxLength(20)]
    public string? BuyerNationalId { get; set; }

    [MaxLength(400)]
    public string? BuyerAddress { get; set; }

    [MaxLength(150)]
    public string? BuyerEmail { get; set; }

    [MaxLength(20)]
    public string? BuyerPhone { get; set; }

    [MaxLength(50)]
    public string? BuyerCode { get; set; }

    [MaxLength(500)]
    public string? AdjustmentReason { get; set; }

    [Required]
    public EInvoiceSubmissionStatus SubmissionStatus { get; set; } = EInvoiceSubmissionStatus.Unsubmitted;

    public DateTime? SubmittedAtUtc { get; set; }

    [ConcurrencyCheck]
    public byte[]? RowVersion { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    [ForeignKey(nameof(OrderId))]
    public Order? Order { get; set; }

    [ForeignKey(nameof(OriginalInvoiceId))]
    public EInvoice? OriginalInvoice { get; set; }

    public ICollection<EInvoice> Adjustments { get; set; } = new List<EInvoice>();
}
