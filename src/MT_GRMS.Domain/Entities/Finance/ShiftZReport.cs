using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Finance;

/// <summary>
/// Bảng ShiftZReports — Quản lý ca bán hàng của thu ngân và phiếu kết ca (Z-Report) đối soát tiền két.
/// </summary>
public class ShiftZReport : ITenantEntity
{
    /// <summary>Khóa chính định danh ca làm việc (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã gian hàng (Tenant) sở hữu ca làm việc.</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Khóa ngoại tới chi nhánh mở ca.</summary>
    public Guid BranchId { get; set; }

    /// <summary>ID két tiền mặt tại quầy POS (Till) gắn với ca.</summary>
    public Guid TillId { get; set; }

    /// <summary>Mã ca làm việc duy nhất trong ngày (VD: CA-20261205-01).</summary>
    [Required, MaxLength(50)]
    public string ShiftCode { get; set; } = string.Empty;

    /// <summary>Tên ca hiển thị (VD: Ca Sáng, Ca Chiều).</summary>
    [Required, MaxLength(150)]
    public string ShiftName { get; set; } = string.Empty;

    /// <summary>ID nhân viên thu ngân mở ca.</summary>
    public Guid CashierUserId { get; set; }

    /// <summary>ID lịch làm việc lúc mở ca (nếu liên kết chấm công/ca kíp).</summary>
    public Guid? OpenedScheduleId { get; set; }

    /// <summary>ID lịch làm việc lúc đóng ca.</summary>
    public Guid? ClosedScheduleId { get; set; }

    /// <summary>ID người nhận bàn giao két tiền khi chốt ca (ca sau hoặc Chủ cửa hàng).</summary>
    [MaxLength(50)]
    public string? ReceiverUserId { get; set; }

    /// <summary>Khóa ngoại tới ca liền trước để đối chiếu tiền đầu ca bàn giao.</summary>
    public Guid? PrevShiftId { get; set; }

    /// <summary>Thời điểm mở ca (UTC).</summary>
    public DateTime OpenedAtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm chốt ca hoàn tất (UTC).</summary>
    public DateTime? ClosedAtUtc { get; set; }

    /// <summary>Ngày nghiệp vụ kinh doanh của ca làm việc.</summary>
    public DateOnly BusinessDate { get; set; }

    /// <summary>Số tiền đầu ca kỳ vọng nhận từ ca trước (PrevShift.RetainedFloatAmount).</summary>
    public decimal OpeningFloatExpected { get; set; } = 0.00m;

    /// <summary>Số tiền mặt lẻ thu ngân thực đếm khi mở ca (Float Cash).</summary>
    public decimal OpeningFloat { get; set; } = 0.00m;

    /// <summary>Chênh lệch đầu ca (= OpeningFloat - OpeningFloatExpected).</summary>
    public decimal OpeningDiscrepancy { get; set; } = 0.00m;

    /// <summary>Tổng tiền mặt thu thêm vào két trong ca (nạp tiền lẻ, thu nợ...).</summary>
    public decimal TotalCashIn { get; set; } = 0.00m;

    /// <summary>Tổng tiền mặt chi ra khỏi két trong ca (chi vặt, rút két, hoàn tiền thừa/trả hàng).</summary>
    public decimal TotalCashOut { get; set; } = 0.00m;

    /// <summary>Tổng doanh thu chuyển khoản / VietQR phát sinh trong ca (không tính vào tiền mặt két).</summary>
    public decimal TotalBankRevenue { get; set; } = 0.00m;

    /// <summary>Tổng số hóa đơn hợp lệ phát sinh trong ca.</summary>
    public int TotalOrdersCount { get; set; } = 0;

    /// <summary>Tiền mặt lý thuyết cuối ca (= OpeningFloat + TotalCashSales + TotalCashIn - TotalCashOut).</summary>
    public decimal ExpectedCash { get; set; } = 0.00m;

    /// <summary>Tiền mặt thực tế thu ngân kiểm đếm cuối ca (null khi ca đang mở).</summary>
    public decimal? ActualCashCounted { get; set; }

    /// <summary>Chênh lệch thừa/thiếu cuối ca (= ActualCashCounted - ExpectedCash).</summary>
    public decimal? Discrepancy { get; set; }

    /// <summary>Lý do giải trình chênh lệch thừa/thiếu tiền cuối ca.</summary>
    [MaxLength(500)]
    public string? DiscrepancyReason { get; set; }

    /// <summary>Phiên bản chốt ca phục vụ kiểm soát đồng thời.</summary>
    public long ClosingVersion { get; set; } = 1;

    /// <summary>Khóa ngoại tới quỹ đích nhận tiền rút nộp cuối ca (thường là Két sắt chi nhánh).</summary>
    public Guid? DestinationFundId { get; set; }

    /// <summary>Số tiền mặt giữ lại trong két làm tiền lẻ đầu ca cho ca kế tiếp.</summary>
    public decimal RetainedFloatAmount { get; set; } = 0.00m;

    /// <summary>Số tiền mặt rút khỏi két quầy để nộp về Két sắt chi nhánh.</summary>
    public decimal DroppedToSafeAmount { get; set; } = 0.00m;

    /// <summary>Tổng doanh thu bán hàng bằng tiền mặt trong ca (bao gồm phần CASH của đơn MIXED/trả trước).</summary>
    public decimal TotalCashSales { get; set; } = 0.00m;

    /// <summary>Trạng thái xác nhận bàn giao ca (PENDING, CONFIRMED, DISPUTED).</summary>
    public HandoverStatus HandoverStatus { get; set; } = HandoverStatus.PENDING;

    /// <summary>Trạng thái vòng đời ca (Open, Closing = đang kiểm đếm khóa POS, Closed).</summary>
    public ShiftState Status { get; set; } = ShiftState.Open;

    /// <summary>Ghi chú bổ sung khi mở/kết ca.</summary>
    [MaxLength(1000)]
    public string? Notes { get; set; }

    /// <summary>ID người bấm bắt đầu kiểm đếm chốt ca (chuyển sang Closing).</summary>
    public Guid? ClosingStartedByUserId { get; set; }

    /// <summary>Thời điểm bắt đầu kiểm đếm chốt ca (UTC).</summary>
    public DateTime? ClosingStartedAtUtc { get; set; }

    /// <summary>ID người hoàn tất chốt ca.</summary>
    public Guid? ClosedByUserId { get; set; }

    /// <summary>Ảnh chụp JSON danh sách nhân sự tham gia bán hàng trong ca POS.</summary>
    [Required]
    public string ParticipantsJson { get; set; } = "[]";

    /// <summary>Lý do cưỡng chế đóng ca của Chủ cửa hàng (nếu có).</summary>
    [MaxLength(500)]
    public string? ForceCloseReason { get; set; }

    /// <summary>Cờ khóa ảnh chụp số liệu Z-Report sau khi chốt ca.</summary>
    public bool SnapshotLocked { get; set; }

    /// <summary>Trạng thái hạch toán tiền ca vào Sổ quỹ Két sắt (NotPosted, Posted).</summary>
    public CashbookPostingStatus CashbookPostingStatus { get; set; } = CashbookPostingStatus.NotPosted;


    /// <summary>ID người dùng tạo bản ghi.</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm tạo bản ghi (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm.</summary>
    public bool IsDeleted { get; set; } = false;

    /// <summary>Chi nhánh mở ca làm việc.</summary>
    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    /// <summary>Tài khoản quỹ đích nhận tiền nộp cuối ca.</summary>
    [ForeignKey(nameof(DestinationFundId))]
    public FinanceAccount? DestinationFund { get; set; }

    /// <summary>Ca làm việc liền trước.</summary>
    [ForeignKey(nameof(PrevShiftId))]
    public ShiftZReport? PrevShift { get; set; }

    /// <summary>Danh sách các phiếu thu/chi tiền mặt phát sinh trong ca.</summary>
    public ICollection<ShiftCashMovement> CashMovements { get; set; } = new List<ShiftCashMovement>();
}
