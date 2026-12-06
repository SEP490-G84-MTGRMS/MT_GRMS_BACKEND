using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Finance;

/// <summary>
/// Bảng Sổ quỹ (CashbookEntries) lưu toàn bộ dòng tiền thu/chi của hệ thống theo nguyên tắc nối tiếp (Append-Only).
/// Loại quỹ (Till/Safe/Bank) được suy ra chuẩn 3NF qua khóa ngoại AccountId -> FinanceAccounts.
/// Phiếu sai chỉ được hủy bằng cách sinh bút toán đảo (COMPENSATING) trỏ ReversedEntryId về phiếu gốc.
/// </summary>
[Table("CashbookEntries")]
public class CashbookEntry : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã cửa hàng (Tenant).</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Mã phiếu duy nhất trong phạm vi cửa hàng (VD: PT-..., PC-..., CB-...).</summary>
    [Required, MaxLength(50)]
    public string EntryCode { get; set; } = string.Empty;

    /// <summary>Khóa ngoại trỏ tới quỹ phát sinh giao dịch (Till / Safe / Bank).</summary>
    [Required]
    public Guid AccountId { get; set; }

    /// <summary>Chi nhánh phát sinh. Bắt buộc với két vật lý Till/Safe.</summary>
    public Guid? BranchId { get; set; }

    /// <summary>Mã nhóm nghiệp vụ nguyên tử: hai vế thu-chi của một lần chuyển két/chuyển quỹ dùng chung OperationId.</summary>
    public Guid? OperationId { get; set; }

    /// <summary>Mã ca POS liên kết: có giá trị khi bán hàng tại quầy, chi trong ca, bù két giữa ca hay bàn giao cuối ca; để trống khi thiết lập két trước ca.</summary>
    public Guid? ShiftId { get; set; }

    /// <summary>Chiều tiền: Receipt (Thu vào quỹ) hoặc Payment (Chi ra khỏi quỹ).</summary>
    [Required]
    public CashbookEntryType EntryType { get; set; }

    /// <summary>Số tiền giao dịch (luôn > 0).</summary>
    [Required]
    [Column(TypeName = "decimal(18,2)")]
    public decimal Amount { get; set; }

    /// <summary>Số dư của quỹ ngay sau khi ghi bút toán này.</summary>
    [Required]
    [Column(TypeName = "decimal(18,2)")]
    public decimal BalanceAfter { get; set; }

    /// <summary>Nguồn sinh bút toán trong hệ thống (xem hằng số CashbookSourceTypes).</summary>
    [Required, MaxLength(50)]
    public string SourceType { get; set; } = CashbookSourceTypes.Manual;

    /// <summary>Mã loại nghiệp vụ phục vụ tổng hợp báo cáo (VD: OWNER_DEPOSIT, OFF_POS_SALE, OTHER_PAYMENT, TAX_PAYMENT, INTERNAL_TRANSFER...).</summary>
    [Required, MaxLength(50)]
    public string CategoryCode { get; set; } = "OTHER";

    /// <summary>Tên loại thu/chi hiển thị  (VD: "Chi phí điện", "Chi phí thuê mặt bằng").</summary>
    [MaxLength(120)]
    public string? CategoryName { get; set; }

    /// <summary>Loại đối tượng nộp/nhận: CUSTOMER, SUPPLIER, EMPLOYEE, TAX_AUTHORITY, INTERNAL hoặc OTHER (lưu dạng chuỗi qua HasConversion&lt;string&gt;).</summary>
    public CounterpartyType? CounterpartyType { get; set; }

    /// <summary>Tên đối tượng nộp/nhận tiền (VD: Điện lực TP.HCM, Nguyễn Văn A...).</summary>
    [MaxLength(200)]
    public string? CounterpartyName { get; set; }

    /// <summary>Cờ xác định bút toán có tính vào thuế HKD hay không (Receipt = doanh thu chịu thuế, Payment = chi phí được trừ).</summary>
    [Required]
    public bool IsTaxApplicable { get; set; }

    /// <summary>ID chứng từ gốc nếu sinh tự động từ phân hệ khác (Order, ShiftZReport, ShiftCashMovement, ExpenseVoucher...); để null khi lập phiếu thủ công.</summary>
    public Guid? SourceId { get; set; }

    /// <summary>Số hóa đơn, mã giao dịch ngân hàng hoặc mã đối chiếu.</summary>
    [Required, MaxLength(100)]
    public string ReferenceCode { get; set; } = string.Empty;

    /// <summary>Liên kết ngược từ bút toán đảo (COMPENSATING) về ID của phiếu gốc bị hủy.</summary>
    public Guid? ReversedEntryId { get; set; }

    /// <summary>Diễn giải nghiệp vụ.</summary>
    [Required, MaxLength(500)]
    public string Description { get; set; } = string.Empty;

    /// <summary>Thời điểm giao dịch phát sinh thực tế (UTC).</summary>
    [Required]
    public DateTime OccurredAtUtc { get; set; } = DateTime.UtcNow;

    // --- Trường hệ thống ---
    public Guid? CreatedBy { get; set; }

    [Required]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // --- Navigation để truy xuất AccountType qua AccountId chuẩn 3NF ---
    [ForeignKey(nameof(AccountId))]
    public FinanceAccount? Account { get; set; }
}
