using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.Finance.FinanceAccounts;

/// <summary>
/// Kết quả kiểm tra ca POS đang cản trở thao tác trên két quỹ của một chi nhánh.
/// </summary>
public readonly record struct BranchShiftBlockStatus(
    bool HasOpenOrClosingShift,
    bool HasUnconfirmedHandover);

/// <summary>
/// Hợp đồng truy vấn và lưu trữ thuần DB cho phân hệ Tài khoản ngân hàng & Két quỹ.
/// </summary>
public interface IFinanceAccountRepository
{
    Task<List<FinanceAccount>> GetAllAsync(Guid? branchId, CancellationToken ct = default);

    Task<FinanceAccount?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<List<FinanceAccount>> GetActiveByBranchAndTypeAsync(
        Guid branchId,
        FinanceAccountType accountType,
        Guid? excludeId = null,
        CancellationToken ct = default);

    Task<List<FinanceAccount>> GetActiveOrDefaultBanksByBranchAsync(
        Guid branchId,
        Guid? excludeId = null,
        CancellationToken ct = default);

    Task<(Guid Id, Guid? BranchId)?> FindDuplicateBankAsync(
        string normalizedBankCode,
        string normalizedAccountNumber,
        Guid? excludeId = null,
        CancellationToken ct = default);

    Task<Branch?> GetBranchByIdAsync(Guid branchId, bool asNoTracking = false, CancellationToken ct = default);

    Task<bool> BranchExistsAsync(Guid branchId, CancellationToken ct = default);

    Task<Dictionary<Guid, string>> GetBranchNamesAsync(CancellationToken ct = default);

    Task<List<Branch>> GetBranchesLinkedToBankAsync(Guid bankAccountId, CancellationToken ct = default);

    Task<Tenant?> GetTenantByIdAsync(string tenantId, CancellationToken ct = default);

    Task<bool> IsTenantSepayEnabledAsync(string tenantId, CancellationToken ct = default);

    Task<bool> HasOtherConnectedSepayBankAsync(string tenantId, Guid excludeAccountId, CancellationToken ct = default);

    Task<BranchShiftBlockStatus> GetBranchShiftBlockStatusAsync(
        Guid branchId,
        Guid? tillId = null,
        CancellationToken ct = default);

    Task<HashSet<Guid>> GetUsedAccountIdsAsync(
        IReadOnlyList<FinanceAccount> accounts,
        CancellationToken ct = default);

    Task<FinanceAccount?> GetActiveBankForBranchAsync(
        Guid? bankId,
        string tenantId,
        Guid branchId,
        CancellationToken ct = default);

    Task<SepayTransactionPageDto> GetSepayTransactionsPageAsync(
        SepayTransactionQuery query,
        CancellationToken ct = default);

    void AddAccount(FinanceAccount account);
}
