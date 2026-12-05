using System.ComponentModel.DataAnnotations;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Finance;

/// <summary>
/// Bảng CashbookEntries — Sổ quỹ thu/chi bất biến (Append-Only Ledger) ghi nhận mọi dòng tiền vào/ra Két sắt và Ngân hàng.
/// </summary>
public class CashbookEntry : ITenantEntity
{
    /// <summary>Khóa chính định danh bút toán sổ quỹ (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã gian hàng (Tenant) sở hữu bút toán.</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Mã chứng từ sổ quỹ (VD: CB-..., CB-SEPAY-...).</summary>
    [Required, MaxLength(50)]
    public string EntryCode { get; set; } = string.Empty;

    /// <summary>Khóa ngoại tới tài khoản tài chính (FinanceAccounts.Id) phát sinh thu/chi.</summary>
    public Guid AccountId { get; set; }

    /// <summary>Loại tài khoản phát sinh (Safe = két sắt, Bank = ngân hàng, Till = két quầy).</summary>
    public FinanceAccountType AccountType { get; set; }

    /// <summary>Khóa ngoại tới chi nhánh phát sinh bút toán.</summary>
    public Guid? BranchId { get; set; }

    /// <summary>Chiều giao dịch (Receipt = phiếu thu, Disbursement = phiếu chi).</summary>
    public CashbookEntryType EntryType { get; set; }

    /// <summary>Số tiền thu hoặc chi của bút toán (luôn dương).</summary>
    public decimal Amount { get; set; }

    /// <summary>Số dư tài khoản ngay sau khi ghi nhận bút toán này.</summary>
    public decimal BalanceAfter { get; set; }

    /// <summary>Nguồn nghiệp vụ phát sinh (POS_SALE, OVERPAYMENT_REFUND, ORDER_CANCEL, DEBT, EXPENSE...).</summary>
    [Required, MaxLength(50)]
    public string SourceType { get; set; } = string.Empty;

    /// <summary>Mã danh mục phân loại dòng tiền phục vụ báo cáo tài chính &amp; thuế.</summary>
    [Required, MaxLength(50)]
    public string CategoryCode { get; set; } = "REVIEW_REQUIRED";

    /// <summary>Bản chất tài chính của bút toán (doanh thu, chi phí, điều chuyển nội bộ...).</summary>
    public FinancialNature FinancialNature { get; set; } = FinancialNature.Suspense;

    /// <summary>Cách hạch toán thuế hộ kinh doanh theo Thông tư 152 (TaxableRevenue, NonTaxable...).</summary>
    public CashbookTaxTreatment TaxTreatment { get; set; } = CashbookTaxTreatment.ReviewRequired;

    /// <summary>Giải trình lý do phân loại thuế (nếu được điều chỉnh thủ công).</summary>
    [MaxLength(500)]
    public string? TaxTreatmentReason { get; set; }

    /// <summary>ID bản ghi gốc phát sinh bút toán (Order.Id, PaymentTransaction.Id, ShiftZReport.Id...).</summary>
    public Guid? SourceId { get; set; }

    /// <summary>Mã chứng từ tham chiếu (VD: OrderCode HD..., mã chốt ca...).</summary>
    [Required, MaxLength(100)]
    public string ReferenceCode { get; set; } = string.Empty;

    /// <summary>ID bút toán gốc bị đảo ngược (khi tạo bút toán điều chỉnh đối ứng).</summary>
    public Guid? ReversedEntryId { get; set; }

    /// <summary>Chuỗi băm kiểm toán (Hash Chain) nối với bút toán liền trước để chống sửa dữ liệu sổ quỹ.</summary>
    [Required, MaxLength(128)]
    public string AuditHash { get; set; } = string.Empty;

    /// <summary>Phiên bản thuật toán tính AuditHash.</summary>
    public int AuditSchemaVersion { get; set; } = 2;

    /// <summary>Diễn giải chi tiết nội dung thu/chi hiển thị trên sổ quỹ.</summary>
    [Required, MaxLength(500)]
    public string Description { get; set; } = string.Empty;

    /// <summary>Thời điểm phát sinh thực tế của giao dịch (UTC).</summary>
    public DateTime OccurredAtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>ID người dùng lập bút toán.</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm tạo bản ghi (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm.</summary>
    public bool IsDeleted { get; set; } = false;
}
