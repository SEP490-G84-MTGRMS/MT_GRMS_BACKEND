using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Domain.Entities.Inventory;

/// <summary>
/// Bảng BranchStocks (Tồn kho chi nhánh tối giản):
/// - Sản phẩm quản lý theo lô (HasBatches = true): phân biệt theo ExpiryDate, BatchCode chuẩn hóa từ HSD (yyyyMMdd).
/// - Sản phẩm không theo lô (HasBatches = false): ExpiryDate = null, BatchCode dùng UID (Id.ToString("N")), duy nhất 1 dòng / sản phẩm / chi nhánh.
/// - Giá vốn lấy thống nhất từ Product.CostPrice (bình quân gia quyền).
/// </summary>
public class BranchStock : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid BranchId { get; set; }
    public Guid ProductId { get; set; }

    [Required, MaxLength(64)]
    public string BatchCode { get; set; } = string.Empty;

    public DateTime? ExpiryDate { get; set; }
    public decimal QuantityOnHand { get; set; } = 0.000m;

    // Giảm giá cận hạn FEFO
    public decimal FefoDiscountPercent { get; set; } = 0.00m;
    public bool IsFefoDiscountActive { get; set; } = false;
    public DateTime? FefoDiscountStartAtUtc { get; set; }
    public DateTime? FefoDiscountEndAtUtc { get; set; }

    public int RowVersion { get; set; } = 1;

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigations
    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    [ForeignKey(nameof(ProductId))]
    public Product? Product { get; set; }
}
