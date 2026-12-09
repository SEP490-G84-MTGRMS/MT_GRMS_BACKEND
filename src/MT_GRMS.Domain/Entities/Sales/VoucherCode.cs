using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.Sales;

/// <summary>
/// Bảng VoucherCodes (Quản lý trạng thái và việc sử dụng từng mã voucher/coupon theo đợt)
/// </summary>
public class VoucherCode : ITenantEntity
{
    /// <summary>Khóa chính mã voucher cá thể (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã gian hàng (Tenant) sở hữu mã voucher.</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Khóa ngoại tới đợt phát hành voucher cha (Promotions.Id).</summary>
    public Guid PromotionId { get; set; }

    /// <summary>Chuỗi mã voucher duy nhất dùng để nhập trên POS (VD: TET2026-AB12).</summary>
    [Required, MaxLength(100)]
    public string Code { get; set; } = string.Empty;

    /// <summary>Trạng thái mã: UNUSED (chưa dùng), USED (đã dùng), EXPIRED (hết hạn), LOCKED (bị khóa).</summary>
    [Required, MaxLength(30)]
    public string Status { get; set; } = "UNUSED";

    /// <summary>ID khách hàng được cấp riêng hoặc khách hàng đã sử dụng mã (null = dùng cho mọi khách).</summary>
    public Guid? CustomerId { get; set; }

    /// <summary>Tên khách hàng đã sử dụng mã voucher.</summary>
    [MaxLength(150)]
    public string? CustomerName { get; set; }

    /// <summary>Số điện thoại khách hàng đã sử dụng mã voucher.</summary>
    [MaxLength(30)]
    public string? CustomerPhone { get; set; }

    /// <summary>ID hóa đơn POS đã sử dụng mã voucher.</summary>
    public Guid? OrderId { get; set; }

    /// <summary>Mã hóa đơn POS đã sử dụng mã voucher (VD: HD261208...).</summary>
    [MaxLength(50)]
    public string? OrderCode { get; set; }

    /// <summary>Thời điểm mã voucher được sử dụng (UTC).</summary>
    public DateTime? UsedAt { get; set; }

    /// <summary>ID người dùng tạo bản ghi.</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm tạo bản ghi (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm.</summary>
    public bool IsDeleted { get; set; } = false;

    // Navigations
    [ForeignKey(nameof(PromotionId))]
    public Promotion? Promotion { get; set; }
}
