using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Finance.FinanceAccounts;

/// <summary>
/// Phần truy vấn cho FinanceAccountService: danh sách quỹ và tài khoản VietQR động mặc định cho POS.
/// </summary>
public partial class FinanceAccountService
{
    /// <summary>Lấy danh sách tất cả tài khoản ngân hàng và két quỹ của gian hàng (kèm trạng thái quyền thao tác).</summary>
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

    /// <summary>Lấy thông tin tài khoản ngân hàng VietQR động đang hoạt động của một chi nhánh (xác nhận thủ công).</summary>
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

        return new VietQrAccountDto(
            account.Id,
            account.BankCode ?? string.Empty,
            account.BankName ?? string.Empty,
            account.AccountNumber ?? string.Empty,
            account.AccountHolderName ?? string.Empty,
            "MANUAL");
    }

    /// <summary>Lấy danh sách tài khoản ngân hàng đang hoạt động (riêng chi nhánh + dùng chung toàn cửa hàng) phục vụ dropdown POS.</summary>
    public async Task<List<VietQrOptionDto>> GetVietQrOptionsAsync(
        Guid? effectiveBranchId,
        CancellationToken ct = default)
    {
        if (!effectiveBranchId.HasValue || effectiveBranchId.Value == Guid.Empty)
            return [];

        var branch = await _repo.GetBranchByIdAsync(effectiveBranchId.Value, asNoTracking: true, ct);
        if (branch == null)
            return [];

        var accounts = await _repo.GetActiveBanksForBranchAsync(branch.TenantId, branch.Id, ct);
        return accounts
            .Select(x => new VietQrOptionDto(
                Id: x.Id,
                AccountName: x.AccountName,
                BankCode: x.BankCode ?? string.Empty,
                BankName: x.BankName ?? string.Empty,
                AccountNumber: x.AccountNumber ?? string.Empty,
                AccountHolderName: x.AccountHolderName ?? string.Empty,
                Scope: x.BranchId.HasValue ? "Branch" : "Shared",
                IsDefaultForVietQr: x.BranchId == branch.Id && (x.IsDefaultForVietQr || branch.CurrentBankFinanceAccountId == x.Id)))
            .ToList();
    }
}
