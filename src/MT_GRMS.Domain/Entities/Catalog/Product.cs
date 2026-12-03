using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Catalog;

/// <summary>
/// Bảng Products (Mặt hàng sản phẩm chuẩn 3NF)
/// </summary>
public class Product : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid CategoryId { get; set; }

    [Required, MaxLength(50)]
    public string ProductCode { get; set; } = string.Empty;

    [MaxLength(50)]
    public string? Barcode { get; set; }

    [Required, MaxLength(255)]
    public string Name { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string BaseUnit { get; set; } = "Cái";

    public decimal? CostPrice { get; set; }
    public decimal SellingPrice { get; set; } = 0.00m;
    public decimal MinStock { get; set; } = 0.00m;
    public decimal MaxStock { get; set; } = 1000.00m;
    public decimal VatRate { get; set; } = 0.00m;

    [Required, MaxLength(50)]
    public string TaxCategory { get; set; } = "STANDARD_1PCT";

    [Required, MaxLength(30)]
    public string ProductType { get; set; } = "STANDARD";

    public ProductStatus Status { get; set; } = ProductStatus.Active;

    [MaxLength(500)]
    public string? ImageUrl { get; set; }

    public string? ImageUrlsJson { get; set; }

    [MaxLength(2000)]
    public string? Description { get; set; }

    [MaxLength(1000)]
    public string? InternalNote { get; set; }

    public bool HasBatches { get; set; } = false;

    /// <summary>Số ngày trước HSD được tính cận hạn. Null = mặc định 30 ngày.</summary>
    public int? NearExpiryThresholdDays { get; set; }

    public bool IsFavorite { get; set; } = false;

    /// <summary>True nếu là hàng nguyên liệu phục vụ sản xuất/chế biến (BOM).</summary>
    public bool IsRawMaterial { get; set; } = false;

    /// <summary>Cho phép chia khay / sơ chế (chỉ có ý nghĩa với SP cân kg).</summary>
    public bool AllowRepack { get; set; } = false;

    /// <summary>Cho bán nguyên quả (cân kg tại quầy). Chỉ có ý nghĩa với SP cân kg.</summary>
    public bool SellRawByWeight { get; set; } = true;

    /// <summary>
    /// Giá bán đ/kg khi đóng khay / sau chế biến (PROCESSED).
    /// Null = dùng SellingPrice (RAW) — case chia khay không đổi giá (vd. thịt CP).
    /// </summary>
    public decimal? ProcessedSellingPricePerKg { get; set; }

    /// <summary>
    /// True nếu hàng hóa thuộc nhóm đủ điều kiện giảm 20% thuế GTGT
    /// theo NQ 204/2025/QH15 &amp; khoản 3 Điều 9 Luật GTGT 48/2024.
    /// Mặc định false — người dùng phải chủ động đánh dấu khi tạo/sửa sản phẩm.
    /// </summary>
    public bool EligibleForVatReduction { get; set; } = false;

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    private List<string> _imageUrls = new();

    /// <summary>
    /// Danh sách ảnh sản phẩm (lưu bền vững qua cột ImageUrlsJson, đồng bộ ảnh đại diện vào ImageUrl).
    /// </summary>
    [NotMapped]
    public List<string> ImageUrls
    {
        get
        {
            if (_imageUrls.Count == 0)
            {
                if (!string.IsNullOrWhiteSpace(ImageUrlsJson))
                {
                    try
                    {
                        var parsed = JsonSerializer.Deserialize<List<string>>(ImageUrlsJson);
                        if (parsed != null && parsed.Count > 0)
                        {
                            _imageUrls = parsed
                                .Where(u => !string.IsNullOrWhiteSpace(u))
                                .Select(u => u.Trim())
                                .ToList();
                        }
                    }
                    catch
                    {
                        // fallback to ImageUrl below
                    }
                }
                if (_imageUrls.Count == 0 && !string.IsNullOrWhiteSpace(ImageUrl))
                {
                    _imageUrls.Add(ImageUrl);
                }
            }
            return _imageUrls;
        }
        set
        {
            _imageUrls = value?
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Select(u => u.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToList() ?? new List<string>();
            ImageUrl = _imageUrls.FirstOrDefault();
            ImageUrlsJson = _imageUrls.Count > 0 ? JsonSerializer.Serialize(_imageUrls) : null;
        }
    }

    // Backward compatibility aliases
    [NotMapped]
    public string SKU { get => ProductCode; set => ProductCode = value; }
    [NotMapped]
    public string ProductName { get => Name; set => Name = value; }
    [NotMapped]
    public decimal BasePrice { get => SellingPrice; set => SellingPrice = value; }
    [NotMapped]
    public string UnitName { get => BaseUnit; set => BaseUnit = value; }
    [NotMapped]
    public bool IsActive { get => Status == ProductStatus.Active; set => Status = value ? ProductStatus.Active : ProductStatus.Inactive; }

    // Navigations
    [ForeignKey(nameof(CategoryId))]
    public Category? Category { get; set; }

    public ICollection<ProductUnit> Units { get; set; } = new List<ProductUnit>();
    public ICollection<ProductComponent> Components { get; set; } = new List<ProductComponent>();
}
