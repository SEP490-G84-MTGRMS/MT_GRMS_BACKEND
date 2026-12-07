using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.Tax.Dtos;

/// <summary>Kết quả phân trang Hóa đơn điện tử kèm tổng số hóa đơn chưa hợp lệ trên toàn bộ tập lọc.</summary>
public sealed class EInvoicePagedResult : PagedResult<EInvoiceDto>
{
    public int TotalInvalidCount { get; init; }
}

/// <summary>Bộ lọc truy vấn danh sách Hóa đơn điện tử (gom [FromQuery] vào 1 DTO).</summary>
public sealed record EInvoiceQuery(
    int? Year = null,
    int? Quarter = null,
    DateOnly? FromDate = null,
    DateOnly? ToDate = null,
    Guid? BranchId = null,
    EInvoiceSubmissionStatus? SubmissionStatus = null,
    EInvoiceNature? Nature = null,
    bool OnlyInvalid = false,
    string? Keyword = null,
    int Page = 1,
    int PageSize = 50
);

/// <summary>Chi tiết một dòng hàng hóa/dịch vụ trên hóa đơn điện tử mẫu 2.</summary>
public sealed record EInvoiceItemDto(
    int LineNumber,
    string ItemCode,
    string ItemName,
    string UnitName,
    decimal Quantity,
    decimal UnitPrice,
    decimal DiscountAmount,
    decimal LineTotal,
    int LineType
);

/// <summary>Thông tin hiển thị một Hóa đơn điện tử (kèm kết quả kiểm duyệt SePay Sandbox).</summary>
public sealed record EInvoiceDto(
    Guid Id,
    Guid BranchId,
    string? BranchName,
    Guid? OrderId,
    string? OrderCode,
    Guid? OriginalInvoiceId,
    string? OriginalReferenceCode,
    string ReferenceCode,
    string InvoiceSymbol,
    string? InvoiceNumber,
    DateOnly InvoiceDate,
    EInvoiceNature Nature,
    EInvoiceAdjustmentType? AdjustmentType,
    decimal Amount,
    bool VatTaxable,
    string PaymentMethod,
    EInvoiceBuyerType BuyerType,
    string? BuyerName,
    string? BuyerLegalName,
    string? BuyerTaxCode,
    string? BuyerNationalId,
    string? BuyerAddress,
    string? BuyerEmail,
    string? BuyerPhone,
    string? BuyerCode,
    string? AdjustmentReason,
    EInvoiceSubmissionStatus SubmissionStatus,
    DateTime? SubmittedAtUtc,
    DateTime CreatedAt,
    bool IsValidForSePay,
    IReadOnlyList<string> ValidationErrors
);

/// <summary>Chi tiết đầy đủ một Hóa đơn điện tử kèm danh sách mặt hàng từ OrderDetails hoặc dòng điều chỉnh.</summary>
public sealed record EInvoiceDetailDto(
    EInvoiceDto Invoice,
    IReadOnlyList<EInvoiceItemDto> Items
);

/// <summary>Nhóm trường thông tin người mua dùng chung để chia sẻ validator giữa lập mới, sửa và điều chỉnh HĐĐT.</summary>
public interface IBuyerInvoiceRequest
{
    string? PaymentMethod { get; }
    string? BuyerName { get; }
    string? BuyerLegalName { get; }
    string? BuyerTaxCode { get; }
    string? BuyerNationalId { get; }
    string? BuyerAddress { get; }
    string? BuyerEmail { get; }
    string? BuyerPhone { get; }
    string? BuyerCode { get; }
}

/// <summary>Tạo mới Hóa đơn điện tử gốc từ đơn hàng POS (hoặc phiếu thu hợp lệ).</summary>
public sealed record CreateEInvoiceFromOrderRequest(
    Guid OrderId,
    string? InvoiceSymbol = null,
    DateOnly? InvoiceDate = null,
    string? PaymentMethod = null,
    EInvoiceBuyerType BuyerType = EInvoiceBuyerType.Personal,
    string? BuyerName = null,
    string? BuyerLegalName = null,
    string? BuyerTaxCode = null,
    string? BuyerNationalId = null,
    string? BuyerAddress = null,
    string? BuyerEmail = null,
    string? BuyerPhone = null,
    string? BuyerCode = null
) : IBuyerInvoiceRequest;

/// <summary>Cập nhật thông tin hóa đơn khi còn ở trạng thái Chưa nộp (Unsubmitted).</summary>
public sealed record UpdateEInvoiceBuyerRequest(
    string? InvoiceSymbol,
    DateOnly? InvoiceDate,
    string? PaymentMethod,
    EInvoiceBuyerType BuyerType,
    string? BuyerName,
    string? BuyerLegalName,
    string? BuyerTaxCode,
    string? BuyerNationalId,
    string? BuyerAddress,
    string? BuyerEmail,
    string? BuyerPhone,
    string? BuyerCode
) : IBuyerInvoiceRequest;

/// <summary>Lập Hóa đơn điều chỉnh (-DC1, -DC2) cho hóa đơn gốc Đã nộp (NĐ 70/2025 &amp; SePay /invoices/adjust).</summary>
public sealed record CreateAdjustmentEInvoiceRequest(
    Guid OriginalInvoiceId,
    EInvoiceAdjustmentType AdjustmentType,
    decimal Amount,
    bool VatTaxable,
    DateOnly InvoiceDate,
    string AdjustmentReason,
    string? PaymentMethod = null,
    EInvoiceBuyerType? BuyerType = null,
    string? BuyerName = null,
    string? BuyerLegalName = null,
    string? BuyerTaxCode = null,
    string? BuyerNationalId = null,
    string? BuyerAddress = null,
    string? BuyerEmail = null,
    string? BuyerPhone = null,
    string? BuyerCode = null
) : IBuyerInvoiceRequest;

/// <summary>Một hóa đơn được xác nhận Đã nộp lên SePay/CQT (kèm tùy chọn số hóa đơn 8 chữ số).</summary>
public sealed record MarkEInvoiceSubmittedItem(
    Guid Id,
    string? InvoiceNumber = null
);

/// <summary>Yêu cầu đánh dấu hàng loạt hóa đơn sang trạng thái Đã nộp.</summary>
public sealed record MarkEInvoicesSubmittedRequest(
    IReadOnlyList<MarkEInvoiceSubmittedItem> Items
);

/// <summary>Yêu cầu xuất gói JSON / Excel chuẩn SePay eInvoice Sandbox API v1 (khớp bộ lọc UI).</summary>
public sealed record ExportEInvoicesRequest(
    IReadOnlyList<Guid>? InvoiceIds = null,
    int? Year = null,
    int? Quarter = null,
    DateOnly? FromDate = null,
    DateOnly? ToDate = null,
    Guid? BranchId = null,
    EInvoiceSubmissionStatus? SubmissionStatus = null,
    EInvoiceNature? Nature = null,
    string? Keyword = null
);

/// <summary>Gói JSON chuẩn đầu vào POST /v1/invoices/create và POST /v1/invoices/adjust của SePay Sandbox.</summary>
public sealed record SePayExportBundleDto(
    DateTime ExportedAtUtc,
    int TotalInvoices,
    IReadOnlyList<object> CreatePayloads,
    IReadOnlyList<object> AdjustPayloads
);
