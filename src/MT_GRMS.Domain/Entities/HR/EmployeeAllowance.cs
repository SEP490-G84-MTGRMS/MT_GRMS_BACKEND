using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.HR;

/// <summary>
/// Bảng EmployeeAllowances (Khoản phụ cấp cố định hàng tháng của nhân viên)
/// </summary>
public class EmployeeAllowance : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();             // Khóa chính định danh khoản phụ cấp (UUIDv7)

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;        // Mã định danh Tenant (cửa hàng / doanh nghiệp)

    public Guid EmployeeId { get; set; }                        // ID nhân viên được hưởng khoản phụ cấp này

    [Required, MaxLength(150)]
    public string Name { get; set; } = string.Empty;            // Tên khoản phụ cấp (VD: Phụ cấp ăn trưa, xăng xe, trách nhiệm)

    public decimal Amount { get; set; } = 0.00m;                // Số tiền phụ cấp cố định hàng tháng (VNĐ)

    // ─── Thông tin kiểm toán (Audit) & Xóa mềm ───
    public Guid? CreatedBy { get; set; }                        // ID người dùng tạo khoản phụ cấp
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;  // Thời điểm tạo bản ghi (UTC)
    public DateTime? UpdatedAt { get; set; }                    // Thời điểm cập nhật gần nhất
    public bool IsDeleted { get; set; } = false;                // Cờ xóa mềm (true: không còn tính vào phiếu lương)

    // ─── Navigations ───
    [ForeignKey(nameof(EmployeeId))]
    public Employee? Employee { get; set; }                     // Nhân viên sở hữu khoản phụ cấp này
}
