using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.HR.ShiftConfigs;
using MT_GRMS.Application.HR.ShiftConfigs.Dtos;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public class ShiftConfigRepository : IShiftConfigRepository
{
    private readonly AppDbContext _context;
    private readonly DbSet<ShiftConfig> _dbSet;

    /// <summary>Khởi tạo repository quản lý cấu hình ca làm việc.</summary>
    public ShiftConfigRepository(AppDbContext context)
    {
        _context = context;
        _dbSet = context.Set<ShiftConfig>();
    }

    /// <summary>Lấy cấu hình ca làm việc theo ID kèm thông tin chi nhánh.</summary>
    public async Task<ShiftConfig?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _dbSet
            .Include(s => s.Branch)
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
    }

    /// <summary>Lấy danh sách cấu hình ca theo chi nhánh và trạng thái hoạt động tùy chọn.</summary>
    public async Task<IReadOnlyList<ShiftConfig>> GetByBranchIdAsync(
        Guid? branchId,
        bool? isActive = null,
        CancellationToken cancellationToken = default)
    {
        var query = _dbSet.Include(s => s.Branch).AsQueryable();

        if (branchId.HasValue && branchId.Value != Guid.Empty)
        {
            var branchStr = branchId.Value.ToString();
            query = query.Where(s => s.BranchId == branchId.Value || (s.BranchIds != null && s.BranchIds.Contains(branchStr)));
        }

        if (isActive.HasValue)
        {
            query = query.Where(s => s.IsActive == isActive.Value);
        }

        return await query
            .OrderBy(s => s.StartTime)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Truy vấn danh sách cấu hình ca làm việc phân trang theo bộ lọc.</summary>
    public async Task<(IReadOnlyList<ShiftConfig> Items, int TotalCount)> GetPagedListAsync(
        ShiftConfigQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        var query = _dbSet
            .AsNoTracking()
            .Include(s => s.Branch)
            .Where(s => !s.IsDeleted);

        if (!string.IsNullOrWhiteSpace(filter.Keyword))
        {
            var kw = filter.Keyword.Trim().ToLower();
            query = query.Where(s => s.ShiftCode.ToLower().Contains(kw) || s.ShiftName.ToLower().Contains(kw));
        }

        if (filter.BranchIds != null && filter.BranchIds.Count > 0)
        {
            var validBranchIds = filter.BranchIds.Where(id => id != Guid.Empty).ToList();
            if (validBranchIds.Count == 1)
            {
                var bId = validBranchIds[0];
                var bStr = bId.ToString();
                query = query.Where(s => s.BranchId == bId || (s.BranchIds != null && s.BranchIds.Contains(bStr)));
            }
            else if (validBranchIds.Count > 1)
            {
                var branchFilterExpr = BuildBranchFilter(validBranchIds);
                query = query.Where(branchFilterExpr);
            }
        }
        else if (filter.BranchId.HasValue && filter.BranchId.Value != Guid.Empty)
        {
            var bId = filter.BranchId.Value;
            var bStr = bId.ToString();
            query = query.Where(s => s.BranchId == bId || (s.BranchIds != null && s.BranchIds.Contains(bStr)));
        }

        if (filter.IsActive.HasValue)
        {
            query = query.Where(s => s.IsActive == filter.IsActive.Value);
        }

        var totalCount = await query.CountAsync(cancellationToken);

        var page = filter.Page > 0 ? filter.Page : 1;
        var pageSize = filter.PageSize > 0 ? filter.PageSize : 20;

        var items = await query
            .OrderBy(s => s.StartTime)
            .ThenBy(s => s.ShiftCode)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    /// <summary>Tạo biểu thức lọc động cho cấu hình ca thuộc một hoặc nhiều chi nhánh.</summary>
    private static Expression<Func<ShiftConfig, bool>> BuildBranchFilter(List<Guid> branchIds)
    {
        var param = Expression.Parameter(typeof(ShiftConfig), "s");
        var branchIdProp = Expression.Property(param, nameof(ShiftConfig.BranchId));
        var containsBranchIdMethod = typeof(List<Guid>).GetMethod("Contains", new[] { typeof(Guid) })!;
        var containsBranchIdExpr = Expression.Call(Expression.Constant(branchIds), containsBranchIdMethod, branchIdProp);

        Expression combined = containsBranchIdExpr;

        var branchIdsProp = Expression.Property(param, nameof(ShiftConfig.BranchIds));
        var notNullExpr = Expression.NotEqual(branchIdsProp, Expression.Constant(null, typeof(string)));
        var containsStrMethod = typeof(string).GetMethod("Contains", new[] { typeof(string) })!;

        foreach (var bId in branchIds)
        {
            var bStr = bId.ToString();
            var callContains = Expression.Call(branchIdsProp, containsStrMethod, Expression.Constant(bStr));
            var branchCheck = Expression.AndAlso(notNullExpr, callContains);
            combined = Expression.OrElse(combined, branchCheck);
        }

        return Expression.Lambda<Func<ShiftConfig, bool>>(combined, param);
    }

    /// <summary>Tìm cấu hình ca làm việc theo chi nhánh và mã ca chuẩn hóa.</summary>
    public async Task<ShiftConfig?> GetByCodeAsync(
        Guid branchId,
        string shiftCode,
        CancellationToken cancellationToken = default)
    {
        var normalizedCode = shiftCode.Trim().ToUpper();
        return await _dbSet
            .FirstOrDefaultAsync(s => s.BranchId == branchId && s.ShiftCode.ToUpper() == normalizedCode, cancellationToken);
    }

    /// <summary>Kiểm tra tồn tại cấu hình ca thỏa mãn biểu thức điều kiện.</summary>
    public async Task<bool> ExistsAsync(
        Expression<Func<ShiftConfig, bool>> predicate,
        CancellationToken cancellationToken = default)
    {
        return await _dbSet.AnyAsync(predicate, cancellationToken);
    }

    /// <summary>Kiểm tra cấu hình ca có đang được tham chiếu bởi lịch làm việc chưa hủy hay không.</summary>
    public async Task<bool> HasReferencedSchedulesAsync(
        Guid shiftConfigId,
        CancellationToken cancellationToken = default)
    {
        return await _context.Set<EmployeeSchedule>()
            .AsNoTracking()
            .AnyAsync(
                s => s.ShiftConfigId == shiftConfigId
                     && !s.IsDeleted
                     && s.Status != ScheduleStatus.Cancelled,
                cancellationToken);
    }

    /// <summary>Thêm mới một cấu hình ca làm việc vào DbContext.</summary>
    public async Task AddAsync(ShiftConfig shiftConfig, CancellationToken cancellationToken = default)
    {
        await _dbSet.AddAsync(shiftConfig, cancellationToken);
    }

    /// <summary>Cập nhật thời gian chỉnh sửa và thông tin cấu hình ca làm việc.</summary>
    public void Update(ShiftConfig shiftConfig)
    {
        shiftConfig.UpdatedAt = DateTime.UtcNow;
        _dbSet.Update(shiftConfig);
    }

    /// <summary>Xóa mềm cấu hình ca làm việc và cập nhật thời gian chỉnh sửa.</summary>
    public void Delete(ShiftConfig shiftConfig)
    {
        shiftConfig.IsDeleted = true;
        shiftConfig.UpdatedAt = DateTime.UtcNow;
        _dbSet.Update(shiftConfig);
    }
}

