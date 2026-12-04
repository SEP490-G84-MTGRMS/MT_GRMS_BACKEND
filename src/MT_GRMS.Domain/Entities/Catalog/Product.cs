using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Catalog;

/// <summary>
/// Bảng Products (Mặt hàng sản phẩm chuẩn 3NF)
/// </summary>
public class Product : ITenantEntity
{
    /// <summary>Khóa chính định danh sản phẩm (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã gian hàng (Tenant) sở hữu sản phẩm.</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Khóa ngoại trỏ tới Chi nhánh sở hữu sản phẩm (quan hệ 1 Branch : N Product).</summary>
    public Guid BranchId { get; set; }

    /// <summary>Khóa ngoại trỏ tới Nhóm hàng (Category).</summary>
    public Guid CategoryId { get; set; }

    /// <summary>Mã hàng hóa / SKU (duy nhất theo TenantId + BranchId).</summary>
    [Required, MaxLength(50)]
    public string ProductCode { get; set; } = string.Empty;

    /// <summary>Mã vạch sản phẩm của đơn vị cơ bản (duy nhất theo TenantId + BranchId nếu có).</summary>
    [MaxLength(50)]
    public string? Barcode { get; set; }

    /// <summary>Tên hiển thị của sản phẩm.</summary>
    [Required, MaxLength(255)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Tên đơn vị tính gốc / nhỏ nhất để quản lý tồn kho (VD: Cái, Lon, Chai, Kg).</summary>
    [Required, MaxLength(50)]
    public string BaseUnit { get; set; } = "Cái";

    /// <summary>Giá vốn gốc tính theo 1 đơn vị cơ bản (BaseUnit). Giá vốn ĐVT quy đổi = CostPrice * ConversionRate.</summary>
    public decimal? CostPrice { get; set; }

    /// <summary>Định mức tồn kho tối thiểu để cảnh báo sắp hết hàng.</summary>
    public decimal MinStock { get; set; } = 0.00m;

    /// <summary>Định mức tồn kho tối đa.</summary>
    public decimal MaxStock { get; set; } = 1000.00m;

    /// <summary>Thuế suất VAT áp dụng cho sản phẩm (%).</summary>
    public decimal VatRate { get; set; } = 0.00m;

    /// <summary>Nhóm ngành thuế hộ kinh doanh theo TT152 (VD: STANDARD_1PCT).</summary>
    [Required, MaxLength(50)]
    public string TaxCategory { get; set; } = "STANDARD_1PCT";

    /// <summary>Phân loại hàng hóa (STANDARD: hàng thương mại, MANUFACTURED: hàng tự sản xuất/chế biến có BOM).</summary>
    [Required, MaxLength(30)]
    public string ProductType { get; set; } = "STANDARD";

    /// <summary>Trạng thái kinh doanh của sản phẩm (Active / Inactive).</summary>
    public ProductStatus Status { get; set; } = ProductStatus.Active;

    /// <summary>Danh sách URL ảnh sản phẩm (lưu trực tiếp kiểu text[] trên PostgreSQL 16; phần tử đầu là ảnh đại diện).</summary>
    public List<string> ImageUrls { get; set; } = new();

    /// <summary>Mô tả chi tiết sản phẩm hiển thị cho nhân viên/khách hàng.</summary>
    [MaxLength(2000)]
    public string? Description { get; set; }

    /// <summary>Ghi chú nội bộ dành cho chủ cửa hàng / nhân viên kho.</summary>
    [MaxLength(1000)]
    public string? InternalNote { get; set; }

    /// <summary>True nếu sản phẩm quản lý tồn kho theo Lô &amp; Hạn sử dụng (FEFO).</summary>
    public bool HasBatches { get; set; } = false;

    /// <summary>Số ngày trước HSD được tính cận hạn. Null = mặc định 30 ngày.</summary>
    public int? NearExpiryThresholdDays { get; set; }

    /// <summary>Đánh dấu sản phẩm bán chạy / ghim ưu tiên trên màn hình POS.</summary>
    public bool IsFavorite { get; set; } = false;

    /// <summary>True nếu là hàng nguyên liệu phục vụ sản xuất/chế biến (BOM).</summary>
    public bool IsRawMaterial { get; set; } = false;

    /// <summary>Cho bán nguyên quả (cân kg tại quầy). Chỉ có ý nghĩa với SP cân kg.</summary>
    public bool SellRawByWeight { get; set; } = true;

    /// <summary>
    /// True nếu hàng hóa thuộc nhóm đủ điều kiện giảm 20% thuế GTGT
    /// theo NQ 204/2025/QH15 &amp; khoản 3 Điều 9 Luật GTGT 48/2024.
    /// Mặc định false — người dùng phải chủ động đánh dấu khi tạo/sửa sản phẩm.
    /// </summary>
    public bool EligibleForVatReduction { get; set; } = false;

    /// <summary>ID người dùng đã tạo bản ghi.</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm tạo bản ghi (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm (true = đã xóa logic).</summary>
    public bool IsDeleted { get; set; } = false;

    // Navigations
    /// <summary>Chi nhánh sở hữu sản phẩm này.</summary>
    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    /// <summary>Nhóm hàng mà sản phẩm trực thuộc.</summary>
    [ForeignKey(nameof(CategoryId))]
    public Category? Category { get; set; }

    /// <summary>Danh sách các đơn vị tính quy đổi (VD: Lốc, Thùng) và giá bán tương ứng.</summary>
    public ICollection<ProductUnit> Units { get; set; } = new List<ProductUnit>();

    /// <summary>Danh sách nguyên liệu cấu thành (BOM) nếu là sản phẩm chế biến.</summary>
    public ICollection<ProductComponent> Components { get; set; } = new List<ProductComponent>();

    /// <summary>Lấy giá bán niêm yết của đơn vị cơ bản từ danh sách ProductUnits (đã nạp).</summary>
    public decimal GetBaseSellingPrice()
        => Units?.FirstOrDefault(u => !u.IsDeleted && u.IsBaseUnit)?.Price
           ?? Units?.FirstOrDefault(u => !u.IsDeleted)?.Price
           ?? 0.00m;
}
