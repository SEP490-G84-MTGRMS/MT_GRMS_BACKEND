using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Application.PosShifts;

public interface IShiftRepository
{
    Task<ShiftZReport?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<ShiftZReport?> GetActiveShiftAsync(Guid branchId, Guid? tillId = null, Guid? cashierUserId = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ShiftZReport>> GetActiveShiftsByBranchAsync(Guid branchId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ShiftZReport>>(Array.Empty<ShiftZReport>());
    Task<ShiftZReport?> GetLatestClosedShiftAsync(Guid branchId, Guid? tillId = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ShiftZReport>> GetHistoryAsync(Guid branchId, DateTime? fromUtc = null, DateTime? toUtc = null, CancellationToken cancellationToken = default);

    /// <summary>Tra cứu lịch sử ca của riêng một thu ngân tại chi nhánh (cách ly lịch sử ca giữa các nhân viên).</summary>
    async Task<IReadOnlyList<ShiftZReport>> GetHistoryByCashierAsync(
        Guid branchId,
        Guid cashierUserId,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        CancellationToken cancellationToken = default)
    {
        var all = await GetHistoryAsync(branchId, fromUtc, toUtc, cancellationToken);
        return all.Where(s => s.CashierUserId == cashierUserId).ToList();
    }
    Task AddShiftAsync(ShiftZReport shift, CancellationToken cancellationToken = default);
    Task AddCashMovementAsync(ShiftCashMovement movement, CancellationToken cancellationToken = default);
    Task<(decimal CashSales, decimal BankRevenue, int OrdersCount)> GetShiftSalesMetricsAsync(Guid shiftId, CancellationToken cancellationToken = default);
    Task<string> GenerateNextShiftCodeAsync(Guid branchId, CancellationToken cancellationToken = default);
    Task<ShiftCashMovement?> GetCashMovementByIdAsync(Guid movementId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ShiftCashMovement>> GetPendingMovementsAsync(Guid? branchId, CancellationToken cancellationToken = default);
    Task<Tenant?> GetPaymentConfigAsync(string tenantId, CancellationToken cancellationToken = default);
    Task SavePaymentConfigAsync(Tenant config, CancellationToken cancellationToken = default);
    Task<Guid?> ResolveBranchIdAsync(string? branchIdOrCode, CancellationToken cancellationToken = default);
    Task<Employee?> GetEmployeeByUserIdAsync(string userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeSchedule>> GetCashierSchedulesAsync(Guid employeeId, Guid branchId, DateTime workDate, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeSchedule>> GetBranchCashierSchedulesAsync(Guid branchId, DateTime workDate, CancellationToken cancellationToken = default);
    Task<TimeSpan> GetBusinessDayStartTimeAsync(Guid branchId, CancellationToken cancellationToken = default) => Task.FromResult(new TimeSpan(6, 0, 0));
    Task<Guid?> GetOrCreateBranchTillIdAsync(Guid branchId, string defaultTillName = "Két quầy chính", CancellationToken cancellationToken = default) => Task.FromResult<Guid?>(null);
    Task<IReadOnlyList<FinanceAccount>> GetBranchTillsAsync(Guid branchId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<FinanceAccount>>(Array.Empty<FinanceAccount>());
    Task<Guid?> GetBranchSafeAccountIdAsync(Guid branchId, CancellationToken cancellationToken = default) => Task.FromResult<Guid?>(null);
    Task<IReadOnlyList<ShiftZReport>> GetShiftsByScheduleIdAsync(Guid scheduleId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ShiftZReport>>(Array.Empty<ShiftZReport>());
}

