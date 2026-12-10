using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.PosShifts;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public class ShiftRepository : GenericRepository<ShiftZReport>, IShiftRepository
{
    public ShiftRepository(AppDbContext context) : base(context)
    {
    }

    /// <summary>[Đóng ca / Phiếu bàn giao] Lấy chi tiết ca làm việc kèm danh sách thu chi két, két quầy và thông tin chi nhánh.</summary>
    public override async Task<ShiftZReport?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.ShiftZReports
            .Include(s => s.CashMovements)
            .Include(s => s.Branch)
            .Include(s => s.TillAccount)
            .Include(s => s.PrevShift)
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
    }

    /// <summary>[Mở ca & Ca hiện tại] Lấy ca đang mở (Open/Closing) theo chi nhánh, két quầy hoặc tài khoản thu ngân.</summary>
    public async Task<ShiftZReport?> GetActiveShiftAsync(Guid branchId, Guid? tillId = null, Guid? cashierUserId = null, CancellationToken cancellationToken = default)
    {
        var query = _context.ShiftZReports
            .Include(s => s.CashMovements)
            .Include(s => s.Branch)
            .Include(s => s.TillAccount)
            .Include(s => s.PrevShift)
            .Where(s => s.BranchId == branchId && (s.Status == ShiftState.Open || s.Status == ShiftState.Closing));

        if (tillId.HasValue && tillId.Value != Guid.Empty)
        {
            query = query.Where(s => s.TillId == tillId.Value);
        }

        if (cashierUserId.HasValue && cashierUserId.Value != Guid.Empty)
        {
            query = query.Where(s => s.CashierUserId == cashierUserId.Value);
        }

        return await query.OrderByDescending(s => s.OpenedAtUtc).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>[Quản lý ca / Chọn két quầy] Lấy toàn bộ các ca đang mở (Open/Closing) của chi nhánh.</summary>
    public async Task<IReadOnlyList<ShiftZReport>> GetActiveShiftsByBranchAsync(Guid branchId, CancellationToken cancellationToken = default)
    {
        return await _context.ShiftZReports
            .Include(s => s.CashMovements)
            .Include(s => s.Branch)
            .Include(s => s.TillAccount)
            .Where(s => s.BranchId == branchId && (s.Status == ShiftState.Open || s.Status == ShiftState.Closing))
            .OrderByDescending(s => s.OpenedAtUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<TimeSpan> GetBusinessDayStartTimeAsync(Guid branchId, CancellationToken cancellationToken = default)
    {
        var value = await _context.Branches.Where(b => b.Id == branchId)
            .Select(b => b.BusinessDayStartTime).FirstOrDefaultAsync(cancellationToken);
        return value == default ? new TimeSpan(6, 0, 0) : value;
    }

    /// <summary>[Mở ca] Lấy ca đã đóng gần nhất của chi nhánh/két quầy để liên kết PrevShiftId và gợi ý tiền mặt đầu ca.</summary>
    public async Task<ShiftZReport?> GetLatestClosedShiftAsync(Guid branchId, Guid? tillId = null, CancellationToken cancellationToken = default)
    {
        var query = _context.ShiftZReports
            .Where(s => s.BranchId == branchId && (s.Status == ShiftState.Closed || s.Status == ShiftState.ForceClosed));

        if (tillId.HasValue && tillId.Value != Guid.Empty)
        {
            query = query.Where(s => s.TillId == tillId.Value);
        }

        return await query.OrderByDescending(s => s.ClosedAtUtc ?? s.OpenedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>[Mở ca / Lịch sử ca] Tra cứu danh sách ca của chi nhánh theo khoảng thời gian (dùng kiểm tra đã chốt ca trong ngày).</summary>
    public Task<IReadOnlyList<ShiftZReport>> GetHistoryAsync(
        Guid branchId,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        CancellationToken cancellationToken = default)
        => QueryHistoryAsync(branchId, null, fromUtc, toUtc, cancellationToken);

    /// <summary>[Lịch sử ca] Tra cứu lịch sử ca của riêng một thu ngân trực tiếp tại Database (chống rò rỉ lịch sử giữa các nhân viên).</summary>
    public Task<IReadOnlyList<ShiftZReport>> GetHistoryByCashierAsync(
        Guid branchId,
        Guid cashierUserId,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        CancellationToken cancellationToken = default)
        => QueryHistoryAsync(branchId, cashierUserId, fromUtc, toUtc, cancellationToken);

    private async Task<IReadOnlyList<ShiftZReport>> QueryHistoryAsync(
        Guid branchId,
        Guid? cashierUserId,
        DateTime? fromUtc,
        DateTime? toUtc,
        CancellationToken cancellationToken)
    {
        var query = _context.ShiftZReports
            .Include(s => s.CashMovements)
            .Include(s => s.Branch)
            .Include(s => s.TillAccount)
            .Include(s => s.PrevShift)
            .Where(s => s.BranchId == branchId);

        if (cashierUserId.HasValue)
            query = query.Where(s => s.CashierUserId == cashierUserId.Value);

        if (fromUtc.HasValue)
        {
            var fromVn = VietnamTime.Normalize(fromUtc.Value);
            query = query.Where(s => s.OpenedAtUtc >= fromVn);
        }

        if (toUtc.HasValue)
        {
            var toVn = VietnamTime.Normalize(toUtc.Value);
            query = query.Where(s => s.OpenedAtUtc <= toVn);
        }

        return await query.OrderByDescending(s => s.OpenedAtUtc).ToListAsync(cancellationToken);
    }

    /// <summary>[Mở ca] Thêm bản ghi ca làm việc mới (ShiftZReport) vào ngữ cảnh cơ sở dữ liệu.</summary>
    public async Task AddShiftAsync(ShiftZReport shift, CancellationToken cancellationToken = default)
    {
        await _context.ShiftZReports.AddAsync(shift, cancellationToken);
    }

    public async Task AddCashMovementAsync(ShiftCashMovement movement, CancellationToken cancellationToken = default)
    {
        await _context.ShiftCashMovements.AddAsync(movement, cancellationToken);
    }

    /// <summary>[Đóng ca / Phiếu bàn giao] Tổng hợp doanh thu tiền mặt, chuyển khoản và số hóa đơn bán hàng hợp lệ trong ca (loại đơn hủy, nháp và phiếu trả hàng thuần).</summary>
    public async Task<(decimal CashSales, decimal BankRevenue, int OrdersCount)> GetShiftSalesMetricsAsync(
        Guid shiftId,
        CancellationToken cancellationToken = default)
    {
        var orders = await _context.Orders
            .Where(o => o.ShiftId == shiftId
                && o.Status != "Cancelled"
                && o.Status != "PendingPayment"
                && o.Status != "Draft"
                && o.PaymentStatus != "PENDING_PAYMENT"
                && o.PaymentStatus != "DRAFT"
                && o.PaymentStatus != "CANCELLED")
            .ToListAsync(cancellationToken);

        decimal cashSales = 0m;
        decimal bankRevenue = 0m;
        int salesOrdersCount = 0;

        foreach (var order in orders)
        {
            cashSales += OrderPaymentSplitHelper.GetCashAmount(order);
            bankRevenue += OrderPaymentSplitHelper.GetBankAmount(order);

            // Không đếm phiếu trả hàng thuần (DT..., không phát sinh thu thêm) vào số hóa đơn bán hàng
            bool isPureReturnOrder =
                order.OrderCode.StartsWith("DT", StringComparison.OrdinalIgnoreCase)
                && order.FinalAmount <= 0m;
            if (!isPureReturnOrder)
            {
                salesOrdersCount++;
            }
        }

        return (cashSales, bankRevenue, salesOrdersCount);
    }

    /// <summary>[Mở ca] Sinh mã ca kế tiếp trong ngày theo giờ Việt Nam (định dạng CA-yyyyMMdd-NN).</summary>
    public async Task<string> GenerateNextShiftCodeAsync(Guid branchId, CancellationToken cancellationToken = default)
    {
        var vnNow = VietnamTime.Now;
        var vnTodayStart = vnNow.Date;
        var vnTomorrowStart = vnTodayStart.AddDays(1);
        var datePrefix = vnNow.ToString("yyyyMMdd");

        var countToday = await _context.ShiftZReports
            .CountAsync(s => s.OpenedAtUtc >= vnTodayStart && s.OpenedAtUtc < vnTomorrowStart, cancellationToken);

        return $"CA-{datePrefix}-{(countToday + 1):D2}";
    }

    public async Task<ShiftCashMovement?> GetCashMovementByIdAsync(Guid movementId, CancellationToken cancellationToken = default)
    {
        return await _context.ShiftCashMovements
            .Include(m => m.Shift)
            .FirstOrDefaultAsync(m => m.Id == movementId, cancellationToken);
    }

    public async Task<IReadOnlyList<ShiftCashMovement>> GetPendingMovementsAsync(Guid? branchId, CancellationToken cancellationToken = default)
    {
        var query = _context.ShiftCashMovements
            .Include(m => m.Shift)
            .Where(m => m.Shift != null &&
                        (m.Status == CashMovementStatus.PendingApproval ||
                         (m.Category == CashMovementCategory.CASH_DRAW && !m.IsConfirmedByOwner)));

        if (branchId.HasValue && branchId.Value != Guid.Empty)
        {
            query = query.Where(m => m.Shift != null && m.Shift.BranchId == branchId.Value);
        }

        return await query
            .OrderByDescending(m => m.OccurredAtUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<MT_GRMS.Domain.Entities.SaaS.Tenant?> GetPaymentConfigAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        return await _context.Tenants.FirstOrDefaultAsync(c => c.Id == tenantId && !c.IsDeleted, cancellationToken);
    }

    public Task SavePaymentConfigAsync(MT_GRMS.Domain.Entities.SaaS.Tenant config, CancellationToken cancellationToken = default)
    {
        config.UpdatedAt = DateTime.UtcNow;
        return Task.CompletedTask;
    }

    public async Task<Guid?> ResolveBranchIdAsync(string? branchIdOrCode, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(branchIdOrCode))
        {
            var defaultBranch = await _context.Branches.OrderBy(b => b.Id).FirstOrDefaultAsync(cancellationToken);
            return defaultBranch?.Id;
        }

        if (Guid.TryParse(branchIdOrCode, out var guid) && guid != Guid.Empty)
        {
            return guid;
        }

        var branch = await _context.Branches
            .FirstOrDefaultAsync(b => b.BranchCode == branchIdOrCode || b.Name.Contains(branchIdOrCode), cancellationToken);

        if (branch != null) return branch.Id;

        var fallback = await _context.Branches.OrderBy(b => b.Id).FirstOrDefaultAsync(cancellationToken);
        return fallback?.Id;
    }

    /// <summary>[Mở ca & Đóng ca] Tra hồ sơ nhân viên HR theo UserId để kiểm tra điều kiện trực ca.</summary>
    public async Task<Employee?> GetEmployeeByUserIdAsync(string userId, CancellationToken cancellationToken = default)
    {
        var employee = await _context.Employees
            .FirstOrDefaultAsync(e => e.UserId == userId, cancellationToken);

        if (employee == null && Guid.TryParse(userId, out var empId))
        {
            employee = await _context.Employees
                .FirstOrDefaultAsync(e => e.Id == empId, cancellationToken);
        }

        return employee;
    }

    /// <summary>[Mở ca & Đóng ca] Lấy lịch phân ca HR của thu ngân theo chi nhánh và ngày làm việc để đối chiếu Check-in/Check-out và OT.</summary>
    public async Task<IReadOnlyList<EmployeeSchedule>> GetCashierSchedulesAsync(Guid employeeId, Guid branchId, DateTime workDate, CancellationToken cancellationToken = default)
    {
        return await _context.EmployeeSchedules
            .Where(s => s.EmployeeId == employeeId && s.BranchId == branchId && s.WorkDate.Date == workDate.Date && s.Status != ScheduleStatus.Cancelled)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<EmployeeSchedule>> GetBranchCashierSchedulesAsync(Guid branchId, DateTime workDate, CancellationToken cancellationToken = default)
    {
        return await _context.EmployeeSchedules
            .Include(s => s.Employee)
            .Where(s => s.BranchId == branchId && s.WorkDate.Date == workDate.Date && s.Status != ScheduleStatus.Cancelled)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ShiftZReport>> GetShiftsByScheduleIdAsync(Guid scheduleId, CancellationToken cancellationToken = default)
    {
        return await _context.ShiftZReports
            .AsNoTracking()
            .Where(s => !s.IsDeleted && (s.OpenedScheduleId == scheduleId || s.ClosedScheduleId == scheduleId))
            .OrderByDescending(s => s.OpenedAtUtc)
            .ToListAsync(cancellationToken);
    }

    /// <summary>[Mở ca] Lấy hoặc tự khởi tạo ID két quầy (Till) của chi nhánh để gán khóa ngoại ShiftZReport.TillId.</summary>
    public async Task<Guid?> GetOrCreateBranchTillIdAsync(Guid branchId, string defaultTillName = "Két quầy chính", CancellationToken cancellationToken = default)
    {
        var existingId = await _context.FinanceAccounts
            .AsNoTracking()
            .Where(a => a.BranchId == branchId && a.AccountType == FinanceAccountType.Till && a.IsActive && !a.IsDeleted)
            .OrderBy(a => a.CreatedAt)
            .Select(a => (Guid?)a.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (existingId.HasValue) return existingId.Value;

        var tenantId = await _context.Branches
            .AsNoTracking()
            .Where(b => b.Id == branchId)
            .Select(b => b.TenantId)
            .FirstOrDefaultAsync(cancellationToken);

        if (string.IsNullOrWhiteSpace(tenantId)) return null;

        var till = new FinanceAccount
        {
            TenantId = tenantId,
            BranchId = branchId,
            AccountType = FinanceAccountType.Till,
            AccountName = string.IsNullOrWhiteSpace(defaultTillName) ? "Két quầy chính" : defaultTillName.Trim(),
            CurrentBalance = 0m,
            IsActive = true
        };

        await _context.FinanceAccounts.AddAsync(till, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);
        return till.Id;
    }

    /// <summary>[Mở ca] Lấy danh sách toàn bộ két quầy (Till) đang hoạt động của chi nhánh; tự khởi tạo Két quầy chính nếu chưa có.</summary>
    public async Task<IReadOnlyList<FinanceAccount>> GetBranchTillsAsync(Guid branchId, CancellationToken cancellationToken = default)
    {
        var tills = await _context.FinanceAccounts
            .AsNoTracking()
            .Where(a => a.BranchId == branchId && a.AccountType == FinanceAccountType.Till && a.IsActive && !a.IsDeleted)
            .OrderBy(a => a.CreatedAt)
            .ThenBy(a => a.AccountName)
            .ToListAsync(cancellationToken);

        if (tills.Count > 0) return tills;

        var createdId = await GetOrCreateBranchTillIdAsync(branchId, "Két quầy chính", cancellationToken);
        if (!createdId.HasValue) return Array.Empty<FinanceAccount>();

        return await _context.FinanceAccounts
            .AsNoTracking()
            .Where(a => a.Id == createdId.Value)
            .ToListAsync(cancellationToken);
    }

    /// <summary>[Đóng ca] Lấy ID két sắt (Safe) của chi nhánh để gán ShiftZReport.DestinationFundId khi nộp tiền về két sắt.</summary>
    public async Task<Guid?> GetBranchSafeAccountIdAsync(Guid branchId, CancellationToken cancellationToken = default)
    {
        return await _context.FinanceAccounts
            .AsNoTracking()
            .Where(a => a.BranchId == branchId && a.AccountType == FinanceAccountType.Safe && a.IsActive && !a.IsDeleted)
            .OrderBy(a => a.CreatedAt)
            .Select(a => (Guid?)a.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
