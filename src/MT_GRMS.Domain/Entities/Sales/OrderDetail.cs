using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;

namespace MT_GRMS.Domain.Entities.Sales;

/// <summary>
/// Bảng OrderDetails — Chi tiết từng dòng sản phẩm trên hóa đơn bán lẻ POS.
/// </summary>
public class OrderDetail : IAuditableEntity, ISoftDeletable
{
    /// <summary>Khóa chính định danh dòng chi tiết đơn hàng (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Khóa ngoại tới hóa đơn cha (Orders).</summary>
    [Required]
    public Guid OrderId { get; set; }

    /// <summary>Khóa ngoại tới sản phẩm được bán hoặc tặng (Products).</summary>
    [Required]
    public Guid ProductId { get; set; }

    /// <summary>Khóa ngoại tới chương trình khuyến mãi áp trên dòng hàng (nếu có).</summary>
    public Guid? PromotionId { get; set; }

    /// <summary>ID lô hàng chính (BranchStocks.Id) được xuất cho dòng hàng này.</summary>
    public Guid? BatchId { get; set; }

    /// <summary>Snapshot mã lô hàng chính tại thời điểm bán.</summary>
    [MaxLength(100)]
    public string? BatchCode { get; set; }

    /// <summary>Snapshot hạn sử dụng của lô hàng chính.</summary>
    public DateTime? BatchExpiryDate { get; set; }

    /// <summary>JSON lưu danh sách phân bổ xuất/giữ kho theo từng lô BranchStocks và số lượng đã trả.</summary>
    public string? StockAllocationsJson { get; set; }

    /// <summary>Thứ tự dòng hiển thị trên hóa đơn.</summary>
    [Range(1, int.MaxValue)]
    public int LineNumber { get; set; } = 1;

    /// <summary>Số lượng bán theo đơn vị tính đã chọn.</summary>
    [Range(0, double.MaxValue)]
    public decimal Qty { get; set; } = 1.00m;

    /// <summary>Đơn giá bán gốc theo đơn vị tính trước khi chiết khấu dòng.</summary>
    [Range(0, double.MaxValue)]
    public decimal UnitPrice { get; set; } = 0.00m;

    /// <summary>Số tiền chiết khấu trên dòng (gồm giảm cận hạn FEFO hoặc khuyến mãi).</summary>
    [Range(0, double.MaxValue)]
    public decimal DiscountAmount { get; set; } = 0.00m;

    /// <summary>Đơn giá thực bán sau chiết khấu dòng (Thành tiền = ActualPrice * Qty).</summary>
    [Range(0, double.MaxValue)]
    public decimal ActualPrice { get; set; } = 0.00m;

    /// <summary>Giá vốn bình quân chốt cứng tại thời điểm bán từ BranchStocks.LandedCostPerUnit.</summary>
    [Range(0, double.MaxValue)]
    public decimal CostPriceAtSale { get; set; } = 0.00m;

    /// <summary>True nếu dòng này là quà tặng khuyến mãi 0đ (BUY_X_GET_Y).</summary>
    public bool IsGift { get; set; } = false;

    /// <summary>Khóa ngoại tới đơn vị tính quy đổi được chọn bán (ProductUnits, null = ĐVT cơ bản).</summary>
    public Guid? ProductUnitId { get; set; }

    /// <summary>Snapshot tên đơn vị tính tại thời điểm bán.</summary>
    [MaxLength(50)]
    public string? UnitName { get; set; }

    /// <summary>Hệ số quy đổi về ĐVT cơ bản để trừ kho (SL trừ kho = Qty * ConversionRate).</summary>
    [Range(0.0001, double.MaxValue)]
    public decimal ConversionRate { get; set; } = 1.00m;

    /// <summary>Thuế suất GTGT áp dụng cho dòng hàng theo TT 152/2025/TT-BTC.</summary>
    [Range(0, 1)]
    public decimal AppliedVatRate { get; set; } = 0.01m;

    /// <summary>Tiền thuế GTGT của dòng hàng.</summary>
    [Range(0, double.MaxValue)]
    public decimal VatAmount { get; set; } = 0m;

    /// <summary>Thời điểm tạo dòng hàng (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm.</summary>
    public bool IsDeleted { get; set; } = false;

    // ── Aliases tương thích ngược (không ánh xạ cột DB) ────────────────────────
    [NotMapped]
    public decimal Quantity { get => Qty; set => Qty = value; }

    [NotMapped]
    public decimal TotalLineAmount
    {
        get => ActualPrice * Qty;
        set
        {
            if (Qty > 0)
            {
                ActualPrice = value / Qty;
            }
            else
            {
                ActualPrice = value;
            }
        }
    }

    [NotMapped]
    public string ProductName { get; set; } = string.Empty;

    // ── Khóa ngoại & Navigation ────────────────────────────────────────────────
    /// <summary>Đơn hàng cha chứa dòng hàng này.</summary>
    [ForeignKey(nameof(OrderId))]
    public Order? Order { get; set; }

    /// <summary>Sản phẩm của dòng hàng.</summary>
    [ForeignKey(nameof(ProductId))]
    public Product? Product { get; set; }

    /// <summary>Đơn vị tính quy đổi được chọn bán.</summary>
    [ForeignKey(nameof(ProductUnitId))]
    public ProductUnit? ProductUnit { get; set; }

    /// <summary>Chương trình khuyến mãi áp trên dòng hàng.</summary>
    [ForeignKey(nameof(PromotionId))]
    public Promotion? Promotion { get; set; }
}
