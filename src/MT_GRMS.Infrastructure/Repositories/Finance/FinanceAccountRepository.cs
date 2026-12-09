using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Finance.FinanceAccounts;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

/// <summary>
/// Repository thuần truy vấn EF Core cho phân hệ Tài khoản ngân hàng & Két quỹ.
/// Toàn bộ lọc, tìm kiếm từ khóa và phân trang lịch sử SePay được đẩy trực tiếp xuống SQL.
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

    public Task<bool> IsTenantSepayEnabledAsync(string tenantId, CancellationToken ct = default) =>
        _db.Tenants.AsNoTracking().AnyAsync(x => x.Id == tenantId && x.IsSepayEnabled && !x.IsDeleted, ct);

    public Task<bool> HasOtherConnectedSepayBankAsync(string tenantId, Guid excludeAccountId, CancellationToken ct = default) =>
        _db.FinanceAccounts.AsNoTracking().AnyAsync(
            x => x.TenantId == tenantId &&
                 x.Id != excludeAccountId &&
                 !x.IsDeleted &&
                 x.AccountType == FinanceAccountType.Bank &&
                 x.SepayConnectionStatus == SepayConnectionStatus.Connected,
            ct);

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

        var paymentTxIds = await _db.PaymentTransactions.AsNoTracking()
            .Where(tx => tx.FinanceAccountId.HasValue && ids.Contains(tx.FinanceAccountId.Value))
            .Select(tx => tx.FinanceAccountId!.Value).Distinct().ToListAsync(ct);
        used.UnionWith(paymentTxIds);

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

    public Task<FinanceAccount?> GetActiveBankForBranchAsync(
        Guid? bankId,
        string tenantId,
        Guid branchId,
        CancellationToken ct = default)
    {
        var query = _db.FinanceAccounts.AsNoTracking().Where(x =>
            x.TenantId == tenantId &&
            x.BranchId == branchId &&
            x.AccountType == FinanceAccountType.Bank &&
            x.IsActive &&
            !x.IsDeleted);

        if (bankId.HasValue)
            return query.FirstOrDefaultAsync(x => x.Id == bankId.Value, ct);

        return query
            .OrderByDescending(x => x.IsDefaultForVietQr)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<SepayTransactionPageDto> GetSepayTransactionsPageAsync(
        SepayTransactionQuery query,
        CancellationToken ct = default)
    {
        var txQuery = BuildSepayTransactionsQuery(query);
        var totalCount = await txQuery.CountAsync(ct);
        var rawItems = await txQuery
            .OrderByDescending(x => x.TransactionDate)
            .ThenByDescending(x => x.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(x => new RawSepayTxRow(
                x.Id, x.OrderId, x.BranchId, x.FinanceAccountId,
                x.BankTransactionId, x.TransactionDate, x.AmountIn,
                x.TransactionContent, x.ReferenceNumber, x.Gateway, x.VerifiedBySepayApi))
            .ToListAsync(ct);

        var items = await HydrateSepayTransactionItemsAsync(rawItems, ct);
        return new SepayTransactionPageDto(items, totalCount, query.Page, query.PageSize);
    }

    private IQueryable<PaymentTransaction> BuildSepayTransactionsQuery(SepayTransactionQuery query)
    {
        var txQuery = _db.PaymentTransactions.AsNoTracking();
        if (query.FinanceAccountId.HasValue && query.FinanceAccountId.Value != Guid.Empty)
            txQuery = txQuery.Where(x => x.FinanceAccountId == query.FinanceAccountId.Value);
        else if (query.BranchId.HasValue && query.BranchId.Value != Guid.Empty)
            txQuery = txQuery.Where(x => x.BranchId == query.BranchId.Value);

        if (string.IsNullOrWhiteSpace(query.Keyword)) return txQuery;

        var kw = query.Keyword.Trim().ToLower();
        var matchingOrderIds = _db.Orders.AsNoTracking()
            .Where(o => o.OrderCode.ToLower().Contains(kw))
            .Select(o => o.Id);
        var matchingAccountIds = _db.FinanceAccounts.AsNoTracking()
            .Where(a => a.AccountName.ToLower().Contains(kw))
            .Select(a => a.Id);

        return txQuery.Where(x =>
            x.BankTransactionId.ToLower().Contains(kw) ||
            x.TransactionContent.ToLower().Contains(kw) ||
            (x.OrderId.HasValue && matchingOrderIds.Contains(x.OrderId.Value)) ||
            (x.FinanceAccountId.HasValue && matchingAccountIds.Contains(x.FinanceAccountId.Value)));
    }

    private async Task<List<SepayTransactionItemDto>> HydrateSepayTransactionItemsAsync(
        List<RawSepayTxRow> rawItems,
        CancellationToken ct)
    {
        if (rawItems.Count == 0) return [];

        var orderIds = rawItems.Where(x => x.OrderId.HasValue).Select(x => x.OrderId!.Value).Distinct().ToList();
        var orderCodes = orderIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await _db.Orders.AsNoTracking().Where(o => orderIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.OrderCode, ct);

        var accountIds = rawItems.Where(x => x.FinanceAccountId.HasValue).Select(x => x.FinanceAccountId!.Value).Distinct().ToList();
        var accountsList = accountIds.Count == 0
            ? []
            : await _db.FinanceAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id))
                .Select(a => new RawAccountMeta(a.Id, a.AccountName, a.AccountNumber, a.AccountHolderName, a.BankName, a.BankCode, a.BranchId))
                .ToListAsync(ct);
        var accountDict = accountsList.ToDictionary(a => a.Id);

        var branchIds = rawItems.Where(x => x.BranchId.HasValue).Select(x => x.BranchId!.Value)
            .Union(accountsList.Where(a => a.BranchId.HasValue).Select(a => a.BranchId!.Value))
            .Distinct().ToList();
        var branchNames = branchIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await _db.Branches.AsNoTracking().Where(b => branchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Name, ct);

        return rawItems.Select(x => MapSepayItem(x, orderCodes, accountDict, branchNames)).ToList();
    }

    private static SepayTransactionItemDto MapSepayItem(
        RawSepayTxRow x,
        IReadOnlyDictionary<Guid, string> orderCodes,
        IReadOnlyDictionary<Guid, RawAccountMeta> accountDict,
        IReadOnlyDictionary<Guid, string> branchNames)
    {
        accountDict.TryGetValue(x.FinanceAccountId ?? Guid.Empty, out var foundAcc);
        string? accBranchName = null;
        if (foundAcc != null)
        {
            if (!foundAcc.BranchId.HasValue)
                accBranchName = "Toàn cửa hàng";
            else if (branchNames.TryGetValue(foundAcc.BranchId.Value, out var name))
                accBranchName = name;
        }

        var orderCode = x.OrderId.HasValue && orderCodes.TryGetValue(x.OrderId.Value, out var code) ? code : null;
        var orderBranchName = x.BranchId.HasValue && branchNames.TryGetValue(x.BranchId.Value, out var bName) ? bName : null;

        return new SepayTransactionItemDto(
            x.Id, x.OrderId, orderCode, x.BranchId, orderBranchName,
            x.FinanceAccountId, foundAcc?.AccountName, foundAcc?.AccountNumber,
            foundAcc?.AccountHolderName, foundAcc?.BankName, foundAcc?.BankCode,
            foundAcc?.BranchId, accBranchName, x.BankTransactionId,
            NormalizeUtcDateTime(x.TransactionDate), x.AmountIn, x.TransactionContent,
            x.ReferenceNumber, x.Gateway, x.VerifiedBySepayApi);
    }

    private sealed record RawSepayTxRow(
        Guid Id, Guid? OrderId, Guid? BranchId, Guid? FinanceAccountId,
        string BankTransactionId, DateTime TransactionDate, decimal AmountIn,
        string TransactionContent, string? ReferenceNumber, string Gateway, bool VerifiedBySepayApi);

    private sealed record RawAccountMeta(
        Guid Id, string AccountName, string? AccountNumber, string? AccountHolderName,
        string? BankName, string? BankCode, Guid? BranchId);

    public void AddAccount(FinanceAccount account) => _db.FinanceAccounts.Add(account);

    private static DateTime NormalizeUtcDateTime(DateTime value)
    {
        return value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
    }
}
