using System.ComponentModel.DataAnnotations;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.Sales;

/// <summary>
/// Bảng Customers (Khách hàng thành viên &amp; Công nợ hợp nhất - Single Source of Truth)
/// </summary>
public class Customer : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string CustomerCode { get; set; } = string.Empty;

    [Required, MaxLength(150)]
    public string Name { get; set; } = string.Empty;

    [Required, MaxLength(30)]
    public string Phone { get; set; } = string.Empty;

    [MaxLength(150)]
    public string? Email { get; set; }

    [MaxLength(500)]
    public string? Address { get; set; }

    [Required, MaxLength(30)]
    public string MembershipTier { get; set; } = "Standard";

    public int RewardPoints { get; set; } = 0;
    public decimal TotalSpending { get; set; } = 0.00m;

    // Tổng dư nợ khách hàng. Chỉ StoreOwner được phép phát sinh đơn bán nợ.
    public decimal TotalDebt { get; set; } = 0.00m;
    public DateTime? LastDebtIncurredAtUtc { get; set; }
    public DateTime? LastRepaymentAtUtc { get; set; }

    [MaxLength(1000)]
    public string? Notes { get; set; }

    public byte[]? RowVersion { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigations
    public ICollection<Order> Orders { get; set; } = new List<Order>();
}
