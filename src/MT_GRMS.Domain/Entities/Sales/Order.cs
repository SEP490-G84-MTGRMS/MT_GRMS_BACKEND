using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Sales;

/// <summary>
/// Bảng Orders (Hóa đơn bán lẻ POS)
/// </summary>
public class Order : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid BranchId { get; set; }
    public Guid? CustomerId { get; set; }
    public Guid? ShiftId { get; set; }

    /// <summary>Snapshot tài khoản ngân hàng được chọn khi tạo thanh toán chuyển khoản.</summary>
    public Guid? PaymentAccountId { get; set; }

    public Guid? FinanceAccountId { get; set; }

    [Required, MaxLength(50)]
    public string OrderCode { get; set; } = string.Empty;

    public DateTime OrderDate { get; set; } = DateTime.UtcNow;
    public DateOnly BusinessDate { get; set; }
    public Guid? BusinessDayClosingId { get; set; }
    public decimal TotalAmount { get; set; } = 0.00m;
    public decimal DiscountAmount { get; set; } = 0.00m;
    public decimal FinalAmount { get; set; } = 0.00m;
    public decimal ReturnedAmount { get; set; } = 0.00m;
    public decimal DebtOffsetAmount { get; set; } = 0.00m;
    public decimal DepositAmount { get; set; } = 0.00m;

    [Required, MaxLength(30)]
    public string PaymentMethod { get; set; } = "CASH";

    [Required, MaxLength(30)]
    public string PaymentStatus { get; set; } = "PAID";

    [Required, MaxLength(30)]
    public string Status { get; set; } = "Completed";

    [MaxLength(150)]
    public string? CashierName { get; set; }

    [MaxLength(150)]
    public string? FulfilledByCashierName { get; set; }

    public DateTime? FulfilledAtUtc { get; set; }
    public DateTime? ExpectedPickupDate { get; set; }

    [MaxLength(1000)]
    public string? Note { get; set; }

    [MaxLength(300)]
    public string? TaxExcludeReason { get; set; }

    public Guid? AppliedPromotionId { get; set; }

    [MaxLength(500)]
    public string? AppliedPromotionSummary { get; set; }

    public decimal PromotionDiscountAmount { get; set; } = 0.00m;

    [MaxLength(100)]
    public string? AppliedVoucherCode { get; set; }

    public decimal VoucherDiscountAmount { get; set; } = 0.00m;
    public int PointsRedeemed { get; set; } = 0;
    public decimal PointsDiscountAmount { get; set; } = 0.00m;

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Backward compatibility aliases
    [NotMapped]
    public Guid StoreId { get => BranchId; set => BranchId = value; }
    [NotMapped]
    public decimal SubTotal { get => TotalAmount; set => TotalAmount = value; }
    [NotMapped]
    public PaymentMethod PaymentMethodEnum
    {
        get => Enum.TryParse<PaymentMethod>(PaymentMethod, true, out var m) ? m : Enums.PaymentMethod.Cash;
        set => PaymentMethod = value.ToString().ToUpper();
    }
    [NotMapped]
    public PaymentStatus PaymentStatusEnum
    {
        get => Enum.TryParse<PaymentStatus>(PaymentStatus, true, out var s) ? s : Enums.PaymentStatus.Paid;
        set => PaymentStatus = value.ToString().ToUpper();
    }
    [NotMapped]
    public ICollection<OrderDetail> Items { get => Details; set => Details = value; }

    // Navigations
    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    [ForeignKey(nameof(CustomerId))]
    public Customer? Customer { get; set; }

    [ForeignKey(nameof(ShiftId))]
    public ShiftZReport? Shift { get; set; }

    [ForeignKey(nameof(FinanceAccountId))]
    public FinanceAccount? FinanceAccount { get; set; }

    public ICollection<OrderDetail> Details { get; set; } = new List<OrderDetail>();
}
