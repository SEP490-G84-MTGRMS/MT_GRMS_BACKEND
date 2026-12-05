using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.Finance;

namespace MT_GRMS.Application.Cashbook;

/// <summary>
/// Repository chuyên biệt cho bảng Sổ quỹ (CashbookEntries) và khóa bi quan tài khoản quỹ khi ghi số dư.
/// </summary>
public interface ICashbookRepository : IRepository<CashbookEntry>
{
    /// <summary>Khóa dòng tài khoản quỹ (FOR UPDATE / UPDLOCK) trong transaction để tránh race condition số dư.</summary>
    Task<FinanceAccount?> GetAccountWithLockAsync(Guid accountId, CancellationToken ct = default);

    /// <summary>Lấy ca đang mở của một két quầy từ bảng ShiftZReports.</summary>
    Task<ShiftZReport?> GetActiveShiftByTillIdAsync(Guid tillId, CancellationToken ct = default);

    /// <summary>Lấy ca đóng gần nhất của một két quầy.</summary>
    Task<ShiftZReport?> GetLastClosedShiftByTillIdAsync(Guid tillId, CancellationToken ct = default);

    /// <summary>Lấy các ca Open, Closing hoặc Closed chưa xác nhận bàn giao của chi nhánh để kiểm tra điều kiện chuyển 2 két.</summary>
    Task<List<ShiftZReport>> GetBranchShiftsForDrawerCheckAsync(Guid branchId, CancellationToken ct = default) =>
        Task.FromResult(new List<ShiftZReport>());

    /// <summary>Xác định ca POS có phải do nhân viên (không phải chủ cửa hàng/admin) mở hay không.</summary>
    Task<bool> IsEmployeeShiftAsync(ShiftZReport shift, string tenantId, CancellationToken ct = default) =>
        Task.FromResult(shift.OpenedScheduleId.HasValue || shift.CashierUserId != Guid.Empty);

    /// <summary>Thêm phiếu biến động tiền mặt trong ca (dùng khi chủ bù két quầy TILL_TOP_UP).</summary>
    Task AddShiftCashMovementAsync(ShiftCashMovement movement, CancellationToken ct = default) =>
        Task.CompletedTask;

    /// <summary>
    /// Tra cứu tên hiển thị (FullName / UserName) theo danh sách UserId của các phiếu Sổ quỹ.
    /// Giúp Backend trả về CreatedByName thật từ bảng Users trong 1 câu truy vấn duy nhất (tránh N+1 query).
    /// </summary>
    Task<Dictionary<Guid, string>> GetUserNamesByIdsAsync(IEnumerable<Guid> userIds, CancellationToken ct = default) =>
        Task.FromResult(new Dictionary<Guid, string>());
}
