using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;

namespace MT_GRMS.Domain.Entities.GoodsReceipts;

/// <summary>
/// Bảng GoodsReceiptDetails (Chi tiết dòng hàng nhập kho trực tiếp).
/// </summary>
[Table("GoodsReceiptDetails")]
public class GoodsReceiptDetail : ITenantEntity
{
    /// <summary>Khóa chính định danh dòng chi tiết phiếu nhập (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã gian hàng (Tenant) sở hữu bản ghi; phục vụ Global Query Filter.</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Khóa ngoại trỏ tới phiếu nhập hàng cha (GoodsReceipts.Id).</summary>
    [Required]
    public Guid GoodsReceiptId { get; set; }

    /// <summary>Khóa ngoại trỏ tới sản phẩm được nhập.</summary>
    [Required]
    public Guid ProductId { get; set; }

    /// <summary>Khóa ngoại trỏ tới đơn vị tính quy đổi (ProductUnits.Id); có thể null nếu nhập theo đơn vị cơ sở của Product.</summary>
    public Guid? UnitId { get; set; }

    /// <summary>Snapshot tên đơn vị tính tại thời điểm nhập (VD: Thùng, Lốc, Hộp) để bảo toàn lịch sử nếu danh mục đổi tên.</summary>
    [Required, MaxLength(50)]
    public string UnitName { get; set; } = string.Empty;

    /// <summary>Snapshot tỷ lệ quy đổi từ đơn vị nhập về đơn vị cơ sở tại thời điểm nhập (VD: 1 Thùng = 24 Hộp => 24.0000).</summary>
    [Column(TypeName = "decimal(18,4)")]
    public decimal ConversionRate { get; set; } = 1.0000m;

    /// <summary>Số lượng thực nhận nhập kho theo đơn vị nhập (UnitName).</summary>
    [Column(TypeName = "decimal(18,3)")]
    public decimal ReceivedQty { get; set; } = 0.000m;

    /// <summary>Đơn giá nhập theo đơn vị nhập (đã bao gồm VAT).</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal UnitPrice { get; set; } = 0.00m;

    /// <summary>Tổng số tiền giảm giá áp dụng riêng cho dòng hàng này.</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal DiscountAmount { get; set; } = 0.00m;

    /// <summary>Thành tiền của dòng sau giảm giá dòng (= ReceivedQty * UnitPrice - DiscountAmount).</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal LineAmount { get; set; } = 0.00m;

    /// <summary>Giá vốn thực tế trên 1 đơn vị cơ sở (BaseUnit) sau khi đã phân bổ giảm giá toàn phiếu và chi phí nhập trả NCC.</summary>
    [Column(TypeName = "decimal(18,4)")]
    public decimal PurchaseUnitCost { get; set; } = 0.0000m;

    /// <summary>Mã lô hàng của nhà sản xuất (bắt buộc nếu sản phẩm quản lý theo lô HasBatches = true).</summary>
    [MaxLength(100)]
    public string? BatchCode { get; set; }

    /// <summary>Ngày sản xuất của lô hàng (nếu có).</summary>
    public DateTime? ManufactureDate { get; set; }

    /// <summary>Hạn sử dụng của lô hàng (bắt buộc nếu sản phẩm quản lý theo lô FEFO).</summary>
    public DateTime? ExpiryDate { get; set; }

    /// <summary>Khóa ngoại liên kết tới lớp tồn kho BranchStocks được sinh ra khi hoàn thành phiếu.</summary>
    public Guid? BranchStockId { get; set; }

    /// <summary>Ghi chú riêng cho dòng hàng nhập.</summary>
    [MaxLength(500)]
    public string? Note { get; set; }

    /// <summary>ID người dùng tạo dòng bản ghi.</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm tạo bản ghi (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm (true = đã xóa logic).</summary>
    public bool IsDeleted { get; set; } = false;

    // Navigations
    /// <summary>Phiếu nhập hàng cha chứa dòng chi tiết này.</summary>
    [ForeignKey(nameof(GoodsReceiptId))]
    public GoodsReceipt? GoodsReceipt { get; set; }

    /// <summary>Thông tin sản phẩm được nhập.</summary>
    [ForeignKey(nameof(ProductId))]
    public Product? Product { get; set; }

    /// <summary>Lớp tồn kho tại chi nhánh tương ứng với dòng nhập đã hoàn thành.</summary>
    [ForeignKey(nameof(BranchStockId))]
    public BranchStock? BranchStock { get; set; }
}
