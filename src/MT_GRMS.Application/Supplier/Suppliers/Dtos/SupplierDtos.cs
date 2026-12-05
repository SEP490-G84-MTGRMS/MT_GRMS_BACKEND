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


/// <summary>Công nợ được phân nhóm theo số ngày quá hạn.</summary>
public class SupplierApAgingDto
{
    public decimal Current { get; set; } // Dư nợ chưa quá hạn, bao gồm khoản chưa có ngày đến hạn.
    public decimal Days1To30 { get; set; } // Dư nợ quá hạn từ 1 đến 30 ngày.
    public decimal Days31To60 { get; set; } // Dư nợ quá hạn từ 31 đến 60 ngày.
    public decimal Days61To90 { get; set; } // Dư nợ quá hạn từ 61 đến 90 ngày.
    public decimal Over90Days { get; set; } // Dư nợ quá hạn trên 90 ngày.
    public decimal TotalOverdue => Days1To30 + Days31To60 + Days61To90 + Over90Days; // Tổng dư nợ của tất cả nhóm quá hạn.
    public decimal TotalDebt => Current + TotalOverdue; // Tổng dư nợ chưa quá hạn và quá hạn.
}

/// <summary>Tổng hợp dư nợ và tuổi nợ của một nhà cung cấp.</summary>
public class SupplierApSummaryDto
{
    public Guid SupplierId { get; set; } // ID nhà cung cấp có liên quan đến dữ liệu hoặc giao dịch này.
    public decimal CurrentDebt { get; set; } // Dư nợ hiện tại tính từ tổng Amount nhân Direction của lịch sử công nợ; không lưu trên Supplier.
    public decimal OverdueDebt { get; set; } // Phần dư nợ quá hạn tính theo lịch sử và ngày đến hạn của phiếu nhập.
    public int OpenPurchaseOrderCount { get; set; } // Số đơn mua chưa hoàn tất; luồng hiện tại chưa tính và đang trả 0.
    public SupplierApAgingDto Aging { get; set; } = new(); // Chi tiết công nợ chia theo các nhóm tuổi nợ.
}

/// <summary>Một dòng lịch sử biến động công nợ trả cho FE.</summary>
public class SupplierAPLedgerDto
{
    public Guid Id { get; set; } // ID bản ghi giao dịch.
    public Guid SupplierId { get; set; } // ID nhà cung cấp có liên quan đến dữ liệu hoặc giao dịch này.
    public Guid? GoodsReceiptId { get; set; } // ID phiếu nhập kho phát sinh giao dịch; có thể để trống với giao dịch ghi riêng.
    public DateTime TransactionDate { get; set; } // Ngày phát sinh giao dịch; command để trống sẽ dùng thời điểm UTC hiện tại.
    public APDocType DocType { get; set; } // Loại chứng từ công nợ, ví dụ hóa đơn nhập hàng hoặc phiếu thanh toán.
    public string DocTypeName => DocType switch // Tên loại chứng từ bằng tiếng Việt, tính từ DocType.
    {
        APDocType.PurchaseInvoice => "Nhập hàng",
        APDocType.ServiceInvoice => "Hóa đơn dịch vụ",
        APDocType.PaymentVoucher => "Phiếu chi trả nợ",
        _ => "Khác"
    };
    public string DocNo { get; set; } = string.Empty; // Mã chứng từ; phiếu thanh toán có thể được tự sinh mã khi không nhập.
    public string Description { get; set; } = string.Empty; // Nội dung diễn giải giao dịch công nợ.
    public decimal Amount { get; set; } // Số tiền của giao dịch; chiều tăng hoặc giảm được xác định bằng Direction.
    public int Direction { get; set; } // Chiều biến động: 1 = tăng công nợ, -1 = giảm công nợ.
    public decimal BalanceAfter { get; set; } // Dư nợ ngay sau khi ghi nhận giao dịch.
    public string CreatedByName { get; set; } = string.Empty; // Tên hiển thị người ghi nhận; service có thể lấy từ tài khoản đang đăng nhập.
    public string? IdempotencyKey { get; set; } // Khóa nhận diện yêu cầu để retry cùng giao dịch không bị ghi công nợ lần nữa.
    public string? PaymentMethod { get; set; } // Hình thức thanh toán: CASH, BANK_TRANSFER hoặc OTHER.
    public string? ReferenceNo { get; set; } // Mã tham chiếu giao dịch chuyển khoản hoặc số phiếu giấy.
    public DateTime CreatedAt { get; set; } // Thời điểm tạo bản ghi, sử dụng giờ UTC.
}

/// <summary>Dữ liệu ghi tăng nợ hoặc thanh toán giảm nợ nhà cung cấp.</summary>
public class RecordAPTransactionCommand
{
    public Guid SupplierId { get; set; } // ID nhà cung cấp có liên quan đến dữ liệu hoặc giao dịch này.
    public Guid? GoodsReceiptId { get; set; } // ID phiếu nhập kho phát sinh giao dịch; có thể để trống với giao dịch ghi riêng.
    public DateTime? TransactionDate { get; set; } // Ngày phát sinh giao dịch; command để trống sẽ dùng thời điểm UTC hiện tại.
    public APDocType DocType { get; set; } = APDocType.PurchaseInvoice; // Loại chứng từ công nợ, ví dụ hóa đơn nhập hàng hoặc phiếu thanh toán.
    public string DocNo { get; set; } = string.Empty; // Mã chứng từ; phiếu thanh toán có thể được tự sinh mã khi không nhập.
    public string Description { get; set; } = string.Empty; // Nội dung diễn giải giao dịch công nợ.
    public decimal Amount { get; set; } // Số tiền của giao dịch; chiều tăng hoặc giảm được xác định bằng Direction.
    public int Direction { get; set; } = 1; // Chiều biến động: 1 = tăng công nợ, -1 = giảm công nợ.
    public string CreatedByName { get; set; } = "Hệ thống"; // Tên hiển thị người ghi nhận; service có thể lấy từ tài khoản đang đăng nhập.
    public string? IdempotencyKey { get; set; } // Khóa nhận diện yêu cầu để retry cùng giao dịch không bị ghi công nợ lần nữa.
    public string? PaymentMethod { get; set; } // Hình thức thanh toán: CASH, BANK_TRANSFER hoặc OTHER.
    public string? ReferenceNo { get; set; } // Mã tham chiếu giao dịch chuyển khoản hoặc số phiếu giấy.
    public Guid? PaymentSourceAccountId { get; set; } // ID tài khoản quỹ nguồn dùng để ghi phiếu chi thanh toán nhà cung cấp.
    public FinanceAccountType? PaymentSourceType { get; set; } // Loại tài khoản quỹ nguồn; cần khớp với hình thức thanh toán.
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

/// <summary>Một dòng lịch sử nhập hàng của nhà cung cấp.</summary>
public class SupplierTransactionDto
{
    public Guid Id { get; set; } // ID bản ghi giao dịch.
    public string TransactionCode { get; set; } = string.Empty; // Mã phiếu giao dịch, hiện là mã phiếu nhập kho.
    public string TransactionType { get; set; } = string.Empty; // Loại giao dịch; hiện là GRN (phiếu nhập kho).
    public DateTime TransactionDate { get; set; } // Ngày phát sinh giao dịch; command để trống sẽ dùng thời điểm UTC hiện tại.
    public DateTime? DeliveryDate { get; set; } // Thời điểm hoàn tất nhập kho; nếu chưa có thì dùng thời điểm nhận hàng.
    public decimal Amount { get; set; } // Số tiền của giao dịch; chiều tăng hoặc giảm được xác định bằng Direction.
    public string Status { get; set; } = string.Empty; // Trạng thái phiếu nhập kho, ví dụ COMPLETED hoặc CANCELLED.
    public Guid? BranchId { get; set; } // ID chi nhánh thực hiện giao dịch.
    public string? BranchName { get; set; } // Tên chi nhánh thực hiện giao dịch.
}
