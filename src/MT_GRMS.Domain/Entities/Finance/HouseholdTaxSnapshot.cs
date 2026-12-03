using System.ComponentModel.DataAnnotations;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Finance;

/// <summary>
/// Bản ghi chốt kỳ tính thuế bất biến của Hộ kinh doanh theo TT 152/2025/TT-BTC &amp; NĐ 141/2026/NĐ-CP (FE-19).
/// </summary>
public class HouseholdTaxSnapshot : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid? BranchId { get; set; }
    public TaxPeriodType PeriodType { get; set; }
    public int Year { get; set; }
    public int PeriodNumber { get; set; }

    public decimal AnnualAccumulatedRevenue { get; set; }
    public HouseholdTaxGroup HouseholdGroup { get; set; }
    public bool IsTaxExempt { get; set; }
    public decimal TaxableRevenueInPeriod { get; set; }

    public decimal VatRate { get; set; }
    public decimal VatAmount { get; set; }
    public decimal PitRate { get; set; }
    public decimal PitAmount { get; set; }
    public decimal TotalTaxAmount { get; set; }

    /// <summary>
    /// Phương pháp tính TNCN được áp dụng trong kỳ này (chỉ ghi nhận khi !IsTaxExempt).
    /// </summary>
    public TaxCalculationMethod? AppliedPitMethod { get; set; }

    /// <summary>
    /// Lưu trữ snapshot chi tiết 4 sổ kế toán (S2b, S2c, S2d, S2e) dạng JSON tại thời điểm chốt.
    /// </summary>
    [Required]
    public string BookDataJson { get; set; } = "{}";

    /// <summary>Quy tắc thuế và khóa phương pháp tại thời điểm chốt, lưu dạng JSON.</summary>
    [Required]
    public string TaxPolicyJson { get; set; } = "{}";

    /// <summary>
    /// Chữ ký số HMAC-SHA256 bảo đảm tính toàn vẹn và chống giả mạo số liệu của snapshot chốt kỳ.
    /// </summary>
    [Required, MaxLength(128)]
    public string AuditSignatureHash { get; set; } = string.Empty;

    [Required, MaxLength(150)]
    public string FinalizedBy { get; set; } = string.Empty;

    public DateTime FinalizedAtUtc { get; set; } = DateTime.UtcNow;

    [MaxLength(1000)]
    public string? Notes { get; set; }

    /// <summary>
    /// Trạng thái của snapshot: Finalized (đang khóa kỳ) hoặc Superseded (lịch sử đã bị sửa đổi).
    /// </summary>
    public TaxSnapshotStatus Status { get; set; } = TaxSnapshotStatus.Finalized;

    /// <summary>
    /// Phiên bản điều chỉnh (0: bản gốc, 1, 2...: các bản sửa đổi hồi tố).
    /// </summary>
    public int RevisionNumber { get; set; } = 0;

    /// <summary>
    /// Id của snapshot trước đó mà bản ghi này thay thế (nếu có).
    /// </summary>
    public Guid? SupersededSnapshotId { get; set; }

    /// <summary>
    /// Lý do thay thế / số biên bản điều chỉnh khi chốt lại kỳ tính thuế đã khóa.
    /// </summary>
    [MaxLength(1000)]
    public string? RectificationReason { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;
}
