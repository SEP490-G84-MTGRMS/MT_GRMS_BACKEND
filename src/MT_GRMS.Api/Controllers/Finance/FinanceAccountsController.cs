using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Api.Common;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Api.Controllers;

[ApiController]
[Route("api/finance-accounts")]
[Authorize(Roles = SystemRoles.HrAllStaffAndOwner)]
public class FinanceAccountsController : BaseApiController
{
    private readonly AppDbContext _db;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IDataProtector _protector;
    private readonly IConfiguration _configuration;
    private readonly ITenantContext? _tenantContext;

    public FinanceAccountsController(
        AppDbContext db,
        IHttpClientFactory httpClientFactory,
        IDataProtectionProvider dataProtectionProvider,
        IConfiguration configuration,
        ITenantContext? tenantContext = null)
    {
        _db = db;
        _httpClientFactory = httpClientFactory;
        _protector = dataProtectionProvider.CreateProtector("MT_GRMS.SePay.ApiToken.v1");
        _configuration = configuration;
        _tenantContext = tenantContext;
    }

    [HttpGet]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<List<FinanceAccountDto>>>> GetAll([FromQuery] Guid? branchId, CancellationToken ct)
    {
        var query = _db.FinanceAccounts.AsNoTracking().Where(x => !x.IsDeleted);
        if (branchId.HasValue) query = query.Where(x => x.BranchId == branchId || x.BranchId == null);
        var branches = await _db.Branches.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var accounts = await query.OrderBy(x => x.AccountType).ThenBy(x => x.AccountName).ToListAsync(ct);
        var usedIds = await GetUsedFinanceAccountIdsAsync(accounts, ct);
        return Ok(ApiResponse<List<FinanceAccountDto>>.Ok(accounts.Select(x => Map(x, branches, usedIds.Contains(x.Id))).ToList()));
    }

    [HttpGet("sepay/transactions")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<IActionResult> GetSepayTransactions(
        [FromQuery] Guid? branchId,
        [FromQuery] Guid? financeAccountId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 9,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = _db.PaymentTransactions.AsNoTracking();

        if (financeAccountId.HasValue && financeAccountId.Value != Guid.Empty)
        {
            query = query.Where(x => x.FinanceAccountId == financeAccountId.Value);
        }
        else if (branchId.HasValue && branchId.Value != Guid.Empty)
        {
            query = query.Where(x => x.BranchId == branchId.Value);
        }

        var totalCount = await query.CountAsync(ct);
        var rawItems = await query.OrderByDescending(x => x.TransactionDate).ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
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
        var accountDict = accountsList.ToDictionary(a => a.Id, a => a);

        var branchIds = rawItems.Where(x => x.BranchId.HasValue).Select(x => x.BranchId!.Value)
            .Union(accountsList.Where(a => a.BranchId.HasValue).Select(a => a.BranchId!.Value))
            .Distinct().ToList();
        var branchNames = await _db.Branches.AsNoTracking()
            .Where(b => branchIds.Contains(b.Id))
            .ToDictionaryAsync(b => b.Id, b => b.Name, ct);

        var items = rawItems.Select(x =>
        {
            var foundAcc = x.FinanceAccountId.HasValue && accountDict.TryGetValue(x.FinanceAccountId.Value, out var a) ? a : null;
            string? accBranchName = null;
            if (foundAcc != null)
            {
                if (foundAcc.BranchId.HasValue && branchNames.TryGetValue(foundAcc.BranchId.Value, out var foundBranchName))
                    accBranchName = foundBranchName;
                else if (!foundAcc.BranchId.HasValue)
                    accBranchName = "Toàn hệ thống";
            }

            return new
            {
                x.Id,
                x.OrderId,
                OrderCode = x.OrderId.HasValue && orderCodes.TryGetValue(x.OrderId.Value, out var code) ? code : null,
                x.BranchId,
                BranchName = x.BranchId.HasValue && branchNames.TryGetValue(x.BranchId.Value, out var orderBranchName) ? orderBranchName : null,
                x.FinanceAccountId,
                AccountName = foundAcc?.AccountName,
                AccountNumber = foundAcc?.AccountNumber,
                AccountHolderName = foundAcc?.AccountHolderName,
                BankName = foundAcc?.BankName,
                BankCode = foundAcc?.BankCode,
                AccountBranchId = foundAcc?.BranchId,
                AccountBranchName = accBranchName,
                x.BankTransactionId,
                TransactionDate = DateTime.SpecifyKind(x.TransactionDate, DateTimeKind.Utc),
                x.AmountIn,
                x.TransactionContent,
                x.ReferenceNumber,
                x.Gateway,
                x.VerifiedBySepayApi
            };
        }).ToList();

        return Ok(ApiResponse<object>.Ok(new { items, totalCount, page, pageSize }));
    }

    [HttpGet("{id:guid}/sepay/transactions")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public Task<IActionResult> GetSepayTransactionsByAccount(Guid id, [FromQuery] int page = 1, [FromQuery] int pageSize = 9, CancellationToken ct = default)
    {
        return GetSepayTransactions(null, id, page, pageSize, ct);
    }

    [HttpGet("vietqr-default")]
    [Authorize(Roles = SystemRoles.HrAllStaffAndOwner)]
    public async Task<ActionResult<ApiResponse<VietQrAccountDto>>> GetVietQrDefault([FromQuery] Guid? branchId, CancellationToken ct)
    {
        var effectiveBranchId = branchId;
        var isOwner = User?.IsInRole(SystemRoles.StoreOwner) == true ||
                      string.Equals(_tenantContext?.CurrentRole, SystemRoles.StoreOwner, StringComparison.OrdinalIgnoreCase);
        var isStaffOrEmployee = User?.IsInRole(SystemRoles.Staff) == true ||
                                User?.IsInRole(SystemRoles.Employee) == true ||
                                string.Equals(_tenantContext?.CurrentRole, SystemRoles.Staff, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(_tenantContext?.CurrentRole, SystemRoles.Employee, StringComparison.OrdinalIgnoreCase);

        if (!isOwner && isStaffOrEmployee)
        {
            var staffBranchId = ResolveCallerBranchId();
            if (!staffBranchId.HasValue || staffBranchId.Value == Guid.Empty)
            {
                return Forbid();
            }
            if (branchId.HasValue && branchId.Value != staffBranchId.Value)
            {
                return Forbid();
            }
            effectiveBranchId = staffBranchId.Value;
        }

        var branch = effectiveBranchId.HasValue
            ? await _db.Branches.AsNoTracking().FirstOrDefaultAsync(x => x.Id == effectiveBranchId.Value && !x.IsDeleted, ct)
            : null;
        var account = branch?.CurrentBankFinanceAccountId is Guid bankId
            ? await _db.FinanceAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == bankId &&
                x.TenantId == branch.TenantId && x.BranchId == branch.Id &&
                x.AccountType == FinanceAccountType.Bank && x.IsActive && !x.IsDeleted, ct)
            : null;
        if (branch == null || account == null)
            return NotFound(ApiResponse<VietQrAccountDto>.Fail("VIETQR_ACCOUNT_NOT_CONFIGURED", "Chi nhánh chưa có tài khoản ngân hàng đang hoạt động để nhận VietQR."));
        var isSepayAuto = await _db.Tenants.AnyAsync(x => x.Id == branch.TenantId && x.IsSepayEnabled && !x.IsDeleted, ct)
            && string.Equals(account.SepayConnectionStatus, "Connected", StringComparison.OrdinalIgnoreCase);
        return Ok(ApiResponse<VietQrAccountDto>.Ok(new(
            account.Id,
            account.BankCode ?? string.Empty,
            account.BankName ?? string.Empty,
            account.AccountNumber ?? string.Empty,
            account.AccountHolderName ?? string.Empty,
            isSepayAuto,
            isSepayAuto ? "SEPAY_AUTO" : "MANUAL")));
    }

    [HttpPost]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<FinanceAccountDto>>> Create([FromBody] SaveFinanceAccountRequest request, CancellationToken ct)
    {
        var validation = await ValidateRequest(request, null, ct);
        if (validation != null) return BadRequest(ApiResponse<FinanceAccountDto>.Fail("FINANCE_ACCOUNT_INVALID", validation));

        var account = new FinanceAccount { IsActive = request.IsActive };
        Apply(account, request);
        // Hỗ trợ 2 chế độ cho tài khoản ngân hàng:
        // - VietQR thủ công (IsActive = true, SepayConnectionStatus = "NotConfigured"): dùng ngay, không cần SePay.
        // - Chờ kết nối SePay (IsActive = false, SepayConnectionStatus = "NotConfigured"): kích hoạt tự động sau khi kết nối SePay thành công.
        if (account.AccountType == FinanceAccountType.Bank)
        {
            account.IsActive = request.IsActive;
            account.SepayConnectionStatus = "NotConfigured";
            if (account.IsActive)
            {
                account.IsDefaultForVietQr = true;
            }
        }

        var isActivatingCashFund = account.IsActive
            && (account.AccountType == FinanceAccountType.Safe || account.AccountType == FinanceAccountType.Till)
            && account.BranchId.HasValue;

        var isActivatingBank = account.IsActive
            && account.AccountType == FinanceAccountType.Bank
            && account.BranchId.HasValue;

        if (isActivatingCashFund &&
            await _db.FinanceAccounts.AnyAsync(
                x => x.BranchId == account.BranchId && x.AccountType == account.AccountType && x.IsActive && !x.IsDeleted && x.ActiveShiftId.HasValue,
                ct))
        {
            return Conflict(ApiResponse<FinanceAccountDto>.Fail(
                "FINANCE_ACCOUNT_SHIFT_OPEN",
                "Không thể tạo hoặc kích hoạt két mới vì két hiện tại của chi nhánh đang có ca POS mở.",
                409));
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
            await EnsureSingleDefault(account, ct);
            _db.FinanceAccounts.Add(account);
            await _db.SaveChangesAsync(ct);
        }

        return Ok(ApiResponse<FinanceAccountDto>.Ok(Map(account, await BranchNames(ct), hasTransactions: false), "Đã thêm tài khoản/két quỹ."));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<FinanceAccountDto>>> Update(Guid id, [FromBody] SaveFinanceAccountRequest request, CancellationToken ct)
    {
        var account = await _db.FinanceAccounts.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (account == null) return NotFound(ApiResponse<FinanceAccountDto>.Fail("FINANCE_ACCOUNT_NOT_FOUND", "Không tìm thấy tài khoản/két quỹ."));
        var validation = await ValidateRequest(request, id, ct);
        if (validation != null) return BadRequest(ApiResponse<FinanceAccountDto>.Fail("FINANCE_ACCOUNT_INVALID", validation));
        var requestedType = Enum.Parse<FinanceAccountType>(request.AccountType, true);
        if (requestedType != account.AccountType)
            return Conflict(ApiResponse<FinanceAccountDto>.Fail("ACCOUNT_TYPE_IMMUTABLE", "Không thể thay đổi loại tài khoản/két sau khi đã tạo."));

        var hasTransactions = await HasTransactionsAsync(account, ct);
        if (hasTransactions)
            return Conflict(ApiResponse<FinanceAccountDto>.Fail(
                "FINANCE_ACCOUNT_LOCKED_BY_TRANSACTIONS",
                "Tài khoản/két quỹ đã phát sinh giao dịch không thể chỉnh sửa."));

        var normalizedNewBankCode = NormalizeBankCode(request.BankCode);
        var normalizedOldBankCode = NormalizeBankCode(account.BankCode);
        var normalizedNewAccountNumber = NormalizeBankAccountNumber(request.AccountNumber);
        var bankIdentityChanged = account.AccountType == FinanceAccountType.Bank &&
            (!string.Equals(normalizedOldBankCode, normalizedNewBankCode, StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(account.AccountNumber ?? string.Empty, normalizedNewAccountNumber, StringComparison.Ordinal));
        var branchChanged = account.BranchId != request.BranchId;
        if (account.ActiveShiftId.HasValue && (!request.IsActive || branchChanged))
            return Conflict(ApiResponse<FinanceAccountDto>.Fail("FINANCE_ACCOUNT_SHIFT_OPEN", "Không thể ngừng hoặc chuyển chi nhánh két đang có ca POS mở.", 409));
        if (request.IsActive && (account.AccountType == FinanceAccountType.Safe || account.AccountType == FinanceAccountType.Till) && request.BranchId.HasValue &&
            await _db.FinanceAccounts.AnyAsync(x => x.Id != account.Id && x.BranchId == request.BranchId && x.AccountType == account.AccountType && x.IsActive && !x.IsDeleted && x.ActiveShiftId.HasValue, ct))
            return Conflict(ApiResponse<FinanceAccountDto>.Fail("FINANCE_ACCOUNT_SHIFT_OPEN", "Không thể kích hoạt két mới vì két hiện tại của chi nhánh đang có ca POS mở.", 409));

        var previousBranchId = account.BranchId;
        var isActivatingCashFund = request.IsActive
            && (account.AccountType == FinanceAccountType.Safe || account.AccountType == FinanceAccountType.Till)
            && request.BranchId.HasValue;

        if (isActivatingCashFund)
        {
            await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
            await DeactivateOtherCashFundsAsync(account.Id, request.BranchId!.Value, account.AccountType, ct);
            await _db.SaveChangesAsync(ct);

            Apply(account, request);
            account.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);
        }
        else
        {
            await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
            Apply(account, request);
            if (account.AccountType == FinanceAccountType.Bank)
            {
                account.IsActive = request.IsActive;
                if (bankIdentityChanged)
                {
                    // Đổi ngân hàng hoặc số tài khoản → bắt buộc kết nối lại SePay nếu muốn dùng tự động
                    account.SepayConnectionStatus = "NotConfigured";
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

                if (account.IsActive && account.BranchId.HasValue)
                {
                    account.IsDefaultForVietQr = true;
                    await DeactivateOtherBankAccountsAsync(account.Id, account.BranchId.Value, ct);
                    var branch = await _db.Branches.FirstOrDefaultAsync(x => x.Id == account.BranchId.Value && !x.IsDeleted, ct);
                    if (branch != null) branch.CurrentBankFinanceAccountId = account.Id;
                }
                else if (!account.IsActive && account.BranchId.HasValue)
                {
                    account.IsDefaultForVietQr = false;
                    var branch = await _db.Branches.FirstOrDefaultAsync(x => x.Id == account.BranchId.Value && !x.IsDeleted, ct);
                    if (branch != null && branch.CurrentBankFinanceAccountId == account.Id)
                        branch.CurrentBankFinanceAccountId = null;
                }
            }
            else
            {
                await EnsureSingleDefault(account, ct);
            }
            account.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);
        }

        return Ok(ApiResponse<FinanceAccountDto>.Ok(Map(account, await BranchNames(ct), hasTransactions), "Đã cập nhật tài khoản/két quỹ."));
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<bool>>> Delete(Guid id, CancellationToken ct)
    {
        var account = await _db.FinanceAccounts.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (account == null) return NotFound(ApiResponse<bool>.Fail("FINANCE_ACCOUNT_NOT_FOUND", "Không tìm thấy tài khoản/két quỹ."));

        if (await HasTransactionsAsync(account, ct))
        {
            return Conflict(ApiResponse<bool>.Fail(
                "FINANCE_ACCOUNT_HAS_TRANSACTIONS",
                "Không thể xóa tài khoản/két quỹ đã phát sinh giao dịch, đang có số dư hoặc đang gắn ca POS. Vui lòng chọn Tạm ngưng thay vì xóa.",
                409));
        }

        await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
        account.IsDeleted = true;
        account.IsActive = false;
        account.IsDefaultForVietQr = false;
        account.SepayConnectionStatus = "NotConfigured";
        account.SepayLastError = null;
        account.UpdatedAt = DateTime.UtcNow;

        if (account.AccountType == FinanceAccountType.Bank)
        {
            var linkedBranches = await _db.Branches
                .Where(b => b.CurrentBankFinanceAccountId == account.Id)
                .ToListAsync(ct);
            foreach (var b in linkedBranches)
            {
                b.CurrentBankFinanceAccountId = null;
            }
            await SyncTenantSepayFlagIfNoOtherConnectedAsync(account.TenantId, account.Id, ct);
        }

        await _db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);

        return Ok(ApiResponse<bool>.Ok(true, "Đã xóa tài khoản/két quỹ."));
    }

    [HttpPatch("{id:guid}/status")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<bool>>> SetStatus(Guid id, [FromBody] SetFinanceAccountStatusRequest request, CancellationToken ct)
    {
        var account = await _db.FinanceAccounts.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (account == null) return NotFound(ApiResponse<bool>.Fail("FINANCE_ACCOUNT_NOT_FOUND", "Không tìm thấy tài khoản/két quỹ."));
        if (!request.IsActive && account.AccountType == FinanceAccountType.Till)
        {
            var hasOpenPosShift = account.ActiveShiftId.HasValue || await _db.ShiftZReports.AsNoTracking().AnyAsync(s =>
                !s.IsDeleted &&
                (s.Status == ShiftState.Open || s.Status == ShiftState.Closing) &&
                (s.TillId == account.Id || (account.BranchId.HasValue && s.BranchId == account.BranchId.Value && s.TillId == Guid.Empty)), ct);
            if (hasOpenPosShift)
                return Conflict(ApiResponse<bool>.Fail("FINANCE_ACCOUNT_SHIFT_OPEN", "Không thể ngừng hoạt động két quầy đang có ca POS mở hoặc đang kiểm đếm.", 409));
        }
        else if (!request.IsActive && account.ActiveShiftId.HasValue)
        {
            return Conflict(ApiResponse<bool>.Fail("FINANCE_ACCOUNT_SHIFT_OPEN", "Không thể ngừng két đang có ca POS mở.", 409));
        }

        if (request.IsActive && account.AccountType == FinanceAccountType.Bank &&
            (string.IsNullOrWhiteSpace(account.BankCode) || string.IsNullOrWhiteSpace(account.AccountNumber) ||
             string.IsNullOrWhiteSpace(account.AccountHolderName)))
            return BadRequest(ApiResponse<bool>.Fail("FINANCE_ACCOUNT_INVALID", "Tài khoản ngân hàng cần đủ ngân hàng, số tài khoản và chủ tài khoản."));

        // REQ: Mỗi chi nhánh duy trì 01 Két sắt và 01 Két quầy hoạt động; khi đổi sang két khác thì két cũ tự động tắt (trừ khi két cũ đang có ca mở)
        if (request.IsActive && (account.AccountType == FinanceAccountType.Safe || account.AccountType == FinanceAccountType.Till) && account.BranchId.HasValue)
        {
            var others = await _db.FinanceAccounts
                .Where(x => x.Id != account.Id && x.BranchId == account.BranchId && x.AccountType == account.AccountType && x.IsActive && !x.IsDeleted)
                .ToListAsync(ct);

            if (account.AccountType == FinanceAccountType.Till && others.Count > 0)
            {
                var otherIds = others.Select(o => o.Id).ToList();
                var otherHasOpenShift = others.Any(o => o.ActiveShiftId.HasValue) || await _db.ShiftZReports.AsNoTracking().AnyAsync(s =>
                    !s.IsDeleted &&
                    (s.Status == ShiftState.Open || s.Status == ShiftState.Closing) &&
                    (s.BranchId == account.BranchId.Value || otherIds.Contains(s.TillId)), ct);
                if (otherHasOpenShift)
                    return Conflict(ApiResponse<bool>.Fail("FINANCE_ACCOUNT_SHIFT_OPEN", "Không thể đổi két quầy khi chi nhánh đang có ca POS mở hoặc đang kiểm đếm.", 409));
            }
            else if (others.Any(o => o.ActiveShiftId.HasValue))
            {
                return Conflict(ApiResponse<bool>.Fail("FINANCE_ACCOUNT_SHIFT_OPEN", "Không thể tắt két đang có ca POS mở để kích hoạt két mới.", 409));
            }

            await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
            foreach (var other in others)
            {
                other.IsActive = false;
                other.UpdatedAt = DateTime.UtcNow;
            }
            if (others.Count > 0)
            {
                await _db.SaveChangesAsync(ct);
            }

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
                account.UpdatedAt = DateTime.UtcNow;
                if (branch != null)
                {
                    branch.CurrentBankFinanceAccountId = account.Id;
                }
            }
            else
            {
                account.IsActive = false;
                account.IsDefaultForVietQr = false;
                account.UpdatedAt = DateTime.UtcNow;
                if (branch != null && branch.CurrentBankFinanceAccountId == account.Id)
                {
                    branch.CurrentBankFinanceAccountId = null;
                }
            }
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
                ? (string.Equals(account.SepayConnectionStatus, "Connected", StringComparison.OrdinalIgnoreCase)
                    ? "Đã kích hoạt tài khoản ngân hàng nhận VietQR tự động qua SePay."
                    : "Đã kích hoạt tài khoản ngân hàng ở chế độ VietQR xác nhận thủ công.")
                : "Đã kích hoạt và chuyển làm két hoạt động chính của chi nhánh.";
        return Ok(ApiResponse<bool>.Ok(true, successMsg));
    }

    [HttpPost("{id:guid}/sepay/connect")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<SepayConnectionDto>>> ConnectSepay(Guid id, [FromBody] ConnectSepayRequest request, CancellationToken ct)
    {
        var account = await _db.FinanceAccounts.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (account == null || account.AccountType != FinanceAccountType.Bank)
            return NotFound(ApiResponse<SepayConnectionDto>.Fail("BANK_ACCOUNT_NOT_FOUND", "Không tìm thấy tài khoản ngân hàng."));
        if (string.IsNullOrWhiteSpace(request.ApiToken))
            return BadRequest(ApiResponse<SepayConnectionDto>.Fail("SEPAY_TOKEN_REQUIRED", "API Token SePay là bắt buộc."));

        try
        {
            var trimmedToken = request.ApiToken.Trim();
            await VerifySepayAccountAsync(trimmedToken, account.AccountNumber ?? string.Empty, ct);
            var tenant = await _db.Tenants.FirstOrDefaultAsync(x => x.Id == account.TenantId && !x.IsDeleted, ct);
            if (tenant == null) return NotFound(ApiResponse<SepayConnectionDto>.Fail("TENANT_NOT_FOUND", "Không tìm thấy cửa hàng."));
            tenant.SepayApiKeyEncrypted = "DP:" + _protector.Protect(trimmedToken);
            tenant.SepayWebhookSecret = string.IsNullOrWhiteSpace(tenant.SepayWebhookSecret)
                ? Convert.ToHexString(Guid.NewGuid().ToByteArray()) : tenant.SepayWebhookSecret;
            tenant.IsSepayEnabled = true;
            account.SepayConnectionStatus = "Connected";
            account.SepayLastVerifiedAtUtc = DateTime.UtcNow;
            account.SepayLastError = null;
            account.IsDefaultForVietQr = true;
            if (account.BranchId.HasValue)
            {
                await DeactivateOtherBankAccountsAsync(account.Id, account.BranchId.Value, ct);
            }
            else
            {
                await EnsureSingleDefault(account, ct);
            }
            account.IsActive = true;
            account.UpdatedAt = DateTime.UtcNow;
            if (account.BranchId.HasValue)
            {
                var branch = await _db.Branches.FirstOrDefaultAsync(x => x.Id == account.BranchId.Value, ct);
                if (branch != null)
                {
                    branch.CurrentBankFinanceAccountId = account.Id;
                }
            }
            await _db.SaveChangesAsync(ct);
            var publicBase = _configuration["SePay:PublicWebhookBaseUrl"]?.TrimEnd('/');
            string webhookUrl;
            if (!string.IsNullOrWhiteSpace(publicBase))
            {
                webhookUrl = publicBase.EndsWith("/api", StringComparison.OrdinalIgnoreCase)
                    ? $"{publicBase}/payments/sepay-webhook"
                    : $"{publicBase}/api/payments/sepay-webhook";
            }
            else
            {
                webhookUrl = $"{Request.Scheme}://{Request.Host}/api/payments/sepay-webhook";
            }
            return Ok(ApiResponse<SepayConnectionDto>.Ok(new("Connected", account.SepayLastVerifiedAtUtc, null, webhookUrl, tenant.SepayWebhookSecret), "Kết nối SePay thành công."));
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException)
        {
            account.SepayConnectionStatus = "Error";
            account.SepayLastError = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
            account.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return BadRequest(ApiResponse<SepayConnectionDto>.Fail("SEPAY_VERIFICATION_FAILED", $"Không thể xác minh SePay: {account.SepayLastError}"));
        }
    }

    [HttpDelete("{id:guid}/sepay")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<bool>>> DisconnectSepay(Guid id, CancellationToken ct)
    {
        var account = await _db.FinanceAccounts.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (account == null || account.AccountType != FinanceAccountType.Bank) return NotFound(ApiResponse<bool>.Fail("BANK_ACCOUNT_NOT_FOUND", "Không tìm thấy tài khoản ngân hàng."));
        var wasConfigured = string.Equals(account.SepayConnectionStatus, "Connected", StringComparison.OrdinalIgnoreCase)
            || string.Equals(account.SepayConnectionStatus, "Paused", StringComparison.OrdinalIgnoreCase)
            || account.SepayLastVerifiedAtUtc.HasValue;
        // Giữ lại cấu hình SePay đã xác minh (trạng thái Paused) để chủ tiệm có thể bật lại bằng 1 click mà không phải nhập lại API Token / Webhook.
        account.SepayConnectionStatus = wasConfigured ? "Paused" : "NotConfigured";
        account.SepayLastError = null;
        var hasOtherSepayBank = await _db.FinanceAccounts.AnyAsync(
            x => x.Id != account.Id && !x.IsDeleted && x.AccountType == FinanceAccountType.Bank && x.SepayConnectionStatus == "Connected",
            ct);
        var tenant = await _db.Tenants.FirstOrDefaultAsync(x => x.Id == account.TenantId && !x.IsDeleted, ct);
        if (tenant != null && !hasOtherSepayBank) tenant.IsSepayEnabled = false;
        // Giữ nguyên branch.CurrentBankFinanceAccountId nếu tài khoản vẫn đang IsActive để chuyển mượt sang chế độ VietQR xác nhận thủ công.
        if (!account.IsActive)
        {
            var branch = await _db.Branches.FirstOrDefaultAsync(x => x.CurrentBankFinanceAccountId == account.Id, ct);
            if (branch != null) branch.CurrentBankFinanceAccountId = null;
        }
        account.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(ApiResponse<bool>.Ok(true, "Đã chuyển sang VietQR thủ công. Cấu hình SePay vẫn được lưu để bật lại bất cứ lúc nào."));
    }

    [HttpPost("{id:guid}/sepay/resume")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<bool>>> ResumeSepay(Guid id, CancellationToken ct)
    {
        var account = await _db.FinanceAccounts.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (account == null || account.AccountType != FinanceAccountType.Bank)
            return NotFound(ApiResponse<bool>.Fail("BANK_ACCOUNT_NOT_FOUND", "Không tìm thấy tài khoản ngân hàng."));

        var tenant = await _db.Tenants.FirstOrDefaultAsync(x => x.Id == account.TenantId && !x.IsDeleted, ct);
        if (tenant == null)
            return NotFound(ApiResponse<bool>.Fail("TENANT_NOT_FOUND", "Không tìm thấy cửa hàng."));

        if (string.IsNullOrWhiteSpace(tenant.SepayApiKeyEncrypted) ||
            (!string.Equals(account.SepayConnectionStatus, "Paused", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(account.SepayConnectionStatus, "Connected", StringComparison.OrdinalIgnoreCase)))
        {
            return BadRequest(ApiResponse<bool>.Fail("SEPAY_TOKEN_REQUIRED", "Tài khoản chưa có cấu hình SePay được lưu. Vui lòng kết nối lại bằng API Token SePay."));
        }

        var storedToken = TryUnprotectSepayToken(tenant.SepayApiKeyEncrypted);
        if (string.IsNullOrWhiteSpace(storedToken))
        {
            return BadRequest(ApiResponse<bool>.Fail("SEPAY_TOKEN_REQUIRED", "Không thể đọc API Token SePay đã lưu. Vui lòng nhập lại API Token để kết nối."));
        }

        try
        {
            await VerifySepayAccountAsync(storedToken, account.AccountNumber ?? string.Empty, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException)
        {
            account.SepayConnectionStatus = "Error";
            account.SepayLastError = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
            account.UpdatedAt = DateTime.UtcNow;
            await SyncTenantSepayFlagIfNoOtherConnectedAsync(account.TenantId, account.Id, ct);
            await _db.SaveChangesAsync(ct);
            return BadRequest(ApiResponse<bool>.Fail("SEPAY_VERIFICATION_FAILED", $"Không thể bật lại SePay do xác minh thất bại: {account.SepayLastError}"));
        }

        await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
        tenant.IsSepayEnabled = true;
        tenant.UpdatedAt = DateTime.UtcNow;
        account.SepayConnectionStatus = "Connected";
        account.SepayLastVerifiedAtUtc = DateTime.UtcNow;
        account.SepayLastError = null;
        account.IsActive = true;
        account.IsDefaultForVietQr = true;
        account.UpdatedAt = DateTime.UtcNow;

        if (account.BranchId.HasValue)
        {
            await DeactivateOtherBankAccountsAsync(account.Id, account.BranchId.Value, ct);
            var branch = await _db.Branches.FirstOrDefaultAsync(x => x.Id == account.BranchId.Value && !x.IsDeleted, ct);
            if (branch != null)
            {
                branch.CurrentBankFinanceAccountId = account.Id;
            }
        }

        await _db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);

        return Ok(ApiResponse<bool>.Ok(true, "Đã xác minh và bật lại chế độ SePay tự động bằng cấu hình đã lưu."));
    }

    [HttpPost("{id:guid}/sepay/verify")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<SepayConnectionDto>>> VerifySepay(Guid id, CancellationToken ct)
    {
        var account = await _db.FinanceAccounts.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (account == null || account.AccountType != FinanceAccountType.Bank)
            return NotFound(ApiResponse<SepayConnectionDto>.Fail("BANK_ACCOUNT_NOT_FOUND", "Không tìm thấy tài khoản ngân hàng."));

        var tenant = await _db.Tenants.FirstOrDefaultAsync(x => x.Id == account.TenantId && !x.IsDeleted, ct);
        if (tenant == null)
            return NotFound(ApiResponse<SepayConnectionDto>.Fail("TENANT_NOT_FOUND", "Không tìm thấy cửa hàng."));

        var storedToken = TryUnprotectSepayToken(tenant.SepayApiKeyEncrypted);
        if (string.IsNullOrWhiteSpace(storedToken))
        {
            account.SepayConnectionStatus = "Error";
            account.SepayLastError = "Chưa có API Token SePay hợp lệ được lưu. Vui lòng kết nối lại bằng API Token.";
            account.UpdatedAt = DateTime.UtcNow;
            await SyncTenantSepayFlagIfNoOtherConnectedAsync(account.TenantId, account.Id, ct);
            await _db.SaveChangesAsync(ct);
            return BadRequest(ApiResponse<SepayConnectionDto>.Fail("SEPAY_TOKEN_REQUIRED", account.SepayLastError));
        }

        try
        {
            await VerifySepayAccountAsync(storedToken, account.AccountNumber ?? string.Empty, ct);
            account.SepayConnectionStatus = "Connected";
            account.SepayLastVerifiedAtUtc = DateTime.UtcNow;
            account.SepayLastError = null;
            account.UpdatedAt = DateTime.UtcNow;
            tenant.IsSepayEnabled = true;
            await _db.SaveChangesAsync(ct);
            return Ok(ApiResponse<SepayConnectionDto>.Ok(
                new("Connected", account.SepayLastVerifiedAtUtc, null, null, tenant.SepayWebhookSecret),
                "Kết nối SePay đang hoạt động bình thường."));
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException)
        {
            account.SepayConnectionStatus = "Error";
            account.SepayLastError = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
            account.UpdatedAt = DateTime.UtcNow;
            await SyncTenantSepayFlagIfNoOtherConnectedAsync(account.TenantId, account.Id, ct);
            await _db.SaveChangesAsync(ct);
            return BadRequest(ApiResponse<SepayConnectionDto>.Fail(
                "SEPAY_VERIFICATION_FAILED",
                $"Kết nối SePay đang bị gián đoạn: {account.SepayLastError}"));
        }
    }

    private async Task<string?> ValidateRequest(SaveFinanceAccountRequest request, Guid? excludeId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.AccountName)) return "Tên tài khoản/két là bắt buộc.";
        if (!Enum.TryParse<FinanceAccountType>(request.AccountType, true, out var type) || type is FinanceAccountType.Transit or FinanceAccountType.Suspense)
            return "Loại tài khoản chỉ được là Till, Safe hoặc Bank.";
        if (type != FinanceAccountType.Bank && !request.BranchId.HasValue) return "Két quầy và két sắt phải thuộc một chi nhánh.";
        if (type == FinanceAccountType.Bank)
        {
            if (!request.BranchId.HasValue || string.IsNullOrWhiteSpace(request.BankCode) || string.IsNullOrWhiteSpace(request.AccountNumber) || string.IsNullOrWhiteSpace(request.AccountHolderName))
                return "Tài khoản ngân hàng cần đủ chi nhánh, ngân hàng, số tài khoản và chủ tài khoản.";

            var normalizedBankCode = NormalizeBankCode(request.BankCode);
            var normalizedAccountNumber = NormalizeBankAccountNumber(request.AccountNumber);
            var normalizedHolder = request.AccountHolderName.Trim();

            if (!System.Text.RegularExpressions.Regex.IsMatch(normalizedAccountNumber, "^[0-9]{6,19}$"))
                return "Số tài khoản ngân hàng chỉ được gồm 6 đến 19 chữ số (không chứa chữ cái hoặc ký tự đặc biệt).";
            if (normalizedHolder.Length < 2 || normalizedHolder.Length > 100)
                return "Tên chủ tài khoản phải từ 2 đến 100 ký tự.";

            // Chỉ báo trùng khi CÙNG ngân hàng VÀ CÙNG số tài khoản (khác ngân hàng được phép trùng số, VD số điện thoại)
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
        if (request.BranchId.HasValue && !await _db.Branches.AnyAsync(x => x.Id == request.BranchId && !x.IsDeleted, ct)) return "Chi nhánh không tồn tại.";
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
            : System.Text.RegularExpressions.Regex.Replace(accountNumber, @"\s+", string.Empty).Trim();

    private static void Apply(FinanceAccount account, SaveFinanceAccountRequest request)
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
            // Non-bank cash funds (Till/Safe) must never retain bank metadata.
            account.BankCode = null;
            account.BankName = null;
            account.AccountNumber = null;
            account.AccountHolderName = null;
            account.IsDefaultForVietQr = false;
            account.IsActive = request.IsActive;
        }
    }

    private async Task DeactivateOtherCashFundsAsync(Guid excludeId, Guid branchId, FinanceAccountType accountType, CancellationToken ct)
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
            .Where(x => x.Id != excludeId && x.BranchId == branchId && x.AccountType == FinanceAccountType.Bank && (x.IsActive || x.IsDefaultForVietQr) && !x.IsDeleted)
            .ToListAsync(ct);
        foreach (var other in others)
        {
            other.IsActive = false;
            other.IsDefaultForVietQr = false;
            other.UpdatedAt = DateTime.UtcNow;
        }
    }

    private Guid? ResolveCallerBranchId()
    {
        if (_tenantContext?.CurrentBranchId is Guid ctxBranchId && ctxBranchId != Guid.Empty)
        {
            return ctxBranchId;
        }

        var claimValue = User?.FindFirst("branchId")?.Value
            ?? User?.FindFirst("BranchId")?.Value
            ?? User?.FindFirst("branch_id")?.Value;
        return Guid.TryParse(claimValue, out var parsed) && parsed != Guid.Empty ? parsed : null;
    }

    private async Task EnsureSingleDefault(FinanceAccount account, CancellationToken ct)
    {
        if (account.AccountType == FinanceAccountType.Bank)
        {
            if (!account.IsDefaultForVietQr) return;
            var others = await _db.FinanceAccounts.Where(x => x.Id != account.Id && x.AccountType == FinanceAccountType.Bank && x.BranchId == account.BranchId && x.IsDefaultForVietQr).ToListAsync(ct);
            foreach (var other in others) other.IsDefaultForVietQr = false;
        }
        else if ((account.AccountType == FinanceAccountType.Safe || account.AccountType == FinanceAccountType.Till) && account.IsActive && account.BranchId.HasValue)
        {
            var others = await _db.FinanceAccounts
                .Where(x => x.Id != account.Id && x.BranchId == account.BranchId && x.AccountType == account.AccountType && x.IsActive && !x.IsDeleted)
                .ToListAsync(ct);
            foreach (var other in others)
            {
                other.IsActive = false;
                other.UpdatedAt = DateTime.UtcNow;
            }
        }
    }

    private async Task<Dictionary<Guid, string>> BranchNames(CancellationToken ct) => await _db.Branches.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);

    private static bool ContainsAccountNumber(JsonElement element, string accountNumber)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if ((property.NameEquals("account_number") || property.NameEquals("accountNumber")) &&
                    property.Value.ValueKind == JsonValueKind.String &&
                    string.Equals(property.Value.GetString(), accountNumber, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (ContainsAccountNumber(property.Value, accountNumber)) return true;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray()) if (ContainsAccountNumber(item, accountNumber)) return true;
        }
        return false;
    }

    private async Task<HashSet<Guid>> GetUsedFinanceAccountIdsAsync(IReadOnlyList<FinanceAccount> accounts, CancellationToken ct)
    {
        var used = new HashSet<Guid>();
        if (accounts.Count == 0) return used;

        foreach (var a in accounts)
        {
            if (a.CurrentBalance != 0m || a.ActiveShiftId.HasValue)
                used.Add(a.Id);
        }

        var ids = accounts.Select(a => a.Id).ToList();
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

        var shiftTillIds = await _db.ShiftZReports.AsNoTracking()
            .Where(s => ids.Contains(s.TillId))
            .Select(s => s.TillId)
            .Distinct()
            .ToListAsync(ct);
        foreach (var id in shiftTillIds) used.Add(id);

        var shiftDestIds = await _db.ShiftZReports.AsNoTracking()
            .Where(s => s.DestinationFundId.HasValue && ids.Contains(s.DestinationFundId.Value))
            .Select(s => s.DestinationFundId!.Value)
            .Distinct()
            .ToListAsync(ct);
        foreach (var id in shiftDestIds) used.Add(id);

        return used;
    }

    private async Task<bool> HasTransactionsAsync(FinanceAccount account, CancellationToken ct)
    {
        var used = await GetUsedFinanceAccountIdsAsync(new[] { account }, ct);
        return used.Contains(account.Id);
    }

    private async Task SyncTenantSepayFlagIfNoOtherConnectedAsync(string tenantId, Guid excludeAccountId, CancellationToken ct)
    {
        var hasOtherSepayBank = await _db.FinanceAccounts.AnyAsync(
            x => x.Id != excludeAccountId && !x.IsDeleted && x.AccountType == FinanceAccountType.Bank && x.SepayConnectionStatus == "Connected",
            ct);
        if (!hasOtherSepayBank)
        {
            var tenant = await _db.Tenants.FirstOrDefaultAsync(x => x.Id == tenantId && !x.IsDeleted, ct);
            if (tenant != null) tenant.IsSepayEnabled = false;
        }
    }

    private string? TryUnprotectSepayToken(string? storedValue)
    {
        if (string.IsNullOrWhiteSpace(storedValue)) return null;
        if (storedValue.StartsWith("DP:", StringComparison.Ordinal))
        {
            try { return _protector.Unprotect(storedValue[3..]); }
            catch { return null; }
        }
        return storedValue.StartsWith("AES256:", StringComparison.Ordinal) ? null : storedValue.Trim();
    }

    private async Task VerifySepayAccountAsync(string apiToken, string accountNumber, CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient()
            ?? throw new InvalidOperationException("Không thể khởi tạo kết nối HTTP tới SePay.");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiToken);
        var testMode = SePayTestMode.IsEnabled(_configuration);
        var url = testMode ? SePayTestMode.BankAccountsUrl(accountNumber) : "https://my.sepay.vn/userapi/bankaccounts/list?limit=100";
        using var response = await client.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("Không kết nối được SePay.");
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (!(testMode
            ? SePayTestMode.ContainsAccount(payload.RootElement, accountNumber)
            : ContainsAccountNumber(payload.RootElement, accountNumber)))
            throw new InvalidOperationException("Số tài khoản chưa được liên kết trong tài khoản SePay này.");
    }

    private static FinanceAccountDto Map(FinanceAccount x, IReadOnlyDictionary<Guid, string> branches, bool hasTransactions = false) => new(
        x.Id,
        x.BranchId,
        x.BranchId.HasValue && branches.TryGetValue(x.BranchId.Value, out var name) ? name : "Toàn hệ thống",
        x.AccountName,
        x.AccountType.ToString(),
        x.BankCode,
        x.BankName,
        Mask(x.AccountNumber),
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
    private static string? Mask(string? value) => string.IsNullOrWhiteSpace(value) ? value : value.Length <= 4 ? value : $"**** {value[^4..]}";
}

public record FinanceAccountDto(
    Guid Id,
    Guid? BranchId,
    string BranchName,
    string AccountName,
    string AccountType,
    string? BankCode,
    string? BankName,
    string? MaskedAccountNumber,
    string? AccountHolderName,
    decimal CurrentBalance,
    bool IsActive,
    bool IsDefaultForVietQr,
    string SepayConnectionStatus,
    DateTime? SepayLastVerifiedAtUtc,
    string? SepayLastError,
    string? AccountNumber = null,
    bool HasTransactions = false,
    bool CanEditIdentity = false,
    bool CanDelete = false);
public record SaveFinanceAccountRequest(string AccountName, string AccountType, Guid? BranchId, string? BankCode, string? BankName, string? AccountNumber, string? AccountHolderName, bool IsDefaultForVietQr, bool IsActive = true);
public record SetFinanceAccountStatusRequest(bool IsActive);
public record ConnectSepayRequest(string ApiToken);
public record SepayConnectionDto(string Status, DateTime? VerifiedAtUtc, string? Error, string? WebhookUrl, string? WebhookAuthenticationKey);
public record VietQrAccountDto(Guid Id, string BankCode, string BankName, string AccountNumber, string AccountHolderName, bool IsSepayEnabled = false, string VerificationMode = "MANUAL");
