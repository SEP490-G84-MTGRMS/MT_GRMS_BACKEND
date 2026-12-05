using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Supplier;

/// <summary>Hồ sơ nhà cung cấp lưu trong bảng Suppliers; công nợ được lấy từ lịch sử giao dịch.</summary>
[Table("Suppliers")]
public class Supplier : ITenantEntity
{
    // Định danh và thông tin chung. Required/MaxLength mô tả ràng buộc lưu trữ.
    // Validation đầu vào của từng API được giữ tại SupplierValidators.
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid(); // ID nhà cung cấp.

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty; // ID tenant sở hữu dữ liệu; dùng để tách dữ liệu giữa các cửa hàng.

    public Guid? BranchId { get; set; } // Chi nhánh sở hữu NCC; null chỉ dành cho dữ liệu cũ chưa phân loại.

    [ForeignKey(nameof(BranchId))]
    public MT_GRMS.Domain.Entities.SaaS.Branch? Branch { get; set; } // Chi nhánh thuộc cùng tenant.

    [Required, MaxLength(50)]
    public string Code { get; set; } = string.Empty; // Mã nhà cung cấp.

    [Required, MaxLength(255)]
    public string Name { get; set; } = string.Empty; // Tên nhà cung cấp.

    [MaxLength(255)]
    public string? TradeName { get; set; } // Tên thương mại của nhà cung cấp; có thể để trống.


    // Thông tin liên hệ.
    [Required, MaxLength(150)]
    public string ContactPerson { get; set; } = string.Empty; // Tên người liên hệ của nhà cung cấp.

    [Required, MaxLength(30)]
    public string Phone { get; set; } = string.Empty; // Số điện thoại liên hệ.

    [MaxLength(150)]
    public string? Email { get; set; } // Email liên hệ tùy chọn; nếu nhập phải đúng định dạng.

    [MaxLength(500)]
    public string? Address { get; set; } // Địa chỉ nhà cung cấp.

    [NotMapped]
    public string? Ward { get; set; } // Phường/xã; hiện không được lưu thành cột trong bảng Suppliers.

    public SupplierStatus Status { get; set; } = SupplierStatus.Active; // Trạng thái nhà cung cấp: 1 = hoạt động, 2 = ngừng giao dịch.

    // Thông tin hóa đơn VAT.
    [MaxLength(50)]
    public string? TaxCode { get; set; } // Mã số thuế; khi nhập phải đúng định dạng 10 hoặc 13 chữ số theo validator.

    [MaxLength(255)]
    public string? CompanyName { get; set; } // Tên công ty dùng khi xuất hóa đơn VAT.

    [MaxLength(500)]
    public string? InvoiceAddress { get; set; } // Địa chỉ dùng khi xuất hóa đơn VAT.

    // Tài khoản ngân hàng. Các thuộc tính NotMapped chỉ là tên thay thế cho API.
    [MaxLength(100)]
    public string? BankName { get; set; } // Tên ngân hàng của nhà cung cấp.

    [MaxLength(50)]
    public string? BankAccount { get; set; } // Số tài khoản ngân hàng, được lưu trong bảng Suppliers.

    [NotMapped]
    public string? BankAccountNumber { get => BankAccount; set => BankAccount = value; } // Tên thay thế của BankAccount; không tạo thêm cột database.

    [MaxLength(150)]
    public string? AccountHolder { get; set; } // Tên chủ tài khoản ngân hàng, được lưu trong bảng Suppliers.

    [NotMapped]
    public string? BankAccountHolder { get => AccountHolder; set => AccountHolder = value; } // Tên thay thế của AccountHolder; không tạo thêm cột database.

    [MaxLength(1000)]
    public string? Note { get; set; } // Ghi chú về nhà cung cấp, được lưu trong bảng Suppliers.

    [NotMapped]
    public string? Notes { get => Note; set => Note = value; } // Tên thay thế của Note; không tạo thêm cột database.

    // Thông tin tạo, cập nhật và xóa mềm.
    public Guid? CreatedBy { get; set; } // ID người tạo bản ghi; có thể không có với dữ liệu hệ thống.
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow; // Thời điểm tạo bản ghi, sử dụng giờ UTC.
    public DateTime? UpdatedAt { get; set; } // Thời điểm cập nhật gần nhất, sử dụng giờ UTC.
    public bool IsDeleted { get; set; } = false; // Cờ xóa mềm: true là đã xóa, false là còn sử dụng.

    public ICollection<SupplierDebtHistory> DebtHistories { get; set; } = new List<SupplierDebtHistory>(); // Danh sách lịch sử công nợ liên quan; dữ liệu nằm ở bảng SupplierDebtHistories.
}
