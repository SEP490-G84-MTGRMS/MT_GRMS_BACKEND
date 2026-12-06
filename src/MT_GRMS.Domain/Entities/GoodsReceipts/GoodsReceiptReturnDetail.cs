using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;

namespace MT_GRMS.Domain.Entities.GoodsReceipts;

/// <summary>
/// Bảng GoodsReceiptReturnDetails (Chi tiết từng dòng sản phẩm / lô hàng trả lại Nhà cung cấp).
/// </summary>
[Table("GoodsReceiptReturnDetails")]
public class GoodsReceiptReturnDetail : ITenantEntity
{
    /// <summary>Khóa chính định danh dòng chi tiết trả hàng (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã gian hàng (Tenant) sở hữu bản ghi; phục vụ Global Query Filter.</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Khóa ngoại trỏ tới phiếu trả hàng nhập cha (GoodsReceiptReturns.Id).</summary>
    [Required]
    public Guid GoodsReceiptReturnId { get; set; }

    /// <summary>Khóa ngoại trỏ tới dòng chi tiết phiếu nhập gốc (GoodsReceiptDetails.Id) để đối soát số lượng tối đa được phép trả; null nếu trả trực tiếp theo tồn kho/lô.</summary>
    public Guid? GoodsReceiptDetailId { get; set; }

    /// <summary>Khóa ngoại trỏ tới sản phẩm được trả.</summary>
    [Required]
    public Guid ProductId { get; set; }

    /// <summary>Khóa ngoại đơn vị tính quy đổi kế thừa từ dòng nhập gốc (null nếu theo đơn vị cơ sở).</summary>
    public Guid? UnitId { get; set; }

    /// <summary>Snapshot tên đơn vị tính tại thời điểm trả hàng (kế thừa từ dòng nhập gốc).</summary>
    [Required, MaxLength(50)]
    public string UnitName { get; set; } = string.Empty;

    /// <summary>Snapshot tỷ lệ quy đổi từ đơn vị trả về đơn vị cơ sở (kế thừa từ dòng nhập gốc).</summary>
    [Column(TypeName = "decimal(18,4)")]
    public decimal ConversionRate { get; set; } = 1.0000m;

    /// <summary>Khóa ngoại trỏ tới đúng lớp tồn kho BranchStocks đã bị trừ tồn khi trả hàng.</summary>
    public Guid? BranchStockId { get; set; }

    /// <summary>Snapshot mã lô hàng trả lại (nếu sản phẩm quản lý theo lô).</summary>
    [MaxLength(100)]
    public string? BatchCode { get; set; }

    /// <summary>Snapshot hạn sử dụng của lô hàng trả lại.</summary>
    public DateTime? ExpiryDate { get; set; }

    /// <summary>Số lượng thực tế xuất trả theo đơn vị tính (UnitName), phải lớn hơn 0.</summary>
    [Column(TypeName = "decimal(18,3)")]
    public decimal ReturnQty { get; set; } = 0.000m;

    /// <summary>Giá vốn xuất kho trên 1 đơn vị cơ sở (BaseUnit) tại thời điểm trả hàng (giá vốn bình quân hiện tại).</summary>
    [Column(TypeName = "decimal(18,4)")]
    public decimal UnitCost { get; set; } = 0.0000m;

    /// <summary>Giá nhà cung cấp đồng ý bù trên một đơn vị trả hàng.</summary>
    [Column(TypeName = "decimal(18,4)")]
    public decimal ReturnUnitPrice { get; set; } = 0.0000m;

    /// <summary>Thành tiền NCC đồng ý bù cho dòng hàng trả (= Math.Round(ReturnQty * ReturnUnitPrice, 2)).</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal LineAmount { get; set; } = 0.00m;

    /// <summary>ID người dùng tạo dòng bản ghi.</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm tạo bản ghi (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm (true = đã xóa logic).</summary>
    public bool IsDeleted { get; set; } = false;

    // Navigations
    /// <summary>Phiếu trả hàng nhập cha chứa dòng chi tiết này.</summary>
    [ForeignKey(nameof(GoodsReceiptReturnId))]
    public GoodsReceiptReturn? GoodsReceiptReturn { get; set; }

    /// <summary>Dòng chi tiết phiếu nhập gốc được trả lại.</summary>
    [ForeignKey(nameof(GoodsReceiptDetailId))]
    public GoodsReceiptDetail? GoodsReceiptDetail { get; set; }

    /// <summary>Thông tin sản phẩm được trả.</summary>
    [ForeignKey(nameof(ProductId))]
    public Product? Product { get; set; }

    /// <summary>Lớp tồn kho tại chi nhánh tương ứng bị trừ tồn khi trả hàng.</summary>
    [ForeignKey(nameof(BranchStockId))]
    public BranchStock? BranchStock { get; set; }
}
