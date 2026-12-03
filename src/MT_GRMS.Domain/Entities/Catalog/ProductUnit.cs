using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.Catalog;

/// <summary>
/// Bảng ProductUnits (Đơn vị tính quy đổi)
/// </summary>
public class ProductUnit : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid ProductId { get; set; }

    [Required, MaxLength(50)]
    public string UnitName { get; set; } = string.Empty;

    public decimal ConversionRate { get; set; } = 1.00m;
    public decimal Price { get; set; } = 0.00m;

    [MaxLength(50)]
    public string? Barcode { get; set; }

    public bool IsBaseUnit { get; set; } = false;
    public bool IsPurchaseUnit { get; set; } = false;

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigation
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
