namespace MT_GRMS.Application.Common;

/// <summary>Cấu hình cổng thanh toán SePay cấp hệ thống (nạp ví SaaS và tài khoản nhận mặc định).</summary>
public class SePaySettings
{
    public const string SectionName = "SePay";

    /// <summary>API Key xác thực webhook SePay cấp hệ thống.</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>Mã ngân hàng nhận tiền mặc định của hệ thống.</summary>
    public string BankCode { get; set; } = "MBBank";

    /// <summary>Tên ngân hàng hiển thị mặc định.</summary>
    public string BankName { get; set; } = "MB Bank (Ngân hàng Quân Đội)";

    /// <summary>Số tài khoản ngân hàng nhận tiền nạp ví hệ thống.</summary>
    public string AccountNumber { get; set; } = "190065228888";

    /// <summary>Tên chủ tài khoản nhận tiền nạp ví hệ thống.</summary>
    public string AccountName { get; set; } = "CONG TY TNHH PHAN MEM MT-GRMS";
}

