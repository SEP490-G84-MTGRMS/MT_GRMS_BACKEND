using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

/// <summary>
/// Triển khai EF Core cho Sổ quỹ CashbookEntries và truy vấn trạng thái ca từ ShiftZReports.
/// </summary>
public class CashbookRepository : GenericRepository<CashbookEntry>, ICashbookRepository
{
    private readonly ITenantContext? _tenantContext;

    public CashbookRepository(AppDbContext context, ITenantContext? tenantContext = null) : base(context)
    {
        _tenantContext = tenantContext;
    }

    /// <summary>
    /// Khóa bi quan (row-level lock) trên bản ghi FinanceAccounts khi cập nhật số dư để chống chi âm đồng thời.
    /// </summary>
    public async Task<FinanceAccount?> GetAccountWithLockAsync(Guid accountId, CancellationToken ct = default)
    {
        var wasAlreadyTracked = _context.ChangeTracker.Entries<FinanceAccount>()
            .Any(e => e.Entity.Id == accountId);
        var tenantId = _tenantContext?.CurrentTenantId;
        FinanceAccount? account;

        if (_context.Database.IsSqlServer())
        {
            account = !string.IsNullOrWhiteSpace(tenantId)
                ? await _context.FinanceAccounts
                    .FromSqlInterpolated($"SELECT * FROM FinanceAccounts WITH (UPDLOCK, ROWLOCK) WHERE Id = {accountId} AND TenantId = {tenantId}")
                    .SingleOrDefaultAsync(ct)
                : await _context.FinanceAccounts
                    .FromSqlInterpolated($"SELECT * FROM FinanceAccounts WITH (UPDLOCK, ROWLOCK) WHERE Id = {accountId}")
                    .SingleOrDefaultAsync(ct);
        }
        else if (_context.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
        {
            account = !string.IsNullOrWhiteSpace(tenantId)
                ? await _context.FinanceAccounts
                    .FromSqlInterpolated($"SELECT * FROM \"FinanceAccounts\" WHERE \"Id\" = {accountId} AND \"TenantId\" = {tenantId} FOR UPDATE")
                    .SingleOrDefaultAsync(ct)
                : await _context.FinanceAccounts
                    .FromSqlInterpolated($"SELECT * FROM \"FinanceAccounts\" WHERE \"Id\" = {accountId} FOR UPDATE")
                    .SingleOrDefaultAsync(ct);
        }
        else
        {
            account = await _context.FinanceAccounts.SingleOrDefaultAsync(a => a.Id == accountId, ct);
        }

        if (wasAlreadyTracked && account != null && _context.Entry(account).State != EntityState.Detached)
        {
            await _context.Entry(account).ReloadAsync(ct);
        }

        return account;
    }

    public async Task<FinanceAccount?> GetAccountAsNoTrackingAsync(Guid accountId, CancellationToken ct = default)
    {
        return await _context.FinanceAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == accountId, ct);
    }

    public async Task<IReadOnlyList<FinanceAccount>?> FindAccountsAsNoTrackingAsync(
        Expression<Func<FinanceAccount, bool>> predicate,
        CancellationToken ct = default)
    {
        return await _context.FinanceAccounts
            .AsNoTracking()
            .Where(predicate)
            .ToListAsync(ct);
    }

    /// <summary>
    /// Lấy các ca đang mở, đang chốt hoặc đã đóng nhưng chưa bàn giao của chi nhánh.
    /// Dùng làm căn cứ duy nhất (Single Source of Truth) thay cho cột ActiveShiftId đã bỏ.
    /// </summary>
    public async Task<List<ShiftZReport>> GetBranchShiftsForDrawerCheckAsync(Guid branchId, CancellationToken ct = default)
    {
        return await _context.ShiftZReports
            .Where(s => !s.IsDeleted && s.BranchId == branchId &&
                        (s.Status == ShiftState.Open ||
                         s.Status == ShiftState.Closing ||
                         ((s.Status == ShiftState.Closed || s.Status == ShiftState.ForceClosed) &&
                          s.HandoverStatus != HandoverStatus.CONFIRMED)))
            .OrderByDescending(s => s.OpenedAtUtc)
            .ToListAsync(ct);
    }

    /// <summary>
    /// Ghi thêm bản ghi biến động tiền mặt vào ca khi chủ nạp thêm tiền vào két quầy giữa ca mở.
    /// </summary>
    public async Task AddShiftCashMovementAsync(ShiftCashMovement movement, CancellationToken ct = default)
    {
        await _context.ShiftCashMovements.AddAsync(movement, ct);
    }

    /// <summary>
    /// Đẩy toàn bộ điều kiện lọc, đếm tổng và cắt trang (Skip/Take) xuống SQL trên PostgreSQL,
    /// tránh tải toàn bộ bảng CashbookEntries vào RAM.
    /// </summary>
    public async Task<CashbookEntryPageData?> QueryEntriesPageAsync(
        CashbookEntryPageFilter filter,
        CancellationToken ct = default)
    {
        var query = _context.CashbookEntries
            .AsNoTracking()
            .Include(e => e.Account)
            .AsQueryable();

        if (filter.AccountId.HasValue)
            query = query.Where(e => e.AccountId == filter.AccountId.Value);

        if (filter.BranchId.HasValue)
        {
            var branchId = filter.BranchId.Value;
            query = query.Where(e =>
                e.BranchId == branchId ||
                (!e.BranchId.HasValue && e.Account != null && e.Account.AccountType == FinanceAccountType.Bank && !e.Account.BranchId.HasValue));
        }

        if (filter.FromUtc.HasValue)
            query = query.Where(e => e.OccurredAtUtc >= filter.FromUtc.Value);

        if (filter.ToUtc.HasValue)
            query = query.Where(e => e.OccurredAtUtc < filter.ToUtc.Value);

        if (filter.EntryType.HasValue)
            query = query.Where(e => e.EntryType == filter.EntryType.Value && e.SourceType != CashbookSourceTypes.Adjustment);

        if (!string.IsNullOrEmpty(filter.SourceType))
            query = query.Where(e => e.SourceType == filter.SourceType);

        if (!string.IsNullOrEmpty(filter.Counterparty))
        {
            var party = filter.Counterparty;
            query = query.Where(e => e.CounterpartyName != null && e.CounterpartyName.ToLower().Contains(party));
        }

        if (!string.IsNullOrEmpty(filter.Keyword))
        {
            var kw = filter.Keyword;
            var isGuid = Guid.TryParse(kw, out var searchGuid);
            query = query.Where(e =>
                e.Description.ToLower().Contains(kw) ||
                e.ReferenceCode.ToLower().Contains(kw) ||
                e.EntryCode.ToLower().Contains(kw) ||
                (e.CategoryName != null && e.CategoryName.ToLower().Contains(kw)) ||
                (e.CounterpartyName != null && e.CounterpartyName.ToLower().Contains(kw)) ||
                (isGuid && e.SourceId == searchGuid));
        }

        query = filter.FundType switch
        {
            "TILL" => query.Where(e => e.Account != null && e.Account.AccountType == FinanceAccountType.Till),
            "SAFE" => query.Where(e => e.Account != null && e.Account.AccountType == FinanceAccountType.Safe),
            "BANK" => query.Where(e => e.Account != null && e.Account.AccountType == FinanceAccountType.Bank),
            "CASH" => query.Where(e => e.Account != null &&
                (e.Account.AccountType == FinanceAccountType.Till || e.Account.AccountType == FinanceAccountType.Safe)),
            _ => query
        };

        query = filter.AccountingMode switch
        {
            "INCLUDED" => query.Where(e => e.IsTaxApplicable),
            "EXCLUDED" => query.Where(e => !e.IsTaxApplicable),
            _ => query
        };

        query = filter.Status switch
        {
            "COMPENSATING" => query.Where(e =>
                e.SourceType == CashbookSourceTypes.Compensating ||
                e.SourceType == CashbookSourceTypes.ExpenseReversal),
            "VOIDED" => query.Where(e =>
                e.SourceType != CashbookSourceTypes.Compensating &&
                e.SourceType != CashbookSourceTypes.ExpenseReversal &&
                (_context.CashbookEntries.Any(r =>
                    r.SourceType == CashbookSourceTypes.Compensating &&
                    (r.ReversedEntryId == e.Id || r.SourceId == e.Id)) ||
                 (e.SourceType == CashbookSourceTypes.Expense && e.SourceId.HasValue &&
                  _context.CashbookEntries.Any(r =>
                    r.SourceType == CashbookSourceTypes.ExpenseReversal &&
                    r.SourceId == e.SourceId)))),
            "ACTIVE" => query.Where(e =>
                e.SourceType != CashbookSourceTypes.Compensating &&
                e.SourceType != CashbookSourceTypes.ExpenseReversal &&
                !_context.CashbookEntries.Any(r =>
                    r.SourceType == CashbookSourceTypes.Compensating &&
                    (r.ReversedEntryId == e.Id || r.SourceId == e.Id)) &&
                !(e.SourceType == CashbookSourceTypes.Expense && e.SourceId.HasValue &&
                  _context.CashbookEntries.Any(r =>
                    r.SourceType == CashbookSourceTypes.ExpenseReversal &&
                    r.SourceId == e.SourceId))),
            _ => query
        };

        var totalItems = await query.CountAsync(ct);
        var pageItems = await query
            .OrderByDescending(e => e.OccurredAtUtc)
            .ThenByDescending(e => e.Id)
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(ct);

        // Chỉ kiểm tra trạng thái đã đảo sổ cho đúng các dòng thuộc trang hiện tại (tối đa PageSize dòng)
        var voidedIds = await ResolveVoidedIdsForPageAsync(pageItems, ct);
        return new CashbookEntryPageData(pageItems, totalItems, voidedIds);
    }

    private async Task<HashSet<Guid>> ResolveVoidedIdsForPageAsync(
        IReadOnlyList<CashbookEntry> pageItems,
        CancellationToken ct)
    {
        var voidedIds = new HashSet<Guid>();
        var entryIds = pageItems
            .Where(e => e.SourceType != CashbookSourceTypes.Compensating && e.SourceType != CashbookSourceTypes.ExpenseReversal)
            .Select(e => e.Id)
            .ToArray();

        if (entryIds.Length > 0)
        {
            var reversedList = await _context.CashbookEntries
                .AsNoTracking()
                .Where(r => r.SourceType == CashbookSourceTypes.Compensating &&
                    ((r.ReversedEntryId.HasValue && entryIds.Contains(r.ReversedEntryId.Value)) ||
                     (r.SourceId.HasValue && entryIds.Contains(r.SourceId.Value))))
                .Select(r => r.ReversedEntryId ?? r.SourceId!.Value)
                .ToListAsync(ct);
            foreach (var id in reversedList) voidedIds.Add(id);
        }

        var expenseSourceIds = pageItems
            .Where(e => string.Equals(e.SourceType, CashbookSourceTypes.Expense, StringComparison.OrdinalIgnoreCase) && e.SourceId.HasValue)
            .Select(e => e.SourceId!.Value)
            .Distinct()
            .ToArray();

        if (expenseSourceIds.Length > 0)
        {
            var reversedExpenses = (await _context.CashbookEntries
                .AsNoTracking()
                .Where(r => r.SourceType == CashbookSourceTypes.ExpenseReversal && r.SourceId.HasValue && expenseSourceIds.Contains(r.SourceId.Value))
                .Select(r => r.SourceId!.Value)
                .ToListAsync(ct))
                .ToHashSet();

            foreach (var entry in pageItems.Where(e =>
                e.SourceId.HasValue &&
                reversedExpenses.Contains(e.SourceId.Value) &&
                string.Equals(e.SourceType, CashbookSourceTypes.Expense, StringComparison.OrdinalIgnoreCase)))
            {
                voidedIds.Add(entry.Id);
            }
        }

        return voidedIds;
    }

    /// <summary>
    /// Tra cứu hàng loạt tên người dùng từ bảng Users theo danh sách CreatedBy (Guid) để hiển thị người lập phiếu.
    /// Hỗ trợ cả Users.Id dạng UUID chuẩn lẫn chuỗi định danh (VD: "demo-owner-pro" được băm qua TenantContext.ResolveDeterministicGuid).
    /// Dùng AsNoTracking và truy vấn theo lô (IN ...) để tránh N+1 query khi phân trang Sổ quỹ.
    /// </summary>
    public async Task<Dictionary<Guid, string>> GetUserNamesByIdsAsync(IEnumerable<Guid> userIds, CancellationToken ct = default)
    {
        var distinctIds = userIds.Where(id => id != Guid.Empty).Distinct().ToHashSet();
        if (distinctIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        // Bước 1: Tra trực tiếp theo khóa chính Users.Id cho các tài khoản có Id là UUID chuẩn
        var idStrings = distinctIds.Select(id => id.ToString()).ToList();
        var directUsers = await _context.Users.AsNoTracking()
            .Where(u => idStrings.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.UserName })
            .ToListAsync(ct);

        var result = new Dictionary<Guid, string>();
        foreach (var user in directUsers)
        {
            var resolvedGuid = TenantContext.ResolveDeterministicGuid(user.Id);
            if (resolvedGuid == Guid.Empty || !distinctIds.Contains(resolvedGuid)) continue;
            var displayName = !string.IsNullOrWhiteSpace(user.FullName) ? user.FullName.Trim() : user.UserName.Trim();
            if (!string.IsNullOrEmpty(displayName))
                result[resolvedGuid] = displayName;
        }

        // Bước 2: Nếu còn Guid chưa khớp (tài khoản có Users.Id không phải UUID, VD "demo-owner-pro"),
        // tra gọn danh sách user thuộc tenant hiện tại rồi đối chiếu qua ResolveDeterministicGuid
        if (result.Count < distinctIds.Count && !string.IsNullOrWhiteSpace(_tenantContext?.CurrentTenantId))
        {
            var tenantId = _tenantContext.CurrentTenantId;
            var tenantUserIds = await _context.TenantUsers.AsNoTracking()
                .Where(tu => tu.TenantId == tenantId)
                .Select(tu => tu.UserId)
                .Distinct()
                .ToListAsync(ct);

            if (tenantUserIds.Count > 0)
            {
                var tenantUsers = await _context.Users.AsNoTracking()
                    .Where(u => tenantUserIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.FullName, u.UserName })
                    .ToListAsync(ct);

                foreach (var user in tenantUsers)
                {
                    var resolvedGuid = TenantContext.ResolveDeterministicGuid(user.Id);
                    if (resolvedGuid == Guid.Empty || !distinctIds.Contains(resolvedGuid) || result.ContainsKey(resolvedGuid))
                        continue;
                    var displayName = !string.IsNullOrWhiteSpace(user.FullName) ? user.FullName.Trim() : user.UserName.Trim();
                    if (!string.IsNullOrEmpty(displayName))
                        result[resolvedGuid] = displayName;
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Lấy danh sách bút toán Sổ quỹ đang hiệu lực (chưa bị xóa và chưa bị đảo sổ) theo SourceType và SourceId.
    /// Dùng để đối soát thanh toán thực tế của đơn POS và truy đúng tài khoản đã chi của phiếu nhập hàng.
    /// </summary>
    public async Task<IReadOnlyList<SourceCashbookEntrySummary>> GetActiveEntriesBySourceAsync(
        string sourceType,
        Guid sourceId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourceType) || sourceId == Guid.Empty)
            return Array.Empty<SourceCashbookEntrySummary>();

        var entries = await _context.CashbookEntries
            .AsNoTracking()
            .Where(e => !e.IsDeleted &&
                        e.SourceType == sourceType &&
                        e.SourceId == sourceId &&
                        e.SourceType != CashbookSourceTypes.Compensating &&
                        e.SourceType != CashbookSourceTypes.ExpenseReversal)
            .OrderBy(e => e.OccurredAtUtc)
            .ThenBy(e => e.Id)
            .ToListAsync(ct);

        if (entries.Count == 0)
            return Array.Empty<SourceCashbookEntrySummary>();

        var voidedIds = await ResolveVoidedIdsForPageAsync(entries, ct);
        var activeEntries = entries.Where(e => !voidedIds.Contains(e.Id)).ToList();
        if (activeEntries.Count == 0)
            return Array.Empty<SourceCashbookEntrySummary>();

        var accountIds = activeEntries.Select(e => e.AccountId).Distinct().ToList();
        var accountTypes = await _context.FinanceAccounts
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(a => accountIds.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, a => a.AccountType, ct);

        return activeEntries
            .Where(e => accountTypes.ContainsKey(e.AccountId))
            .Select(e => new SourceCashbookEntrySummary(
                EntryId: e.Id,
                AccountId: e.AccountId,
                AccountType: accountTypes[e.AccountId],
                EntryType: e.EntryType,
                Amount: e.Amount,
                BranchId: e.BranchId))
            .ToList();
    }
}
