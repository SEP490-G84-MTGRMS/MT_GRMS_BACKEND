using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;

namespace MT_GRMS.Domain.Entities.Sales;

/// <summary>
/// Bảng OrderDetails (Chi tiết mặt hàng trên hóa đơn bán lẻ POS)
/// </summary>
public class OrderDetail : IAuditableEntity, ISoftDeletable
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    public Guid OrderId { get; set; }
    public Guid ProductId { get; set; }
    public Guid? PromotionId { get; set; }
    public Guid? BatchId { get; set; }

    [MaxLength(100)]
    public string? BatchCode { get; set; }

    public DateTime? BatchExpiryDate { get; set; }

    /// <summary>JSON of per-lot base quantities issued or reserved for this line.</summary>
    public string? StockAllocationsJson { get; set; }

    public int LineNumber { get; set; } = 1;
    public decimal Qty { get; set; } = 1.00m;
    public decimal UnitPrice { get; set; } = 0.00m;
    public decimal DiscountAmount { get; set; } = 0.00m;
    public decimal ActualPrice { get; set; } = 0.00m;
    public decimal CostPriceAtSale { get; set; } = 0.00m; // Giá vốn chốt cứng tại thời điểm xuất bán (Chống méo mó hồi tố)
    public bool IsGift { get; set; } = false;

    // Đơn vị tính quy đổi trên đơn hàng
    public Guid? ProductUnitId { get; set; }

    [MaxLength(50)]
    public string? UnitName { get; set; }

    public decimal ConversionRate { get; set; } = 1.00m;

    /// <summary>Có giá trị khi dòng hóa đơn là bán khay.</summary>
    public Guid? PackageId { get; set; }

    // Thuế GTGT từng dòng hàng theo TT 152/2025/TT-BTC
    public decimal AppliedVatRate { get; set; } = 0.01m;
    public decimal VatAmount { get; set; } = 0m;
    public decimal VatDiscountAmount { get; set; } = 0m;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Backward compatibility aliases
    [NotMapped]
    public decimal Quantity { get => Qty; set => Qty = value; }
    [NotMapped]
    public decimal TotalLineAmount { get => ActualPrice * Qty; set => ActualPrice = Qty > 0 ? value / Qty : value; }
    [NotMapped]
    public string ProductName { get; set; } = string.Empty;

    // Navigations
    [ForeignKey(nameof(OrderId))]
    public Order? Order { get; set; }

    [ForeignKey(nameof(ProductId))]
    public Product? Product { get; set; }

    [ForeignKey(nameof(ProductUnitId))]
    public ProductUnit? ProductUnit { get; set; }

    [ForeignKey(nameof(PromotionId))]
    public Promotion? Promotion { get; set; }
}
