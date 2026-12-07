using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.Finance;

/// <summary>
/// Bảng PaymentTransactions — Lưu vết giao dịch chuyển khoản ngân hàng qua SePay / VietQR
/// để chống xử lý trùng webhook (Idempotency) và đối soát đơn hàng POS.
/// </summary>
public class PaymentTransaction : ITenantEntity
{
    /// <summary>Khóa chính định danh giao dịch ngân hàng (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã gian hàng (Tenant) nhận giao dịch.</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>ID đơn hàng POS đã đối khớp được (null nếu giao dịch chưa khớp đơn).</summary>
    public Guid? OrderId { get; set; }

    /// <summary>ID chi nhánh liên quan tới giao dịch.</summary>
    public Guid? BranchId { get; set; }

    /// <summary>Snapshot ID tài khoản thanh toán cũ (trước khi gom về FinanceAccounts).</summary>
    public Guid? PaymentAccountId { get; set; }

    /// <summary>Khóa ngoại tới tài khoản ngân hàng (FinanceAccounts) nhận tiền.</summary>
    public Guid? FinanceAccountId { get; set; }

    /// <summary>Mã giao dịch duy nhất từ SePay / Ngân hàng (Unique theo TenantId để chống lặp).</summary>
    [Required, MaxLength(100)]
    public string BankTransactionId { get; set; } = string.Empty;

    /// <summary>Tên ngân hàng hoặc cổng thanh toán (VD: MBBank, Vietcombank, VietQR).</summary>
    [Required, MaxLength(50)]
    public string Gateway { get; set; } = string.Empty;

    /// <summary>Số tiền chuyển khoản thực nhận (VNĐ).</summary>
    [Range(0, double.MaxValue)]
    public decimal AmountIn { get; set; }

    /// <summary>Số dư lũy kế tài khoản ngân hàng do SePay trả về.</summary>
    public decimal? Accumulated { get; set; }

    /// <summary>Nội dung chuyển khoản chứa mã đơn hàng để hệ thống tự đối khớp.</summary>
    [Required, MaxLength(500)]
    public string TransactionContent { get; set; } = string.Empty;

    /// <summary>Mã tham chiếu ngân hàng (ReferenceNumber).</summary>
    [MaxLength(100)]
    public string? ReferenceNumber { get; set; }

    /// <summary>Thời điểm ngân hàng ghi nhận giao dịch.</summary>
    public DateTime TransactionDate { get; set; }

    /// <summary>True nếu giao dịch đã được đối soát chéo 2 chiều qua API SePay.</summary>
    public bool VerifiedBySepayApi { get; set; } = false;

    /// <summary>Chuỗi JSON nguyên bản từ webhook SePay phục vụ kiểm tra/tra soát.</summary>
    public string? RawPayloadJson { get; set; }

    /// <summary>ID người dùng tạo bản ghi (null nếu do webhook tự động).</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm tạo bản ghi (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm.</summary>
    public bool IsDeleted { get; set; } = false;

    // ── Khóa ngoại & Navigation ────────────────────────────────────────────────
    /// <summary>Tài khoản ngân hàng nhận giao dịch chuyển khoản.</summary>
    [ForeignKey(nameof(FinanceAccountId))]
    public FinanceAccount? FinanceAccount { get; set; }
}
