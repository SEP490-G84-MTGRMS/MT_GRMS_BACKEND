using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Domain.Entities.Inventory;

/// <summary>
/// Bảng BranchStocks — Tồn kho chi nhánh theo từng Lô hàng và Hạn sử dụng (FEFO).
/// </summary>
public class BranchStock : ITenantEntity
{
    /// <summary>Khóa chính định danh bản ghi tồn lô (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã gian hàng (Tenant) sở hữu tồn kho.</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Khóa ngoại tới chi nhánh quản lý lô hàng.</summary>
    [Required]
    public Guid BranchId { get; set; }

    /// <summary>Khóa ngoại tới sản phẩm trong lô hàng.</summary>
    [Required]
    public Guid ProductId { get; set; }

    /// <summary>Khóa ngoại tới nhà cung cấp đã giao lô hàng (nếu có).</summary>
    public Guid? SupplierId { get; set; }

    /// <summary>Mã lô hàng (dùng phân biệt các đợt nhập / hạn sử dụng khác nhau).</summary>
    [MaxLength(100)]
    public string? BatchCode { get; set; }

    /// <summary>Ngày sản xuất của lô hàng.</summary>
    public DateTime? ManufactureDate { get; set; }

    /// <summary>Hạn sử dụng của lô hàng (ưu tiên xuất lô sắp hết hạn trước theo FEFO).</summary>
    public DateTime? ExpiryDate { get; set; }

    /// <summary>Số lượng tồn thực tế tính theo ĐVT cơ bản.</summary>
    [Range(0, double.MaxValue)]
    public decimal QuantityOnHand { get; set; } = 0.000m;

    /// <summary>Số lượng đang giữ cho đơn đặt trước (tồn bán được = OnHand - Reserved - Quarantined).</summary>
    [Range(0, double.MaxValue)]
    public decimal QuantityReserved { get; set; } = 0.000m;

    /// <summary>Số lượng đang cách ly (hàng hỏng/lỗi chờ duyệt xuất hủy).</summary>
    [Range(0, double.MaxValue)]
    public decimal QuantityQuarantined { get; set; } = 0.000m;

    /// <summary>Giá vốn thực tế theo 1 ĐVT cơ bản của lô hàng (lưu sang OrderDetail.CostPriceAtSale khi bán).</summary>
    [Range(0, double.MaxValue)]
    public decimal LandedCostPerUnit { get; set; } = 0.00m;

    /// <summary>Giá bán lẻ riêng cho lô này (nếu có ghi đè).</summary>
    [Range(0, double.MaxValue)]
    public decimal? RetailPrice { get; set; }

    /// <summary>Phần trăm giảm giá tự động xả hàng cận hạn trên POS (0–100%).</summary>
    [Range(0, 100)]
    public decimal FefoDiscountPercent { get; set; } = 0.00m;

    /// <summary>Bật/tắt chế độ tự động áp giảm giá cận hạn FEFO cho lô này.</summary>
    public bool IsFefoDiscountActive { get; set; } = false;

    /// <summary>Thời điểm bắt đầu áp dụng giảm giá cận hạn (UTC).</summary>
    public DateTime? FefoDiscountStartAtUtc { get; set; }

    /// <summary>Thời điểm kết thúc áp dụng giảm giá cận hạn (UTC).</summary>
    public DateTime? FefoDiscountEndAtUtc { get; set; }

    /// <summary>Trạng thái kinh doanh của lô hàng (VD: Active).</summary>
    [Required, MaxLength(30)]
    public string Status { get; set; } = "Active";

    /// <summary>Vị trí kệ trưng bày hàng tại chi nhánh.</summary>
    [MaxLength(100)]
    public string? ShelfLocation { get; set; }

    /// <summary>Khu vực lưu trữ hàng trong kho/cửa hàng.</summary>
    [MaxLength(100)]
    public string? ZoneArea { get; set; }

    /// <summary>Phiên bản khóa lạc quan (tự tăng mỗi lần cập nhật tồn kho).</summary>
    public int RowVersion { get; set; } = 1;

    /// <summary>ID người dùng tạo bản ghi.</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm tạo bản ghi (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm.</summary>
    public bool IsDeleted { get; set; } = false;

    // ── Khóa ngoại & Navigation ────────────────────────────────────────────────
    /// <summary>Chi nhánh sở hữu lô tồn kho.</summary>
    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    /// <summary>Sản phẩm của lô tồn kho.</summary>
    [ForeignKey(nameof(ProductId))]
    public Product? Product { get; set; }

    /// <summary>Nhà cung cấp của lô tồn kho.</summary>
    [ForeignKey(nameof(SupplierId))]
    public Supplier.Supplier? Supplier { get; set; }
}
