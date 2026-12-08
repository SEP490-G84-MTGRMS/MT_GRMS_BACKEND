namespace MT_GRMS.Application.Debt.Dtos;

/// <summary>Yêu cầu thu nợ khách hàng (loại quỹ thực được xác định từ FinanceAccounts, chặn Két quầy Till và Bank SePay tự động).</summary>
public record RepayDebtRequest(
    Guid CustomerId,
    decimal Amount,
    Guid PaymentSourceAccountId,
    string? ReferenceCode = null,
    string? Notes = null
);

/// <summary>Bộ lọc truy vấn danh sách khách hàng dùng chung giữa Controller và Service.</summary>
public sealed record CustomerListQuery(
    string? Search = null,
    string? DebtStatus = null
);

/// <summary>Kết quả lập phiếu thu nợ khách hàng.</summary>
public record RepaymentResultResponse(
    Guid CashbookEntryId,
    string EntryCode,
    decimal RepaidAmount,
    decimal BalanceBefore,
    decimal RemainingDebt
);

/// <summary>Kết quả đối soát tự động giao dịch thu nợ từ SePay Webhook (mẫu THUNO &lt;CustomerCode&gt;).</summary>
public sealed record SepayDebtRepaymentResult(
    bool MatchedCustomer,
    bool IsIdempotentReplay,
    Guid? CustomerId = null,
    string? CustomerCode = null,
    string? CustomerName = null,
    decimal AppliedAmount = 0m,
    decimal OverpaidAmount = 0m,
    decimal RemainingDebt = 0m,
    string? EntryCode = null
);

/// <summary>Thông tin hồ sơ khách hàng, điểm tích lũy và tổng công nợ trả về cho FE.</summary>
public record CustomerResponse(
    Guid Id,
    string CustomerCode,
    string FullName,
    string PhoneNumber,
    string? Email,
    string? Address,
    int LoyaltyPoints,
    decimal TotalSpending,
    decimal CurrentDebtAR,
    string Status,
    DateTime CreatedAt,
    List<CustomerInvoiceSummaryResponse>? Invoices = null,
    List<CustomerPaymentSummaryResponse>? Payments = null,
    int DebtOrderCount = 0,
    decimal TotalDebtPurchased = 0m
);

public record CustomerInvoiceSummaryResponse(
    string Id,
    string Date,
    decimal Amount,
    string Status,
    string PaymentMethod = "CREDIT",
    decimal? OrderTotal = null
);

public record CustomerPaymentSummaryResponse(
    string Id,
    string Date,
    decimal Amount,
    string Method,
    string? StaffName,
    string? Note
);

/// <summary>Yêu cầu tạo mới hồ sơ khách hàng.</summary>
public record CreateCustomerRequest(
    string PhoneNumber,
    string FullName,
    string? Email,
    string? Address
);

/// <summary>Yêu cầu cập nhật hồ sơ khách hàng.</summary>
public record UpdateCustomerRequest(
    string? FullName,
    string? Email,
    string? Address
);

/// <summary>Thống kê phát sinh công nợ theo từng khách hàng (gom từ các hóa đơn có phần ghi nợ &gt; 0).</summary>
public sealed record CustomerDebtOrderStat(
    int OrderCount,
    decimal TotalDebtPurchased
);
