using System.ComponentModel.DataAnnotations;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Finance;

/// <summary>
/// Bảng FinanceAccounts — Tài khoản tài chính hợp nhất gồm Két quầy (Till), Két sắt chi nhánh (Safe) và Tài khoản ngân hàng (Bank/VietQR).
/// </summary>
public class FinanceAccount : ITenantEntity
{
    /// <summary>Khóa chính định danh tài khoản tài chính (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã gian hàng (Tenant) sở hữu tài khoản.</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Khóa ngoại tới chi nhánh sở hữu két / tài khoản ngân hàng (null nếu dùng chung toàn gian hàng).</summary>
    public Guid? BranchId { get; set; }

    /// <summary>ID tài khoản ngân hàng vật lý mà sổ chi nhánh này ánh xạ tới.</summary>
    public Guid? PaymentAccountId { get; set; }

    /// <summary>Loại tài khoản (Till = két quầy, Safe = két sắt chi nhánh, Bank = ngân hàng).</summary>
    public FinanceAccountType AccountType { get; set; }

    /// <summary>Tên hiển thị của tài khoản (VD: Két sắt CN1, MBBank - 0987...).</summary>
    [Required, MaxLength(150)]
    public string AccountName { get; set; } = string.Empty;

    /// <summary>Số dư hiện tại của tài khoản (cập nhật đồng bộ cùng CashbookEntries).</summary>
    public decimal CurrentBalance { get; set; }

    /// <summary>Tên ngân hàng (chỉ dùng cho tài khoản loại Bank).</summary>
    [MaxLength(100)]
    public string? BankName { get; set; }

    /// <summary>Số tài khoản ngân hàng nhận chuyển khoản VietQR.</summary>
    [MaxLength(50)]
    public string? AccountNumber { get; set; }

    /// <summary>Tên chủ tài khoản ngân hàng hiển thị trên mã QR.</summary>
    [MaxLength(150)]
    public string? AccountHolderName { get; set; }

    /// <summary>Mã ngân hàng chuẩn Napas (VD: MB, VCB, TCB) để sinh ảnh VietQR động.</summary>
    [MaxLength(50)]
    public string? BankCode { get; set; }

    /// <summary>Đơn vị tiền tệ (mặc định VND).</summary>
    [Required, MaxLength(10)]
    public string Currency { get; set; } = "VND";

    /// <summary>Đánh dấu tài khoản mặc định phát mã VietQR.</summary>
    public bool IsDefaultForVietQr { get; set; }

    /// <summary>API Key SePay đã mã hóa (tuyệt đối không trả ra API công khai).</summary>
    public string? SepayApiKeyEncrypted { get; set; }

    /// <summary>Chuỗi bí mật xác thực Webhook SePay.</summary>
    public string? SepayWebhookSecret { get; set; }

    /// <summary>Trạng thái kết nối SePay (NotConfigured, Connected, Error) quyết định chế độ SEPAY_AUTO hay MANUAL.</summary>
    [Required, MaxLength(50)]
    public string SepayConnectionStatus { get; set; } = "NotConfigured";

    /// <summary>Thời điểm kiểm tra kết nối SePay thành công gần nhất (UTC).</summary>
    public DateTime? SepayLastVerifiedAtUtc { get; set; }

    /// <summary>Thông báo lỗi kết nối SePay gần nhất (nếu có).</summary>
    [MaxLength(500)]
    public string? SepayLastError { get; set; }

    /// <summary>ID ca thu ngân đang mở gắn với két quầy này (nếu là Till).</summary>
    public Guid? ActiveShiftId { get; set; }

    /// <summary>Trạng thái đang hoạt động (false sẽ không phát mã VietQR).</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>Token chống ghi đè đồng thời (Optimistic Concurrency).</summary>
    public byte[]? RowVersion { get; set; }

    /// <summary>ID người dùng tạo bản ghi.</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm tạo bản ghi (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm.</summary>
    public bool IsDeleted { get; set; } = false;
}
