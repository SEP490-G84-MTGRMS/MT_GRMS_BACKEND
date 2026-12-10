using System.Text.RegularExpressions;
using FluentValidation;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Finance.FinanceAccounts;

/// <summary>
/// Dịch vụ nghiệp vụ quản lý Tài khoản ngân hàng (theo chi nhánh hoặc dùng chung toàn cửa hàng)
/// và hai Két vật lý cố định 1-1 theo chi nhánh (Két quầy / Két sắt).
/// </summary>
public partial class FinanceAccountService : IFinanceAccountService
{
    private readonly IFinanceAccountRepository _repo;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext? _tenantContext;
    private readonly IValidator<SaveFinanceAccountRequest> _saveValidator;
    private readonly IValidator<RenameFinanceAccountRequest> _renameValidator;

    public FinanceAccountService(
        IFinanceAccountRepository repo,
        IUnitOfWork unitOfWork,
        ITenantContext? tenantContext = null,
        IValidator<SaveFinanceAccountRequest>? saveValidator = null,
        IValidator<RenameFinanceAccountRequest>? renameValidator = null)
    {
        _repo = repo;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
        _saveValidator = saveValidator ?? new SaveFinanceAccountRequestValidator();
        _renameValidator = renameValidator ?? new RenameFinanceAccountRequestValidator();
    }

    /// <summary>Tạo mới tài khoản ngân hàng (theo chi nhánh hoặc dùng chung) hoặc két quỹ vật lý (Till/Safe).</summary>
    public async Task<FinanceAccountDto> CreateAsync(SaveFinanceAccountRequest request, CancellationToken ct = default)
    {
        RequireOwner();
        await _saveValidator.ValidateAndThrowAsync(request, ct);

        var accountType = Enum.Parse<FinanceAccountType>(request.AccountType.Trim(), true);
        if (request.BranchId.HasValue && !await _repo.BranchExistsAsync(request.BranchId.Value, ct))
            throw new BusinessException("BRANCH_NOT_FOUND", "Chi nhánh được chọn không tồn tại.");

        if (accountType is FinanceAccountType.Till or FinanceAccountType.Safe)
            return await CreateCashFundAsync(request, accountType, ct);

        return await CreateBankAccountAsync(request, ct);
    }

    /// <summary>Đảm bảo chi nhánh đã có đủ 01 Két quầy và 01 Két sắt đang hoạt động (tạo mới nếu còn thiếu).</summary>
    public async Task<EnsureBranchFundsResultDto> EnsureBranchFundsAsync(Guid branchId, CancellationToken ct = default)
    {
        RequireOwner();
        var branch = await _repo.GetBranchByIdAsync(branchId, asNoTracking: true, ct)
            ?? throw new NotFoundException("Không tìm thấy chi nhánh.");

        var activeTills = await _repo.GetActiveByBranchAndTypeAsync(branchId, FinanceAccountType.Till, null, ct);
        var activeSafes = await _repo.GetActiveByBranchAndTypeAsync(branchId, FinanceAccountType.Safe, null, ct);
        var created = new List<FinanceAccount>();

        if (activeTills.Count == 0)
            created.Add(BuildDefaultBranchFund(branch.TenantId, branch.Id, FinanceAccountType.Till, $"Két quầy - {branch.Name}"));
        if (activeSafes.Count == 0)
            created.Add(BuildDefaultBranchFund(branch.TenantId, branch.Id, FinanceAccountType.Safe, $"Két sắt - {branch.Name}"));

        if (created.Count > 0)
        {
            await _unitOfWork.ExecuteInTransactionAsync(async token =>
            {
                foreach (var fund in created) _repo.AddAccount(fund);
                await _unitOfWork.SaveChangesAsync(token);
            }, ct);
        }

        var allFunds = activeTills.Concat(activeSafes).Concat(created).OrderBy(x => x.AccountType).ToList();
        var branchNames = new Dictionary<Guid, string> { [branch.Id] = branch.Name };
        var usedIds = await _repo.GetUsedAccountIdsAsync(allFunds, ct);
        var dtos = allFunds.Select(x => FinanceAccountMapper.ToDto(x, branchNames, usedIds.Contains(x.Id))).ToList();
        return new EnsureBranchFundsResultDto(branch.Id, created.Count, dtos);
    }

    /// <summary>Khởi tạo nhanh entity két quỹ mặc định (Két quầy Till hoặc Két sắt Safe) cho 1 chi nhánh.</summary>
    private static FinanceAccount BuildDefaultBranchFund(
        string tenantId,
        Guid branchId,
        FinanceAccountType accountType,
        string accountName) => new()
    {
        TenantId = tenantId,
        BranchId = branchId,
        AccountType = accountType,
        AccountName = accountName,
        CurrentBalance = 0m,
        IsActive = true
    };

    /// <summary>Đổi tên hiển thị cho tài khoản ngân hàng hoặc két quỹ (cho phép kể cả khi đã có giao dịch).</summary>
    public async Task<FinanceAccountDto> RenameAsync(
        Guid id,
        RenameFinanceAccountRequest request,
        CancellationToken ct = default)
    {
        RequireOwner();
        await _renameValidator.ValidateAndThrowAsync(request, ct);

        var account = await _repo.GetByIdAsync(id, ct)
            ?? throw new NotFoundException("Không tìm thấy tài khoản hoặc két quỹ.");

        account.AccountName = request.AccountName.Trim();
        account.UpdatedAt = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync(ct);

        var usedIds = await _repo.GetUsedAccountIdsAsync([account], ct);
        var activeSameTypeCount = account.AccountType == FinanceAccountType.Till && account.BranchId.HasValue
            ? (await _repo.GetActiveByBranchAndTypeAsync(account.BranchId.Value, FinanceAccountType.Till, excludeId: null, ct)).Count
            : 1;
        return FinanceAccountMapper.ToDto(account, await _repo.GetBranchNamesAsync(ct), usedIds.Contains(account.Id), activeSameTypeCount);
    }

    /// <summary>Cập nhật thông tin tài khoản ngân hàng / két quỹ kèm kiểm tra quyền sửa danh tính và khóa chi nhánh.</summary>
    public async Task<FinanceAccountDto> UpdateAsync(
        Guid id,
        SaveFinanceAccountRequest request,
        CancellationToken ct = default)
    {
        RequireOwner();
        await _saveValidator.ValidateAndThrowAsync(request, ct);

        var account = await _repo.GetByIdAsync(id, ct)
            ?? throw new NotFoundException("Không tìm thấy tài khoản hoặc két quỹ.");

        var requestedType = Enum.Parse<FinanceAccountType>(request.AccountType.Trim(), true);
        if (requestedType != account.AccountType)
            throw new BusinessException("ACCOUNT_TYPE_IMMUTABLE", "Không thể thay đổi loại quỹ sau khi đã tạo.");

        if (request.BranchId.HasValue && !await _repo.BranchExistsAsync(request.BranchId.Value, ct))
            throw new BusinessException("BRANCH_NOT_FOUND", "Chi nhánh được chọn không tồn tại.");

        var hasTransactions = (await _repo.GetUsedAccountIdsAsync([account], ct)).Contains(account.Id);
        var identityChanged = HasIdentityChanged(account, request);
        if (hasTransactions && identityChanged)
        {
            throw new BusinessException(
                "FINANCE_ACCOUNT_IDENTITY_LOCKED",
                "Tài khoản hoặc két quỹ đã phát sinh giao dịch nên chỉ được phép đổi tên hiển thị.");
        }

        if (hasTransactions)
        {
            account.AccountName = request.AccountName.Trim();
            account.UpdatedAt = DateTime.UtcNow;
            await _unitOfWork.SaveChangesAsync(ct);
            var activeSameTypeCount = account.AccountType == FinanceAccountType.Till && account.BranchId.HasValue
                ? (await _repo.GetActiveByBranchAndTypeAsync(account.BranchId.Value, FinanceAccountType.Till, excludeId: null, ct)).Count
                : 1;
            return FinanceAccountMapper.ToDto(account, await _repo.GetBranchNamesAsync(ct), hasTransactions: true, activeSameTypeCount);
        }

        return await UpdateUnusedAccountAsync(account, request, ct);
    }

    /// <summary>Xóa mềm tài khoản ngân hàng hoặc két quỹ (chỉ cho phép khi chưa phát sinh giao dịch và không phải két vật lý đang mở).</summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        RequireOwner();
        var account = await _repo.GetByIdAsync(id, ct)
            ?? throw new NotFoundException("Không tìm thấy tài khoản hoặc két quỹ.");

        if (account.AccountType == FinanceAccountType.Safe && account.IsActive)
        {
            throw new BusinessException(
                "CASH_FUND_CANNOT_DEACTIVATE",
                "Không thể xóa Két sắt đang hoạt động của chi nhánh.");
        }

        if (account.AccountType == FinanceAccountType.Till && account.IsActive && account.BranchId.HasValue)
        {
            var otherActiveTills = await _repo.GetActiveByBranchAndTypeAsync(
                account.BranchId.Value,
                FinanceAccountType.Till,
                account.Id,
                ct);
            if (otherActiveTills.Count == 0)
            {
                throw new BusinessException(
                    "CASH_FUND_CANNOT_DEACTIVATE",
                    "Chi nhánh phải duy trì ít nhất 01 Két quầy đang hoạt động.");
            }
        }

        var usedIds = await _repo.GetUsedAccountIdsAsync([account], ct);
        if (usedIds.Contains(account.Id))
        {
            throw new BusinessException(
                "FINANCE_ACCOUNT_HAS_TRANSACTIONS",
                "Không thể xóa tài khoản hoặc két quỹ đã phát sinh giao dịch, đang có số dư hoặc đã gắn ca bán hàng.");
        }

        await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            account.IsDeleted = true;
            account.IsActive = false;
            account.IsDefaultForVietQr = false;
            account.UpdatedAt = DateTime.UtcNow;

            if (account.AccountType == FinanceAccountType.Bank)
            {
                var linkedBranches = await _repo.GetBranchesLinkedToBankAsync(account.Id, token);
                foreach (var branch in linkedBranches)
                    await PromoteFallbackBranchBankAsync(branch, account.Id, token);
            }

            await _unitOfWork.SaveChangesAsync(token);
        }, ct);
    }

    /// <summary>Bật hoặc tạm ngưng trạng thái hoạt động của tài khoản ngân hàng (kiểm tra số dư bằng 0 khi tạm ngưng).</summary>
    public async Task<string> SetStatusAsync(
        Guid id,
        SetFinanceAccountStatusRequest request,
        CancellationToken ct = default)
    {
        RequireOwner();
        var account = await _repo.GetByIdAsync(id, ct)
            ?? throw new NotFoundException("Không tìm thấy tài khoản hoặc két quỹ.");

        return account.AccountType switch
        {
            FinanceAccountType.Till or FinanceAccountType.Safe => await SetCashFundStatusAsync(account, request.IsActive, ct),
            FinanceAccountType.Bank => await SetBankStatusAsync(account, request.IsActive, ct),
            _ => throw new BusinessException("FINANCE_ACCOUNT_INVALID", "Loại quỹ không hợp lệ.")
        };
    }

    /// <summary>Đặt một tài khoản ngân hàng đang hoạt động của chi nhánh làm mặc định nhận VietQR tại POS (giữ nguyên trạng thái hoạt động của các tài khoản khác trên Sổ quỹ).</summary>
    public async Task<string> SetDefaultVietQrAsync(Guid id, CancellationToken ct = default)
    {
        RequireOwner();
        var account = await _repo.GetByIdAsync(id, ct)
            ?? throw new NotFoundException("Không tìm thấy tài khoản ngân hàng.");

        if (account.AccountType != FinanceAccountType.Bank)
            throw new BusinessException("FINANCE_ACCOUNT_INVALID", "Chỉ tài khoản ngân hàng mới được đặt làm mặc định nhận VietQR.");

        if (!account.BranchId.HasValue)
            throw new BusinessException("SHARED_BANK_NOT_VIETQR_DEFAULT", "Tài khoản dùng chung toàn cửa hàng đã hỗ trợ nhận VietQR tại POS của mọi chi nhánh, không cần đặt làm mặc định riêng cho một chi nhánh.");

        if (!account.IsActive)
            throw new BusinessException("BANK_ACCOUNT_INACTIVE", "Vui lòng kích hoạt tài khoản ngân hàng trước khi chọn làm mặc định nhận VietQR.");

        EnsureCompleteBankIdentity(account);

        await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            await SyncBranchBankSelectionInTxAsync(account, isActive: true, makeDefault: true, token);
            await _unitOfWork.SaveChangesAsync(token);
        }, ct);

        return "Đã đặt làm tài khoản mặc định nhận VietQR cho chi nhánh.";
    }

    /// <summary>Tạo mới két tiền mặt (Till/Safe) cho chi nhánh; kiểm tra không trùng tên và chỉ cho phép tối đa 1 Két sắt mỗi chi nhánh.</summary>
    private async Task<FinanceAccountDto> CreateCashFundAsync(
        SaveFinanceAccountRequest request,
        FinanceAccountType accountType,
        CancellationToken ct)
    {
        var branchId = request.BranchId!.Value;
        var existingActive = await _repo.GetActiveByBranchAndTypeAsync(branchId, accountType, null, ct);

        if (accountType == FinanceAccountType.Safe)
        {
            if (existingActive.Count > 0)
            {
                throw new BusinessException(
                    "CASH_FUND_ALREADY_EXISTS",
                    "Chi nhánh đã có Két sắt đang hoạt động. Mỗi chi nhánh chỉ duy trì đúng 01 Két sắt.");
            }

            await EnsureNoBlockingShiftAsync(branchId, null, ct);
        }

        var account = new FinanceAccount
        {
            TenantId = _tenantContext?.CurrentTenantId ?? string.Empty,
            IsActive = true
        };
        ApplyRequestToEntity(account, request, accountType);

        _repo.AddAccount(account);
        await _unitOfWork.SaveChangesAsync(ct);

        var activeCount = accountType == FinanceAccountType.Till ? existingActive.Count + 1 : 1;
        return FinanceAccountMapper.ToDto(account, await _repo.GetBranchNamesAsync(ct), hasTransactions: false, activeCount);
    }

    /// <summary>Tạo mới tài khoản ngân hàng nhận VietQR (kiểm tra trùng ngân hàng + số tài khoản, hỗ trợ đặt làm TK mặc định chi nhánh).</summary>
    private async Task<FinanceAccountDto> CreateBankAccountAsync(
        SaveFinanceAccountRequest request,
        CancellationToken ct)
    {
        await EnsureNoDuplicateBankAsync(request.BankCode, request.AccountNumber, null, ct);

        var account = new FinanceAccount
        {
            TenantId = _tenantContext?.CurrentTenantId ?? string.Empty,
            IsActive = request.IsActive
        };
        ApplyRequestToEntity(account, request, FinanceAccountType.Bank);

        // Tài khoản dùng chung toàn cửa hàng (BranchId == null) không gắn VietQR riêng của từng chi nhánh
        if (!account.BranchId.HasValue)
        {
            account.IsDefaultForVietQr = false;
            _repo.AddAccount(account);
            await _unitOfWork.SaveChangesAsync(ct);
            return FinanceAccountMapper.ToDto(account, await _repo.GetBranchNamesAsync(ct), hasTransactions: false);
        }

        await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            _repo.AddAccount(account);
            await _unitOfWork.SaveChangesAsync(token);

            await SyncBranchBankSelectionInTxAsync(
                account,
                isActive: account.IsActive,
                makeDefault: account.IsActive && request.IsDefaultForVietQr,
                token);

            await _unitOfWork.SaveChangesAsync(token);
        }, ct);

        return FinanceAccountMapper.ToDto(account, await _repo.GetBranchNamesAsync(ct), hasTransactions: false);
    }

    /// <summary>Cập nhật đầy đủ thông tin định danh tài khoản/két quỹ khi chưa phát sinh giao dịch Sổ quỹ nào.</summary>
    private async Task<FinanceAccountDto> UpdateUnusedAccountAsync(
        FinanceAccount account,
        SaveFinanceAccountRequest request,
        CancellationToken ct)
    {
        if (account.AccountType == FinanceAccountType.Bank)
            await EnsureNoDuplicateBankAsync(request.BankCode, request.AccountNumber, account.Id, ct);

        var previousBranchId = account.BranchId;
        if (account.AccountType is FinanceAccountType.Safe or FinanceAccountType.Till && request.BranchId != previousBranchId)
            await ValidateCashFundBranchTransferAsync(account, previousBranchId, request.BranchId!.Value, ct);

        await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            ApplyRequestToEntity(account, request, account.AccountType);
            if (account.AccountType == FinanceAccountType.Bank)
            {
                await ApplyBankUpdateRelationsAsync(account, request.IsActive, request.IsDefaultForVietQr, previousBranchId, token);
            }

            account.UpdatedAt = DateTime.UtcNow;
            await _unitOfWork.SaveChangesAsync(token);
        }, ct);

        var activeCount = account.AccountType == FinanceAccountType.Till && account.BranchId.HasValue
            ? (await _repo.GetActiveByBranchAndTypeAsync(account.BranchId.Value, FinanceAccountType.Till, null, ct)).Count
            : 1;
        return FinanceAccountMapper.ToDto(account, await _repo.GetBranchNamesAsync(ct), hasTransactions: false, activeCount);
    }

    /// <summary>Kiểm tra hợp lệ khi chuyển chi nhánh của két vật lý chưa phát sinh giao dịch để không làm chi nhánh cũ thiếu két tối thiểu.</summary>
    private async Task ValidateCashFundBranchTransferAsync(
        FinanceAccount account,
        Guid? previousBranchId,
        Guid targetBranchId,
        CancellationToken ct)
    {
        if (account.IsActive && previousBranchId.HasValue)
        {
            var remainingOnOldBranch = await _repo.GetActiveByBranchAndTypeAsync(
                previousBranchId.Value,
                account.AccountType,
                account.Id,
                ct);
            if (remainingOnOldBranch.Count == 0)
            {
                var message = account.AccountType == FinanceAccountType.Safe
                    ? "Không thể chuyển Két sắt đang hoạt động sang chi nhánh khác vì chi nhánh cũ sẽ không còn Két sắt."
                    : "Không thể chuyển Két quầy cuối cùng đang hoạt động sang chi nhánh khác. Mỗi chi nhánh phải duy trì ít nhất 01 Két quầy.";
                throw new BusinessException("CASH_FUND_CANNOT_DEACTIVATE", message);
            }
        }

        if (account.AccountType == FinanceAccountType.Safe)
        {
            var existingOnTarget = await _repo.GetActiveByBranchAndTypeAsync(targetBranchId, FinanceAccountType.Safe, account.Id, ct);
            if (existingOnTarget.Count > 0)
                throw new BusinessException("CASH_FUND_ALREADY_EXISTS", "Chi nhánh đích đã có Két sắt đang hoạt động.");
        }
    }

    /// <summary>Bật/tắt trạng thái Két quầy/Két sắt (chặn ngưng Két sắt, chặn ngưng Két quầy cuối cùng, số dư phải về 0đ và không có ca đang mở).</summary>
    private async Task<string> SetCashFundStatusAsync(FinanceAccount account, bool isActive, CancellationToken ct)
    {
        if (!account.BranchId.HasValue)
            throw new BusinessException("FINANCE_ACCOUNT_INVALID", "Két quỹ phải thuộc một chi nhánh.");

        // ─── Két quầy (Till): cho phép 1..N két hoạt động song song ───
        if (account.AccountType == FinanceAccountType.Till)
        {
            if (!isActive)
            {
                if (!account.IsActive) return "Két quầy đang tạm ngưng.";

                if (account.CurrentBalance != 0m)
                {
                    throw new BusinessException(
                        "ACCOUNT_HAS_NONZERO_BALANCE",
                        "Không thể tạm ngưng két quầy còn số dư khác 0 đ. Vui lòng chuyển hết số dư trên Sổ quỹ về 0 đ trước.");
                }

                await EnsureNoBlockingShiftAsync(account.BranchId.Value, account.Id, ct);

                var otherActiveTills = await _repo.GetActiveByBranchAndTypeAsync(
                    account.BranchId.Value,
                    FinanceAccountType.Till,
                    account.Id,
                    ct);
                if (otherActiveTills.Count == 0)
                {
                    throw new BusinessException(
                        "CASH_FUND_CANNOT_DEACTIVATE",
                        "Chi nhánh phải duy trì ít nhất 01 Két quầy đang hoạt động.");
                }

                account.IsActive = false;
                account.UpdatedAt = DateTime.UtcNow;
                await _unitOfWork.SaveChangesAsync(ct);
                return "Đã tạm ngưng két quầy.";
            }

            if (account.IsActive) return "Két quầy đang hoạt động.";

            account.IsActive = true;
            account.UpdatedAt = DateTime.UtcNow;
            await _unitOfWork.SaveChangesAsync(ct);
            return "Đã kích hoạt két quầy.";
        }

        // ─── Két sắt (Safe): cố định 1:1 trên mỗi chi nhánh ───
        if (!isActive)
        {
            throw new BusinessException(
                "CASH_FUND_CANNOT_DEACTIVATE",
                "Không thể tạm ngưng Két sắt của chi nhánh vì két luôn cần thiết cho sổ quỹ.");
        }

        if (account.IsActive) return "Két sắt đang hoạt động.";

        await EnsureNoBlockingShiftAsync(account.BranchId.Value, null, ct);
        var activeOthers = await _repo.GetActiveByBranchAndTypeAsync(account.BranchId.Value, account.AccountType, account.Id, ct);
        if (activeOthers.Any(x => x.CurrentBalance != 0m))
        {
            throw new BusinessException(
                "ACCOUNT_HAS_NONZERO_BALANCE",
                "Két hiện tại của chi nhánh vẫn còn số dư. Vui lòng chuyển hết tiền trên Sổ quỹ về 0 đ trước khi đổi két.");
        }

        await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            foreach (var other in activeOthers)
            {
                other.IsActive = false;
                other.UpdatedAt = DateTime.UtcNow;
            }
            await _unitOfWork.SaveChangesAsync(token);

            account.IsActive = true;
            account.UpdatedAt = DateTime.UtcNow;
            await _unitOfWork.SaveChangesAsync(token);
        }, ct);

        return "Đã kích hoạt Két sắt làm két chính của chi nhánh.";
    }

    /// <summary>Bật/tắt trạng thái tài khoản ngân hàng (chặn tạm ngưng khi còn số dư != 0đ hoặc khi là TK mặc định đang dùng của chi nhánh chưa đổi).</summary>
    private async Task<string> SetBankStatusAsync(FinanceAccount account, bool isActive, CancellationToken ct)
    {
        if (!isActive && account.CurrentBalance != 0m)
        {
            throw new BusinessException(
                "ACCOUNT_HAS_NONZERO_BALANCE",
                "Không thể tạm ngưng tài khoản ngân hàng còn số dư khác 0 đ. Vui lòng chuyển hết số dư trên Sổ quỹ trước.");
        }

        if (isActive) EnsureCompleteBankIdentity(account);

        await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            if (account.BranchId.HasValue)
            {
                await SyncBranchBankSelectionInTxAsync(account, isActive, makeDefault: false, token);
            }
            else
            {
                account.IsActive = isActive;
                account.IsDefaultForVietQr = false;
                account.UpdatedAt = DateTime.UtcNow;
                if (!isActive)
                {
                    var linkedBranches = await _repo.GetBranchesLinkedToBankAsync(account.Id, ct);
                    foreach (var linked in linkedBranches)
                    {
                        await PromoteFallbackBranchBankAsync(linked, account.Id, ct);
                    }
                }
            }

            await _unitOfWork.SaveChangesAsync(token);
        }, ct);

        if (!isActive) return "Đã tạm ngưng tài khoản ngân hàng.";
        if (!account.BranchId.HasValue) return "Đã kích hoạt tài khoản ngân hàng dùng chung toàn cửa hàng.";

        return account.IsDefaultForVietQr
            ? "Đã kích hoạt tài khoản ngân hàng và đặt làm mặc định nhận VietQR cho chi nhánh."
            : "Đã kích hoạt tài khoản ngân hàng của chi nhánh.";
    }

    /// <summary>Đồng bộ trạng thái hoạt động và cờ mặc định VietQR của tài khoản ngân hàng thuộc chi nhánh mà không tạm ngưng các tài khoản đang hoạt động khác.</summary>
    private async Task SyncBranchBankSelectionInTxAsync(
        FinanceAccount account,
        bool isActive,
        bool makeDefault,
        CancellationToken ct)
    {
        var branchId = account.BranchId!.Value;
        var branch = await _repo.GetBranchByIdAsync(branchId, asNoTracking: false, ct);
        var others = await _repo.GetActiveOrDefaultBanksByBranchAsync(branchId, account.Id, ct);

        if (!isActive)
        {
            account.IsActive = false;
            account.IsDefaultForVietQr = false;
            account.UpdatedAt = DateTime.UtcNow;
            if (branch != null && branch.CurrentBankFinanceAccountId == account.Id)
                await PromoteFallbackBranchBankAsync(branch, account.Id, ct);
            return;
        }

        account.IsActive = true;
        var hasOtherDefault = others.Any(x => x.IsActive && x.IsDefaultForVietQr)
            && branch?.CurrentBankFinanceAccountId is Guid currentId
            && currentId != account.Id
            && others.Any(x => x.Id == currentId && x.IsActive);

        if (makeDefault || !hasOtherDefault)
        {
            foreach (var other in others.Where(x => x.IsDefaultForVietQr))
            {
                other.IsDefaultForVietQr = false;
                other.UpdatedAt = DateTime.UtcNow;
            }
            account.IsDefaultForVietQr = true;
            if (branch != null) branch.CurrentBankFinanceAccountId = account.Id;
        }
        else
        {
            account.IsDefaultForVietQr = false;
        }
        account.UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Đồng bộ liên kết TK ngân hàng mặc định (Branches.CurrentBankFinanceAccountId) sau khi cập nhật/bật-tắt tài khoản.</summary>
    private async Task ApplyBankUpdateRelationsAsync(
        FinanceAccount account,
        bool isActive,
        bool makeDefault,
        Guid? previousBranchId,
        CancellationToken ct)
    {
        account.IsActive = isActive;

        if (previousBranchId.HasValue && previousBranchId != account.BranchId)
        {
            var oldBranch = await _repo.GetBranchByIdAsync(previousBranchId.Value, asNoTracking: false, ct);
            if (oldBranch != null && oldBranch.CurrentBankFinanceAccountId == account.Id)
                await PromoteFallbackBranchBankAsync(oldBranch, account.Id, ct);
        }

        if (!account.BranchId.HasValue)
        {
            account.IsDefaultForVietQr = false;
            return;
        }

        await SyncBranchBankSelectionInTxAsync(account, isActive, makeDefault, ct);
    }

    /// <summary>Chuyển mặc định VietQR của chi nhánh sang một tài khoản ngân hàng đang hoạt động khác (nếu có) khi tài khoản hiện tại bị tạm ngưng/xóa/chuyển chi nhánh.</summary>
    private async Task PromoteFallbackBranchBankAsync(
        Domain.Entities.SaaS.Branch? branch,
        Guid excludeAccountId,
        CancellationToken ct)
    {
        if (branch == null) return;
        var remaining = await _repo.GetActiveOrDefaultBanksByBranchAsync(branch.Id, excludeAccountId, ct);
        foreach (var staleInactive in remaining.Where(x => !x.IsActive && x.IsDefaultForVietQr))
        {
            staleInactive.IsDefaultForVietQr = false;
            staleInactive.UpdatedAt = DateTime.UtcNow;
        }

        static bool HasCompleteIdentity(FinanceAccount a) =>
            !string.IsNullOrWhiteSpace(a.BankCode) &&
            !string.IsNullOrWhiteSpace(a.AccountNumber) &&
            !string.IsNullOrWhiteSpace(a.AccountHolderName);

        var orderedActive = remaining
            .Where(x => x.IsActive && HasCompleteIdentity(x))
            .OrderByDescending(x => x.IsDefaultForVietQr)
            .ThenBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .ToList();

        var nextDefault = orderedActive.FirstOrDefault()
            ?? remaining.Where(x => x.IsActive).OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).FirstOrDefault();

        if (nextDefault != null)
        {
            foreach (var other in remaining.Where(x => x.Id != nextDefault.Id && x.IsDefaultForVietQr))
            {
                other.IsDefaultForVietQr = false;
                other.UpdatedAt = DateTime.UtcNow;
            }
            nextDefault.IsDefaultForVietQr = true;
            nextDefault.UpdatedAt = DateTime.UtcNow;
            branch.CurrentBankFinanceAccountId = nextDefault.Id;
        }
        else
        {
            branch.CurrentBankFinanceAccountId = null;
        }
    }

    /// <summary>Kiểm tra tài khoản ngân hàng đã có đủ mã ngân hàng, số tài khoản và tên chủ tài khoản trước khi kích hoạt.</summary>
    private static void EnsureCompleteBankIdentity(FinanceAccount account)
    {
        if (string.IsNullOrWhiteSpace(account.BankCode) ||
            string.IsNullOrWhiteSpace(account.AccountNumber) ||
            string.IsNullOrWhiteSpace(account.AccountHolderName))
        {
            throw new BusinessException("FINANCE_ACCOUNT_INVALID", "Tài khoản ngân hàng cần đủ ngân hàng, số tài khoản và chủ tài khoản.");
        }
    }

    /// <summary>Chặn tạm ngưng/sửa két quầy nếu chi nhánh hoặc két đó đang có ca bán hàng mở/đang chốt.</summary>
    private async Task EnsureNoBlockingShiftAsync(Guid branchId, Guid? tillId, CancellationToken ct)
    {
        var shiftStatus = await _repo.GetBranchShiftBlockStatusAsync(branchId, tillId, ct);
        if (shiftStatus.HasOpenOrClosingShift)
        {
            throw new BusinessException(
                "FINANCE_ACCOUNT_SHIFT_OPEN",
                "Không thể thay đổi cấu hình két vì chi nhánh đang có ca bán hàng mở hoặc đang chốt ca.");
        }

        if (shiftStatus.HasUnconfirmedHandover)
        {
            throw new BusinessException(
                "FINANCE_ACCOUNT_UNCONFIRMED_SHIFT",
                "Chi nhánh vẫn còn ca trước chưa xác nhận bàn giao. Vui lòng hoàn tất bàn giao ca trước.");
        }
    }

    /// <summary>Kiểm tra cặp (BankCode, AccountNumber) không bị trùng với tài khoản ngân hàng khác trong cùng Tenant.</summary>
    private async Task EnsureNoDuplicateBankAsync(
        string? bankCode,
        string? accountNumber,
        Guid? excludeId,
        CancellationToken ct)
    {
        var normalizedCode = NormalizeBankCode(bankCode);
        var normalizedNumber = NormalizeBankAccountNumber(accountNumber);
        var duplicate = await _repo.FindDuplicateBankAsync(normalizedCode, normalizedNumber, excludeId, ct);
        if (!duplicate.HasValue) return;

        if (duplicate.Value.BranchId.HasValue)
        {
            var branchNames = await _repo.GetBranchNamesAsync(ct);
            if (branchNames.TryGetValue(duplicate.Value.BranchId.Value, out var dupBranchName) &&
                !string.IsNullOrWhiteSpace(dupBranchName))
            {
                throw new BusinessException(
                    "DUPLICATE_BANK_ACCOUNT",
                    $"Số tài khoản ngân hàng này đã được gán cho chi nhánh \"{dupBranchName}\".");
            }
        }

        throw new BusinessException("DUPLICATE_BANK_ACCOUNT", "Tài khoản ngân hàng này đã tồn tại trong cửa hàng.");
    }

    /// <summary>Kiểm tra yêu cầu cập nhật có thay đổi các trường định danh cốt lõi (chi nhánh, ngân hàng, số TK, chủ TK) hay không.</summary>
    private static bool HasIdentityChanged(FinanceAccount account, SaveFinanceAccountRequest request)
    {
        if (account.BranchId != request.BranchId) return true;
        if (account.AccountType != FinanceAccountType.Bank) return false;

        var sameCode = string.Equals(
            NormalizeBankCode(account.BankCode),
            NormalizeBankCode(request.BankCode),
            StringComparison.OrdinalIgnoreCase);
        var sameNumber = string.Equals(
            account.AccountNumber ?? string.Empty,
            NormalizeBankAccountNumber(request.AccountNumber),
            StringComparison.Ordinal);
        var sameHolder = string.Equals(
            (account.AccountHolderName ?? string.Empty).Trim(),
            (request.AccountHolderName ?? string.Empty).Trim(),
            StringComparison.OrdinalIgnoreCase);

        return !sameCode || !sameNumber || !sameHolder;
    }

    /// <summary>Ánh xạ dữ liệu đã chuẩn hóa từ SaveFinanceAccountRequest vào entity FinanceAccount.</summary>
    private static void ApplyRequestToEntity(
        FinanceAccount account,
        SaveFinanceAccountRequest request,
        FinanceAccountType accountType)
    {
        account.AccountType = accountType;
        account.AccountName = request.AccountName.Trim();
        account.BranchId = request.BranchId;

        if (accountType == FinanceAccountType.Bank)
        {
            account.BankCode = NormalizeBankCode(request.BankCode);
            account.BankName = string.IsNullOrWhiteSpace(request.BankName) ? null : request.BankName.Trim();
            account.AccountNumber = NormalizeBankAccountNumber(request.AccountNumber);
            account.AccountHolderName = request.AccountHolderName?.Trim().ToUpperInvariant();
            account.IsDefaultForVietQr = request.BranchId.HasValue && request.IsDefaultForVietQr;
            return;
        }

        account.BankCode = null;
        account.BankName = null;
        account.AccountNumber = null;
        account.AccountHolderName = null;
        account.IsDefaultForVietQr = false;
        // Giữ nguyên trạng thái IsActive hiện có của Till/Safe (thay đổi trạng thái đi qua PATCH /status)
    }

    /// <summary>Chuẩn hóa mã ngân hàng về chữ hoa không khoảng trắng (theo chuẩn BIN/code VietQR).</summary>
    private static string NormalizeBankCode(string? bankCode)
    {
        if (string.IsNullOrWhiteSpace(bankCode)) return string.Empty;
        var upper = bankCode.Trim().ToUpperInvariant();
        return upper == "CTG" ? "ICB" : upper;
    }

    /// <summary>Loại bỏ toàn bộ khoảng trắng khỏi số tài khoản ngân hàng để lưu và so khớp trùng chính xác.</summary>
    private static string NormalizeBankAccountNumber(string? accountNumber)
    {
        if (string.IsNullOrWhiteSpace(accountNumber)) return string.Empty;
        return Regex.Replace(accountNumber, @"\s+", string.Empty).Trim();
    }

    /// <summary>Yêu cầu vai trò Chủ cửa hàng (STORE_OWNER); ném UnauthorizedAccessException nếu tài khoản không đủ quyền.</summary>
    private void RequireOwner()
    {
        if (_tenantContext == null)
            throw new UnauthorizedAccessException("Chỉ chủ cửa hàng được truy cập quản lý tài khoản và két quỹ.");

        TenantRoleGuard.RequireStoreOwner(_tenantContext, "quản lý tài khoản và két quỹ");
    }
}
