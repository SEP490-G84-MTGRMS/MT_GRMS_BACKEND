using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.Catalog;

/// <summary>
/// Bảng ProductUnits (Đơn vị tính quy đổi)
/// </summary>
public class ProductUnit : ITenantEntity
{
    /// <summary>Khóa chính định danh đơn vị tính quy đổi (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã gian hàng (Tenant) sở hữu bản ghi.</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Khóa ngoại trỏ tới sản phẩm (Product) sở hữu đơn vị tính này.</summary>
    public Guid ProductId { get; set; }

    /// <summary>Tên đơn vị tính (VD: Lon, Lốc, Thùng, Hộp).</summary>
    [Required, MaxLength(50)]
    public string UnitName { get; set; } = string.Empty;

    /// <summary>Hệ số quy đổi ra đơn vị cơ bản của Product (VD: 1 Thùng = 24 Lon =&gt; ConversionRate = 24). Giá vốn ĐVT = Product.CostPrice * ConversionRate.</summary>
    public decimal ConversionRate { get; set; } = 1.00m;

    /// <summary>Giá bán lẻ niêm yết theo đơn vị tính này.</summary>
    public decimal Price { get; set; } = 0.00m;

    /// <summary>Mã vạch riêng của đơn vị tính quy đổi (VD: mã vạch in trên vỏ thùng).</summary>
    [MaxLength(50)]
    public string? Barcode { get; set; }

    /// <summary>True nếu đây là đơn vị tính cơ bản gốc (ConversionRate luôn = 1).</summary>
    public bool IsBaseUnit { get; set; } = false;

    /// <summary>True nếu đây là đơn vị tính mặc định dùng khi nhập hàng từ nhà cung cấp.</summary>
    public bool IsPurchaseUnit { get; set; } = false;

    /// <summary>ID người dùng đã tạo bản ghi.</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm tạo bản ghi (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm (true = đã xóa logic).</summary>
    public bool IsDeleted { get; set; } = false;

    /// <summary>Navigation tới sản phẩm cha.</summary>
    [ForeignKey(nameof(ProductId))]
    public Product? Product { get; set; }

    /// <summary>
    /// Constructor mặc định cho EF Core và Object Initializer
    /// </summary>
    public ProductUnit() { }

    /// <summary>
    /// Constructor tiện ích để khởi tạo đơn vị tính quy đổi
    /// </summary>
    public ProductUnit(
        Guid productId,
        string unitName,
        decimal conversionRate,
        decimal price,
        string? barcode = null,
        bool isBaseUnit = false,
        bool isPurchaseUnit = false)
    {
        ProductId = productId;
        UnitName = unitName;
        ConversionRate = isBaseUnit ? 1.00m : conversionRate;
        Price = price;
        Barcode = barcode;
        IsBaseUnit = isBaseUnit;
        IsPurchaseUnit = isPurchaseUnit;
    }
}
