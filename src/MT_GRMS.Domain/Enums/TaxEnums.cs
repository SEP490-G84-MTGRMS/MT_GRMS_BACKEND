namespace MT_GRMS.Domain.Enums;

/// <summary>
/// Phân nhóm hộ kinh doanh bán lẻ theo ngưỡng doanh thu 1 tỷ đồng/năm (NĐ 68/2026 &amp; NĐ 141/2026).
/// </summary>
public enum HouseholdTaxGroup
{
    /// <summary>Nhóm 1: Doanh thu năm &lt;= 1 tỷ đ — miễn GTGT &amp; TNCN, lập sổ S1a-HKD, tờ khai 01/TKN-CNKD.</summary>
    Group1_Exempt = 1,

    /// <summary>Nhóm 2: Doanh thu năm &gt; 1 tỷ đ — GTGT 1% toàn bộ doanh thu chịu thuế, TNCN 0,5% phần vượt 1 tỷ, sổ S2a-HKD, tờ khai 01/CNKD.</summary>
    Group2_RevenuePercent = 2
}

/// <summary>
/// Trạng thái nộp kỳ kê khai thuế trong bảng TaxPeriodFilings.
/// </summary>
public enum TaxFilingStatus
{
    Unsubmitted = 0,
    Submitted = 1
}

/// <summary>
/// Tính chất hóa đơn điện tử mẫu 2 (hóa đơn bán hàng HKD theo NĐ 70/2025 &amp; SePay Sandbox).
/// </summary>
public enum EInvoiceNature
{
    Original = 1,
    Adjusted = 2
}

/// <summary>
/// Loại điều chỉnh hóa đơn điện tử theo API POST /v1/invoices/adjust của SePay.
/// </summary>
public enum EInvoiceAdjustmentType
{
    Increase = 1,
    Decrease = 2,
    Info = 3
}

/// <summary>
/// Phân loại người mua trên hóa đơn điện tử SePay.
/// </summary>
public enum EInvoiceBuyerType
{
    Personal = 1,
    Company = 2
}

/// <summary>
/// Vòng đời 2 trạng thái tối giản của hóa đơn điện tử offline (chỉ xuất file để nộp cổng SePay/CQT).
/// </summary>
public enum EInvoiceSubmissionStatus
{
    Unsubmitted = 0,
    Submitted = 1
}
