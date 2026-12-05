using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Finance;

/// <summary>
/// Bảng ShiftCashMovements — Chi tiết từng phiếu thu/chi tiền mặt tại két quầy trong ca làm việc.
/// </summary>
public class ShiftCashMovement : ITenantEntity
{
    /// <summary>Khóa chính định danh phiếu thu/chi két ca (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã gian hàng (Tenant) sở hữu phiếu thu/chi.</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Khóa ngoại tới ca làm việc (ShiftZReports.Id).</summary>
    public Guid ShiftId { get; set; }

    /// <summary>Chiều dòng tiền trong két (IN = thu vào két, OUT = chi ra khỏi két).</summary>
    public CashMovementType MovementType { get; set; }

    /// <summary>Phân loại phiếu (EXPENSE, CASH_DRAW, CASH_DEPOSIT, DEBT_COLLECT, PREORDER_PICKUP, RETURN_REFUND).</summary>
    public CashMovementCategory Category { get; set; }

    /// <summary>Số tiền thu hoặc chi của phiếu (VNĐ).</summary>
    public decimal Amount { get; set; }

    /// <summary>Lý do / diễn giải chi tiết của phiếu thu chi.</summary>
    [Required, MaxLength(500)]
    public string Reason { get; set; } = string.Empty;

    /// <summary>Tên nhân viên lập phiếu.</summary>
    [MaxLength(150)]
    public string? CreatedByName { get; set; }

    /// <summary>Thời điểm phát sinh phiếu (UTC).</summary>
    public DateTime OccurredAtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Trạng thái duyệt phiếu (Recorded = có hiệu lực ngay, PendingApproval = chờ chủ duyệt, Rejected, Cancelled).</summary>
    public CashMovementStatus Status { get; set; } = CashMovementStatus.Recorded;

    /// <summary>Tên người phê duyệt phiếu chi vượt hạn mức.</summary>
    [MaxLength(150)]
    public string? ApprovedBy { get; set; }

    /// <summary>Thời điểm phê duyệt phiếu (UTC).</summary>
    public DateTime? ApprovedAtUtc { get; set; }

    /// <summary>Lý do từ chối duyệt phiếu (nếu bị từ chối).</summary>
    [MaxLength(500)]
    public string? RejectionReason { get; set; }

    /// <summary>Đánh dấu Chủ cửa hàng đã xác nhận nhận tiền mặt rút két.</summary>
    public bool IsConfirmedByOwner { get; set; } = false;

    /// <summary>Thời điểm Chủ cửa hàng xác nhận phiếu rút két (UTC).</summary>
    public DateTime? ConfirmedByOwnerAtUtc { get; set; }

    /// <summary>Thời điểm hạch toán phiếu vào Sổ quỹ (UTC).</summary>
    public DateTime? PostedAtUtc { get; set; }

    /// <summary>ID người dùng tạo phiếu.</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm tạo bản ghi (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm.</summary>
    public bool IsDeleted { get; set; } = false;

    /// <summary>Ca làm việc chứa phiếu thu/chi này.</summary>
    [ForeignKey(nameof(ShiftId))]
    public ShiftZReport? Shift { get; set; }
}
