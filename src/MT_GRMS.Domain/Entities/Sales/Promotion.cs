using System.ComponentModel.DataAnnotations;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.Sales;

/// <summary>
/// Bảng Promotions (Chương trình khuyến mại &amp; Chiến dịch Voucher chuẩn 3NF)
/// </summary>
public class Promotion : ITenantEntity
{
    /// <summary>Khóa chính chương trình khuyến mãi / đợt phát hành voucher (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã gian hàng (Tenant) sở hữu chương trình.</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Mã định danh ngắn của chương trình (VD: KM-TET2026, VCH-KHAI-TRUONG).</summary>
    [Required, MaxLength(50)]
    public string PromotionCode { get; set; } = string.Empty;

    /// <summary>Tên hiển thị của chương trình khuyến mãi hoặc đợt voucher.</summary>
    [Required, MaxLength(200)]
    public string PromotionName { get; set; } = string.Empty;

    /// <summary>Loại chương trình: ORDER_DISCOUNT, FIXED_AMOUNT, PERCENT, BUY_X_GET_Y, PRODUCT_DISCOUNT hoặc VOUCHER.</summary>
    [Required, MaxLength(30)]
    public string Type { get; set; } = string.Empty;

    /// <summary>Giá trị giảm (% nếu loại PERCENT, hoặc VNĐ nếu loại FIXED_AMOUNT/ORDER_DISCOUNT).</summary>
    public decimal DiscountValue { get; set; } = 0.00m;

    /// <summary>Giá trị đơn hàng tối thiểu để được áp dụng chương trình (VNĐ).</summary>
    public decimal MinOrderValue { get; set; } = 0.00m;

    /// <summary>Mức giảm tối đa (VNĐ) khi áp dụng khuyến mãi/voucher theo phần trăm.</summary>
    public decimal? MaxDiscountAmount { get; set; }

    /// <summary>Tổng số lượt áp dụng tối đa của chương trình (null = không giới hạn).</summary>
    public int? UsageLimit { get; set; }

    /// <summary>Số lượt thực tế đã áp dụng thành công trên các đơn hàng.</summary>
    public int UsedCount { get; set; } = 0;

    /// <summary>Thời điểm bắt đầu hiệu lực chương trình (UTC).</summary>
    public DateTime StartDate { get; set; }

    /// <summary>Thời điểm kết thúc hiệu lực chương trình (UTC).</summary>
    public DateTime EndDate { get; set; }

    /// <summary>Trạng thái bật/tạm ngưng của chương trình.</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>Mô tả chương trình (có thể kèm metadata [TIERS_JSON] hoặc [CONFIG_JSON]).</summary>
    [MaxLength(1000)]
    public string? Description { get; set; }

    /// <summary>Phạm vi chi nhánh áp dụng ("ALL" = toàn cửa hàng, hoặc danh sách mã/ID chi nhánh phân cách dấu phẩy).</summary>
    [Required, MaxLength(500)]
    public string TargetBranches { get; set; } = "ALL";

    /// <summary>Ngân sách khuyến mãi tối đa (VNĐ, null = không giới hạn).</summary>
    public decimal? BudgetLimit { get; set; }

    /// <summary>Tổng giá trị chiết khấu và quà tặng quy đổi đã chi từ chương trình (VNĐ).</summary>
    public decimal TotalDiscountGiven { get; set; } = 0.00m;

    /// <summary>Tiền tố sinh mã tự động cho đợt phát hành voucher (VD: TET2026).</summary>
    [MaxLength(50)]
    public string? VoucherPrefix { get; set; }

    /// <summary>Tổng số mã voucher đã phát hành trong đợt.</summary>
    public int TotalVoucherQuantity { get; set; } = 0;

    /// <summary>ID người dùng tạo bản ghi.</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm tạo bản ghi (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm.</summary>
    public bool IsDeleted { get; set; } = false;

    // Navigations
    public ICollection<PromotionCondition> Conditions { get; set; } = new List<PromotionCondition>();
    public ICollection<VoucherCode> VoucherCodes { get; set; } = new List<VoucherCode>();
    public ICollection<OrderDetail> OrderDetails { get; set; } = new List<OrderDetail>();
}
