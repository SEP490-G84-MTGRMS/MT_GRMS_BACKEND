using System;
using System.ComponentModel.DataAnnotations;

namespace MT_GRMS.Application.Finance.Payments.Dtos;

/// <summary>Tham số truy vấn cấu hình VietQR công khai cho quầy bán hàng POS.</summary>
public class PublicQrConfigQuery
{
    /// <summary>Mã gian hàng (chỉ dùng khi gọi chưa đăng nhập).</summary>
    [MaxLength(50)]
    public string? TenantId { get; set; }

    /// <summary>ID chi nhánh đang bán hàng (khuyến nghị truyền để lấy đúng tài khoản ngân hàng chi nhánh).</summary>
    public Guid? BranchId { get; set; }

    /// <summary>Mã đơn hàng (nếu truyền sẽ lấy đúng tài khoản đã khóa trên đơn đó).</summary>
    [MaxLength(50)]
    public string? OrderCode { get; set; }

    /// <summary>ID tài khoản ngân hàng thu ngân chọn trên dropdown POS (ưu tiên dùng khi chưa tạo đơn).</summary>
    public Guid? FinanceAccountId { get; set; }
}

/// <summary>Thông tin cấu hình VietQR công khai trả cho màn POS (tuyệt đối không trả API Key / Secret).</summary>
public record PublicQrConfigResponse(
    string TenantId,
    string TenantPrefix,
    Guid? BranchId,
    Guid PaymentAccountId,
    Guid FinanceAccountId,
    string BankCode,
    string BankName,
    string BankAccountNumber,
    string BankAccountName,
    bool IsActive,
    string VerificationMode = "MANUAL"
);

/// <summary>Trạng thái thanh toán của đơn hàng VietQR phục vụ polling tại màn POS.</summary>
public record OrderPaymentStatusResponse(
    string OrderCode,
    string Status,
    bool IsPaid,
    string PaymentStatus,
    decimal FinalAmount,
    decimal DepositAmount,
    decimal RemainingAmount,
    DateTime? UpdatedAt,
    decimal ExpectedBankAmount = 0m,
    decimal OverpaidAmount = 0m,
    bool OverpaidRefunded = false
);
