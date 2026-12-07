using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Finance.FinanceAccounts;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Services;

/// <summary>
/// Dịch vụ quản lý Tài khoản ngân hàng (VietQR / SePay) và hai Két vật lý (Till / Safe) theo chi nhánh.
/// </summary>
public partial class FinanceAccountService : IFinanceAccountService
{
    private readonly AppDbContext _db;
    private readonly ISepayGateway _sepayGateway;
    private readonly ITenantContext? _tenantContext;

    public FinanceAccountService(
        AppDbContext db,
        ISepayGateway sepayGateway,
        ITenantContext? tenantContext = null)
    {
        _db = db;
        _sepayGateway = sepayGateway;
        _tenantContext = tenantContext;
    }

    public async Task<FinanceAccountOpResult<FinanceAccountDto>> CreateAsync(
        SaveFinanceAccountRequest request,
        CancellationToken ct = default)
    {
        RequireOwner();
        var validation = await ValidateRequestAsync(request, null, ct);
        if (validation != null)
            return FinanceAccountOpResult<FinanceAccountDto>.BadRequest("FINANCE_ACCOUNT_INVALID", validation);

        var account = new FinanceAccount { IsActive = request.IsActive };
        ApplyRequestToEntity(account, request);

        // Tài khoản ngân hàng hỗ trợ 2 chế độ:
        // - VietQR thủ công (IsActive = true, NotConfigured): dùng ngay không cần SePay.
        // - Chờ kết nối SePay (IsActive = false, NotConfigured): kích hoạt sau khi xác minh token.
        if (account.AccountType == FinanceAccountType.Bank)
        {
            account.IsActive = request.IsActive;
            account.SepayConnectionStatus = SepayConnectionStatus.NotConfigured;
            if (account.IsActive) account.IsDefaultForVietQr = true;
        }

        var isActivatingCashFund = account.IsActive
            && account.AccountType is FinanceAccountType.Safe or FinanceAccountType.Till
            && account.BranchId.HasValue;

        var isActivatingBank = account.IsActive
            && account.AccountType == FinanceAccountType.Bank
            && account.BranchId.HasValue;

        if (isActivatingCashFund && await HasOpenShiftOnBranchAsync(account.BranchId!.Value, null, ct))
        {
            return FinanceAccountOpResult<FinanceAccountDto>.Conflict(
                "FINANCE_ACCOUNT_SHIFT_OPEN",
                "Không thể tạo hoặc kích hoạt két mới vì két hiện tại của chi nhánh đang có ca POS mở.");
        }

        if (isActivatingCashFund)
        {
            await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
            await DeactivateOtherCashFundsAsync(account.Id, account.BranchId!.Value, account.AccountType, ct);
            await _db.SaveChangesAsync(ct);
            _db.FinanceAccounts.Add(account);
            await _db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);
        }
        else if (isActivatingBank)
        {
            await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
            await DeactivateOtherBankAccountsAsync(account.Id, account.BranchId!.Value, ct);
            _db.FinanceAccounts.Add(account);
            await _db.SaveChangesAsync(ct);

            var branch = await _db.Branches.FirstOrDefaultAsync(x => x.Id == account.BranchId.Value && !x.IsDeleted, ct);
            if (branch != null)
            {
                branch.CurrentBankFinanceAccountId = account.Id;
                await _db.SaveChangesAsync(ct);
            }
            if (tx != null) await tx.CommitAsync(ct);
        }
        else
        {
            await EnsureSingleBankDefaultAsync(account, ct);
            _db.FinanceAccounts.Add(account);
            await _db.SaveChangesAsync(ct);
        }

        var dto = MapAccountDto(account, await GetBranchNamesAsync(ct), hasTransactions: false);
        return FinanceAccountOpResult<FinanceAccountDto>.Ok(dto, "Đã thêm tài khoản/két quỹ.");
    }

    public async Task<FinanceAccountOpResult<FinanceAccountDto>> UpdateAsync(
        Guid id,
        SaveFinanceAccountRequest request,
        CancellationToken ct = default)
    {
        RequireOwner();
        var account = await _db.FinanceAccounts.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (account == null)
            return FinanceAccountOpResult<FinanceAccountDto>.NotFound("FINANCE_ACCOUNT_NOT_FOUND", "Không tìm thấy tài khoản/két quỹ.");

        var validation = await ValidateRequestAsync(request, id, ct);
        if (validation != null)
            return FinanceAccountOpResult<FinanceAccountDto>.BadRequest("FINANCE_ACCOUNT_INVALID", validation);

        var requestedType = Enum.Parse<FinanceAccountType>(request.AccountType, true);
        if (requestedType != account.AccountType)
            return FinanceAccountOpResult<FinanceAccountDto>.Conflict("ACCOUNT_TYPE_IMMUTABLE", "Không thể thay đổi loại tài khoản/két sau khi đã tạo.");

        var hasTransactions = await HasTransactionsAsync(account, ct);
        if (hasTransactions)
        {
            return FinanceAccountOpResult<FinanceAccountDto>.Conflict(
                "FINANCE_ACCOUNT_LOCKED_BY_TRANSACTIONS",
                "Tài khoản/két quỹ đã phát sinh giao dịch không thể chỉnh sửa.");
        }

        var bankIdentityChanged = account.AccountType == FinanceAccountType.Bank &&
            (!string.Equals(NormalizeBankCode(account.BankCode), NormalizeBankCode(request.BankCode), StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(account.AccountNumber ?? string.Empty, NormalizeBankAccountNumber(request.AccountNumber), StringComparison.Ordinal));
        var previousBranchId = account.BranchId;
        var branchChanged = previousBranchId != request.BranchId;

        var isCashFund = account.AccountType is FinanceAccountType.Safe or FinanceAccountType.Till;
        if (request.IsActive && isCashFund && request.BranchId.HasValue &&
            await HasOpenShiftOnBranchAsync(request.BranchId.Value, null, ct))
        {
            return FinanceAccountOpResult<FinanceAccountDto>.Conflict(
                "FINANCE_ACCOUNT_SHIFT_OPEN",
                "Không thể kích hoạt két mới vì két hiện tại của chi nhánh đang có ca POS mở.");
        }

        await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
        if (request.IsActive && isCashFund && request.BranchId.HasValue)
        {
            await DeactivateOtherCashFundsAsync(account.Id, request.BranchId.Value, account.AccountType, ct);
            await _db.SaveChangesAsync(ct);
        }

        ApplyRequestToEntity(account, request);

        if (account.AccountType == FinanceAccountType.Bank)
        {
            await ApplyBankUpdateRelationsAsync(account, request.IsActive, bankIdentityChanged, branchChanged, previousBranchId, ct);
        }

        account.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);

        var dto = MapAccountDto(account, await GetBranchNamesAsync(ct), hasTransactions: false);
        return FinanceAccountOpResult<FinanceAccountDto>.Ok(dto, "Đã cập nhật tài khoản/két quỹ.");
    }

    public async Task<FinanceAccountOpResult<bool>> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        RequireOwner();
        var account = await _db.FinanceAccounts.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (account == null)
            return FinanceAccountOpResult<bool>.NotFound("FINANCE_ACCOUNT_NOT_FOUND", "Không tìm thấy tài khoản/két quỹ.");

        if (await HasTransactionsAsync(account, ct))
        {
            return FinanceAccountOpResult<bool>.Conflict(
                "FINANCE_ACCOUNT_HAS_TRANSACTIONS",
                "Không thể xóa tài khoản/két quỹ đã phát sinh giao dịch, đang có số dư hoặc đang gắn ca POS. Vui lòng chọn Tạm ngưng thay vì xóa.");
        }

        await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
        account.IsDeleted = true;
        account.IsActive = false;
        account.IsDefaultForVietQr = false;
        account.SepayConnectionStatus = SepayConnectionStatus.NotConfigured;
        account.SepayLastError = null;
        account.UpdatedAt = DateTime.UtcNow;

        if (account.AccountType == FinanceAccountType.Bank)
        {
            var linkedBranches = await _db.Branches
                .Where(b => b.CurrentBankFinanceAccountId == account.Id)
                .ToListAsync(ct);
            foreach (var b in linkedBranches) b.CurrentBankFinanceAccountId = null;

            await SyncTenantSepayFlagIfNoOtherConnectedAsync(account.TenantId, account.Id, ct);
        }

        await _db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);

        return FinanceAccountOpResult<bool>.Ok(true, "Đã xóa tài khoản/két quỹ.");
    }

    public async Task<FinanceAccountOpResult<bool>> SetStatusAsync(
        Guid id,
        SetFinanceAccountStatusRequest request,
        CancellationToken ct = default)
    {
        RequireOwner();
        var account = await _db.FinanceAccounts.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (account == null)
            return FinanceAccountOpResult<bool>.NotFound("FINANCE_ACCOUNT_NOT_FOUND", "Không tìm thấy tài khoản/két quỹ.");

        if (!request.IsActive && account.AccountType == FinanceAccountType.Till && account.BranchId.HasValue &&
            await HasOpenShiftOnBranchAsync(account.BranchId.Value, account.Id, ct))
        {
            return FinanceAccountOpResult<bool>.Conflict(
                "FINANCE_ACCOUNT_SHIFT_OPEN",
                "Không thể ngừng hoạt động két quầy đang có ca POS mở hoặc đang kiểm đếm.");
        }

        if (request.IsActive && account.AccountType == FinanceAccountType.Bank &&
            (string.IsNullOrWhiteSpace(account.BankCode) ||
             string.IsNullOrWhiteSpace(account.AccountNumber) ||
             string.IsNullOrWhiteSpace(account.AccountHolderName)))
        {
            return FinanceAccountOpResult<bool>.BadRequest(
                "FINANCE_ACCOUNT_INVALID",
                "Tài khoản ngân hàng cần đủ ngân hàng, số tài khoản và chủ tài khoản.");
        }

        if (request.IsActive &&
            account.AccountType is FinanceAccountType.Safe or FinanceAccountType.Till &&
            account.BranchId.HasValue)
        {
            if (account.AccountType == FinanceAccountType.Till)
            {
                var hasOtherActiveTill = await _db.FinanceAccounts.AnyAsync(
                    x => x.Id != account.Id && x.BranchId == account.BranchId &&
                         x.AccountType == FinanceAccountType.Till && x.IsActive && !x.IsDeleted, ct);
                if (hasOtherActiveTill && await HasOpenShiftOnBranchAsync(account.BranchId.Value, null, ct))
                {
                    return FinanceAccountOpResult<bool>.Conflict(
                        "FINANCE_ACCOUNT_SHIFT_OPEN",
                        "Không thể đổi két quầy khi chi nhánh đang có ca POS mở hoặc đang kiểm đếm.");
                }
            }

            await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
            await DeactivateOtherCashFundsAsync(account.Id, account.BranchId.Value, account.AccountType, ct);
            await _db.SaveChangesAsync(ct);

            account.IsActive = true;
            account.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);
        }
        else if (account.AccountType == FinanceAccountType.Bank && account.BranchId.HasValue)
        {
            await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
            var branch = await _db.Branches.FirstOrDefaultAsync(x => x.Id == account.BranchId.Value && !x.IsDeleted, ct);

            if (request.IsActive)
            {
                // GBR-PAY-05: 1 chi nhánh = 1 tài khoản ngân hàng nhận VietQR đang hoạt động
                await DeactivateOtherBankAccountsAsync(account.Id, account.BranchId.Value, ct);
                account.IsActive = true;
                account.IsDefaultForVietQr = true;
                if (branch != null) branch.CurrentBankFinanceAccountId = account.Id;
            }
            else
            {
                account.IsActive = false;
                account.IsDefaultForVietQr = false;
                if (branch != null && branch.CurrentBankFinanceAccountId == account.Id)
                    branch.CurrentBankFinanceAccountId = null;
            }

            account.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);
        }
        else
        {
            account.IsActive = request.IsActive;
            account.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
        }

        var successMsg = !request.IsActive
            ? "Đã ngừng hoạt động."
            : account.AccountType == FinanceAccountType.Bank
                ? (account.SepayConnectionStatus == SepayConnectionStatus.Connected
                    ? "Đã kích hoạt tài khoản ngân hàng nhận VietQR tự động qua SePay."
                    : "Đã kích hoạt tài khoản ngân hàng ở chế độ VietQR xác nhận thủ công.")
                : "Đã kích hoạt và chuyển làm két hoạt động chính của chi nhánh.";

        return FinanceAccountOpResult<bool>.Ok(true, successMsg);
    }

    private async Task ApplyBankUpdateRelationsAsync(
        FinanceAccount account,
        bool isActive,
        bool bankIdentityChanged,
        bool branchChanged,
        Guid? previousBranchId,
        CancellationToken ct)
    {
        account.IsActive = isActive;

        if (bankIdentityChanged)
        {
            account.SepayConnectionStatus = SepayConnectionStatus.NotConfigured;
            account.SepayLastVerifiedAtUtc = null;
            account.SepayLastError = null;
            await SyncTenantSepayFlagIfNoOtherConnectedAsync(account.TenantId, account.Id, ct);
        }

        if (branchChanged && previousBranchId.HasValue)
        {
            var oldBranch = await _db.Branches.FirstOrDefaultAsync(x => x.Id == previousBranchId.Value && !x.IsDeleted, ct);
            if (oldBranch != null && oldBranch.CurrentBankFinanceAccountId == account.Id)
                oldBranch.CurrentBankFinanceAccountId = null;
        }

        if (!account.BranchId.HasValue) return;

        var currentBranch = await _db.Branches.FirstOrDefaultAsync(x => x.Id == account.BranchId.Value && !x.IsDeleted, ct);
        if (isActive)
        {
            account.IsDefaultForVietQr = true;
            await DeactivateOtherBankAccountsAsync(account.Id, account.BranchId.Value, ct);
            if (currentBranch != null) currentBranch.CurrentBankFinanceAccountId = account.Id;
        }
        else
        {
            account.IsDefaultForVietQr = false;
            if (currentBranch != null && currentBranch.CurrentBankFinanceAccountId == account.Id)
                currentBranch.CurrentBankFinanceAccountId = null;
        }
    }

    private async Task<string?> ValidateRequestAsync(
        SaveFinanceAccountRequest request,
        Guid? excludeId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.AccountName))
            return "Tên tài khoản/két là bắt buộc.";

        if (!Enum.TryParse<FinanceAccountType>(request.AccountType, true, out var type) ||
            type is FinanceAccountType.Transit or FinanceAccountType.Suspense)
        {
            return "Loại tài khoản chỉ được là Till, Safe hoặc Bank.";
        }

        if (type != FinanceAccountType.Bank && !request.BranchId.HasValue)
            return "Két quầy và két sắt phải thuộc một chi nhánh.";

        if (type == FinanceAccountType.Bank)
        {
            if (!request.BranchId.HasValue ||
                string.IsNullOrWhiteSpace(request.BankCode) ||
                string.IsNullOrWhiteSpace(request.AccountNumber) ||
                string.IsNullOrWhiteSpace(request.AccountHolderName))
            {
                return "Tài khoản ngân hàng cần đủ chi nhánh, ngân hàng, số tài khoản và chủ tài khoản.";
            }

            var normalizedBankCode = NormalizeBankCode(request.BankCode);
            var normalizedAccountNumber = NormalizeBankAccountNumber(request.AccountNumber);
            var normalizedHolder = request.AccountHolderName.Trim();

            if (!Regex.IsMatch(normalizedAccountNumber, "^[0-9]{6,19}$"))
                return "Số tài khoản ngân hàng chỉ được gồm 6 đến 19 chữ số (không chứa chữ cái hoặc ký tự đặc biệt).";

            if (normalizedHolder.Length is < 2 or > 100)
                return "Tên chủ tài khoản phải từ 2 đến 100 ký tự.";

            // Chỉ báo trùng khi cùng ngân hàng và cùng số tài khoản
            var existingSameNumber = await _db.FinanceAccounts.AsNoTracking()
                .Where(x =>
                    x.Id != excludeId &&
                    !x.IsDeleted &&
                    x.AccountType == FinanceAccountType.Bank &&
                    x.AccountNumber == normalizedAccountNumber)
                .Select(x => new { x.Id, x.BankCode, x.BranchId })
                .ToListAsync(ct);

            var duplicate = existingSameNumber.FirstOrDefault(x =>
                string.Equals(NormalizeBankCode(x.BankCode), normalizedBankCode, StringComparison.OrdinalIgnoreCase));
            if (duplicate != null)
            {
                if (duplicate.BranchId.HasValue && duplicate.BranchId != request.BranchId)
                {
                    var dupBranchName = await _db.Branches.AsNoTracking()
                        .Where(b => b.Id == duplicate.BranchId.Value)
                        .Select(b => b.Name)
                        .FirstOrDefaultAsync(ct);
                    return string.IsNullOrWhiteSpace(dupBranchName)
                        ? "Số tài khoản ngân hàng này đã được gán cho chi nhánh khác. Mỗi số tài khoản chỉ áp dụng cho 1 chi nhánh."
                        : $"Số tài khoản ngân hàng này đã được gán cho chi nhánh \"{dupBranchName}\". Mỗi số tài khoản chỉ áp dụng cho 1 chi nhánh.";
                }
                return "Tài khoản ngân hàng này đã tồn tại trong chi nhánh.";
            }
        }

        if (request.BranchId.HasValue && !await _db.Branches.AnyAsync(x => x.Id == request.BranchId && !x.IsDeleted, ct))
            return "Chi nhánh không tồn tại.";

        return null;
    }

    private static string NormalizeBankCode(string? bankCode)
    {
        if (string.IsNullOrWhiteSpace(bankCode)) return string.Empty;
        var upper = bankCode.Trim().ToUpperInvariant();
        return upper == "CTG" ? "ICB" : upper;
    }

    private static string NormalizeBankAccountNumber(string? accountNumber) =>
        string.IsNullOrWhiteSpace(accountNumber)
            ? string.Empty
            : Regex.Replace(accountNumber, @"\s+", string.Empty).Trim();

    private static void ApplyRequestToEntity(FinanceAccount account, SaveFinanceAccountRequest request)
    {
        account.AccountType = Enum.Parse<FinanceAccountType>(request.AccountType, true);
        account.AccountName = request.AccountName.Trim();
        account.BranchId = request.BranchId;

        if (account.AccountType == FinanceAccountType.Bank)
        {
            account.BankCode = NormalizeBankCode(request.BankCode);
            account.BankName = request.BankName?.Trim();
            account.AccountNumber = NormalizeBankAccountNumber(request.AccountNumber);
            account.AccountHolderName = request.AccountHolderName?.Trim().ToUpperInvariant();
            account.IsDefaultForVietQr = request.IsDefaultForVietQr;
        }
        else
        {
            account.BankCode = null;
            account.BankName = null;
            account.AccountNumber = null;
            account.AccountHolderName = null;
            account.IsDefaultForVietQr = false;
            account.IsActive = request.IsActive;
        }
    }

    private async Task DeactivateOtherCashFundsAsync(
        Guid excludeId,
        Guid branchId,
        FinanceAccountType accountType,
        CancellationToken ct)
    {
        var others = await _db.FinanceAccounts
            .Where(x => x.Id != excludeId && x.BranchId == branchId && x.AccountType == accountType && x.IsActive && !x.IsDeleted)
            .ToListAsync(ct);

        foreach (var other in others)
        {
            other.IsActive = false;
            other.UpdatedAt = DateTime.UtcNow;
        }
    }

    private async Task DeactivateOtherBankAccountsAsync(Guid excludeId, Guid branchId, CancellationToken ct)
    {
        var others = await _db.FinanceAccounts
            .Where(x => x.Id != excludeId && x.BranchId == branchId &&
                        x.AccountType == FinanceAccountType.Bank &&
                        (x.IsActive || x.IsDefaultForVietQr) && !x.IsDeleted)
            .ToListAsync(ct);

        foreach (var other in others)
        {
            other.IsActive = false;
            other.IsDefaultForVietQr = false;
            other.UpdatedAt = DateTime.UtcNow;
        }
    }

    private async Task EnsureSingleBankDefaultAsync(FinanceAccount account, CancellationToken ct)
    {
        if (account.AccountType != FinanceAccountType.Bank || !account.IsDefaultForVietQr) return;

        var others = await _db.FinanceAccounts
            .Where(x => x.Id != account.Id && x.AccountType == FinanceAccountType.Bank &&
                        x.BranchId == account.BranchId && x.IsDefaultForVietQr)
            .ToListAsync(ct);

        foreach (var other in others) other.IsDefaultForVietQr = false;
    }

    private void RequireOwner()
    {
        if (_tenantContext == null)
            throw new UnauthorizedAccessException("Chỉ chủ cửa hàng được truy cập quản lý tài khoản tài chính.");

        TenantRoleGuard.RequireStoreOwner(_tenantContext, "quản lý tài khoản tài chính");
    }
}
