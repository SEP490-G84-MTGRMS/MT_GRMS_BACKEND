using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Finance.FinanceAccounts;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Infrastructure.Services;

/// <summary>
/// Phần truy vấn cho FinanceAccountService: danh sách tài khoản, VietQR mặc định, lịch sử SePay và kiểm tra phát sinh giao dịch.
/// </summary>
public partial class FinanceAccountService
{
    public async Task<List<FinanceAccountDto>> GetAllAsync(Guid? branchId, CancellationToken ct = default)
    {
        var query = _db.FinanceAccounts.AsNoTracking().Where(x => !x.IsDeleted);
        if (branchId.HasValue)
            query = query.Where(x => x.BranchId == branchId || x.BranchId == null);

        var branches = await GetBranchNamesAsync(ct);
        var accounts = await query.OrderBy(x => x.AccountType).ThenBy(x => x.AccountName).ToListAsync(ct);
        var usedIds = await GetUsedFinanceAccountIdsAsync(accounts, ct);

        return accounts.Select(x => MapAccountDto(x, branches, usedIds.Contains(x.Id))).ToList();
    }

    public async Task<SepayTransactionPageDto> GetSepayTransactionsAsync(
        Guid? branchId,
        Guid? financeAccountId,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = _db.PaymentTransactions.AsNoTracking();
        if (financeAccountId.HasValue && financeAccountId.Value != Guid.Empty)
            query = query.Where(x => x.FinanceAccountId == financeAccountId.Value);
        else if (branchId.HasValue && branchId.Value != Guid.Empty)
            query = query.Where(x => x.BranchId == branchId.Value);

        var totalCount = await query.CountAsync(ct);
        var rawItems = await query.OrderByDescending(x => x.TransactionDate).ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new
            {
                x.Id,
                x.OrderId,
                x.BranchId,
                x.FinanceAccountId,
                x.BankTransactionId,
                x.TransactionDate,
                x.AmountIn,
                x.TransactionContent,
                x.ReferenceNumber,
                x.Gateway,
                x.VerifiedBySepayApi
            })
            .ToListAsync(ct);

        var orderIds = rawItems.Where(x => x.OrderId.HasValue).Select(x => x.OrderId!.Value).Distinct().ToList();
        var orderCodes = await _db.Orders.AsNoTracking()
            .Where(o => orderIds.Contains(o.Id))
            .ToDictionaryAsync(o => o.Id, o => o.OrderCode, ct);

        var accountIds = rawItems.Where(x => x.FinanceAccountId.HasValue).Select(x => x.FinanceAccountId!.Value).Distinct().ToList();
        var accountsList = await _db.FinanceAccounts.AsNoTracking()
            .Where(a => accountIds.Contains(a.Id))
            .Select(a => new { a.Id, a.AccountName, a.AccountNumber, a.AccountHolderName, a.BankName, a.BankCode, a.BranchId })
            .ToListAsync(ct);
        var accountDict = accountsList.ToDictionary(a => a.Id);

        var branchIds = rawItems.Where(x => x.BranchId.HasValue).Select(x => x.BranchId!.Value)
            .Union(accountsList.Where(a => a.BranchId.HasValue).Select(a => a.BranchId!.Value))
            .Distinct()
            .ToList();
        var branchNames = await _db.Branches.AsNoTracking()
            .Where(b => branchIds.Contains(b.Id))
            .ToDictionaryAsync(b => b.Id, b => b.Name, ct);

        var items = rawItems.Select(x =>
        {
            var foundAcc = x.FinanceAccountId.HasValue && accountDict.TryGetValue(x.FinanceAccountId.Value, out var a) ? a : null;
            string? accBranchName = null;
            if (foundAcc != null)
            {
                accBranchName = foundAcc.BranchId.HasValue && branchNames.TryGetValue(foundAcc.BranchId.Value, out var name)
                    ? name
                    : !foundAcc.BranchId.HasValue ? "Toàn hệ thống" : null;
            }

            return new SepayTransactionItemDto(
                x.Id,
                x.OrderId,
                x.OrderId.HasValue && orderCodes.TryGetValue(x.OrderId.Value, out var code) ? code : null,
                x.BranchId,
                x.BranchId.HasValue && branchNames.TryGetValue(x.BranchId.Value, out var orderBranch) ? orderBranch : null,
                x.FinanceAccountId,
                foundAcc?.AccountName,
                foundAcc?.AccountNumber,
                foundAcc?.AccountHolderName,
                foundAcc?.BankName,
                foundAcc?.BankCode,
                foundAcc?.BranchId,
                accBranchName,
                x.BankTransactionId,
                DateTime.SpecifyKind(x.TransactionDate, DateTimeKind.Utc),
                x.AmountIn,
                x.TransactionContent,
                x.ReferenceNumber,
                x.Gateway,
                x.VerifiedBySepayApi);
        }).ToList();

        return new SepayTransactionPageDto(items, totalCount, page, pageSize);
    }

    public async Task<FinanceAccountOpResult<VietQrAccountDto>> GetVietQrDefaultAsync(
        Guid? effectiveBranchId,
        CancellationToken ct = default)
    {
        var branch = effectiveBranchId.HasValue
            ? await _db.Branches.AsNoTracking().FirstOrDefaultAsync(x => x.Id == effectiveBranchId.Value && !x.IsDeleted, ct)
            : null;

        var account = branch?.CurrentBankFinanceAccountId is Guid bankId
            ? await _db.FinanceAccounts.AsNoTracking().FirstOrDefaultAsync(x =>
                x.Id == bankId &&
                x.TenantId == branch.TenantId &&
                x.BranchId == branch.Id &&
                x.AccountType == FinanceAccountType.Bank &&
                x.IsActive &&
                !x.IsDeleted, ct)
            : null;

        if (branch == null || account == null)
        {
            return FinanceAccountOpResult<VietQrAccountDto>.NotFound(
                "VIETQR_ACCOUNT_NOT_CONFIGURED",
                "Chi nhánh chưa có tài khoản ngân hàng đang hoạt động để nhận VietQR.");
        }

        var isSepayAuto = await _db.Tenants.AnyAsync(x => x.Id == branch.TenantId && x.IsSepayEnabled && !x.IsDeleted, ct)
            && string.Equals(account.SepayConnectionStatus, "Connected", StringComparison.OrdinalIgnoreCase);

        var dto = new VietQrAccountDto(
            account.Id,
            account.BankCode ?? string.Empty,
            account.BankName ?? string.Empty,
            account.AccountNumber ?? string.Empty,
            account.AccountHolderName ?? string.Empty,
            isSepayAuto,
            isSepayAuto ? "SEPAY_AUTO" : "MANUAL");

        return FinanceAccountOpResult<VietQrAccountDto>.Ok(dto);
    }

    private Task<Dictionary<Guid, string>> GetBranchNamesAsync(CancellationToken ct) =>
        _db.Branches.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);

    /// <summary>
    /// Kiểm tra từ bảng ShiftZReports xem chi nhánh hoặc két quầy có ca POS đang mở hay đang chốt kiểm đếm không.
    /// </summary>
    private Task<bool> HasOpenShiftOnBranchAsync(Guid branchId, Guid? tillId, CancellationToken ct) =>
        _db.ShiftZReports.AsNoTracking().AnyAsync(s =>
            !s.IsDeleted &&
            (s.Status == ShiftState.Open || s.Status == ShiftState.Closing) &&
            (s.BranchId == branchId || (tillId.HasValue && s.TillId == tillId.Value)), ct);

    private async Task<bool> HasTransactionsAsync(FinanceAccount account, CancellationToken ct)
    {
        var used = await GetUsedFinanceAccountIdsAsync(new[] { account }, ct);
        return used.Contains(account.Id);
    }

    private async Task<HashSet<Guid>> GetUsedFinanceAccountIdsAsync(
        IReadOnlyList<FinanceAccount> accounts,
        CancellationToken ct)
    {
        var used = new HashSet<Guid>();
        if (accounts.Count == 0) return used;

        foreach (var account in accounts.Where(a => a.CurrentBalance != 0m))
            used.Add(account.Id);

        var ids = accounts.Select(a => a.Id).ToList();

        // Gom 1 truy vấn ShiftZReports duy nhất để kiểm tra cả ca đang mở lẫn lịch sử két quầy/két nhận bàn giao
        var shiftRecords = await _db.ShiftZReports.AsNoTracking()
            .Where(s =>
                (!s.IsDeleted && (s.Status == ShiftState.Open || s.Status == ShiftState.Closing)) ||
                ids.Contains(s.TillId) ||
                (s.DestinationFundId.HasValue && ids.Contains(s.DestinationFundId.Value)))
            .Select(s => new { s.IsDeleted, s.Status, s.BranchId, s.TillId, s.DestinationFundId })
            .ToListAsync(ct);

        var openShifts = shiftRecords.Where(s => !s.IsDeleted && s.Status is ShiftState.Open or ShiftState.Closing).ToList();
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

        var cashbookIds = await _db.CashbookEntries.AsNoTracking()
            .Where(e => ids.Contains(e.AccountId))
            .Select(e => e.AccountId)
            .Distinct()
            .ToListAsync(ct);
        foreach (var id in cashbookIds) used.Add(id);

        var paymentTxIds = await _db.PaymentTransactions.AsNoTracking()
            .Where(tx => tx.FinanceAccountId.HasValue && ids.Contains(tx.FinanceAccountId.Value))
            .Select(tx => tx.FinanceAccountId!.Value)
            .Distinct()
            .ToListAsync(ct);
        foreach (var id in paymentTxIds) used.Add(id);

        var orderIds = await _db.Orders.AsNoTracking()
            .Where(o => o.FinanceAccountId.HasValue && ids.Contains(o.FinanceAccountId.Value))
            .Select(o => o.FinanceAccountId!.Value)
            .Distinct()
            .ToListAsync(ct);
        foreach (var id in orderIds) used.Add(id);

        return used;
    }

    private static FinanceAccountDto MapAccountDto(
        FinanceAccount x,
        IReadOnlyDictionary<Guid, string> branches,
        bool hasTransactions = false) => new(
        x.Id,
        x.BranchId,
        x.BranchId.HasValue && branches.TryGetValue(x.BranchId.Value, out var name) ? name : "Toàn hệ thống",
        x.AccountName,
        x.AccountType.ToString(),
        x.BankCode,
        x.BankName,
        MaskAccountNumber(x.AccountNumber),
        x.AccountHolderName,
        x.CurrentBalance,
        x.IsActive,
        x.IsDefaultForVietQr,
        x.SepayConnectionStatus,
        x.SepayLastVerifiedAtUtc,
        x.SepayLastError,
        x.AccountNumber,
        hasTransactions,
        !hasTransactions,
        !hasTransactions);

    private static string? MaskAccountNumber(string? value) =>
        string.IsNullOrWhiteSpace(value) ? value : value.Length <= 4 ? value : $"**** {value[^4..]}";
}
