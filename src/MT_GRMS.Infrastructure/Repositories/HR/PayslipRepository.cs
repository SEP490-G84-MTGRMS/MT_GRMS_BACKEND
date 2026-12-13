using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.HR.Payslips;
using MT_GRMS.Application.HR.Payslips.Dtos;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public class PayslipRepository : IPayslipRepository
{
    private readonly AppDbContext _context;
    private readonly ITenantContext _tenantContext;

    /// <summary>Khởi tạo repository quản lý phiếu lương.</summary>
    public PayslipRepository(AppDbContext context, ITenantContext tenantContext)
    {
        _context = context;
        _tenantContext = tenantContext;
    }

    /// <summary>Lấy chi tiết phiếu lương theo ID trong phạm vi tenant hiện tại.</summary>
    public async Task<Payslip?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.Payslips
            .Include(p => p.Employee)
            .Include(p => p.Branch)
            .Include(p => p.CashbookEntry)
            .FirstOrDefaultAsync(p => p.Id == id && p.TenantId == _tenantContext.CurrentTenantId, cancellationToken);
    }

    /// <summary>Lấy phiếu lương của một nhân viên theo kỳ tháng trong tenant hiện tại.</summary>
    public async Task<Payslip?> GetByEmployeeAndPeriodAsync(Guid employeeId, string periodMonth, CancellationToken cancellationToken = default)
    {
        return await _context.Payslips
            .Include(p => p.Employee)
            .Include(p => p.Branch)
            .Include(p => p.CashbookEntry)
            .FirstOrDefaultAsync(p => p.EmployeeId == employeeId && p.PeriodMonth == periodMonth && p.TenantId == _tenantContext.CurrentTenantId, cancellationToken);
    }

    /// <summary>Truy vấn danh sách phiếu lương phân trang theo bộ lọc.</summary>
    public async Task<(IReadOnlyList<Payslip> Items, int TotalCount)> GetPagedListAsync(
        PayslipQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        var query = _context.Payslips
            .AsNoTracking()
            .Include(p => p.Employee)
            .Include(p => p.Branch)
            .Include(p => p.CashbookEntry)
            .Where(p => p.TenantId == _tenantContext.CurrentTenantId);

        if (!string.IsNullOrWhiteSpace(filter.PeriodMonth))
        {
            query = query.Where(p => p.PeriodMonth == filter.PeriodMonth);
        }

        if (filter.BranchId.HasValue && filter.BranchId.Value != Guid.Empty)
        {
            query = query.Where(p => p.BranchId == filter.BranchId.Value);
        }

        if (filter.EmployeeId.HasValue && filter.EmployeeId.Value != Guid.Empty)
        {
            query = query.Where(p => p.EmployeeId == filter.EmployeeId.Value);
        }

        if (filter.Status.HasValue)
        {
            query = query.Where(p => p.Status == filter.Status.Value);
        }

        if (!string.IsNullOrWhiteSpace(filter.Keyword))
        {
            var keyword = filter.Keyword.Trim().ToLower();
            query = query.Where(p =>
                p.PayslipCode.ToLower().Contains(keyword) ||
                (p.Employee != null && (p.Employee.FullName.ToLower().Contains(keyword) || p.Employee.EmployeeCode.ToLower().Contains(keyword)))
            );
        }

        var totalCount = await query.CountAsync(cancellationToken);

        var page = filter.Page > 0 ? filter.Page : 1;
        var pageSize = filter.PageSize > 0 ? filter.PageSize : 20;

        var items = await query
            .OrderByDescending(p => p.PeriodMonth)
            .ThenBy(p => p.Employee != null ? p.Employee.EmployeeCode : string.Empty)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    /// <summary>Lấy danh sách phiếu lương theo kỳ tháng và chi nhánh tùy chọn.</summary>
    public async Task<IReadOnlyList<Payslip>> GetByPeriodAndBranchAsync(
        string periodMonth,
        Guid? branchId,
        CancellationToken cancellationToken = default)
    {
        var query = _context.Payslips
            .Include(p => p.Employee)
            .Include(p => p.Branch)
            .Where(p => p.TenantId == _tenantContext.CurrentTenantId && p.PeriodMonth == periodMonth);

        if (branchId.HasValue && branchId.Value != Guid.Empty)
        {
            query = query.Where(p => p.BranchId == branchId.Value);
        }

        return await query.ToListAsync(cancellationToken);
    }

    /// <summary>Thêm mới một phiếu lương vào DbContext.</summary>
    public async Task AddAsync(Payslip payslip, CancellationToken cancellationToken = default)
    {
        await _context.Payslips.AddAsync(payslip, cancellationToken);
    }

    /// <summary>Cập nhật thông tin phiếu lương trong DbContext.</summary>
    public void Update(Payslip payslip)
    {
        _context.Payslips.Update(payslip);
    }

    /// <summary>Xóa phiếu lương khỏi DbContext.</summary>
    public void Delete(Payslip payslip)
    {
        _context.Payslips.Remove(payslip);
    }

    /// <summary>Lấy số thứ tự mã phiếu lương lớn nhất trong một kỳ tháng của tenant hiện tại.</summary>
    public async Task<int> GetMaxSequenceByPeriodMonthAsync(string periodMonth, CancellationToken cancellationToken = default)
    {
        var codes = await _context.Payslips
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.TenantId == _tenantContext.CurrentTenantId && p.PeriodMonth == periodMonth)
            .Select(p => p.PayslipCode)
            .ToListAsync(cancellationToken);

        var maxSeq = 0;
        foreach (var code in codes)
        {
            if (string.IsNullOrWhiteSpace(code)) continue;
            var dashIdx = code.LastIndexOf('-');
            if (dashIdx >= 0 && dashIdx + 1 < code.Length
                && int.TryParse(code.AsSpan(dashIdx + 1), out var seq)
                && seq > maxSeq)
            {
                maxSeq = seq;
            }
        }

        return maxSeq;
    }

}
