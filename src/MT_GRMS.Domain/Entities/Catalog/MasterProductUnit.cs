using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.Catalog;

/// <summary>
/// Thực thể Quy cách đóng gói / Đơn vị tính mẫu toàn cầu
/// </summary>
public class MasterProductUnit : IAuditableEntity, ISoftDeletable
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    public Guid MasterProductId { get; set; }

    [Required, MaxLength(50)]
    public string UnitName { get; set; } = string.Empty;

    public decimal ConversionRate { get; set; } = 1.00m;

    [MaxLength(50)]
    public string? Barcode { get; set; }

    public bool IsPurchaseUnit { get; set; } = true;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigation
    [ForeignKey(nameof(MasterProductId))]
    public MasterProduct? MasterProduct { get; set; }
}
