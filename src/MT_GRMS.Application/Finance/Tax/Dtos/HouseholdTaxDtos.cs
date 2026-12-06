using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.Tax.Dtos;

/// <summary>Thông tin hồ sơ thuế HKD (1 MST hợp nhất trên Tenants).</summary>
public sealed record TaxProfileResponse(
    string TaxpayerName,
    string TaxCode,
    string BusinessLocation,
    string PhoneNumber,
    string? TaxAuthorityName,
    string? TaxSignerName,
    string DefaultInvoiceSymbol,
    DateOnly? TaxApprovedDate,
    bool IsProfileComplete,
    IReadOnlyList<string> MissingFields
);

/// <summary>Yêu cầu cập nhật 4 trường cấu hình hồ sơ thuế trên Tenants.</summary>
public sealed record UpdateTaxProfileRequest(
    string? TaxAuthorityName,
    string? TaxSignerName,
    string? DefaultInvoiceSymbol,
    DateOnly? TaxApprovedDate
);

/// <summary>Trạng thái nộp kỳ kê khai thuế (Quarter = 0 cho Nhóm 1 cả năm, 1..4 cho Nhóm 2 theo quý).</summary>
public sealed record TaxPeriodFilingDto(
    int Year,
    int Quarter,
    string PeriodLabel,
    TaxFilingStatus Status,
    DateTime? FiledAtUtc,
    DateOnly DeadlineLocal,
    bool IsOverdue
);

/// <summary>Yêu cầu đánh dấu Đã nộp / Chưa nộp một kỳ kê khai thuế.</summary>
public sealed record UpdatePeriodFilingStatusRequest(
    int Year,
    int Quarter,
    TaxFilingStatus Status
);

/// <summary>Chi tiết nghĩa vụ thuế GTGT (1%) và TNCN FIFO (0,5% phần vượt 1 tỷ) theo từng quý.</summary>
public sealed record QuarterlyTaxBreakdownDto(
    int Year,
    int Quarter,
    string QuarterLabel,
    decimal PosNetRevenue,
    decimal OffPosTaxableRevenue,
    decimal AdjustmentNetDelta,
    int AdjustmentsCount,
    decimal TotalRevenue,
    decimal VatTaxableRevenue,
    decimal VatNonTaxableRevenue,
    decimal VatAmount,
    decimal PitExemptQuotaUsed,
    decimal PitTaxableRevenue,
    decimal PitAmount,
    decimal TotalTaxAmount,
    TaxFilingStatus FilingStatus,
    DateTime? FiledAtUtc,
    DateOnly FilingDeadlineLocal,
    bool IsOverdue
);

/// <summary>Phân bổ doanh thu và ước tính thuế theo từng chi nhánh bán hàng hoạt động.</summary>
public sealed record BranchTaxBreakdownDto(
    Guid BranchId,
    string BranchCode,
    string BranchName,
    decimal VatTaxableRevenue,
    decimal VatNonTaxableRevenue,
    decimal TotalRevenue,
    decimal EstimatedVatAmount,
    decimal EstimatedPitAmount
);

/// <summary>Báo cáo tổng hợp thuế Hộ kinh doanh bán lẻ theo năm (tự phân nhóm 1/2, FIFO 1 tỷ, kèm chỉ số thực nộp Sổ quỹ 2A).</summary>
public sealed record HouseholdTaxSummaryResponse(
    int Year,
    HouseholdTaxGroup HouseholdGroup,
    string HouseholdGroupLabel,
    string DeclarationFormCode,
    string AccountingBookCode,
    decimal ExemptionThreshold,
    decimal ConsolidatedAnnualRevenue,
    decimal PosNetRevenue,
    decimal OffPosTaxableRevenue,
    decimal AdjustmentNetDelta,
    decimal VatTaxableRevenue,
    decimal VatNonTaxableRevenue,
    decimal TotalVatAmount,
    decimal PitExemptQuotaUsed,
    decimal PitTaxableRevenue,
    decimal TotalPitAmount,
    decimal TotalTaxAmount,
    decimal TotalTaxPaidFromCashbook,
    decimal EstimatedRemainingTax,
    TaxPeriodFilingDto AnnualFiling,
    IReadOnlyList<QuarterlyTaxBreakdownDto> Quarters,
    IReadOnlyList<BranchTaxBreakdownDto> BranchBreakdowns
);

/// <summary>Bộ lọc truy vấn Sổ doanh thu S1a-HKD / S2a-HKD (gom [FromQuery] vào 1 DTO).</summary>
public sealed record TaxRevenueBookQuery(
    int Year,
    int? Quarter = null,
    Guid? BranchId = null,
    string? Keyword = null,
    bool IncludeExcluded = false,
    int Page = 1,
    int PageSize = 50
);

/// <summary>Một dòng chứng từ trên Sổ doanh thu S1a-HKD / S2a-HKD.</summary>
public sealed record TaxRevenueBookRowDto(
    string SourceKind,
    Guid SourceId,
    string DocumentCode,
    DateOnly DocumentDate,
    string Description,
    Guid? BranchId,
    string? BranchName,
    decimal GrossAmount,
    decimal DiscountAmount,
    decimal ReturnAmount,
    decimal NetAmount,
    decimal VatTaxableAmount,
    decimal VatNonTaxableAmount,
    string? PaymentMethod,
    bool IsExcluded,
    string? ExcludeReason,
    Guid? EInvoiceId,
    string? EInvoiceReferenceCode,
    EInvoiceSubmissionStatus? EInvoiceStatus
);

/// <summary>Yêu cầu loại bỏ một đơn hàng nội bộ khỏi Sổ doanh thu &amp; Tờ khai thuế.</summary>
public sealed record ExcludeOrderFromTaxRequest(string Reason);
