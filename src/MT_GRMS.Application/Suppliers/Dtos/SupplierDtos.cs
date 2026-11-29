using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.Suppliers.Dtos;

public class SupplierSummaryDto
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public SupplierType SupplierType { get; set; }
    public string SupplierTypeName => SupplierType switch
    {
        SupplierType.Goods => "Hàng hóa",
        SupplierType.Service => "Dịch vụ",
        SupplierType.Both => "Cả hai",
        _ => "Khác"
    };
    public string Phone { get; set; } = string.Empty;
    public string ContactPerson { get; set; } = string.Empty;
    public string? TaxCode { get; set; }
    public string? Email { get; set; }
    public SupplierStatus Status { get; set; }
    public string StatusName => Status switch
    {
        SupplierStatus.Active => "Đang hoạt động",
        SupplierStatus.Inactive => "Ngừng giao dịch",
        _ => "Không xác định"
    };
    public int PaymentTermDays { get; set; }
    public decimal CreditLimit { get; set; }
    public decimal CurrentDebt { get; set; }
    public decimal OverdueDebt { get; set; }
    public int OpenPurchaseOrderCount { get; set; }
    public Guid? LinkedCustomerId { get; set; }
    public string? Address { get; set; }
    public string? Notes { get; set; }
    public string? CompanyName { get; set; }
    public string? InvoiceAddress { get; set; }
    public string? BankName { get; set; }
    public string? BankAccountNumber { get; set; }
    public string? BankAccountHolder { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class SupplierDetailDto : SupplierSummaryDto
{
    public string? Ward { get; set; }
    public string? District { get; set; }
    public string? Province { get; set; }
    public string? ContactPhone { get; set; }

    public SupplierDeliveryConfigDto? DeliveryConfig { get; set; }
    public List<SupplierBlackoutDateDto> BlackoutDates { get; set; } = [];
}

public class CreateSupplierCommand
{
    public string? Code { get; set; }
    public string Name { get; set; } = string.Empty;
    public SupplierType SupplierType { get; set; } = SupplierType.Goods;
    public SupplierStatus Status { get; set; } = SupplierStatus.Active;
    public string? TaxCode { get; set; }
    public string Phone { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? Ward { get; set; }
    public string? District { get; set; }
    public string? Province { get; set; }
    public string? ContactPerson { get; set; }
    public string? ContactPhone { get; set; }
    public int PaymentTermDays { get; set; } = 30;
    public decimal CreditLimit { get; set; } = 0;
    public string? BankName { get; set; }
    public string? BankAccountNumber { get; set; }
    public string? BankAccountHolder { get; set; }
    public string? Notes { get; set; }
    public Guid? LinkedCustomerId { get; set; }
}

public class UpdateBasicSupplierCommand
{
    public string Name { get; set; } = string.Empty;
    public string? ContactPerson { get; set; }
    public string Phone { get; set; } = string.Empty;
    public string? Email { get; set; }
    public SupplierStatus Status { get; set; } = SupplierStatus.Active;
    public string? TaxCode { get; set; }
    public string? Address { get; set; }
    public string? Notes { get; set; }
}

public class UpdateSupplierCommand
{
    public string Name { get; set; } = string.Empty;
    public SupplierType SupplierType { get; set; }
    public SupplierStatus? Status { get; set; }
    public string? TaxCode { get; set; }
    public string Phone { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? Ward { get; set; }
    public string? District { get; set; }
    public string? Province { get; set; }
    public string? ContactPerson { get; set; }
    public string? ContactPhone { get; set; }
    public int PaymentTermDays { get; set; }
    public decimal CreditLimit { get; set; }
    public string? BankName { get; set; }
    public string? BankAccountNumber { get; set; }
    public string? BankAccountHolder { get; set; }
    public string? CompanyName { get; set; }
    public string? InvoiceAddress { get; set; }
    public string? Notes { get; set; }
    public Guid? LinkedCustomerId { get; set; }
}

public class UpdateSupplierBankCommand
{
    public string? BankName { get; set; }
    public string? BankAccountNumber { get; set; }
    public string? BankAccountHolder { get; set; }
}

public class UpdateSupplierVatCommand
{
    public string? CompanyName { get; set; }
    public string? TaxCode { get; set; }
    public string? InvoiceAddress { get; set; }
}

public class UpdateSupplierStatusRequest
{
    public SupplierStatus Status { get; set; }
    public string? Reason { get; set; }
}

public class LinkCustomerRequest
{
    public Guid CustomerId { get; set; }
}

public class SupplierApAgingDto
{
    public decimal Current { get; set; }
    public decimal Days1To30 { get; set; }
    public decimal Days31To60 { get; set; }
    public decimal Days61To90 { get; set; }
    public decimal Over90Days { get; set; }
    public decimal TotalOverdue => Days1To30 + Days31To60 + Days61To90 + Over90Days;
    public decimal TotalDebt => Current + TotalOverdue;
}

public class SupplierApSummaryDto
{
    public Guid SupplierId { get; set; }
    public decimal CurrentDebt { get; set; }
    public decimal OverdueDebt { get; set; }
    public decimal CreditLimit { get; set; }
    public int PaymentTermDays { get; set; }
    public int OpenPurchaseOrderCount { get; set; }
    public SupplierApAgingDto Aging { get; set; } = new();
}

public class ReplaceSupplierBranchesCommand
{
    public List<Guid> BranchIds { get; set; } = [];
}

public class SupplierBranchAssignmentDto
{
    public Guid BranchId { get; set; }
}

public class SupplierAPLedgerDto
{
    public Guid Id { get; set; }
    public Guid SupplierId { get; set; }
    public DateTime TransactionDate { get; set; }
    public APDocType DocType { get; set; }
    public string DocTypeName => DocType switch
    {
        APDocType.PurchaseInvoice => "Hóa đơn mua hàng",
        APDocType.ServiceInvoice => "Hóa đơn dịch vụ",
        APDocType.PaymentVoucher => "Phiếu chi",
        APDocType.ReturnAdjustment => "Điều chỉnh công nợ",
        _ => "Khác"
    };
    public string DocNo { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public int Direction { get; set; }
    public decimal BalanceAfter { get; set; }
    public string CreatedByName { get; set; } = string.Empty;
    public string? IdempotencyKey { get; set; }
    public string? PaymentMethod { get; set; }
    public string? ReferenceNo { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class RecordAPTransactionCommand
{
    public Guid SupplierId { get; set; }
    public DateTime? TransactionDate { get; set; }
    public APDocType DocType { get; set; } = APDocType.PurchaseInvoice;
    /// <summary>Bắt buộc với hầu hết DocType. Với PaymentVoucher có thể để trống — BE tự sinh PAY-yyyyMMdd-xxxx.</summary>
    public string DocNo { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public int Direction { get; set; } = 1; // +1 increase, -1 decrease
    public string CreatedByName { get; set; } = "Hệ thống";
    public string? IdempotencyKey { get; set; }
    /// <summary>CASH | BANK_TRANSFER | OTHER</summary>
    public string? PaymentMethod { get; set; }
    public string? ReferenceNo { get; set; }
    /// <summary>Bắt buộc khi PaymentVoucher + CASH/BANK_TRANSFER — tài khoản quỹ xuất chi.</summary>
    public Guid? PaymentSourceAccountId { get; set; }
    /// <summary>Till | Safe | Bank — khớp FinanceAccountType.</summary>
    public FinanceAccountType? PaymentSourceType { get; set; }
}

public class SupplierDeliveryConfigDto
{
    public Guid Id { get; set; }
    public Guid SupplierId { get; set; }
    public int CutoffDayOffset { get; set; } = 1;
    public string CutoffTime { get; set; } = "17:00";
    public string OrderCutoffTime { get; set; } = "17:00";
    public int DeliveryWeekdaysMask { get; set; }
    public List<string> DeliveryDays { get; set; } = [];
    public int MinOrderQuantity { get; set; }
    public bool AllowUrgent { get; set; }
    public int UrgentLeadTimeHours { get; set; }
    public decimal UrgentFeePercent { get; set; }
    public bool AllowStoreEdit { get; set; } = true;
    public string EditWindowType { get; set; } = "BEFORE_CUTOFF";
    public int HoursBeforeDelivery { get; set; } = 24;
    public int HoursAfterOrder { get; set; } = 2;
    public DateTime? EarliestDeliveryDate { get; set; }
    public List<SupplierBlackoutDateDto> BlackoutDates { get; set; } = [];
}

public class UpdateSupplierDeliveryConfigCommand
{
    public int CutoffDayOffset { get; set; } = 1;
    public string CutoffTime { get; set; } = "17:00";
    public string OrderCutoffTime { get; set; } = "17:00";
    public List<string> DeliveryDays { get; set; } = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
    public int MinOrderQuantity { get; set; } = 0;
    public bool AllowUrgent { get; set; } = false;
    public int UrgentLeadTimeHours { get; set; } = 0;
    public decimal UrgentFeePercent { get; set; } = 0;
    public bool? AllowStoreEdit { get; set; }
    public string? EditWindowType { get; set; }
    public int? HoursBeforeDelivery { get; set; }
    public int? HoursAfterOrder { get; set; }
    public List<SupplierBlackoutDateDto>? BlackoutDates { get; set; }
}

public class SupplierReturnPolicyCategoryCostShareDto
{
    public Guid? Id { get; set; }
    public Guid CategoryId { get; set; }
    public string CategoryName { get; set; } = string.Empty;
    public decimal StoreCostSharePercent { get; set; }
    public decimal SupplierCostSharePercent { get; set; }
}

public class SupplierReturnPolicyDto
{
    public Guid Id { get; set; }
    public Guid SupplierId { get; set; }
    public bool AllowReturn { get; set; } = true;
    public List<string> AllowedReturnTypes { get; set; } = ["QUALITY_DEFECT", "NEAR_EXPIRY", "WRONG_ITEM"];
    public List<string> AllowedResolutionTypes { get; set; } = ["REDUCE_PAYABLE", "EXCHANGE", "REFUND"];
    public string DefaultResolutionType { get; set; } = "REDUCE_PAYABLE";
    public int? NearExpiryMinDaysLeft { get; set; }
    public bool RequireEvidenceImage { get; set; } = true;
    public int? MaxReturnDaysAfterReceipt { get; set; }
    public bool CostShareEnabled { get; set; }
    public bool CostShareByCategoryEnabled { get; set; }
    public decimal? StoreCostSharePercent { get; set; }
    public decimal? SupplierCostSharePercent { get; set; }
    public string CostShareBase { get; set; } = "REPLACEMENT_VALUE";
    public bool RequireStorePaymentBeforeReplacement { get; set; } = true;
    public string? Notes { get; set; }
    public bool IsActive { get; set; } = true;
    public List<SupplierReturnPolicyCategoryCostShareDto> CategoryCostShares { get; set; } = [];
}

public class UpdateSupplierReturnPolicyCommand
{
    public bool AllowReturn { get; set; } = true;
    public List<string> AllowedReturnTypes { get; set; } = ["QUALITY_DEFECT", "NEAR_EXPIRY", "WRONG_ITEM"];
    public List<string> AllowedResolutionTypes { get; set; } = ["REDUCE_PAYABLE", "EXCHANGE", "REFUND"];
    public string DefaultResolutionType { get; set; } = "REDUCE_PAYABLE";
    public int? NearExpiryMinDaysLeft { get; set; }
    public bool RequireEvidenceImage { get; set; } = true;
    public int? MaxReturnDaysAfterReceipt { get; set; }
    public bool CostShareEnabled { get; set; }
    public bool CostShareByCategoryEnabled { get; set; }
    public decimal? StoreCostSharePercent { get; set; }
    public decimal? SupplierCostSharePercent { get; set; }
    public string CostShareBase { get; set; } = "REPLACEMENT_VALUE";
    public bool RequireStorePaymentBeforeReplacement { get; set; } = true;
    public string? Notes { get; set; }
    public List<SupplierReturnPolicyCategoryCostShareDto>? CategoryCostShares { get; set; }
}

public class SupplierBlackoutDateDto
{
    public Guid? Id { get; set; }
    public Guid SupplierId { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public string Reason { get; set; } = string.Empty;
    public bool IsRecurringAnnual { get; set; }
}

public class SupplierQueryFilter
{
    public string? SearchTerm { get; set; }
    public string? Code { get; set; }
    public string? Name { get; set; }
    public string? ContactPerson { get; set; }
    public string? Phone { get; set; }
    public SupplierType? SupplierType { get; set; }
    public SupplierStatus? Status { get; set; }
    public Guid? CategoryId { get; set; }
    public string? Category { get; set; }
    public List<Guid>? SupplierIds { get; set; }
    public List<Guid>? ProductIds { get; set; }
    public List<string>? Codes { get; set; }
    public List<string>? Names { get; set; }
    public List<string>? ContactPersons { get; set; }
    public List<string>? Phones { get; set; }
    public int PageIndex { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public class SupplierSearchSuggestionsDto
{
    public List<SupplierSuggestionItemDto> Suppliers { get; set; } = new();
    public List<ProductSuggestionItemDto> Products { get; set; } = new();
    public List<ContactPersonSuggestionItemDto> ContactPersons { get; set; } = new();
    public List<PhoneSuggestionItemDto> Phones { get; set; } = new();
}

public class SupplierSuggestionItemDto
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

public class ProductSuggestionItemDto
{
    public Guid Id { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public Guid SupplierId { get; set; }
    public string SupplierName { get; set; } = string.Empty;
}

public class ContactPersonSuggestionItemDto
{
    public string Name { get; set; } = string.Empty;
    public Guid SupplierId { get; set; }
    public string SupplierName { get; set; } = string.Empty;
}

public class PhoneSuggestionItemDto
{
    public string Phone { get; set; } = string.Empty;
    public Guid SupplierId { get; set; }
    public string SupplierName { get; set; } = string.Empty;
}

public class SupplierTransactionDto
{
    public Guid Id { get; set; }
    public string TransactionCode { get; set; } = string.Empty;
    public string TransactionType { get; set; } = string.Empty; // PO / GRN
    public DateTime TransactionDate { get; set; }
    public DateTime? DeliveryDate { get; set; }
    public decimal Amount { get; set; }
    public string Status { get; set; } = string.Empty;
    public Guid? BranchId { get; set; }
    public string? BranchName { get; set; }
}

public class SupplierBranchAssignmentDetailDto
{
    public Guid Id { get; set; }
    public Guid SupplierId { get; set; }
    public string SupplierCode { get; set; } = string.Empty;
    public string SupplierName { get; set; } = string.Empty;
    public SupplierType SupplierType { get; set; }
    public string SupplierTypeName => SupplierType switch
    {
        SupplierType.Goods => "Hàng hóa",
        SupplierType.Service => "Dịch vụ",
        SupplierType.Both => "Cả hai",
        _ => "Khác"
    };
    public Guid BranchId { get; set; }
    public string BranchCode { get; set; } = string.Empty;
    public string BranchName { get; set; } = string.Empty;
    public string BranchAddress { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public string Status { get; set; } = "Active";
    public string? InactiveReason { get; set; }

    /// <summary>Ngày giao override (Mon..Sun). Rỗng = đang dùng base NCC.</summary>
    public List<string> DeliveryDays { get; set; } = [];

    /// <summary>Chuỗi viết tắt hiển thị list, vd. T2, T4, T6.</summary>
    public string DeliveryDaysDisplay { get; set; } = string.Empty;
}

public class SupplierBranchAssignmentQueryFilter
{
    public string? SupplierSearch { get; set; }
    public string? BranchSearch { get; set; }
    public List<string>? SupplierCodes { get; set; }
    public List<string>? SupplierNames { get; set; }
    public List<string>? BranchCodes { get; set; }
    public List<string>? BranchNames { get; set; }
    public Guid? SupplierId { get; set; }
    public Guid? BranchId { get; set; }
    public string? Status { get; set; }
    public int PageIndex { get; set; } = 1;
    public int PageSize { get; set; } = 12;
}

public class AssignSupplierToBranchesCommand
{
    public Guid SupplierId { get; set; }
    public List<Guid> BranchIds { get; set; } = [];
}

public class AssignSupplierToBranchItemDto
{
    public Guid SupplierId { get; set; }
    /// <summary>Override ngày giao Mon..Sun. Bắt buộc ≥1 ngày khi gán mới.</summary>
    public List<string> DeliveryDays { get; set; } = [];
}

public class AssignSuppliersToBranchCommand
{
    public Guid BranchId { get; set; }
    /// <summary>Legacy: chỉ danh sách NCC (không kèm ngày → copy base NCC).</summary>
    public List<Guid> SupplierIds { get; set; } = [];
    /// <summary>Ưu tiên: từng NCC kèm DeliveryDays override.</summary>
    public List<AssignSupplierToBranchItemDto> Items { get; set; } = [];
    /// <summary>Trạng thái khởi tạo (mặc định Active). Nếu Inactive thì bắt buộc có InactiveReason và không sync SP.</summary>
    public SupplierStatus? Status { get; set; }
    public string? InactiveReason { get; set; }
}

public class UpdateSupplierBranchAssignmentStatusRequest
{
    public SupplierStatus Status { get; set; }
    public string? Reason { get; set; }
}

public class UpdateSupplierBranchAssignmentDeliveryDaysRequest
{
    public List<string> DeliveryDays { get; set; } = [];
}

