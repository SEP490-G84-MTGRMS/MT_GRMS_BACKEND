using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Finance;

/// <summary>
/// Bảng lưu trạng thái đã nộp tờ khai thuế theo từng kỳ (Quarter = 0 cho Nhóm 1 cả năm, 1..4 cho Nhóm 2 theo quý).
/// Đồng thời đóng vai trò khóa bảo vệ kỳ thuế (T1) chặn sửa/đảo chứng từ có tính thuế về kỳ đã nộp.
/// </summary>
[Table("TaxPeriodFilings")]
public class TaxPeriodFiling : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required]
    public int Year { get; set; }

    /// <summary>0 = Cả năm (Nhóm 1), 1..4 = Quý 1..4 (Nhóm 2).</summary>
    [Required]
    public int Quarter { get; set; }

    [Required]
    public TaxFilingStatus Status { get; set; } = TaxFilingStatus.Unsubmitted;

    public DateTime? FiledAtUtc { get; set; }

    [ConcurrencyCheck]
    public byte[]? RowVersion { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;
}
