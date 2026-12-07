using System.Linq.Expressions;
using System.Linq.Expressions;
using System.Linq.Expressions;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.Cashbook;

/// <summary>Bộ lọc chuẩn hóa đã quy đổi UTC để đẩy trực tiếp xuống truy vấn SQL phân trang CashbookEntries.</summary>
public sealed record CashbookEntryPageFilter(
    Guid? AccountId,
    Guid? BranchId,
    DateTime? FromUtc,
    DateTime? ToUtc,
    CashbookEntryType? EntryType,
    string? SourceType,
    string? Keyword,
    string? Counterparty,
    string? FundType,
    string? AccountingMode,
    string? Status,
    int Page,
    int PageSize);

/// <summary>Kết quả 1 trang bút toán truy vấn trực tiếp từ DB kèm tập ID phiếu gốc đã bị đảo sổ trong trang đó.</summary>
public sealed record CashbookEntryPageData(
    IReadOnlyList<CashbookEntry> Items,
    int TotalItems,
    HashSet<Guid> VoidedIds);

/// <summary>
/// Repository chuyên biệt cho bảng Sổ quỹ (CashbookEntries) và khóa bi quan tài khoản quỹ khi ghi số dư.
/// </summary>
public interface ICashbookRepository : IRepository<CashbookEntry>
{
    /// <summary>Khóa dòng tài khoản quỹ (FOR UPDATE / UPDLOCK) trong transaction để tránh race condition số dư.</summary>
    Task<FinanceAccount?> GetAccountWithLockAsync(Guid accountId, CancellationToken ct = default);

    /// <summary>Đọc tài khoản quỹ không tracking để tránh làm cũ ChangeTracker trước khi khóa FOR UPDATE.</summary>
    Task<FinanceAccount?> GetAccountAsNoTrackingAsync(Guid accountId, CancellationToken ct = default) =>
        Task.FromResult<FinanceAccount?>(null);

    /// <summary>Truy vấn danh sách tài khoản quỹ không tracking để tránh làm cũ ChangeTracker trước khi khóa FOR UPDATE.</summary>
    Task<IReadOnlyList<FinanceAccount>?> FindAccountsAsNoTrackingAsync(
        Expression<Func<FinanceAccount, bool>> predicate,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<FinanceAccount>?>(null);

    /// <summary>Đọc tài khoản không theo dõi ChangeTracker trước khi khóa FOR UPDATE để tránh dữ liệu cũ.</summary>
    Task<FinanceAccount?> GetAccountAsNoTrackingAsync(Guid accountId, CancellationToken ct = default) =>
        Task.FromResult<FinanceAccount?>(null);

    /// <summary>Truy vấn danh sách tài khoản không theo dõi ChangeTracker để tránh stale entity trước FOR UPDATE.</summary>
    Task<IReadOnlyList<FinanceAccount>?> FindAccountsAsNoTrackingAsync(
        Expression<Func<FinanceAccount, bool>> predicate,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<FinanceAccount>?>(null);

    /// <summary>Đọc 1 tài khoản quỹ ở chế độ AsNoTracking để tránh làm bẩn ChangeTracker trước FOR UPDATE.</summary>
    Task<FinanceAccount?> GetAccountAsNoTrackingAsync(Guid accountId, CancellationToken ct = default) =>
        Task.FromResult<FinanceAccount?>(null);

    /// <summary>Tìm danh sách tài khoản quỹ ở chế độ AsNoTracking để tránh làm bẩn ChangeTracker trước FOR UPDATE.</summary>
    Task<IReadOnlyList<FinanceAccount>?> FindAccountsAsNoTrackingAsync(
        Expression<Func<FinanceAccount, bool>> predicate,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<FinanceAccount>?>(null);

    /// <summary>Lấy các ca Open, Closing hoặc Closed chưa xác nhận bàn giao của chi nhánh để kiểm tra đồng bộ ca khi chuyển quỹ.</summary>
    Task<List<ShiftZReport>> GetBranchShiftsForDrawerCheckAsync(Guid branchId, CancellationToken ct = default) =>
        Task.FromResult(new List<ShiftZReport>());

    /// <summary>Thêm phiếu biến động tiền mặt trong ca khi chủ nạp thêm tiền vào két quầy giữa ca mở.</summary>
    Task AddShiftCashMovementAsync(ShiftCashMovement movement, CancellationToken ct = default) =>
        Task.CompletedTask;

    /// <summary>
    /// Truy vấn phân trang CashbookEntries trực tiếp tại SQL (AsNoTracking + Include Account + CountAsync + Skip/Take).
    /// Trả null nếu triển khai fake trong unit test không hỗ trợ EF Core IQueryable.
    /// </summary>
    Task<CashbookEntryPageData?> QueryEntriesPageAsync(CashbookEntryPageFilter filter, CancellationToken ct = default) =>
        Task.FromResult<CashbookEntryPageData?>(null);

    /// <summary>
    /// Tra cứu hàng loạt tên người dùng từ bảng Users theo danh sách CreatedBy (Guid) để hiển thị người lập phiếu.
    /// Giúp Backend trả về CreatedByName thật từ bảng Users trong 1 câu truy vấn duy nhất (tránh N+1 query).
    /// </summary>
    Task<Dictionary<Guid, string>> GetUserNamesByIdsAsync(IEnumerable<Guid> userIds, CancellationToken ct = default) =>
        Task.FromResult(new Dictionary<Guid, string>());
}
