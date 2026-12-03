using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.Sales;

/// <summary>
/// Bảng VoucherCodes (Quản lý trạng thái và việc sử dụng từng mã voucher/coupon theo đợt)
/// </summary>
public class VoucherCode : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid PromotionId { get; set; }

    [Required, MaxLength(100)]
    public string Code { get; set; } = string.Empty;

    [Required, MaxLength(30)]
    public string Status { get; set; } = "UNUSED"; // UNUSED, USED, EXPIRED, LOCKED

    public Guid? CustomerId { get; set; }

    [MaxLength(150)]
    public string? CustomerName { get; set; }

    [MaxLength(30)]
    public string? CustomerPhone { get; set; }

    public Guid? OrderId { get; set; }

    [MaxLength(50)]
    public string? OrderCode { get; set; }

    public DateTime? UsedAt { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigations
    [ForeignKey(nameof(PromotionId))]
    public Promotion? Promotion { get; set; }
}
