namespace MT_GRMS.Application.Common;

/// <summary>Cấu hình cổng thanh toán SePay cấp hệ thống (nạp ví SaaS và tài khoản nhận mặc định).</summary>
public class SePaySettings
{
    public const string SectionName = "SePay";

    /// <summary>API Key xác thực webhook SePay cấp hệ thống.</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>Mã ngân hàng nhận tiền của hệ thống (bắt buộc cấu hình theo môi trường).</summary>
    public string BankCode { get; set; } = string.Empty;

    /// <summary>Tên ngân hàng hiển thị của hệ thống.</summary>
    public string BankName { get; set; } = string.Empty;

    /// <summary>Số tài khoản ngân hàng nhận tiền nạp ví hệ thống (bắt buộc cấu hình theo môi trường).</summary>
    public string AccountNumber { get; set; } = string.Empty;

    /// <summary>Tên chủ tài khoản nhận tiền nạp ví hệ thống (bắt buộc cấu hình theo môi trường).</summary>
    public string AccountName { get; set; } = string.Empty;
}

