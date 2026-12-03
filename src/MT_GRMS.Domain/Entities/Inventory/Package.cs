using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Domain.Entities.Inventory;

/// <summary>
/// Khay bán sẵn gắn đúng 1 dòng tồn BranchStock (lô).
/// </summary>
public class Package : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid BranchId { get; set; }
    public Guid ProductId { get; set; }
    public Guid BranchStockId { get; set; }

    [Required, MaxLength(100)]
    public string InternalCode { get; set; } = string.Empty;

    /// <summary>Tên hiển thị khi bán / tìm kiếm (vd: Dưa hấu khay 1kg).</summary>
    [MaxLength(255)]
    public string? Name { get; set; }

    [MaxLength(100)]
    public string? Barcode { get; set; }

    public decimal NetWeight { get; set; } = 0.000m;
    public decimal SellingPrice { get; set; } = 0.00m;

    /// <summary>Ngày sản xuất / ngày đóng khay (mặc định = ngày tạo).</summary>
    public DateTime? ManufactureDate { get; set; }
    public DateTime? ExpiryDate { get; set; }

    /// <summary>PORTIONING | PROCESSING | SUPPLIER_TRAY</summary>
    [Required, MaxLength(30)]
    public string RepackType { get; set; } = "PORTIONING";

    public Guid? RepackOrderId { get; set; }
    public Guid? GoodsReceiptLineId { get; set; }

    /// <summary>AVAILABLE | QUARANTINED | SOLD | RETURNED | VOID</summary>
    [Required, MaxLength(30)]
    public string Status { get; set; } = "AVAILABLE";

    [MaxLength(50)]
    public string? VoidMode { get; set; }

    [MaxLength(500)]
    public string? VoidReason { get; set; }

    public Guid? SoldOrderId { get; set; }
    public Guid? SoldOrderDetailId { get; set; }
    public DateTime? SoldAt { get; set; }

    public string? PriceHistoryJson { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    [ForeignKey(nameof(ProductId))]
    public Product? Product { get; set; }

    [ForeignKey(nameof(BranchStockId))]
    public BranchStock? BranchStock { get; set; }

    [ForeignKey(nameof(RepackOrderId))]
    public RepackOrder? RepackOrder { get; set; }
}
