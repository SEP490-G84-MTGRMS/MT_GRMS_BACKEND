using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.Catalog;

/// <summary>
/// Định mức nguyên liệu (BOM) cho sản phẩm tự sản xuất (ProductType = MANUFACTURED).
/// </summary>
public class ProductComponent : ITenantEntity
{
    /// <summary>Khóa chính định danh dòng định mức BOM (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã gian hàng (Tenant) sở hữu bản ghi.</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Khóa ngoại trỏ tới sản phẩm thành phẩm (sản phẩm cha cần chế biến).</summary>
    public Guid ParentProductId { get; set; }

    /// <summary>Khóa ngoại trỏ tới sản phẩm nguyên liệu thành phần.</summary>
    public Guid ComponentProductId { get; set; }

    /// <summary>Định mức số lượng nguyên liệu (theo BaseUnit của nguyên liệu) để tạo ra 1 đơn vị thành phẩm.</summary>
    public decimal Quantity { get; set; } = 1m;

    /// <summary>Thứ tự hiển thị nguyên liệu trong công thức BOM.</summary>
    public int SortOrder { get; set; } = 0;

    /// <summary>ID người dùng đã tạo bản ghi.</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm tạo bản ghi (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm (true = đã xóa logic).</summary>
    public bool IsDeleted { get; set; } = false;

    /// <summary>Navigation tới sản phẩm thành phẩm (cha).</summary>
    [ForeignKey(nameof(ParentProductId))]
    public Product? ParentProduct { get; set; }

    /// <summary>Navigation tới sản phẩm nguyên liệu thành phần.</summary>
    [ForeignKey(nameof(ComponentProductId))]
    public Product? ComponentProduct { get; set; }
}
