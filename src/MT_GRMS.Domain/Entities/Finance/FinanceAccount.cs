using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Finance;

/// <summary>
/// Bảng tài khoản quỹ hợp nhất (FinanceAccounts):
/// Quản lý 3 loại quỹ của cửa hàng gồm Két quầy tại POS (Till), Két sắt chi nhánh của Chủ (Safe) và Tài khoản ngân hàng (Bank).
/// Quy tắc: Mỗi chi nhánh đang hoạt động có tối đa 01 két Till và 01 két Safe active (ràng buộc qua unique index DB).
/// </summary>
[Table("FinanceAccounts")]
public class FinanceAccount : ITenantEntity
{
    /// <summary>Khóa chính định danh tài khoản quỹ/ngân hàng (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã cửa hàng (Tenant) sở hữu quỹ.</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Mã chi nhánh. Bắt buộc có giá trị với két vật lý (Till/Safe); có thể null với tài khoản ngân hàng dùng chung.</summary>
    public Guid? BranchId { get; set; }

    /// <summary>Loại quỹ: 1 = Till (Két quầy ca nhân viên), 2 = Safe (Két sắt chủ), 3 = Bank (Ngân hàng).</summary>
    [Required]
    public FinanceAccountType AccountType { get; set; }

    /// <summary>Tên quỹ hiển thị trên sổ quỹ.</summary>
    [Required, MaxLength(150)]
    public string AccountName { get; set; } = string.Empty;

    /// <summary>Số dư hiện tại. Cập nhật nguyên tử trong cùng transaction khi ghi bút toán CashbookEntries; két vật lý luôn >= 0.</summary>
    [Required]
    [Column(TypeName = "decimal(18,2)")]
    public decimal CurrentBalance { get; set; }

    // --- Nhóm thông tin tài khoản Ngân hàng / VietQR / SePay ---
    /// <summary>Tên ngân hàng hiển thị (VD: MB Bank, Vietcombank).</summary>
    [MaxLength(100)]
    public string? BankName { get; set; }

    /// <summary>Số tài khoản ngân hàng nhận tiền chuyển khoản.</summary>
    [MaxLength(50)]
    public string? AccountNumber { get; set; }

    /// <summary>Tên chủ tài khoản ngân hàng (in hoa không dấu theo chuẩn VietQR).</summary>
    [MaxLength(200)]
    public string? AccountHolderName { get; set; }

    /// <summary>Mã ngân hàng chuẩn Napas/VietQR (VD: MB, VCB, ICB, TCB).</summary>
    [MaxLength(30)]
    public string? BankCode { get; set; }

    /// <summary>Đánh dấu tài khoản ngân hàng mặc định cho VietQR của chi nhánh/gian hàng.</summary>
    public bool IsDefaultForVietQr { get; set; }

    /// <summary>Trạng thái kết nối tự động SePay (lưu dạng chuỗi tối đa 30 ký tự qua HasConversion&lt;string&gt;).</summary>
    [Required]
    public SepayConnectionStatus SepayConnectionStatus { get; set; } = SepayConnectionStatus.NotConfigured;

    /// <summary>Thời điểm gần nhất xác thực kết nối thành công với API SePay (UTC).</summary>
    public DateTime? SepayLastVerifiedAtUtc { get; set; }

    /// <summary>Thông báo lỗi gần nhất khi xác thực hoặc đồng bộ SePay thất bại.</summary>
    [MaxLength(500)]
    public string? SepayLastError { get; set; }

    /// <summary>Trạng thái đang sử dụng của quỹ.</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>Token kiểm soát đồng thời (Optimistic Concurrency) khi cập nhật số dư; AppDbContext tự sinh bytea mới mỗi lần lưu.</summary>
    [ConcurrencyCheck]
    public byte[]? RowVersion { get; set; }

    // --- Trường hệ thống ---
    /// <summary>ID người dùng tạo tài khoản quỹ.</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm tạo bản ghi (UTC).</summary>
    [Required]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm.</summary>
    public bool IsDeleted { get; set; } = false;
}
