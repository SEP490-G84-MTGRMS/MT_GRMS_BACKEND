using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

/// <summary>
/// Triển khai EF Core cho Sổ quỹ CashbookEntries và truy vấn trạng thái ca từ ShiftZReports.
/// </summary>
public class CashbookRepository : GenericRepository<CashbookEntry>, ICashbookRepository
{
    public CashbookRepository(AppDbContext context) : base(context)
    {
    }

    /// <summary>
    /// Khóa bi quan (row-level lock) trên bản ghi FinanceAccounts khi cập nhật số dư để chống chi âm đồng thời.
    /// </summary>
    public async Task<FinanceAccount?> GetAccountWithLockAsync(Guid accountId, CancellationToken ct = default)
    {
        if (_context.Database.IsSqlServer())
        {
            return await _context.FinanceAccounts
                .FromSqlInterpolated($"SELECT * FROM FinanceAccounts WITH (UPDLOCK, ROWLOCK) WHERE Id = {accountId}")
                .SingleOrDefaultAsync(ct);
        }

        if (_context.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
        {
            return await _context.FinanceAccounts
                .FromSqlInterpolated($"SELECT * FROM \"FinanceAccounts\" WHERE \"Id\" = {accountId} FOR UPDATE")
                .SingleOrDefaultAsync(ct);
        }

        return await _context.FinanceAccounts.SingleOrDefaultAsync(a => a.Id == accountId, ct);
    }

    public async Task<ShiftZReport?> GetActiveShiftByTillIdAsync(Guid tillId, CancellationToken ct = default)
    {
        return await _context.ShiftZReports
            .Where(s => !s.IsDeleted && s.TillId == tillId && s.Status == ShiftState.Open)
            .OrderByDescending(s => s.OpenedAtUtc)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<ShiftZReport?> GetLastClosedShiftByTillIdAsync(Guid tillId, CancellationToken ct = default)
    {
        return await _context.ShiftZReports
            .Where(s => !s.IsDeleted && s.TillId == tillId && s.Status == ShiftState.Closed)
            .OrderByDescending(s => s.ClosedAtUtc)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// Lấy các ca đang mở, đang chốt hoặc đã đóng nhưng chưa bàn giao của chi nhánh.
    /// Dùng làm căn cứ duy nhất (Single Source of Truth) thay cho cột ActiveShiftId đã bỏ.
    /// </summary>
    public async Task<List<ShiftZReport>> GetBranchShiftsForDrawerCheckAsync(Guid branchId, CancellationToken ct = default)
    {
        return await _context.ShiftZReports
            .Where(s => !s.IsDeleted && s.BranchId == branchId &&
                        (s.Status == ShiftState.Open ||
                         s.Status == ShiftState.Closing ||
                         ((s.Status == ShiftState.Closed || s.Status == ShiftState.ForceClosed) &&
                          s.HandoverStatus != HandoverStatus.CONFIRMED)))
            .OrderByDescending(s => s.OpenedAtUtc)
            .ToListAsync(ct);
    }

    /// <summary>
    /// Kiểm tra người mở ca thuộc nhóm nhân viên (không phải Chủ cửa hàng hay Admin).
    /// </summary>
    public async Task<bool> IsEmployeeShiftAsync(ShiftZReport shift, string tenantId, CancellationToken ct = default)
    {
        if (shift.CashierUserId == Guid.Empty)
        {
            return false;
        }

        var userIdStr = shift.CashierUserId.ToString();
        var tenantUser = await _context.TenantUsers.AsNoTracking()
            .FirstOrDefaultAsync(tu => tu.TenantId == tenantId && tu.UserId == userIdStr && tu.IsActive, ct);
        if (tenantUser != null)
        {
            var role = tenantUser.Role?.Trim().ToUpperInvariant();
            return role is not ("STORE_OWNER" or "ADMIN");
        }

        if (shift.OpenedScheduleId.HasValue)
        {
            return true;
        }

        return await _context.Employees.AsNoTracking()
            .AnyAsync(e => !e.IsDeleted && (e.Id == shift.CashierUserId || e.UserId == userIdStr), ct);
    }

    /// <summary>
    /// Ghi thêm bản ghi thu tiền mặt vào ca khi Chủ thực hiện bù két TILL_TOP_UP.
    /// </summary>
    public async Task AddShiftCashMovementAsync(ShiftCashMovement movement, CancellationToken ct = default)
    {
        await _context.ShiftCashMovements.AddAsync(movement, ct);
    }
}
