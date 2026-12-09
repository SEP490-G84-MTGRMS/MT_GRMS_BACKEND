using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Cashbook;

/// <summary>
/// Phần 4 của CashbookService: Truy vấn sổ quỹ phân trang và lọc theo quỹ, cờ thuế, trạng thái.
/// </summary>
public partial class CashbookService
{
    public async Task<List<CashbookEntryResponse>> GetEntriesAsync(
        Guid? accountId,
        Guid? branchId,
        DateTime? fromDate,
        DateTime? toDate,
        int page = 1,
        int pageSize = 50,
        CashbookEntryType? entryType = null,
        string? sourceType = null,
        string? keyword = null,
        CancellationToken ct = default)
        => (await GetEntriesPageAsync(
            new CashbookEntryQuery(accountId, branchId, fromDate, toDate, entryType, sourceType, keyword, page, pageSize),
            ct)).Items.ToList();

    /// <summary>
    /// Lấy danh sách phiếu Sổ quỹ có phân trang (đẩy toàn bộ lọc + Count + Skip/Take xuống SQL khi chạy trên DB thật).
    /// </summary>
    public async Task<PagedResult<CashbookEntryResponse>> GetEntriesPageAsync(
        CashbookEntryQuery query,
        CancellationToken ct = default)
    {
        // Bước 1: Kiểm tra quyền Chủ, chuẩn hóa & xác thực tham số lọc (cấm fallback im lặng khi truyền sai giá trị)
        RequireOwner();
        if (query.EntryType.HasValue && !Enum.IsDefined(typeof(CashbookEntryType), query.EntryType.Value))
            throw new BusinessException("INVALID_FILTER", "Loại phiếu lọc không hợp lệ.");
        var (fromUtc, toUtc) = ResolveDateRangeUtc(query.FromDate, query.ToDate);
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 500);
        var normalizedFund = NormalizeFilterValue(query.FundType, ["TILL", "SAFE", "BANK", "CASH"], "Loại quỹ lọc không hợp lệ.");
        var normalizedTaxMode = NormalizeFilterValue(query.AccountingMode, ["INCLUDED", "EXCLUDED"], "Trạng thái phân loại thuế không hợp lệ.");
        var normalizedStatus = NormalizeFilterValue(query.Status, ["ACTIVE", "VOIDED", "COMPENSATING"], "Trạng thái phiếu lọc không hợp lệ.");
        var kw = query.Keyword?.Trim().ToLowerInvariant();
        var party = query.Counterparty?.Trim().ToLowerInvariant();

        // Bước 2: Ưu tiên truy vấn phân trang trực tiếp tại SQL (không tải cả bảng vào RAM)
        var sqlFilter = new CashbookEntryPageFilter(
            query.AccountId,
            query.BranchId,
            fromUtc,
            toUtc,
            query.EntryType,
            string.IsNullOrWhiteSpace(query.SourceType) ? null : query.SourceType.Trim(),
            string.IsNullOrEmpty(kw) ? null : kw,
            string.IsNullOrEmpty(party) ? null : party,
            normalizedFund,
            normalizedTaxMode,
            normalizedStatus,
            page,
            pageSize);

        var sqlPage = await _cashbookRepo.QueryEntriesPageAsync(sqlFilter, ct);
        IReadOnlyList<CashbookEntry> pageEntities;
        int totalItems;
        HashSet<Guid> voidedIds;
        Dictionary<Guid, FinanceAccount>? accountMap = null;

        if (sqlPage != null)
        {
            pageEntities = sqlPage.Items;
            totalItems = sqlPage.TotalItems;
            voidedIds = sqlPage.VoidedIds;
        }
        else
        {
            // Nhánh tương thích cho fake repository trong unit test (không có EF Core IQueryable provider)
            var allAccounts = await _accountRepo.GetAllAsync(ct);
            accountMap = allAccounts.ToDictionary(a => a.Id);
            var unallocatedBankIds = allAccounts
                .Where(a => a.AccountType == FinanceAccountType.Bank && !a.BranchId.HasValue)
                .Select(a => a.Id)
                .ToHashSet();
            var isGuid = Guid.TryParse(kw, out var searchGuid);

            var entries = await _cashbookRepo.FindAsync(e =>
                (!query.AccountId.HasValue || e.AccountId == query.AccountId.Value) &&
                (!query.BranchId.HasValue || e.BranchId == query.BranchId.Value || (!e.BranchId.HasValue && unallocatedBankIds.Contains(e.AccountId))) &&
                (!fromUtc.HasValue || e.OccurredAtUtc >= fromUtc.Value) &&
                (!toUtc.HasValue || e.OccurredAtUtc < toUtc.Value) &&
                (!query.EntryType.HasValue || (e.EntryType == query.EntryType.Value && e.SourceType != CashbookSourceTypes.Adjustment)) &&
                (string.IsNullOrEmpty(sqlFilter.SourceType) || e.SourceType == sqlFilter.SourceType) &&
                (string.IsNullOrEmpty(party) || (e.CounterpartyName != null && e.CounterpartyName.ToLower().Contains(party))) &&
                (string.IsNullOrEmpty(kw) ||
                 e.Description.ToLower().Contains(kw) ||
                 e.ReferenceCode.ToLower().Contains(kw) ||
                 e.EntryCode.ToLower().Contains(kw) ||
                 (e.CategoryName != null && e.CategoryName.ToLower().Contains(kw)) ||
                 (e.CounterpartyName != null && e.CounterpartyName.ToLower().Contains(kw)) ||
                 (isGuid && e.SourceId == searchGuid)),
                ct);

            voidedIds = await ResolveVoidedEntryIdsAsync(entries, ct);
            var filtered = entries
                .Where(e => string.IsNullOrEmpty(normalizedFund) ||
                    (accountMap.TryGetValue(e.AccountId, out var acc) && MatchesFundScope(acc.AccountType, normalizedFund)))
                .Where(e => MatchesAccountingMode(e.IsTaxApplicable, normalizedTaxMode))
                .Where(e => MatchesEntryStatus(e, normalizedStatus, voidedIds))
                .ToList();

            totalItems = filtered.Count;
            pageEntities = filtered
                .OrderByDescending(e => e.OccurredAtUtc)
                .ThenByDescending(e => e.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToList();
        }

        // Bước 3: Batch query bảng Users 1 lần duy nhất cho đúng trang hiện tại (tránh N+1) rồi map DTO bằng Riok.Mapperly
        var creatorIds = pageEntities
            .Where(e => e.CreatedBy.HasValue && e.CreatedBy.Value != Guid.Empty)
            .Select(e => e.CreatedBy!.Value);
        var userNameMap = await _cashbookRepo.GetUserNamesByIdsAsync(creatorIds, ct);

        return new PagedResult<CashbookEntryResponse>
        {
            Items = pageEntities
                .Select(e =>
                {
                    FinanceAccount? acc = e.Account;
                    if (acc == null && accountMap != null)
                        accountMap.TryGetValue(e.AccountId, out acc);
                    var creatorName = ResolveCreatorDisplayName(e, userNameMap);
                    return CashbookMapper.ToEntryResponse(e, acc, creatorName, isVoided: voidedIds.Contains(e.Id));
                })
                .ToList(),
            Page = page,
            PageSize = pageSize,
            TotalItems = totalItems
        };
    }

    // =========================================================================
    // HÀM BỔ TRỢ LỌC & QUY ĐỔI MÚI GIỜ
    // =========================================================================

    private static string? NormalizeFilterValue(string? raw, string[] allowedValues, string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var normalized = raw.Trim().ToUpperInvariant();
        if (normalized == "ALL") return null;
        if (!allowedValues.Contains(normalized, StringComparer.Ordinal))
            throw new BusinessException("INVALID_FILTER", errorMessage);
        return normalized;
    }

    private static readonly TimeSpan VietnamUtcOffset = TimeSpan.FromHours(7);

    private static (DateTime? FromUtc, DateTime? ToExclusiveUtc) ResolveDateRangeUtc(DateTime? fromDate, DateTime? toDate)
    {
        DateTime? fromUtc = null;
        if (fromDate.HasValue)
        {
            var rawFrom = fromDate.Value;
            fromUtc = rawFrom.Kind switch
            {
                DateTimeKind.Utc => rawFrom,
                DateTimeKind.Local => rawFrom.ToUniversalTime(),
                _ => new DateTimeOffset(rawFrom, VietnamUtcOffset).UtcDateTime
            };
        }

        DateTime? toExclusiveUtc = null;
        if (toDate.HasValue)
        {
            var rawTo = toDate.Value;
            if (rawTo.Kind == DateTimeKind.Unspecified)
            {
                toExclusiveUtc = rawTo.TimeOfDay == TimeSpan.Zero
                    ? new DateTimeOffset(rawTo.Date.AddDays(1), VietnamUtcOffset).UtcDateTime
                    : new DateTimeOffset(rawTo, VietnamUtcOffset).UtcDateTime.AddTicks(10);
            }
            else
            {
                var utcVal = rawTo.Kind == DateTimeKind.Utc ? rawTo : rawTo.ToUniversalTime();
                var vnVal = utcVal + VietnamUtcOffset;
                toExclusiveUtc = (vnVal.TimeOfDay == TimeSpan.Zero || rawTo.TimeOfDay == TimeSpan.Zero)
                    ? utcVal.AddDays(1)
                    : utcVal.AddTicks(10);
            }
        }

        if (fromUtc.HasValue && toExclusiveUtc.HasValue && fromUtc.Value >= toExclusiveUtc.Value)
            throw new BusinessException("INVALID_DATE_RANGE", "Ngày bắt đầu không được sau ngày kết thúc.");

        return (fromUtc, toExclusiveUtc);
    }

    private async Task<HashSet<Guid>> ResolveVoidedEntryIdsAsync(IReadOnlyList<CashbookEntry> entries, CancellationToken ct)
    {
        var entryIds = entries
            .Where(e => !CashbookSourceTypes.IsReversal(e.SourceType))
            .Select(e => e.Id)
            .ToArray();
        var voidedIds = entryIds.Length > 0
            ? (await _cashbookRepo.FindAsync(e =>
                (e.SourceType == CashbookSourceTypes.Compensating ||
                 e.SourceType == CashbookSourceTypes.Reversal ||
                 e.SourceType == CashbookSourceTypes.ExpenseReversal) &&
                ((e.SourceId.HasValue && entryIds.Contains(e.SourceId.Value)) ||
                 (e.ReversedEntryId.HasValue && entryIds.Contains(e.ReversedEntryId.Value))), ct))
                .Select(e => e.ReversedEntryId ?? e.SourceId!.Value)
                .ToHashSet()
            : new HashSet<Guid>();

        var expenseSourceIds = entries
            .Where(e => string.Equals(e.SourceType, CashbookSourceTypes.Expense, StringComparison.OrdinalIgnoreCase) && e.SourceId.HasValue)
            .Select(e => e.SourceId!.Value)
            .Distinct()
            .ToArray();
        if (expenseSourceIds.Length > 0)
        {
            var reversedExpenseIds = (await _cashbookRepo.FindAsync(
                e => e.SourceType == CashbookSourceTypes.ExpenseReversal && e.SourceId.HasValue && expenseSourceIds.Contains(e.SourceId.Value), ct))
                .Select(e => e.SourceId!.Value)
                .ToHashSet();
            foreach (var entry in entries.Where(e => e.SourceId.HasValue && reversedExpenseIds.Contains(e.SourceId.Value) &&
                                                     string.Equals(e.SourceType, CashbookSourceTypes.Expense, StringComparison.OrdinalIgnoreCase)))
            {
                voidedIds.Add(entry.Id);
            }
        }
        return voidedIds;
    }

    private static bool MatchesFundScope(FinanceAccountType type, string? fundType) => fundType switch
    {
        "TILL" => type == FinanceAccountType.Till,
        "SAFE" => type == FinanceAccountType.Safe,
        "BANK" => type == FinanceAccountType.Bank,
        "CASH" => type is FinanceAccountType.Till or FinanceAccountType.Safe,
        _ => true
    };

    private static bool MatchesAccountingMode(bool isTaxApplicable, string? mode) => mode switch
    {
        "INCLUDED" => isTaxApplicable,
        "EXCLUDED" => !isTaxApplicable,
        _ => true
    };

    private static bool MatchesEntryStatus(CashbookEntry e, string? status, HashSet<Guid> voidedIds) => status switch
    {
        "VOIDED" => voidedIds.Contains(e.Id),
        "COMPENSATING" => e.SourceType is CashbookSourceTypes.Compensating or CashbookSourceTypes.ExpenseReversal,
        "ACTIVE" => e.SourceType is not (CashbookSourceTypes.Compensating or CashbookSourceTypes.ExpenseReversal) && !voidedIds.Contains(e.Id),
        _ => true
    };
}
