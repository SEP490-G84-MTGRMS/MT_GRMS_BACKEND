using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.HR.Schedules;
using MT_GRMS.Application.HR.Schedules.Dtos;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public class ScheduleRepository : IScheduleRepository
{
    private readonly AppDbContext _context;
    private readonly DbSet<EmployeeSchedule> _dbSet;

    /// <summary>Khởi tạo repository quản lý lịch làm việc nhân viên.</summary>
    public ScheduleRepository(AppDbContext context)
    {
        _context = context;
        _dbSet = context.Set<EmployeeSchedule>();
    }

    /// <summary>Lấy thông tin ca làm việc theo ID kèm nhân viên, chi nhánh, cấu hình ca và phiếu lương.</summary>
    public async Task<EmployeeSchedule?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _dbSet
            .Include(s => s.Employee)
            .Include(s => s.Branch)
            .Include(s => s.ShiftConfig)
            .Include(s => s.Payslip)
            .Include(s => s.ApprovalRequests)
            .FirstOrDefaultAsync(s => s.Id == id && !s.IsDeleted, cancellationToken);
    }

    /// <summary>Lấy danh sách lịch làm việc theo bộ lọc chi nhánh, nhân viên, khoảng ngày và từ khóa.</summary>
    public async Task<IReadOnlyList<EmployeeSchedule>> GetListAsync(
        ScheduleQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        var query = _dbSet
            .AsNoTracking()
            .Include(s => s.Employee)
            .Include(s => s.Branch)
            .Include(s => s.ShiftConfig)
            .Where(s => !s.IsDeleted);

        if (filter.BranchId.HasValue && filter.BranchId.Value != Guid.Empty)
        {
            query = query.Where(s => s.BranchId == filter.BranchId.Value);
        }

        if (filter.EmployeeId.HasValue && filter.EmployeeId.Value != Guid.Empty)
        {
            query = query.Where(s => s.EmployeeId == filter.EmployeeId.Value);
        }
        else
        {
            query = query.Where(s => s.Employee == null || (!s.Employee.IsDeleted && s.Employee.Status == EmployeeStatus.Active));
        }

        if (filter.FromDate.HasValue)
        {
            var from = DateTime.SpecifyKind(filter.FromDate.Value.Date, DateTimeKind.Unspecified);
            query = query.Where(s => s.WorkDate >= from);
        }

        if (filter.ToDate.HasValue)
        {
            var toExclusive = DateTime.SpecifyKind(filter.ToDate.Value.Date.AddDays(1), DateTimeKind.Unspecified);
            query = query.Where(s => s.WorkDate < toExclusive);
        }

        if (filter.Status.HasValue)
        {
            query = query.Where(s => s.Status == filter.Status.Value);
        }

        if (!string.IsNullOrWhiteSpace(filter.Keyword))
        {
            var kw = filter.Keyword.Trim().ToLower();
            query = query.Where(s =>
                s.ShiftName.ToLower().Contains(kw) ||
                s.ShiftCode.ToLower().Contains(kw) ||
                (s.Employee != null && (s.Employee.FullName.ToLower().Contains(kw) || s.Employee.EmployeeCode.ToLower().Contains(kw))));
        }

        query = query
            .OrderBy(s => s.WorkDate)
            .ThenBy(s => s.PlannedStartTime)
            .ThenBy(s => s.Employee != null ? s.Employee.FullName : string.Empty);

        if (filter.Page > 0 && filter.PageSize > 0)
        {
            query = query
                .Skip((filter.Page - 1) * filter.PageSize)
                .Take(filter.PageSize);
        }

        return await query.ToListAsync(cancellationToken);
    }

    /// <summary>Lấy các ca làm việc còn hiệu lực (không hủy) của danh sách nhân viên trong khoảng ngày.</summary>
    public async Task<IReadOnlyList<EmployeeSchedule>> GetActiveSchedulesForEmployeesAsync(
        IEnumerable<Guid> employeeIds,
        DateTime fromDate,
        DateTime toDate,
        CancellationToken cancellationToken = default)
    {
        var idList = employeeIds.ToList();
        var from = DateTime.SpecifyKind(fromDate.Date, DateTimeKind.Unspecified);
        var toExclusive = DateTime.SpecifyKind(toDate.Date.AddDays(1), DateTimeKind.Unspecified);

        return await _dbSet
            .AsNoTracking()
            .Include(s => s.Employee)
            .Where(s => idList.Contains(s.EmployeeId)
                        && s.WorkDate >= from
                        && s.WorkDate < toExclusive
                        && s.Status != ScheduleStatus.Cancelled
                        && !s.IsDeleted)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Lấy các ca đã hoàn thành hoặc nghỉ phép đã duyệt của nhân viên trong kỳ tính lương.</summary>
    public async Task<IReadOnlyList<EmployeeSchedule>> GetCompletedSchedulesInPeriodAsync(
        IEnumerable<Guid> employeeIds,
        DateTime fromDate,
        DateTime toDate,
        CancellationToken cancellationToken = default)
    {
        var idList = employeeIds.ToList();
        var from = DateTime.SpecifyKind(fromDate.Date, DateTimeKind.Unspecified);
        var toExclusive = DateTime.SpecifyKind(toDate.Date.AddDays(1), DateTimeKind.Unspecified);

        return await _dbSet
            .AsNoTracking()
            .Where(s => idList.Contains(s.EmployeeId)
                        && s.WorkDate >= from
                        && s.WorkDate < toExclusive
                        && (s.Status == ScheduleStatus.Completed
                            || ((s.ApprovalType == "PAID_LEAVE" || s.ApprovalType == "UNPAID_LEAVE") && s.ApprovalStatus == ScheduleApprovalStatus.Approved))
                        && !s.IsDeleted)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Lấy toàn bộ lịch làm việc của một nhân viên trong khoảng ngày chỉ định.</summary>
    public async Task<IReadOnlyList<EmployeeSchedule>> GetByEmployeeAndDateRangeAsync(
        Guid employeeId,
        DateTime fromDate,
        DateTime toDate,
        CancellationToken cancellationToken = default)
    {
        var from = DateTime.SpecifyKind(fromDate.Date, DateTimeKind.Unspecified);
        var toExclusive = DateTime.SpecifyKind(toDate.Date.AddDays(1), DateTimeKind.Unspecified);

        return await _dbSet
            .AsNoTracking()
            .Include(s => s.Employee)
            .Include(s => s.Branch)
            .Include(s => s.ShiftConfig)
            .Where(s => s.EmployeeId == employeeId
                        && s.WorkDate >= from
                        && s.WorkDate < toExclusive
                        && !s.IsDeleted)
            .OrderBy(s => s.WorkDate)
            .ThenBy(s => s.PlannedStartTime)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Thêm nhiều lịch làm việc mới vào DbContext.</summary>
    public async Task AddRangeAsync(IEnumerable<EmployeeSchedule> schedules, CancellationToken cancellationToken = default)
    {
        await _dbSet.AddRangeAsync(schedules, cancellationToken);
    }

    /// <summary>Thêm mới một lịch làm việc vào DbContext.</summary>
    public async Task AddAsync(EmployeeSchedule schedule, CancellationToken cancellationToken = default)
    {
        await _dbSet.AddAsync(schedule, cancellationToken);
    }

    /// <summary>Đánh dấu cập nhật lịch làm việc nếu thực thể đang ở trạng thái Detached.</summary>
    public void Update(EmployeeSchedule schedule)
    {
        if (_context.Entry(schedule).State == EntityState.Detached)
        {
            _dbSet.Update(schedule);
        }
    }

    /// <summary>Xóa mềm lịch làm việc và đánh dấu cập nhật nếu thực thể chưa được theo dõi.</summary>
    public void Delete(EmployeeSchedule schedule)
    {
        schedule.IsDeleted = true;
        if (_context.Entry(schedule).State == EntityState.Detached)
        {
            _dbSet.Update(schedule);
        }
    }
}

