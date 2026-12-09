using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Finance.FinanceAccounts;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

/// <summary>
/// Repository thuần truy vấn EF Core cho phân hệ Tài khoản ngân hàng & Két quỹ.
/// </summary>
public class FinanceAccountRepository : IFinanceAccountRepository
{
    private readonly AppDbContext _db;

    public FinanceAccountRepository(AppDbContext db)
    {
        _db = db;
    }

    public Task<List<FinanceAccount>> GetAllAsync(Guid? branchId, CancellationToken ct = default)
    {
        var query = _db.FinanceAccounts.AsNoTracking().Where(x => !x.IsDeleted);
        if (branchId.HasValue)
            query = query.Where(x => x.BranchId == branchId || x.BranchId == null);

        return query
            .OrderBy(x => x.AccountType)
            .ThenBy(x => x.AccountName)
            .ToListAsync(ct);
    }

    public Task<FinanceAccount?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        _db.FinanceAccounts.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);

    public Task<List<FinanceAccount>> GetActiveByBranchAndTypeAsync(
        Guid branchId,
        FinanceAccountType accountType,
        Guid? excludeId = null,
        CancellationToken ct = default) =>
        _db.FinanceAccounts
            .Where(x =>
                (!excludeId.HasValue || x.Id != excludeId.Value) &&
                x.BranchId == branchId &&
                x.AccountType == accountType &&
                x.IsActive &&
                !x.IsDeleted)
            .ToListAsync(ct);

    public Task<List<FinanceAccount>> GetActiveOrDefaultBanksByBranchAsync(
        Guid branchId,
        Guid? excludeId = null,
        CancellationToken ct = default) =>
        _db.FinanceAccounts
            .Where(x =>
                (!excludeId.HasValue || x.Id != excludeId.Value) &&
                x.BranchId == branchId &&
                x.AccountType == FinanceAccountType.Bank &&
                (x.IsActive || x.IsDefaultForVietQr) &&
                !x.IsDeleted)
            .ToListAsync(ct);

    public async Task<(Guid Id, Guid? BranchId)?> FindDuplicateBankAsync(
        string normalizedBankCode,
        string normalizedAccountNumber,
        Guid? excludeId = null,
        CancellationToken ct = default)
    {
        var isIcb = string.Equals(normalizedBankCode, "ICB", StringComparison.OrdinalIgnoreCase);

        var match = await _db.FinanceAccounts.AsNoTracking()
            .Where(x =>
                (!excludeId.HasValue || x.Id != excludeId.Value) &&
                !x.IsDeleted &&
                x.AccountType == FinanceAccountType.Bank &&
                x.AccountNumber == normalizedAccountNumber &&
                x.BankCode != null &&
                (x.BankCode.ToUpper() == normalizedBankCode ||
                 (isIcb && x.BankCode.ToUpper() == "CTG")))
            .Select(x => new { x.Id, x.BranchId })
            .FirstOrDefaultAsync(ct);

        return match == null ? null : (match.Id, match.BranchId);
    }

    public Task<Branch?> GetBranchByIdAsync(Guid branchId, bool asNoTracking = false, CancellationToken ct = default)
    {
        var query = asNoTracking ? _db.Branches.AsNoTracking() : _db.Branches.AsQueryable();
        return query.FirstOrDefaultAsync(x => x.Id == branchId && !x.IsDeleted, ct);
    }

    public Task<bool> BranchExistsAsync(Guid branchId, CancellationToken ct = default) =>
        _db.Branches.AsNoTracking().AnyAsync(x => x.Id == branchId && !x.IsDeleted, ct);

    public Task<Dictionary<Guid, string>> GetBranchNamesAsync(CancellationToken ct = default) =>
        _db.Branches.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);

    public Task<List<Branch>> GetBranchesLinkedToBankAsync(Guid bankAccountId, CancellationToken ct = default) =>
        _db.Branches.Where(b => b.CurrentBankFinanceAccountId == bankAccountId).ToListAsync(ct);

    public Task<Tenant?> GetTenantByIdAsync(string tenantId, CancellationToken ct = default) =>
        _db.Tenants.FirstOrDefaultAsync(x => x.Id == tenantId && !x.IsDeleted, ct);

    public async Task<BranchShiftBlockStatus> GetBranchShiftBlockStatusAsync(
        Guid branchId,
        Guid? tillId = null,
        CancellationToken ct = default)
    {
        var shifts = await _db.ShiftZReports.AsNoTracking()
            .Where(s =>
                !s.IsDeleted &&
                (tillId.HasValue && tillId.Value != Guid.Empty
                    ? s.TillId == tillId.Value
                    : s.BranchId == branchId) &&
                (s.Status == ShiftState.Open ||
                 s.Status == ShiftState.Closing ||
                 ((s.Status == ShiftState.Closed || s.Status == ShiftState.ForceClosed) &&
                  s.HandoverStatus != HandoverStatus.CONFIRMED)))
            .Select(s => new { s.Status, s.HandoverStatus })
            .ToListAsync(ct);

        var hasOpenOrClosing = shifts.Any(s => s.Status is ShiftState.Open or ShiftState.Closing);
        var hasUnconfirmed = shifts.Any(s =>
            s.Status is ShiftState.Closed or ShiftState.ForceClosed &&
            s.HandoverStatus != HandoverStatus.CONFIRMED);

        return new BranchShiftBlockStatus(hasOpenOrClosing, hasUnconfirmed);
    }

    public async Task<HashSet<Guid>> GetUsedAccountIdsAsync(
        IReadOnlyList<FinanceAccount> accounts,
        CancellationToken ct = default)
    {
        var used = new HashSet<Guid>();
        if (accounts.Count == 0) return used;

        foreach (var account in accounts.Where(a => a.CurrentBalance != 0m))
            used.Add(account.Id);

        var ids = accounts.Select(a => a.Id).ToList();
        await CollectShiftUsedAccountIdsAsync(accounts, ids, used, ct);

        var cashbookIds = await _db.CashbookEntries.AsNoTracking()
            .Where(e => ids.Contains(e.AccountId))
            .Select(e => e.AccountId).Distinct().ToListAsync(ct);
        used.UnionWith(cashbookIds);

        var orderIds = await _db.Orders.AsNoTracking()
            .Where(o => o.FinanceAccountId.HasValue && ids.Contains(o.FinanceAccountId.Value))
            .Select(o => o.FinanceAccountId!.Value).Distinct().ToListAsync(ct);
        used.UnionWith(orderIds);

        return used;
    }

    private async Task CollectShiftUsedAccountIdsAsync(
        IReadOnlyList<FinanceAccount> accounts,
        IReadOnlyList<Guid> ids,
        HashSet<Guid> used,
        CancellationToken ct)
    {
        var shiftRecords = await _db.ShiftZReports.AsNoTracking()
            .Where(s =>
                (!s.IsDeleted && (s.Status == ShiftState.Open || s.Status == ShiftState.Closing)) ||
                ids.Contains(s.TillId) ||
                (s.DestinationFundId.HasValue && ids.Contains(s.DestinationFundId.Value)))
            .Select(s => new { s.IsDeleted, s.Status, s.BranchId, s.TillId, s.DestinationFundId })
            .ToListAsync(ct);

        var openShifts = shiftRecords
            .Where(s => !s.IsDeleted && s.Status is ShiftState.Open or ShiftState.Closing)
            .ToList();
        foreach (var till in accounts.Where(x => x.AccountType == FinanceAccountType.Till))
        {
            if (openShifts.Any(s => s.TillId == till.Id || (till.BranchId.HasValue && s.BranchId == till.BranchId.Value)))
                used.Add(till.Id);
        }

        foreach (var s in shiftRecords)
        {
            if (ids.Contains(s.TillId)) used.Add(s.TillId);
            if (s.DestinationFundId.HasValue && ids.Contains(s.DestinationFundId.Value))
                used.Add(s.DestinationFundId.Value);
        }
    }

    public async Task<FinanceAccount?> GetActiveBankForBranchAsync(
        Guid? bankId,
        string tenantId,
        Guid branchId,
        CancellationToken ct = default)
    {
        var query = _db.FinanceAccounts.AsNoTracking().Where(x =>
            x.TenantId == tenantId &&
            (x.BranchId == branchId || x.BranchId == null) &&
            x.AccountType == FinanceAccountType.Bank &&
            x.IsActive &&
            !x.IsDeleted &&
            !string.IsNullOrWhiteSpace(x.BankCode) &&
            !string.IsNullOrWhiteSpace(x.AccountNumber));

        if (bankId.HasValue)
        {
            var matched = await query.FirstOrDefaultAsync(x => x.Id == bankId.Value, ct);
            if (matched != null) return matched;
        }

        return await query
            .OrderByDescending(x => x.BranchId == branchId)
            .ThenByDescending(x => x.IsDefaultForVietQr)
            .ThenBy(x => x.CreatedAt)
            .FirstOrDefaultAsync(ct);
    }

    public Task<List<FinanceAccount>> GetActiveBanksForBranchAsync(
        string tenantId,
        Guid branchId,
        CancellationToken ct = default)
    {
        return _db.FinanceAccounts.AsNoTracking()
            .Where(x =>
                x.TenantId == tenantId &&
                (x.BranchId == branchId || x.BranchId == null) &&
                x.AccountType == FinanceAccountType.Bank &&
                x.IsActive &&
                !x.IsDeleted &&
                !string.IsNullOrWhiteSpace(x.BankCode) &&
                !string.IsNullOrWhiteSpace(x.AccountNumber))
            .OrderByDescending(x => x.BranchId == branchId)
            .ThenByDescending(x => x.IsDefaultForVietQr)
            .ThenBy(x => x.CreatedAt)
            .ToListAsync(ct);
    }

    public void AddAccount(FinanceAccount account) => _db.FinanceAccounts.Add(account);
}
