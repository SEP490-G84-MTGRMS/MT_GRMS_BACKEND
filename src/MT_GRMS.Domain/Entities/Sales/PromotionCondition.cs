using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;

namespace MT_GRMS.Domain.Entities.Sales;

/// <summary>
/// Bảng PromotionConditions (Hiện thực hóa quan hệ eligible_for M:N giữa Promotion và Product)
/// </summary>
public class PromotionCondition : ITenantEntity
{
    /// <summary>Khóa chính dòng điều kiện sản phẩm của khuyến mãi (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã gian hàng (Tenant) sở hữu bản ghi.</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Khóa ngoại tới chương trình khuyến mãi (Promotions.Id).</summary>
    public Guid PromotionId { get; set; }

    /// <summary>Khóa ngoại tới sản phẩm tham gia điều kiện mua/tặng/giảm giá.</summary>
    public Guid ProductId { get; set; }

    /// <summary>Vai trò sản phẩm trong khuyến mãi: BUY (sản phẩm mua), GIFT (sản phẩm tặng), DISCOUNT (sản phẩm giảm giá).</summary>
    [Required, MaxLength(30)]
    public string ProductRole { get; set; } = "BUY";

    /// <summary>Số lượng mua tối thiểu hoặc số lượng tặng tương ứng.</summary>
    public decimal MinQty { get; set; } = 1.00m;

    /// <summary>Mức giảm giá riêng theo sản phẩm (nếu có).</summary>
    public decimal? DiscountValue { get; set; }

    /// <summary>Ghi chú bổ sung cho điều kiện khuyến mãi.</summary>
    [MaxLength(500)]
    public string? Note { get; set; }

    /// <summary>ID người dùng tạo bản ghi.</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm tạo bản ghi (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm.</summary>
    public bool IsDeleted { get; set; } = false;

    /// <summary>Navigation tới chương trình khuyến mãi chứa điều kiện.</summary>
    [ForeignKey(nameof(PromotionId))]
    public Promotion? Promotion { get; set; }

    /// <summary>Navigation tới sản phẩm mua/tặng/giảm giá gắn với điều kiện.</summary>
    [ForeignKey(nameof(ProductId))]
    public Product? Product { get; set; }
}
