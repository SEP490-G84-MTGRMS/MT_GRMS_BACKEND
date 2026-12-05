using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.Catalog;

/// <summary>
/// Bảng Categories (Danh mục ngành hàng dạng phẳng, không phân cấp cha con)
/// </summary>
public class Category : ITenantEntity
{
    /// <summary>Khóa chính định danh nhóm hàng (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã gian hàng (Tenant) sở hữu nhóm hàng này (phục vụ đa thuê bao).</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Mã nhóm hàng nội bộ (duy nhất trong phạm vi Tenant).</summary>
    [Required, MaxLength(50)]
    public string CategoryCode { get; set; } = string.Empty;

    /// <summary>Tên hiển thị của nhóm hàng / ngành hàng.</summary>
    [Required, MaxLength(150)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Mô tả chi tiết về nhóm hàng (không bắt buộc).</summary>
    [MaxLength(500)]
    public string? Description { get; set; }

    /// <summary>ID người dùng đã tạo bản ghi.</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm tạo bản ghi (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm (true = đã ẩn/xóa logic, không xóa cứng khỏi DB).</summary>
    public bool IsDeleted { get; set; } = false;

    /// <summary>Alias tương thích ngược (không tạo cột DB), trỏ sang Name.</summary>
    [NotMapped]
    public string CategoryName { get => Name; set => Name = value; }

    /// <summary>Danh sách các sản phẩm thuộc nhóm hàng này (quan hệ 1:N).</summary>
    public ICollection<Product> Products { get; set; } = new List<Product>();
}
