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
    Task<ShiftZReport?> GetActiveShiftAsync(Guid branchId, Guid? tillId = null, CancellationToken cancellationToken = default);
    Task<ShiftZReport?> GetLatestClosedShiftAsync(Guid branchId, Guid? tillId = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ShiftZReport>> GetHistoryAsync(Guid branchId, DateTime? fromUtc = null, DateTime? toUtc = null, CancellationToken cancellationToken = default);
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

    /// <summary>Lấy danh sách mã hóa đơn trong ca có tiền chuyển khoản dư nhưng chưa thối lại cho khách.</summary>
    Task<IReadOnlyList<string>> GetUnrefundedOverpaymentOrderCodesAsync(Guid shiftId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
}

