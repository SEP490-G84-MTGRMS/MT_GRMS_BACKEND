using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Auth;
using MT_GRMS.Domain.Entities.Identity;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public class UserRepository : IUserRepository
{
    private readonly AppDbContext _context;

    public UserRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<User?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        return await _context.Users
            .Include(u => u.TenantUsers)
            .FirstOrDefaultAsync(u => u.Id == id, cancellationToken);
    }

    public async Task<User?> GetByUsernameAsync(string username, CancellationToken cancellationToken = default)
    {
        var clean = username.Trim().ToLower();
        var phoneClean = clean.Replace(" ", "").Replace(".", "").Replace("-", "");

        return await _context.Users
            .Include(u => u.TenantUsers)
            .FirstOrDefaultAsync(u =>
                u.UserName.ToLower() == clean
                || u.Email.ToLower() == clean
                || (u.Phone != null && (u.Phone.ToLower() == clean || u.Phone.Replace(" ", "").Replace(".", "").Replace("-", "") == phoneClean)),
                cancellationToken);
    }

    public async Task<IReadOnlyList<User>> FindAsync(Expression<Func<User, bool>> predicate, CancellationToken cancellationToken = default)
    {
        return await _context.Users
            .Include(u => u.TenantUsers)
            .Where(predicate)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        return await _context.Users
            .Include(u => u.TenantUsers)
            .ToListAsync(cancellationToken);
    }

    public async Task AddAsync(User user, CancellationToken cancellationToken = default)
    {
        await _context.Users.AddAsync(user, cancellationToken);
    }

    public void Update(User user)
    {
        _context.Users.Update(user);
    }

    public void Delete(User user)
    {
        _context.Users.Remove(user);
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex) when (ex.Entries.Any(e => e.Entity is User))
        {
            throw new UnauthorizedAccessException("Phiên đã thay đổi hoặc refresh token đã được sử dụng. Vui lòng đăng nhập lại.");
        }
    }

    public async Task<bool> ExistsByPhoneOrEmailAsync(string phone, string? email, CancellationToken cancellationToken = default)
    {
        var cleanPhone = System.Text.RegularExpressions.Regex.Replace(phone.Trim(), @"\D", "");
        if (cleanPhone.StartsWith("84") && cleanPhone.Length >= 10)
            cleanPhone = "0" + cleanPhone[2..];
        var cleanEmail = string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant();

        return await _context.Users
            .IgnoreQueryFilters()
            .AnyAsync(u =>
                u.UserName.ToLower() == cleanPhone.ToLower()
                || u.NormalizedPhone == cleanPhone
                || (u.Phone != null && u.Phone.Replace(" ", "").Replace(".", "").Replace("-", "") == cleanPhone)
                || (cleanEmail != null && (u.NormalizedEmail == cleanEmail || u.Email.ToLower() == cleanEmail)),
                cancellationToken);
    }

    public Task<User> RegisterStoreOwnerAsync(User user, MT_GRMS.Domain.Entities.SaaS.Tenant tenant, MT_GRMS.Domain.Entities.SaaS.Branch branch, CancellationToken cancellationToken = default)
        => RegisterStoreOwnerAsync(user, tenant, branch, null, cancellationToken);

    public async Task<User> RegisterStoreOwnerAsync(
        User user,
        MT_GRMS.Domain.Entities.SaaS.Tenant tenant,
        MT_GRMS.Domain.Entities.SaaS.Branch branch,
        MT_GRMS.Domain.Entities.System.AuditLog? auditLog,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = _context.Database.IsRelational() && _context.Database.CurrentTransaction == null
            ? await _context.Database.BeginTransactionAsync(cancellationToken)
            : null;

        await _context.Tenants.AddAsync(tenant, cancellationToken);
        await _context.Users.AddAsync(user, cancellationToken);

        var tenantUser = new TenantUser
        {
            TenantId = tenant.Id,
            UserId = user.Id,
            Role = UserRoleNames.StoreOwner,
            IsActive = true
        };
        await _context.TenantUsers.AddAsync(tenantUser, cancellationToken);

        await _context.Branches.AddAsync(branch, cancellationToken);

        // Khởi tạo sẵn 1 Két quầy (Till) + 1 Két sắt (Safe) cho chi nhánh đầu tiên (đồng bộ BranchService.CreateBranchAsync)
        var nowUtc = DateTime.UtcNow;
        await _context.FinanceAccounts.AddRangeAsync(
            [
                new MT_GRMS.Domain.Entities.Finance.FinanceAccount
                {
                    Id = MT_GRMS.Domain.Common.Uuid7.NewGuid(),
                    TenantId = tenant.Id,
                    BranchId = branch.Id,
                    AccountType = MT_GRMS.Domain.Enums.FinanceAccountType.Till,
                    AccountName = $"Két quầy - {branch.Name}",
                    CurrentBalance = 0m,
                    IsActive = true,
                    CreatedAt = nowUtc
                },
                new MT_GRMS.Domain.Entities.Finance.FinanceAccount
                {
                    Id = MT_GRMS.Domain.Common.Uuid7.NewGuid(),
                    TenantId = tenant.Id,
                    BranchId = branch.Id,
                    AccountType = MT_GRMS.Domain.Enums.FinanceAccountType.Safe,
                    AccountName = $"Két sắt - {branch.Name}",
                    CurrentBalance = 0m,
                    IsActive = true,
                    CreatedAt = nowUtc
                }
            ],
            cancellationToken);

        if (auditLog != null)
        {
            await _context.AuditLogs.AddAsync(auditLog, cancellationToken);
        }

        await _context.SaveNewTenantAsync(tenant, cancellationToken);

        if (transaction != null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return user;
    }

    public async Task<Guid?> GetEmployeeBranchIdAsync(string userId, string tenantId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(tenantId))
            return null;

        return await _context.Employees
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(e => !e.IsDeleted
                && e.TenantId == tenantId
                && e.UserId == userId
                && e.Status == EmployeeStatus.Active
                && _context.Branches.IgnoreQueryFilters().Any(b => b.Id == e.BranchId
                    && b.TenantId == tenantId && !b.IsDeleted && b.IsActive))
            .Select(e => (Guid?)e.BranchId)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<Dictionary<Guid, string>> GetDisplayNamesByTenantAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
            return new Dictionary<Guid, string>();

        var users = await _context.TenantUsers
            .AsNoTracking()
            .Where(tu => tu.TenantId == tenantId && tu.User != null)
            .Select(tu => new
            {
                tu.User!.Id,
                tu.User.FullName,
                tu.User.UserName,
                tu.User.Email
            })
            .Distinct()
            .ToListAsync(cancellationToken);

        var map = new Dictionary<Guid, string>(users.Count);
        foreach (var u in users)
        {
            var deterministicId = MT_GRMS.Application.Common.TenantContext.ResolveDeterministicGuid(u.Id);
            if (deterministicId == Guid.Empty) continue;

            var displayName = !string.IsNullOrWhiteSpace(u.FullName)
                ? u.FullName.Trim()
                : (!string.IsNullOrWhiteSpace(u.UserName) ? u.UserName.Trim() : (u.Email?.Trim() ?? string.Empty));

            if (!string.IsNullOrEmpty(displayName))
                map[deterministicId] = displayName;
        }

        return map;
    }
}
