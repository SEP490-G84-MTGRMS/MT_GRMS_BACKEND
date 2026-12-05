using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Cashbook;

/// <summary>
/// Phần 4 của CashbookService: Truy vấn sổ quỹ phân trang, lọc theo quỹ/thuế/trạng thái và tính 4 KPI đầu kỳ - thu - chi - tồn cuối kỳ.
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
        => (await GetEntriesPageAsync(accountId, branchId, fromDate, toDate, page, pageSize, entryType, sourceType, keyword, null, null, null, null, ct)).Items.ToList();

    public Task<PagedResult<CashbookEntryResponse>> GetEntriesPageAsync(
        Guid? accountId,
        Guid? branchId,
        DateTime? fromDate,
        DateTime? toDate,
        int page = 1,
        int pageSize = 50,
        CashbookEntryType? entryType = null,
        string? sourceType = null,
        string? keyword = null,
        string? status = null,
        string? counterparty = null,
        CancellationToken ct = default)
        => GetEntriesPageAsync(accountId, branchId, fromDate, toDate, page, pageSize, entryType, sourceType, keyword, status, counterparty, null, null, ct);

    /// <summary>
    /// Lấy danh sách phiếu Sổ quỹ có phân trang, hỗ trợ lọc theo tab quỹ (TILL/SAFE/BANK/CASH) và cờ tính thuế (INCLUDED/EXCLUDED).
    /// </summary>
    public async Task<PagedResult<CashbookEntryResponse>> GetEntriesPageAsync(
        Guid? accountId,
        Guid? branchId,
        DateTime? fromDate,
        DateTime? toDate,
        int page,
        int pageSize,
        CashbookEntryType? entryType,
        string? sourceType,
        string? keyword,
        string? status,
        string? counterparty,
        string? fundType,
        string? accountingMode,
        CancellationToken ct = default)
    {
        // Bước 1: Kiểm tra quyền Chủ, quy đổi khoảng ngày lọc sang UTC (+07:00 -> UTC) và tải map tài khoản quỹ
        RequireOwner();
        var (fromUtc, toUtc) = ResolveDateRangeUtc(fromDate, toDate);

        var allAccounts = await _accountRepo.GetAllAsync(ct);
        var accountMap = allAccounts.ToDictionary(a => a.Id);
        // Tài khoản ngân hàng chưa gắn chi nhánh (BranchId == null) được dùng chung khi xem bất kỳ chi nhánh nào
        var unallocatedBankIds = allAccounts
            .Where(a => a.AccountType == FinanceAccountType.Bank && !a.BranchId.HasValue)
            .Select(a => a.Id)
            .ToHashSet();

        // Bước 2: Chuẩn hóa từ khóa tìm kiếm rồi truy vấn trực tiếp bảng CashbookEntries
        var kw = keyword?.Trim().ToLowerInvariant();
        var party = counterparty?.Trim().ToLowerInvariant();
        var isGuid = Guid.TryParse(kw, out var searchGuid);

        var entries = await _cashbookRepo.FindAsync(e =>
            (!accountId.HasValue || e.AccountId == accountId.Value) &&
            (!branchId.HasValue || e.BranchId == branchId.Value || unallocatedBankIds.Contains(e.AccountId)) &&
            (!fromUtc.HasValue || e.OccurredAtUtc >= fromUtc.Value) &&
            (!toUtc.HasValue || e.OccurredAtUtc <= toUtc.Value) &&
            (!entryType.HasValue || (e.EntryType == entryType.Value && e.SourceType != CashbookSourceTypes.Adjustment)) &&
            (string.IsNullOrEmpty(sourceType) || e.SourceType == sourceType) &&
            (string.IsNullOrEmpty(party) ||
             (e.CounterpartyName ?? (e.ReferenceCode == "" ? e.SourceType : e.ReferenceCode)).ToLower().Contains(party)) &&
            (string.IsNullOrEmpty(kw) ||
             e.Description.ToLower().Contains(kw) ||
             e.ReferenceCode.ToLower().Contains(kw) ||
             e.EntryCode.ToLower().Contains(kw) ||
             (e.CategoryName != null && e.CategoryName.ToLower().Contains(kw)) ||
             (e.CounterpartyName != null && e.CounterpartyName.ToLower().Contains(kw)) ||
             (isGuid && e.SourceId == searchGuid)),
            ct);

        // Bước 3: Tìm tập phiếu đã bị gạch bỏ (voidedIds) rồi lọc theo Tab quỹ, chế độ thuế và trạng thái phiếu
        var voidedIds = await ResolveVoidedEntryIdsAsync(entries, ct);
        var normalizedFund = fundType?.Trim().ToUpperInvariant();
        var normalizedTaxMode = accountingMode?.Trim().ToUpperInvariant();
        var normalizedStatus = status?.Trim().ToUpperInvariant();

        var filtered = entries
            .Where(e => MatchesFundScope(
                accountMap.TryGetValue(e.AccountId, out var acc) ? acc.AccountType : FinanceAccountType.Safe,
                normalizedFund))
            .Where(e => MatchesAccountingMode(e.IsTaxApplicable, normalizedTaxMode))
            .Where(e => MatchesEntryStatus(e, normalizedStatus, voidedIds))
            .ToList();

        // Bước 4: Sắp xếp mới nhất trước và cắt trang (Skip/Take)
        var pageEntities = filtered
            .OrderByDescending(e => e.OccurredAtUtc)
            .ThenByDescending(e => e.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToList();

        // Bước 5: Batch query bảng Users 1 lần duy nhất (tránh N+1) cho danh sách CreatedBy của trang hiện tại rồi map DTO
        var creatorIds = pageEntities
            .Where(e => e.CreatedBy.HasValue && e.CreatedBy.Value != Guid.Empty)
            .Select(e => e.CreatedBy!.Value);
        var userNameMap = await _cashbookRepo.GetUserNamesByIdsAsync(creatorIds, ct);

        return new PagedResult<CashbookEntryResponse>
        {
            Items = pageEntities
                .Select(e =>
                {
                    accountMap.TryGetValue(e.AccountId, out var acc);
                    var creatorName = ResolveCreatorDisplayName(e, userNameMap);
                    return MapEntryResponse(e, acc, creatorName) with { IsVoided = voidedIds.Contains(e.Id) };
                })
                .ToList(),
            Page = page,
            PageSize = pageSize,
            TotalItems = filtered.Count
        };
    }

    public Task<CashbookSummaryResponse> GetSummaryAsync(Guid? branchId = null, CancellationToken ct = default) =>
        GetSummaryAsync(branchId, null, null, null, ct);

    /// <summary>
    /// Tính 4 chỉ số KPI Sổ quỹ (Đầu kỳ, Tổng thu, Tổng chi, Tồn cuối kỳ) và số dư hiện tại của 3 nhóm quỹ.
    /// Khi 2 vế chuyển tiền nội bộ (cùng OperationId hoặc Receipt.SourceId == Payment.Id) đều nằm trong phạm vi đang xem,
    /// cả 2 vế được tự động đối trừ để Tổng thu/Tổng chi chỉ phản ánh tiền thực vào/ra phạm vi đó.
    /// </summary>
    public async Task<CashbookSummaryResponse> GetSummaryAsync(
        Guid? branchId,
        string? fundType,
        DateTime? fromDate,
        DateTime? toDate,
        CancellationToken ct = default)
    {
        // Bước 1: Quy đổi khoảng ngày UTC và lấy các tài khoản quỹ thuộc chi nhánh + tab quỹ đang xem
        RequireOwner();
        var (fromUtc, toUtc) = ResolveDateRangeUtc(fromDate, toDate);
        var accounts = await GetAccountsAsync(branchId, ct);
        var normalizedFund = fundType?.Trim().ToUpperInvariant();

        var scopedAccounts = accounts.Where(a => MatchesFundScope(a, normalizedFund)).ToList();
        var scopedAccountIds = scopedAccounts.Select(a => a.Id).ToHashSet();

        var entries = await _cashbookRepo.FindAsync(
            e => scopedAccountIds.Contains(e.AccountId),
            ct);

        // Bước 2: Tính số dư hiện tại của 3 loại quỹ (hiển thị trên thẻ quỹ) và tổng số dư phạm vi đang xem
        decimal totalCashInDrawers = accounts.Where(a => a.AccountType == "CASH" && !a.IsSafeDeposit).Sum(a => a.CurrentBalance);
        decimal totalSafeDepositBalance = accounts.Where(a => a.IsSafeDeposit).Sum(a => a.CurrentBalance);
        decimal totalBankDeposits = accounts.Where(a => a.AccountType == "BANK").Sum(a => a.CurrentBalance);
        decimal currentClosing = scopedAccounts.Sum(a => a.CurrentBalance);

        // Bước 3: Lùi từ số dư hiện tại về cuối kỳ toUtc (nếu đang xem kỳ quá khứ): Closing = Current - Biến động sau toUtc
        decimal afterPeriodNet = toUtc.HasValue
            ? entries.Where(e => e.OccurredAtUtc > toUtc.Value)
                .Sum(e => e.EntryType == CashbookEntryType.Receipt ? e.Amount : -e.Amount)
            : 0m;

        // Bước 4: Trong các bút toán thuộc kỳ [fromUtc, toUtc], đối trừ cặp chuyển quỹ nội bộ cùng phạm vi
        // rồi tính Tổng thu, Tổng chi và suy ra Tồn đầu kỳ theo công thức kế toán: Opening = Closing - Receipts + Payments
        var periodEntries = entries.Where(e =>
            (!fromUtc.HasValue || e.OccurredAtUtc >= fromUtc.Value) &&
            (!toUtc.HasValue || e.OccurredAtUtc <= toUtc.Value)).ToList();

        var pairedInternalIds = FindPairedInternalTransferIds(periodEntries);
        var externalEntries = periodEntries.Where(e => !pairedInternalIds.Contains(e.Id)).ToList();

        decimal totalReceipts = externalEntries.Where(e => e.EntryType == CashbookEntryType.Receipt).Sum(e => e.Amount);
        decimal totalPayments = externalEntries.Where(e => e.EntryType == CashbookEntryType.Payment).Sum(e => e.Amount);
        decimal totalClosingBalance = currentClosing - afterPeriodNet;
        decimal totalOpeningBalance = totalClosingBalance - totalReceipts + totalPayments;

        return new CashbookSummaryResponse(
            totalOpeningBalance,
            totalReceipts,
            totalPayments,
            totalClosingBalance,
            totalCashInDrawers,
            totalBankDeposits,
            totalSafeDepositBalance);
    }

    // =========================================================================
    // HÀM BỔ TRỢ LỌC & ĐỐI TRỪ CHUYỂN QUỸ NỘI BỘ
    // =========================================================================

    private static (DateTime? FromUtc, DateTime? ToUtc) ResolveDateRangeUtc(DateTime? fromDate, DateTime? toDate)
    {
        DateTime? fromUtc = fromDate.HasValue
            ? (fromDate.Value.Kind == DateTimeKind.Utc
                ? fromDate.Value
                : fromDate.Value.Kind == DateTimeKind.Local
                    ? fromDate.Value.ToUniversalTime()
                    : DateTime.SpecifyKind(fromDate.Value.AddHours(-7), DateTimeKind.Utc))
            : null;

        DateTime? toUtc = null;
        if (toDate.HasValue)
        {
            var rawTo = toDate.Value;
            if (rawTo.Kind == DateTimeKind.Utc)
            {
                toUtc = rawTo.TimeOfDay == TimeSpan.Zero ? rawTo.AddDays(1).AddTicks(-1) : rawTo;
            }
            else if (rawTo.Kind == DateTimeKind.Local)
            {
                var utcVal = rawTo.ToUniversalTime();
                toUtc = rawTo.TimeOfDay == TimeSpan.Zero ? utcVal.AddDays(1).AddTicks(-1) : utcVal;
            }
            else
            {
                var effectiveVn = rawTo.TimeOfDay == TimeSpan.Zero ? rawTo.Date.AddDays(1).AddTicks(-1) : rawTo;
                toUtc = DateTime.SpecifyKind(effectiveVn.AddHours(-7), DateTimeKind.Utc);
            }
        }

        if (fromUtc.HasValue && toUtc.HasValue && fromUtc.Value > toUtc.Value)
            throw new BusinessException("INVALID_DATE_RANGE", "Ngày bắt đầu không được sau ngày kết thúc.");

        return (fromUtc, toUtc);
    }

    private async Task<HashSet<Guid>> ResolveVoidedEntryIdsAsync(IReadOnlyList<CashbookEntry> entries, CancellationToken ct)
    {
        var entryIds = entries
            .Where(e => e.SourceType != CashbookSourceTypes.Compensating && e.SourceType != CashbookSourceTypes.ExpenseReversal)
            .Select(e => e.Id)
            .ToArray();
        var voidedIds = entryIds.Length > 0
            ? (await _cashbookRepo.FindAsync(e => e.SourceType == CashbookSourceTypes.Compensating &&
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

    private static HashSet<Guid> FindPairedInternalTransferIds(IReadOnlyList<CashbookEntry> periodEntries)
    {
        var pairedIds = new HashSet<Guid>();
        var internalEntries = periodEntries.Where(e => CashbookSourceTypes.IsInternalTransfer(e.SourceType)).ToList();

        // 1. Đối trừ theo OperationId mới (chuẩn 2 vế cùng OperationId)
        foreach (var group in internalEntries.Where(e => e.OperationId.HasValue).GroupBy(e => e.OperationId!.Value))
        {
            var items = group.ToList();
            if (items.Count == 2 && items[0].AccountId != items[1].AccountId &&
                items[0].EntryType != items[1].EntryType && items[0].Amount == items[1].Amount)
            {
                pairedIds.Add(items[0].Id);
                pairedIds.Add(items[1].Id);
            }
        }

        // 2. Fallback đối trừ theo SourceId cho các bản ghi INTERNAL_TRANSFER cũ
        var byId = internalEntries.ToDictionary(e => e.Id);
        foreach (var entry in internalEntries.Where(e => !pairedIds.Contains(e.Id) && e.SourceId.HasValue))
        {
            if (byId.TryGetValue(entry.SourceId!.Value, out var other) &&
                entry.AccountId != other.AccountId &&
                entry.EntryType != other.EntryType &&
                entry.Amount == other.Amount)
            {
                pairedIds.Add(entry.Id);
                pairedIds.Add(other.Id);
            }
        }

        return pairedIds;
    }

    private static bool MatchesFundScope(FinanceAccountType type, string? fundType) => fundType switch
    {
        "TILL" => type == FinanceAccountType.Till,
        "SAFE" => type == FinanceAccountType.Safe,
        "BANK" => type == FinanceAccountType.Bank,
        "CASH" => type is FinanceAccountType.Till or FinanceAccountType.Safe,
        _ => true
    };

    private static bool MatchesFundScope(CashAccountResponse account, string? fundType) => fundType switch
    {
        "TILL" => account.AccountType == "CASH" && !account.IsSafeDeposit,
        "SAFE" => account.AccountType == "CASH" && account.IsSafeDeposit,
        "BANK" => account.AccountType == "BANK",
        "CASH" => account.AccountType == "CASH",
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
