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

public class SupplierAPLedgerDto
{
    public Guid Id { get; set; }
    public Guid SupplierId { get; set; }
    public Guid? GoodsReceiptId { get; set; }
    public DateTime TransactionDate { get; set; }
    public APDocType DocType { get; set; }
    public string DocTypeName => DocType switch
    {
        APDocType.PurchaseInvoice => "Nhập hàng",
        APDocType.ServiceInvoice => "Hóa đơn dịch vụ",
        APDocType.PaymentVoucher => "Phiếu chi trả nợ",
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
    public Guid? GoodsReceiptId { get; set; }
    public DateTime? TransactionDate { get; set; }
    public APDocType DocType { get; set; } = APDocType.PurchaseInvoice;
    public string DocNo { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public int Direction { get; set; } = 1;
    public string CreatedByName { get; set; } = "Hệ thống";
    public string? IdempotencyKey { get; set; }
    public string? PaymentMethod { get; set; }
    public string? ReferenceNo { get; set; }
    public Guid? PaymentSourceAccountId { get; set; }
    public FinanceAccountType? PaymentSourceType { get; set; }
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
    public string TransactionType { get; set; } = string.Empty; // GRN
    public DateTime TransactionDate { get; set; }
    public DateTime? DeliveryDate { get; set; }
    public decimal Amount { get; set; }
    public string Status { get; set; } = string.Empty;
    public Guid? BranchId { get; set; }
    public string? BranchName { get; set; }
}
