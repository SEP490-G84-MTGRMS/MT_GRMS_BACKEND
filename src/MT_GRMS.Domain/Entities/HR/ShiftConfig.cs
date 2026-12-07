using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Domain.Entities.HR;

/// <summary>
/// Bảng ShiftConfigs: Cấu hình danh mục ca làm việc chuẩn của Chi nhánh (Master Data)
/// </summary>
public class ShiftConfig : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();             // Khóa chính định danh ca mẫu (UUIDv7)

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;        // Mã định danh Tenant (cửa hàng / doanh nghiệp)

    public Guid BranchId { get; set; }                          // Chi nhánh chính khởi tạo ca mẫu
    public string? BranchIds { get; set; }                      // Danh sách JSON các ID chi nhánh áp dụng ca này: ["guid1", "guid2"]

    [Required, MaxLength(50)]
    public string ShiftCode { get; set; } = string.Empty;       // Mã ca duy nhất trong chi nhánh (tự sinh VD: CA-SANG hoặc tùy chỉnh)

    [Required, MaxLength(150)]
    public string ShiftName { get; set; } = string.Empty;       // Tên hiển thị của ca (VD: "Ca Sáng", "Ca Chiều", "Ca Tối")

    public TimeSpan StartTime { get; set; }                     // Giờ bắt đầu chuẩn của ca (VD: 17:00:00)
    public TimeSpan EndTime { get; set; }                       // Giờ kết thúc chuẩn của ca (VD: 21:00:00)
    public decimal DurationHours { get; set; } = 4.00m;         // Tổng thời lượng chuẩn của ca tính theo giờ (VD: 4.00)
    public bool IsCheckInNextDay { get; set; } = false;         // Cờ ca vắt đêm (true nếu EndTime nhỏ hơn StartTime, kết thúc sang ngày hôm sau)

    [MaxLength(500)]
    public string? Description { get; set; }                    // Mô tả hoặc ghi chú quy định của ca làm việc

    public bool IsActive { get; set; } = true;                  // Trạng thái hoạt động (true: cho phép chọn khi phân ca, false: ngừng áp dụng)

    // ─── Thông tin kiểm toán (Audit) & Xóa mềm ───
    public Guid? CreatedBy { get; set; }                        // ID người dùng tạo cấu hình ca mẫu
    public DateTime CreatedAt { get; set; } = VietnamTime.Now;  // Thời điểm tạo cấu hình ca (UTC+7)
    public DateTime? UpdatedAt { get; set; }                    // Thời điểm cập nhật cấu hình ca gần nhất
    public bool IsDeleted { get; set; } = false;                // Cờ xóa mềm (true: ca mẫu đã xóa)

    // ─── Navigation ───
    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }                         // Chi nhánh chính liên kết với ca mẫu
}
