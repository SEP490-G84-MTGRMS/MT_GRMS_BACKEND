using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Finance.FinanceAccounts;

/// <summary>
/// Phần truy vấn cho FinanceAccountService: danh sách quỹ, tài khoản VietQR mặc định cho POS và lịch sử đối soát SePay.
/// </summary>
public partial class FinanceAccountService
{
    public async Task<List<FinanceAccountDto>> GetAllAsync(Guid? branchId, CancellationToken ct = default)
    {
        RequireOwner();
        var branches = await _repo.GetBranchNamesAsync(ct);
        var accounts = await _repo.GetAllAsync(branchId, ct);
        var usedIds = await _repo.GetUsedAccountIdsAsync(accounts, ct);

        var activeTillCountByBranch = accounts
            .Where(x => x.BranchId.HasValue && x.AccountType == FinanceAccountType.Till && x.IsActive)
            .GroupBy(x => x.BranchId!.Value)
            .ToDictionary(g => g.Key, g => g.Count());

        return accounts
            .Select(x => FinanceAccountMapper.ToDto(
                x,
                branches,
                usedIds.Contains(x.Id),
                x.BranchId.HasValue && x.AccountType == FinanceAccountType.Till && activeTillCountByBranch.TryGetValue(x.BranchId.Value, out var count)
                    ? count
                    : 1))
            .ToList();
    }

    public Task<SepayTransactionPageDto> GetSepayTransactionsAsync(
        SepayTransactionQuery query,
        CancellationToken ct = default)
    {
        RequireOwner();
        var normalized = new SepayTransactionQuery(
            query.BranchId,
            query.FinanceAccountId,
            string.IsNullOrWhiteSpace(query.Keyword) ? null : query.Keyword.Trim(),
            Math.Max(1, query.Page),
            Math.Clamp(query.PageSize, 1, 100));

        return _repo.GetSepayTransactionsPageAsync(normalized, ct);
    }

    public async Task<VietQrAccountDto> GetVietQrDefaultAsync(
        Guid? effectiveBranchId,
        CancellationToken ct = default)
    {
        if (!effectiveBranchId.HasValue || effectiveBranchId.Value == Guid.Empty)
            throw new NotFoundException("Chi nhánh chưa có tài khoản ngân hàng đang hoạt động để nhận VietQR.");

        var branch = await _repo.GetBranchByIdAsync(effectiveBranchId.Value, asNoTracking: true, ct);
        if (branch == null)
            throw new NotFoundException("Chi nhánh chưa có tài khoản ngân hàng đang hoạt động để nhận VietQR.");

        var account = await _repo.GetActiveBankForBranchAsync(
            branch.CurrentBankFinanceAccountId,
            branch.TenantId,
            branch.Id,
            ct);
        if (account == null)
            throw new NotFoundException("Chi nhánh chưa có tài khoản ngân hàng đang hoạt động để nhận VietQR.");

        var isSepayAuto = await _repo.IsTenantSepayEnabledAsync(branch.TenantId, ct)
            && account.SepayConnectionStatus == SepayConnectionStatus.Connected;

        return new VietQrAccountDto(
            account.Id,
            account.BankCode ?? string.Empty,
            account.BankName ?? string.Empty,
            account.AccountNumber ?? string.Empty,
            account.AccountHolderName ?? string.Empty,
            isSepayAuto,
            isSepayAuto ? "SEPAY_AUTO" : "MANUAL");
    }
}
