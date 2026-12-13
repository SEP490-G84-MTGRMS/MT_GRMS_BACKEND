using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.HR.Employees;
using MT_GRMS.Application.HR.Employees.Dtos;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public class EmployeeRepository : IEmployeeRepository
{
    private readonly AppDbContext _context;
    private readonly DbSet<Employee> _dbSet;

    /// <summary>Khởi tạo repository quản lý dữ liệu nhân viên.</summary>
    public EmployeeRepository(AppDbContext context)
    {
        _context = context;
        _dbSet = context.Set<Employee>();
    }

    /// <summary>Lấy thông tin nhân viên theo ID kèm chi nhánh và tài khoản liên kết.</summary>
    public async Task<Employee?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _dbSet
            .Include(e => e.Branch)
            .Include(e => e.User)
                .ThenInclude(u => u!.TenantUsers)
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken);
    }

    /// <summary>Lấy thông tin nhân viên theo mã người dùng liên kết.</summary>
    public async Task<Employee?> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default)
    {
        return await _dbSet
            .FirstOrDefaultAsync(e => e.UserId == userId, cancellationToken);
    }

    /// <summary>Truy vấn danh sách nhân viên phân trang theo bộ lọc tìm kiếm.</summary>
    public async Task<(IReadOnlyList<Employee> Items, int TotalCount)> GetPagedListAsync(
        EmployeeQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        var query = _dbSet
            .AsNoTracking()
            .Include(e => e.Branch)
            .Include(e => e.User)
            .Where(e => !e.IsDeleted);

        if (!string.IsNullOrWhiteSpace(filter.Keyword))
        {
            var kw = filter.Keyword.Trim().ToLower();
            query = query.Where(e =>
                e.FullName.ToLower().Contains(kw) ||
                e.EmployeeCode.ToLower().Contains(kw) ||
                e.Phone.Contains(kw) ||
                e.CitizenId.Contains(kw) ||
                (e.Email != null && e.Email.ToLower().Contains(kw)));
        }

        if (filter.BranchIds != null && filter.BranchIds.Count > 0)
        {
            var validBranchIds = filter.BranchIds.Where(id => id != Guid.Empty).ToList();
            if (validBranchIds.Count > 0)
            {
                query = query.Where(e => validBranchIds.Contains(e.BranchId));
            }
        }
        else if (filter.BranchId.HasValue && filter.BranchId.Value != Guid.Empty)
        {
            query = query.Where(e => e.BranchId == filter.BranchId.Value);
        }

        if (!string.IsNullOrWhiteSpace(filter.Status))
        {
            var st = filter.Status.Trim().ToLower();
            if (Enum.TryParse<EmployeeStatus>(st, true, out var parsedStatus))
            {
                query = query.Where(e => e.Status == parsedStatus);
            }
        }

        if (!string.IsNullOrWhiteSpace(filter.SalaryType))
        {
            var st = filter.SalaryType.Trim().ToLower();
            if (Enum.TryParse<SalaryType>(st, true, out var parsedSalaryType))
            {
                query = query.Where(e => e.SalaryType == parsedSalaryType);
            }
        }

        var totalCount = await query.CountAsync(cancellationToken);

        var page = filter.Page > 0 ? filter.Page : 1;
        var pageSize = filter.PageSize > 0 ? filter.PageSize : 20;

        var items = await query
            .OrderBy(e => e.Status == EmployeeStatus.Active ? 0 : 1)
            .ThenByDescending(e => e.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    /// <summary>Lấy mã nhân viên lớn nhất theo tiền tố và độ dài quy định.</summary>
    public async Task<string?> GetMaxSequentialCodeAsync(string prefix, int totalLength, CancellationToken cancellationToken = default)
    {
        var normalizedPrefix = prefix.Trim().ToUpper();
        return await _dbSet
            .IgnoreQueryFilters()
            .Where(e => e.EmployeeCode.StartsWith(normalizedPrefix) && e.EmployeeCode.Length == totalLength)
            .OrderByDescending(e => e.EmployeeCode)
            .Select(e => e.EmployeeCode)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>Kiểm tra có nhân viên nào thỏa mãn điều kiện lọc hay không.</summary>
    public async Task<bool> ExistsAsync(Expression<Func<Employee, bool>> predicate, CancellationToken cancellationToken = default)
    {
        return await _dbSet.AnyAsync(predicate, cancellationToken);
    }

    /// <summary>Kiểm tra tồn tại nhân viên thỏa mãn điều kiện và bỏ qua bộ lọc toàn cục.</summary>
    public async Task<bool> ExistsIgnoringFiltersAsync(Expression<Func<Employee, bool>> predicate, CancellationToken cancellationToken = default)
    {
        return await _dbSet.IgnoreQueryFilters().AnyAsync(predicate, cancellationToken);
    }

    /// <summary>Tìm các bản ghi nhân viên đã xóa mềm bị trùng CCCD, SĐT hoặc mã nhân viên.</summary>
    public async Task<IReadOnlyList<Employee>> GetDeletedDuplicatesAsync(string tenantId, string citizenId, string phone, string? employeeCode = null, Guid? excludeId = null, CancellationToken cancellationToken = default)
    {
        return await _dbSet
            .IgnoreQueryFilters()
            .Where(e => e.TenantId == tenantId
                && e.IsDeleted
                && (!excludeId.HasValue || e.Id != excludeId.Value)
                && (e.CitizenId == citizenId
                    || e.Phone == phone
                    || (!string.IsNullOrEmpty(employeeCode) && e.EmployeeCode == employeeCode)))
            .ToListAsync(cancellationToken);
    }

    /// <summary>Thêm mới một nhân viên vào DbContext.</summary>
    public async Task AddAsync(Employee employee, CancellationToken cancellationToken = default)
    {
        await _dbSet.AddAsync(employee, cancellationToken);
    }

    /// <summary>Đánh dấu cập nhật thông tin nhân viên nếu thực thể chưa được theo dõi.</summary>
    public void Update(Employee employee)
    {
        var entry = _context.Entry(employee);
        if (entry.State == EntityState.Detached)
        {
            _dbSet.Update(employee);
        }
    }

    /// <summary>
    /// Kiểm tra nhân viên đã phát sinh lịch làm việc (EmployeeSchedule) hoặc phiếu lương (Payslip) chưa.
    /// Theo Business Rule: Chỉ được phép xóa nhân viên khi chưa lưu trữ bất kỳ ca làm việc hoặc phiếu lương nào.
    /// </summary>
    public async Task<bool> HasWorkOrPayrollHistoryAsync(Guid employeeId, CancellationToken cancellationToken = default)
    {
        var hasSchedules = await _context.EmployeeSchedules
            .AnyAsync(s => s.EmployeeId == employeeId, cancellationToken);
        if (hasSchedules) return true;

        var hasPayslips = await _context.Payslips
            .AnyAsync(p => p.EmployeeId == employeeId, cancellationToken);
        return hasPayslips;
    }

    /// <summary>Lấy danh sách nhân viên phục vụ tính lương theo chi nhánh tùy chọn.</summary>
    public async Task<IReadOnlyList<Employee>> GetEmployeesForPayrollAsync(Guid? branchId, CancellationToken cancellationToken = default)
    {
        var query = _dbSet
            .Include(e => e.Branch)
            .AsQueryable();

        if (branchId.HasValue && branchId.Value != Guid.Empty)
        {
            query = query.Where(e => e.BranchId == branchId.Value);
        }

        return await query.ToListAsync(cancellationToken);
    }
}
