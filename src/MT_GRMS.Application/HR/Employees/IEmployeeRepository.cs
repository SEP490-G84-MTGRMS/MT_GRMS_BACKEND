using System.Linq.Expressions;
using MT_GRMS.Application.HR.Employees.Dtos;
using MT_GRMS.Domain.Entities.HR;

namespace MT_GRMS.Application.HR.Employees;

public interface IEmployeeRepository
{
    Task<Employee?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<Employee?> GetByCodeAsync(string code, CancellationToken cancellationToken = default);
    Task<Employee?> GetByCitizenIdAsync(string citizenId, CancellationToken cancellationToken = default);
    Task<Employee?> GetByPhoneAsync(string phone, CancellationToken cancellationToken = default);
    Task<Employee?> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default);
    Task<(IReadOnlyList<Employee> Items, int TotalCount)> GetPagedListAsync(EmployeeQueryFilter filter, CancellationToken cancellationToken = default);
    Task<string?> GetMaxSequentialCodeAsync(string prefix, int totalLength, CancellationToken cancellationToken = default);
    Task<bool> ExistsAsync(Expression<Func<Employee, bool>> predicate, CancellationToken cancellationToken = default);
    Task<bool> ExistsIgnoringFiltersAsync(Expression<Func<Employee, bool>> predicate, CancellationToken cancellationToken = default)
        => ExistsAsync(predicate, cancellationToken);
    Task<Employee?> GetDeletedDuplicateAsync(string tenantId, string citizenId, string phone, string? employeeCode = null, Guid? excludeId = null, CancellationToken cancellationToken = default)
        => Task.FromResult<Employee?>(null);
    async Task<IReadOnlyList<Employee>> GetDeletedDuplicatesAsync(string tenantId, string citizenId, string phone, string? employeeCode = null, Guid? excludeId = null, CancellationToken cancellationToken = default)
    {
        Employee? single = await GetDeletedDuplicateAsync(tenantId, citizenId, phone, employeeCode, excludeId, cancellationToken);
        if (single == null)
        {
            return Array.Empty<Employee>();
        }
        return new[] { single };
    }
    Task AddAsync(Employee employee, CancellationToken cancellationToken = default);
    void Update(Employee employee);
    void Delete(Employee employee);
    Task<bool> HasWorkOrPayrollHistoryAsync(Guid employeeId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Employee>> GetActiveEmployeesAsync(Guid? branchId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Employee>> GetEmployeesForPayrollAsync(Guid? branchId, CancellationToken cancellationToken = default)
        => GetActiveEmployeesAsync(branchId, cancellationToken);
}
