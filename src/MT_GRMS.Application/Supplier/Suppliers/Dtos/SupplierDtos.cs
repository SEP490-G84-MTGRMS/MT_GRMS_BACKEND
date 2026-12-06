using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.Suppliers.Dtos;

/// <summary>Thông tin nhà cung cấp trả cho FE khi tải danh sách.</summary>
public class SupplierSummaryDto
{
    public Guid? BranchId { get; set; } // Chi nhánh sở hữu NCC.
    public string? BranchName { get; set; } // Tên chi nhánh để FE hiển thị.

    public Guid Id { get; set; } // ID nhà cung cấp.
    public string Code { get; set; } = string.Empty; // Mã nhà cung cấp.
    public string Name { get; set; } = string.Empty; // Tên nhà cung cấp.
    public string? TradeName { get; set; } // Tên thương mại của nhà cung cấp; có thể để trống.
    public string Phone { get; set; } = string.Empty; // Số điện thoại liên hệ.
    public string ContactPerson { get; set; } = string.Empty; // Tên người liên hệ của nhà cung cấp.
    public string? TaxCode { get; set; } // Mã số thuế; khi nhập phải đúng định dạng 10 hoặc 13 chữ số theo validator.
    public string? Email { get; set; } // Email liên hệ tùy chọn; nếu nhập phải đúng định dạng.
    public SupplierStatus Status { get; set; } // Trạng thái nhà cung cấp: 1 = hoạt động, 2 = ngừng giao dịch.
    public string StatusName => Status switch // Tên trạng thái bằng tiếng Việt, tính từ Status.
    {
        SupplierStatus.Active => "Đang hoạt động",
        SupplierStatus.Inactive => "Ngừng giao dịch",
        _ => "Không xác định"
    };
    public decimal CurrentDebt { get; set; } // Dư nợ hiện tại tính từ tổng Amount nhân Direction của lịch sử công nợ; không lưu trên Supplier.
    public decimal OverdueDebt { get; set; } // Phần dư nợ quá hạn tính theo lịch sử và ngày đến hạn của phiếu nhập.
    public int OpenPurchaseOrderCount { get; set; } // Số đơn mua chưa hoàn tất; luồng hiện tại chưa tính và đang trả 0.
    public string? Address { get; set; } // Địa chỉ nhà cung cấp.
    public string? Notes { get; set; } // Ghi chú về nhà cung cấp; tên trường dùng trong contract API.
    public string? CompanyName { get; set; } // Tên công ty dùng khi xuất hóa đơn VAT.
    public string? InvoiceAddress { get; set; } // Địa chỉ dùng khi xuất hóa đơn VAT.
    public string? BankName { get; set; } // Tên ngân hàng của nhà cung cấp.
    public string? BankAccountNumber { get; set; } // Số tài khoản ngân hàng; tên trường dùng trong contract API.
    public string? BankAccountHolder { get; set; } // Tên chủ tài khoản ngân hàng; tên trường dùng trong contract API.
    public DateTime CreatedAt { get; set; } // Thời điểm tạo bản ghi, sử dụng giờ UTC.
}

/// <summary>Thông tin chi tiết nhà cung cấp, kế thừa các trường trong DTO danh sách.</summary>
public class SupplierDetailDto : SupplierSummaryDto
{
    public string? Ward { get; set; } // Phường/xã; hiện không được lưu thành cột trong bảng Suppliers.
}

/// <summary>Dữ liệu FE gửi khi thêm nhà cung cấp; được kiểm tra bởi CreateSupplierCommandValidator.</summary>
public class CreateSupplierCommand
{
    public Guid BranchId { get; set; } // Bắt buộc chọn chi nhánh khi tạo NCC.

    public string? Code { get; set; } // Mã NCC tùy chọn; service tự sinh nếu không nhập.
    public string Name { get; set; } = string.Empty; // Tên nhà cung cấp.
    public string? TradeName { get; set; } // Tên thương mại của nhà cung cấp; có thể để trống.
    public SupplierStatus Status { get; set; } = SupplierStatus.Active; // Trạng thái nhà cung cấp: 1 = hoạt động, 2 = ngừng giao dịch.
    public string? TaxCode { get; set; } // Mã số thuế; khi nhập phải đúng định dạng 10 hoặc 13 chữ số theo validator.
    public string Phone { get; set; } = string.Empty; // Số điện thoại liên hệ.
    public string? Email { get; set; } // Email liên hệ tùy chọn; nếu nhập phải đúng định dạng.
    public string? Address { get; set; } // Địa chỉ nhà cung cấp.
    public string? Ward { get; set; } // Phường/xã; hiện không được lưu thành cột trong bảng Suppliers.
    public string? ContactPerson { get; set; } // Tên người liên hệ của nhà cung cấp.
    public string? BankName { get; set; } // Tên ngân hàng của nhà cung cấp.
    public string? BankAccountNumber { get; set; } // Số tài khoản ngân hàng; tên trường dùng trong contract API.
    public string? BankAccountHolder { get; set; } // Tên chủ tài khoản ngân hàng; tên trường dùng trong contract API.
    public string? Notes { get; set; } // Ghi chú về nhà cung cấp; tên trường dùng trong contract API.
}

/// <summary>Dữ liệu cập nhật thông tin cơ bản, không ghi đè thông tin ngân hàng hoặc hóa đơn riêng.</summary>
public class UpdateBasicSupplierCommand
{
    public string Name { get; set; } = string.Empty; // Tên nhà cung cấp.
    public string? ContactPerson { get; set; } // Tên người liên hệ của nhà cung cấp.
    public string Phone { get; set; } = string.Empty; // Số điện thoại liên hệ.
    public string? Email { get; set; } // Email liên hệ tùy chọn; nếu nhập phải đúng định dạng.
    public SupplierStatus Status { get; set; } = SupplierStatus.Active; // Trạng thái nhà cung cấp: 1 = hoạt động, 2 = ngừng giao dịch.
    public string? TaxCode { get; set; } // Mã số thuế; khi nhập phải đúng định dạng 10 hoặc 13 chữ số theo validator.
    public string? Address { get; set; } // Địa chỉ nhà cung cấp.
    public string? Notes { get; set; } // Ghi chú về nhà cung cấp; tên trường dùng trong contract API.
}

/// <summary>Dữ liệu cập nhật toàn bộ thông tin nhà cung cấp theo API cập nhật đầy đủ.</summary>
public class UpdateSupplierCommand
{
    public string Name { get; set; } = string.Empty; // Tên nhà cung cấp.
    public string? TradeName { get; set; } // Tên thương mại của nhà cung cấp; có thể để trống.
    public SupplierStatus? Status { get; set; } // Trạng thái nhà cung cấp: 1 = hoạt động, 2 = ngừng giao dịch.
    public string? TaxCode { get; set; } // Mã số thuế; khi nhập phải đúng định dạng 10 hoặc 13 chữ số theo validator.
    public string Phone { get; set; } = string.Empty; // Số điện thoại liên hệ.
    public string? Email { get; set; } // Email liên hệ tùy chọn; nếu nhập phải đúng định dạng.
    public string? Address { get; set; } // Địa chỉ nhà cung cấp.
    public string? Ward { get; set; } // Phường/xã; hiện không được lưu thành cột trong bảng Suppliers.
    public string? ContactPerson { get; set; } // Tên người liên hệ của nhà cung cấp.
    public string? BankName { get; set; } // Tên ngân hàng của nhà cung cấp.
    public string? BankAccountNumber { get; set; } // Số tài khoản ngân hàng; tên trường dùng trong contract API.
    public string? BankAccountHolder { get; set; } // Tên chủ tài khoản ngân hàng; tên trường dùng trong contract API.
    public string? CompanyName { get; set; } // Tên công ty dùng khi xuất hóa đơn VAT.
    public string? InvoiceAddress { get; set; } // Địa chỉ dùng khi xuất hóa đơn VAT.
    public string? Notes { get; set; } // Ghi chú về nhà cung cấp; tên trường dùng trong contract API.
}

/// <summary>Dữ liệu cập nhật hoặc xóa thông tin ngân hàng của nhà cung cấp.</summary>
public class UpdateSupplierBankCommand
{
    public string? BankName { get; set; } // Tên ngân hàng của nhà cung cấp.
    public string? BankAccountNumber { get; set; } // Số tài khoản ngân hàng; tên trường dùng trong contract API.
    public string? BankAccountHolder { get; set; } // Tên chủ tài khoản ngân hàng; tên trường dùng trong contract API.
}

/// <summary>Dữ liệu cập nhật hoặc xóa thông tin hóa đơn VAT.</summary>
public class UpdateSupplierVatCommand
{
    public string? CompanyName { get; set; } // Tên công ty dùng khi xuất hóa đơn VAT.
    public string? TaxCode { get; set; } // Mã số thuế; khi nhập phải đúng định dạng 10 hoặc 13 chữ số theo validator.
    public string? InvoiceAddress { get; set; } // Địa chỉ dùng khi xuất hóa đơn VAT.
}

/// <summary>Yêu cầu thay đổi trạng thái hoạt động của nhà cung cấp.</summary>
public class UpdateSupplierStatusRequest
{
    public SupplierStatus Status { get; set; } // Trạng thái nhà cung cấp: 1 = hoạt động, 2 = ngừng giao dịch.
    public string? Reason { get; set; } // Lý do thay đổi trạng thái nếu người dùng cung cấp.
}

/// <summary>Điều kiện tìm kiếm và phân trang danh sách nhà cung cấp.</summary>
public class SupplierQueryFilter
{
    public Guid? BranchId { get; set; } // Owner lọc chi nhánh; nhân viên bị giới hạn theo chi nhánh đăng nhập.

    public string? SearchTerm { get; set; } // Từ khóa tìm chung theo mã, tên, điện thoại, mã số thuế hoặc người liên hệ.
    public string? Code { get; set; } // Mã nhà cung cấp.
    public string? Name { get; set; } // Tên nhà cung cấp.
    public string? ContactPerson { get; set; } // Tên người liên hệ của nhà cung cấp.
    public string? Phone { get; set; } // Số điện thoại liên hệ.
    public SupplierStatus? Status { get; set; } // Trạng thái nhà cung cấp: 1 = hoạt động, 2 = ngừng giao dịch.
    public Guid? CategoryId { get; set; } // Bộ lọc danh mục cũ; API danh sách hiện từ chối khi được truyền.
    public string? Category { get; set; } // Tên danh mục trong contract cũ; API danh sách hiện chưa hỗ trợ.
    public List<Guid>? SupplierIds { get; set; } // Danh sách ID nhà cung cấp cần lọc.
    public List<Guid>? ProductIds { get; set; } // Bộ lọc sản phẩm cũ; API danh sách hiện chưa hỗ trợ.
    public List<string>? Codes { get; set; } // Các từ khóa mã NCC; khớp ít nhất một giá trị trong nhóm.
    public List<string>? Names { get; set; } // Các từ khóa tên NCC; khớp ít nhất một giá trị trong nhóm.
    public List<string>? ContactPersons { get; set; } // Các từ khóa người liên hệ cần lọc.
    public List<string>? Phones { get; set; } // Các từ khóa số điện thoại cần lọc.
    public int PageIndex { get; set; } = 1; // Số trang cần lấy, bắt đầu từ 1.
    public int PageSize { get; set; } = 20; // Số dòng mỗi trang; API danh sách chấp nhận từ 1 đến 100.
}

/// <summary>Các nhóm gợi ý để FE hiển thị khi người dùng nhập từ khóa.</summary>
public class SupplierSearchSuggestionsDto
{
    public List<SupplierSuggestionItemDto> Suppliers { get; set; } = new(); // Nhóm gợi ý tìm kiếm theo mã hoặc tên nhà cung cấp.
    public List<ProductSuggestionItemDto> Products { get; set; } = new(); // Nhóm gợi ý sản phẩm trong contract; repository hiện chưa nạp nhóm này.
    public List<ContactPersonSuggestionItemDto> ContactPersons { get; set; } = new(); // Nhóm gợi ý theo tên người liên hệ.
    public List<PhoneSuggestionItemDto> Phones { get; set; } = new(); // Nhóm gợi ý theo số điện thoại liên hệ.
}

/// <summary>Một gợi ý nhà cung cấp.</summary>
public class SupplierSuggestionItemDto
{
    public Guid Id { get; set; } // ID nhà cung cấp.
    public string Code { get; set; } = string.Empty; // Mã nhà cung cấp.
    public string Name { get; set; } = string.Empty; // Tên nhà cung cấp.
}

/// <summary>Một gợi ý sản phẩm và nhà cung cấp liên quan.</summary>
public class ProductSuggestionItemDto
{
    public Guid Id { get; set; } // ID sản phẩm được gợi ý.
    public string Sku { get; set; } = string.Empty; // Mã SKU của sản phẩm.
    public string Name { get; set; } = string.Empty; // Tên sản phẩm được gợi ý.
    public Guid SupplierId { get; set; } // ID nhà cung cấp có liên quan đến dữ liệu hoặc giao dịch này.
    public string SupplierName { get; set; } = string.Empty; // Tên nhà cung cấp liên quan đến gợi ý.
}

/// <summary>Một gợi ý theo tên người liên hệ.</summary>
public class ContactPersonSuggestionItemDto
{
    public string Name { get; set; } = string.Empty; // Tên người liên hệ được gợi ý.
    public Guid SupplierId { get; set; } // ID nhà cung cấp có liên quan đến dữ liệu hoặc giao dịch này.
    public string SupplierName { get; set; } = string.Empty; // Tên nhà cung cấp liên quan đến gợi ý.
}

/// <summary>Một gợi ý theo số điện thoại.</summary>
public class PhoneSuggestionItemDto
{
    public string Phone { get; set; } = string.Empty; // Số điện thoại liên hệ.
    public Guid SupplierId { get; set; } // ID nhà cung cấp có liên quan đến dữ liệu hoặc giao dịch này.
    public string SupplierName { get; set; } = string.Empty; // Tên nhà cung cấp liên quan đến gợi ý.
}

/// <summary>Phân nhóm tuổi nợ phải trả Nhà cung cấp (FIFO theo ngày phát sinh chứng từ).</summary>
public class SupplierApAgingDto
{
    public decimal Current { get; set; }
    public decimal Days1To30 { get; set; }
    public decimal Days31To60 { get; set; }
    public decimal Days61To90 { get; set; }
    public decimal Over90Days { get; set; }
    public decimal TotalOverdue { get; set; }
    public decimal TotalDebt { get; set; }
}

/// <summary>Tổng hợp công nợ phải trả Nhà cung cấp (dùng cho tab Công nợ & KPI).</summary>
public class SupplierApSummaryDto
{
    public Guid SupplierId { get; set; }
    public decimal CurrentDebt { get; set; }
    public decimal OverdueDebt { get; set; }
    public int OpenPurchaseOrderCount { get; set; }
    public SupplierApAgingDto Aging { get; set; } = new();
}

/// <summary>Một dòng lịch sử biến động công nợ Nhà cung cấp trên sổ cái SupplierDebtHistories.</summary>
public class SupplierAPLedgerDto
{
    public Guid Id { get; set; }
    public Guid SupplierId { get; set; }
    public Guid? BranchId { get; set; }
    public Guid? GoodsReceiptId { get; set; }
    public DateTime TransactionDate { get; set; }
    public string DocType { get; set; } = string.Empty;
    public string DocTypeName { get; set; } = string.Empty;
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

/// <summary>Một dòng phân bổ tiền thanh toán công nợ vào phiếu nhập hàng cụ thể.</summary>
public class SupplierPaymentAllocationItemDto
{
    public Guid GoodsReceiptId { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>Thông tin một phiếu nhập hàng còn dư nợ chưa thanh toán hết của Nhà cung cấp.</summary>
public class SupplierOpenBillDto
{
    public Guid GoodsReceiptId { get; set; }
    public string DocNo { get; set; } = string.Empty;
    public DateTime TransactionDate { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal PreviouslyPaid { get; set; }
    public decimal RemainingDue { get; set; }
}

/// <summary>Yêu cầu ghi nhận biến động công nợ thủ công (thanh toán trả nợ, chiết khấu, điều chỉnh công nợ).</summary>
public class RecordAPTransactionCommand
{
    public Guid SupplierId { get; set; }
    public Guid? BranchId { get; set; }
    public DateTime? TransactionDate { get; set; }
    public string DocType { get; set; } = "PaymentVoucher";
    public string? DocNo { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public int Direction { get; set; } = -1;
    public string? CreatedByName { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? PaymentMethod { get; set; }
    public string? ReferenceNo { get; set; }
    public Guid? PaymentSourceAccountId { get; set; }
    public int? PaymentSourceType { get; set; }
    public List<SupplierPaymentAllocationItemDto>? Allocations { get; set; }
}

/// <summary>Tóm tắt một chứng từ nhập hàng trong tab Lịch sử giao dịch của Nhà cung cấp.</summary>
public class SupplierTransactionDto
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public Guid BranchId { get; set; }
    public string BranchName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public decimal GrandTotal { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal DebtAmount => Math.Max(0m, GrandTotal - PaidAmount);
    public string? PaymentMethod { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }
}
