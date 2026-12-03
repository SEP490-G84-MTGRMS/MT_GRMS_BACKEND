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
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    public Guid BranchId { get; set; }
    public string? BranchIds { get; set; } // Danh sách JSON các ID chi nhánh áp dụng: ["guid1", "guid2"]

    [Required, MaxLength(50)]
    public string ShiftCode { get; set; } = string.Empty; // Mã ca: Tự sinh hoặc tùy chỉnh

    [Required, MaxLength(150)]
    public string ShiftName { get; set; } = string.Empty; // Tên ca: "Tối", "Sáng", "Chiều"

    public TimeSpan StartTime { get; set; }               // Giờ bắt đầu chuẩn (VD: 17:00:00)
    public TimeSpan EndTime { get; set; }                 // Giờ kết thúc chuẩn (VD: 21:00:00)
    public decimal DurationHours { get; set; } = 4.00m;   // Tổng giờ làm việc (VD: 4.00)
    public bool IsCheckInNextDay { get; set; } = false;   // Kết thúc ca vào hôm sau (ca qua đêm)

    [MaxLength(500)]
    public string? Description { get; set; }              // Ghi chú ca làm việc

    public bool IsActive { get; set; } = true;            // Trạng thái hoạt động (true: đang dùng, false: ngừng hoạt động)

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigation
    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }
}
