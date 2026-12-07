using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.Sales;

/// <summary>
/// Bảng Customers — Lưu hồ sơ khách hàng thành viên, điểm tích lũy và tổng công nợ phải thu (Single Source of Truth).
/// </summary>
[Table("Customers")]
public class Customer : ITenantEntity
{
    /// <summary>Khóa chính định danh khách hàng (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã gian hàng (Tenant) quản lý khách hàng.</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Mã khách hàng hiển thị (VD: KH001, KHACHLE).</summary>
    [Required, MaxLength(30)]
    public string CustomerCode { get; set; } = string.Empty;

    /// <summary>Họ tên khách hàng.</summary>
    [Required, MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Số điện thoại liên hệ (dùng để tìm nhanh trên POS).</summary>
    [Required, MaxLength(20)]
    public string Phone { get; set; } = string.Empty;

    /// <summary>Địa chỉ email khách hàng (không bắt buộc).</summary>
    [MaxLength(100)]
    public string? Email { get; set; }

    /// <summary>Địa chỉ giao hàng / cư trú của khách hàng.</summary>
    [MaxLength(255)]
    public string? Address { get; set; }

    /// <summary>Hạng thành viên (Standard, Silver, Gold, VIP).</summary>
    [Required, MaxLength(30)]
    public string MembershipTier { get; set; } = "Standard";

    /// <summary>Số điểm thưởng tích lũy hiện có (có thể đổi giảm tiền trên POS).</summary>
    public int RewardPoints { get; set; } = 0;

    /// <summary>Tổng doanh số tích lũy khách đã mua tại cửa hàng.</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal TotalSpending { get; set; } = 0.00m;

    /// <summary>Tổng dư nợ phải thu hiện tại của khách hàng (chỉ Chủ cửa hàng được phát sinh bán nợ).</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal TotalDebt { get; set; } = 0.00m;

    /// <summary>Thời điểm gần nhất phát sinh công nợ mới (UTC).</summary>
    public DateTime? LastDebtIncurredAtUtc { get; set; }

    /// <summary>Thời điểm gần nhất khách hàng trả nợ (UTC).</summary>
    public DateTime? LastRepaymentAtUtc { get; set; }

    /// <summary>Ghi chú nội bộ về khách hàng.</summary>
    [MaxLength(500)]
    public string? Notes { get; set; }

    /// <summary>Token chống ghi đè đồng thời (Optimistic Concurrency trên PostgreSQL bytea).</summary>
    [ConcurrencyCheck]
    public byte[]? RowVersion { get; set; }

    /// <summary>ID người dùng tạo bản ghi.</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm tạo bản ghi (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm.</summary>
    public bool IsDeleted { get; set; } = false;

    /// <summary>Danh sách hóa đơn bán hàng gắn với khách hàng này.</summary>
    public ICollection<Order> Orders { get; set; } = new List<Order>();
}
