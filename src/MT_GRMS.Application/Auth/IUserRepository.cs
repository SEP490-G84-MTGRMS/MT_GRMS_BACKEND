using System.Linq.Expressions;
using MT_GRMS.Domain.Entities.Identity;

namespace MT_GRMS.Application.Auth;

/// <summary>
/// Repository quản lý dữ liệu tài khoản User tối giản (Id string Uid)
/// </summary>
public interface IUserRepository
{
    Task<User?> GetByIdAsync(string id, CancellationToken cancellationToken = default);
    Task<User?> GetByUsernameAsync(string username, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<User>> FindAsync(Expression<Func<User, bool>> predicate, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default);
    Task AddAsync(User user, CancellationToken cancellationToken = default);
    void Update(User user);
    void Delete(User user);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
    Task<bool> ExistsByPhoneOrEmailAsync(string phone, string? email, CancellationToken cancellationToken = default);
    Task<User> RegisterStoreOwnerAsync(User user, MT_GRMS.Domain.Entities.SaaS.Tenant tenant, MT_GRMS.Domain.Entities.SaaS.Branch branch, CancellationToken cancellationToken = default);
    Task<User> RegisterStoreOwnerAsync(User user, MT_GRMS.Domain.Entities.SaaS.Tenant tenant, MT_GRMS.Domain.Entities.SaaS.Branch branch, MT_GRMS.Domain.Entities.System.AuditLog? auditLog, CancellationToken cancellationToken = default)
        => RegisterStoreOwnerAsync(user, tenant, branch, cancellationToken);
    Task<Guid?> GetEmployeeBranchIdAsync(string userId, string tenantId, CancellationToken cancellationToken = default) => Task.FromResult<Guid?>(null);
    Task<Dictionary<Guid, string>> GetDisplayNamesByTenantAsync(string tenantId, CancellationToken cancellationToken = default) => Task.FromResult(new Dictionary<Guid, string>());
}
