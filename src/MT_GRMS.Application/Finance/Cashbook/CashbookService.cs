using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Cashbook;

/// <summary>
/// Dịch vụ Sổ quỹ (CashbookService) được tách thành 4 file partial theo đúng vai trò:
/// 1. CashbookService.cs          : Hàm lõi cập nhật số dư + quản lý danh mục quỹ + phân loại tự động.
/// 2. CashbookService.Vouchers.cs : Lập phiếu thu/chi thủ công, nộp thuế, đảo bút toán.
/// 3. CashbookService.Transfers.cs: Chuyển quỹ nội bộ hợp nhất (Két sắt / Két quầy / Ngân hàng).
/// 4. CashbookService.Queries.cs  : Tra cứu sổ quỹ phân trang theo bộ lọc.
/// </summary>
public partial class CashbookService : ICashbookService
{
    /// <summary>Kết quả phân loại danh mục &amp; cờ thuế HKD cho một bút toán Sổ quỹ.</summary>
    private sealed record EntryClassification(
        string CategoryCode,
        string CategoryName,
        bool IsTaxApplicable);

    /// <summary>
    /// Gói tham số ghi 1 bút toán biến động tiền vào bảng CashbookEntries.
    /// Gom nhóm thành record để người gọi truyền theo tên field rõ ràng (thay cho 15 tham số rời rạc trước đây).
    /// </summary>
    private sealed record CashMovementInput(
        CashbookEntryType EntryType,
        decimal Amount,
        string SourceType,
        string ReferenceCode,
        string Description,
        Guid? SourceId = null,
        EntryClassification? Classification = null,
        Guid? OperationId = null,
        Guid? ShiftId = null,
        CounterpartyType? CounterpartyType = null,
        string? CounterpartyName = null,
        string? CustomEntryCode = null,
        DateTime? OccurredAtUtc = null,
        string? InsufficientFundsErrorCode = null,
        Guid? BranchId = null,
        bool AllowInactiveAccount = false);

    private readonly ICashbookRepository _cashbookRepo;
    private readonly IRepository<FinanceAccount> _accountRepo;
    private readonly ITenantContext _tenantContext;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IRepository<Branch>? _branchRepo;
    private readonly Tax.ITaxPeriodLockGuard? _taxPeriodLockGuard;

    public CashbookService(
        ICashbookRepository cashbookRepo,
        IRepository<FinanceAccount> accountRepo,
        ITenantContext tenantContext,
        IUnitOfWork unitOfWork,
        IRepository<Branch>? branchRepo = null,
        Tax.ITaxPeriodLockGuard? taxPeriodLockGuard = null)
    {
        _cashbookRepo = cashbookRepo;
        _accountRepo = accountRepo;
        _tenantContext = tenantContext;
        _unitOfWork = unitOfWork;
        _branchRepo = branchRepo;
        _taxPeriodLockGuard = taxPeriodLockGuard;
    }

    // =========================================================================
    // 1. GHI SỔ QUỸ TỰ ĐỘNG TỪ CÁC PHÂN HỆ (POS, CHI PHÍ, LƯƠNG, CÔNG NỢ...)
    // =========================================================================

    /// <summary>
    /// Ghi nhận một khoản CHI tự động từ phân hệ khác và trừ số dư quỹ trong transaction.
    /// </summary>
    public Task<CashbookEntryResponse> DisburseCashAsync(
        Guid accountId,
        FinanceAccountType accountType,
        decimal amount,
        string sourceType,
        Guid? sourceId,
        string referenceCode,
        string description,
        CancellationToken ct = default)
    {
        _ = accountType;
        return PostCashMovementAsync(accountId, CashbookEntryType.Payment, amount, sourceType, sourceId, referenceCode, description, null, ct);
    }

    /// <summary>
    /// Ghi nhận một khoản THU tự động từ phân hệ khác và cộng số dư quỹ trong transaction.
    /// </summary>
    public Task<CashbookEntryResponse> ReceiveCashAsync(
        Guid accountId,
        FinanceAccountType accountType,
        decimal amount,
        string sourceType,
        Guid? sourceId,
        string referenceCode,
        string description,
        CancellationToken ct = default)
    {
        _ = accountType;
        return PostCashMovementAsync(accountId, CashbookEntryType.Receipt, amount, sourceType, sourceId, referenceCode, description, null, ct);
    }

    /// <summary>
    /// Ghi nhận một khoản THU tự động có đầy đủ đối tượng nộp và kiểm soát Luật 2 két.
    /// </summary>
    public async Task<CashbookEntryResponse> ReceiveCashAsync(
        SystemCashReceiptRequest request,
        CancellationToken ct = default)
    {
        if (request.Amount <= 0)
            throw new BusinessException("INVALID_AMOUNT", "Số tiền thu phải lớn hơn 0.");

        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var account = await _cashbookRepo.GetAccountWithLockAsync(request.AccountId, token)
                ?? throw new NotFoundException("Không tìm thấy tài khoản quỹ.");

            if (request.DisallowTill && account.AccountType == FinanceAccountType.Till)
            {
                throw new BusinessException(
                    "TILL_DEBT_REPAYMENT_DENIED",
                    "Két quầy chỉ dùng cho bán hàng trong ca nhân viên. Vui lòng chọn Két sắt chi nhánh hoặc Tài khoản ngân hàng để thu nợ.");
            }

            var movement = new CashMovementInput(
                EntryType: CashbookEntryType.Receipt,
                Amount: request.Amount,
                SourceType: request.SourceType,
                ReferenceCode: request.ReferenceCode,
                Description: request.Description,
                SourceId: request.SourceId,
                BranchId: request.BranchId,
                ShiftId: request.ShiftId,
                OperationId: request.OperationId,
                CounterpartyType: request.CounterpartyType,
                CounterpartyName: request.CounterpartyName,
                OccurredAtUtc: request.OccurredAtUtc,
                AllowInactiveAccount: request.AllowInactiveAccount);
            var entry = await RecordCashMovementAsync(account, movement, token);
            await _unitOfWork.SaveChangesAsync(token);
            var creatorName = await ResolveCreatorDisplayNameAsync(entry, token);
            return CashbookMapper.ToEntryResponse(entry, account, creatorName);
        }, ct);
    }

    public async Task<CashbookEntryResponse> DisburseCashAsync(SystemCashDisbursementRequest request, CancellationToken ct = default)
    {
        if (request.Amount <= 0m)
            throw new BusinessException("INVALID_AMOUNT", "Số tiền chi phải lớn hơn 0.");

        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var account = await _cashbookRepo.GetAccountWithLockAsync(request.AccountId, token)
                ?? throw new NotFoundException("Không tìm thấy tài khoản quỹ.");

            var movement = new CashMovementInput(
                EntryType: CashbookEntryType.Payment,
                Amount: request.Amount,
                SourceType: request.SourceType,
                ReferenceCode: request.ReferenceCode,
                Description: request.Description,
                SourceId: request.SourceId,
                BranchId: request.BranchId,
                ShiftId: request.ShiftId,
                OperationId: request.OperationId,
                CounterpartyType: request.CounterpartyType,
                CounterpartyName: request.CounterpartyName,
                OccurredAtUtc: request.OccurredAtUtc,
                AllowInactiveAccount: request.AllowInactiveAccount,
                InsufficientFundsErrorCode: "INSUFFICIENT_FUNDS");
            var entry = await RecordCashMovementAsync(account, movement, token);
            await _unitOfWork.SaveChangesAsync(token);
            var creatorName = await ResolveCreatorDisplayNameAsync(entry, token);
            return CashbookMapper.ToEntryResponse(entry, account, creatorName);
        }, ct);
    }

    private async Task<CashbookEntryResponse> PostCashMovementAsync(
        Guid accountId,
        CashbookEntryType entryType,
        decimal amount,
        string sourceType,
        Guid? sourceId,
        string referenceCode,
        string description,
        EntryClassification? classification,
        CancellationToken ct)
    {
        if (amount <= 0)
        {
            var movement = entryType == CashbookEntryType.Payment ? "chi" : "thu";
            throw new BusinessException("INVALID_AMOUNT", $"Số tiền {movement} phải lớn hơn 0.");
        }

        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var account = await _cashbookRepo.GetAccountWithLockAsync(accountId, token)
                ?? throw new NotFoundException("Không tìm thấy tài khoản quỹ.");
            var movement = new CashMovementInput(
                EntryType: entryType,
                Amount: amount,
                SourceType: sourceType,
                ReferenceCode: referenceCode,
                Description: description,
                SourceId: sourceId,
                Classification: classification);
            var entry = await RecordCashMovementAsync(account, movement, token);
            await _unitOfWork.SaveChangesAsync(token);
            var creatorName = await ResolveCreatorDisplayNameAsync(entry, token);
            return CashbookMapper.ToEntryResponse(entry, account, creatorName);
        }, ct);
    }

    /// <summary>
    /// HÀM LÕI DUY NHẤT được phép thay đổi FinanceAccount.CurrentBalance và thêm bản ghi CashbookEntry:
    /// Bước 1: Kiểm tra tài khoản quỹ đang hoạt động.
    /// Bước 2: Nếu là chiều Chi (Payment), chặn vượt số dư hiện có (chống âm quỹ).
    /// Bước 3: Cộng/trừ số dư tài khoản và ghi nhận BalanceAfter vào dòng bút toán nối tiếp.
    /// </summary>
    private async Task<CashbookEntry> RecordCashMovementAsync(
        FinanceAccount account,
        CashMovementInput input,
        CancellationToken ct)
    {
        if (account.IsDeleted || (!account.IsActive && !input.AllowInactiveAccount))
        {
            throw new BusinessException("ACCOUNT_INACTIVE", "Tài khoản quỹ đã ngừng hoạt động, không thể ghi sổ.");
        }

        var isPayment = input.EntryType == CashbookEntryType.Payment;
        // Điểm kiểm tra số dư duy nhất cho mọi luồng Chi / Chuyển quỹ / Hủy phiếu (không check lặp ở ngoài)
        if (isPayment && account.CurrentBalance < input.Amount)
        {
            var message = $"Tài khoản '{account.AccountName}' không đủ số dư để chi (Hiện có: {account.CurrentBalance:N0}đ, Yêu cầu: {input.Amount:N0}đ).";
            var errorCode = !string.IsNullOrEmpty(input.InsufficientFundsErrorCode)
                ? input.InsufficientFundsErrorCode
                : "INSUFFICIENT_FUNDS";
            throw new BusinessException(errorCode, message);
        }

        var entryBranchId = account.BranchId
            ?? (input.BranchId.HasValue && input.BranchId.Value != Guid.Empty ? input.BranchId.Value : (Guid?)null)
            ?? (_tenantContext.CurrentBranchId.HasValue && _tenantContext.CurrentBranchId.Value != Guid.Empty
                ? _tenantContext.CurrentBranchId.Value
                : (Guid?)null);

        // Chống giả mạo X-Branch-Id trên tài khoản dùng chung: xác thực chi nhánh phải thuộc Tenant hiện tại
        if (!account.BranchId.HasValue && entryBranchId.HasValue && _branchRepo != null)
        {
            var branch = await _branchRepo.GetByIdAsync(entryBranchId.Value, ct);
            if (branch == null || branch.IsDeleted ||
                (!string.IsNullOrWhiteSpace(_tenantContext.CurrentTenantId) &&
                 !string.Equals(branch.TenantId, _tenantContext.CurrentTenantId, StringComparison.Ordinal)))
            {
                throw new BusinessException("BRANCH_NOT_FOUND", "Chi nhánh gắn với giao dịch không tồn tại hoặc không thuộc cửa hàng hiện tại.");
            }
        }

        account.CurrentBalance += isPayment ? -input.Amount : input.Amount;
        account.UpdatedAt = DateTime.UtcNow;

        return await BuildAndAddEntryAsync(account, entryBranchId, input, ct);
    }

    /// <summary>
    /// Dựng thực thể CashbookEntry đầy đủ metadata và đưa vào DbContext (chưa SaveChanges để dùng chung transaction).
    /// </summary>
    private async Task<CashbookEntry> BuildAndAddEntryAsync(
        FinanceAccount account,
        Guid? branchId,
        CashMovementInput input,
        CancellationToken ct)
    {
        var classification = input.Classification
            ?? InferAutomaticClassification(input.SourceType);

        var entryCode = !string.IsNullOrWhiteSpace(input.CustomEntryCode)
            ? input.CustomEntryCode.Trim()
            : $"CB-{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Random.Shared.Next(1000, 9999)}";

        var entry = new CashbookEntry
        {
            Id = Uuid7.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EntryCode = entryCode.Length > 50 ? entryCode[..50] : entryCode,
            AccountId = account.Id,
            BranchId = branchId,
            OperationId = input.OperationId,
            ShiftId = input.ShiftId,
            EntryType = input.EntryType,
            Amount = input.Amount,
            BalanceAfter = account.CurrentBalance,
            SourceType = input.SourceType,
            CategoryCode = classification.CategoryCode,
            CategoryName = classification.CategoryName,
            CounterpartyType = input.CounterpartyType,
            CounterpartyName = string.IsNullOrWhiteSpace(input.CounterpartyName) ? null : input.CounterpartyName.Trim(),
            IsTaxApplicable = classification.IsTaxApplicable,
            SourceId = input.SourceId,
            ReversedEntryId = input.SourceType is CashbookSourceTypes.Compensating or CashbookSourceTypes.Reversal
                ? input.SourceId
                : null,
            ReferenceCode = input.ReferenceCode,
            Description = input.Description,
            OccurredAtUtc = input.OccurredAtUtc ?? DateTime.UtcNow,
            CreatedBy = _tenantContext.CurrentUserId != Guid.Empty ? _tenantContext.CurrentUserId : null
        };

        await _cashbookRepo.AddAsync(entry, ct);
        return entry;
    }

    // =========================================================================
    // 2. QUẢN LÝ DANH MỤC QUỸ (TILL / SAFE / BANK)
    // =========================================================================

    public async Task<FinanceAccount> GetOrCreateTillAsync(Guid branchId, string tillName, CancellationToken ct = default)
    {
        RequireBranchFundAccess(branchId);
        var existing = (await FindAccountsReadOnlyAsync(
            t => t.BranchId == branchId && t.AccountType == FinanceAccountType.Till && t.IsActive && !t.IsDeleted, ct))
            .OrderBy(t => t.CreatedAt)
            .FirstOrDefault();
        if (existing != null) return existing;

        var till = new FinanceAccount
        {
            TenantId = _tenantContext.CurrentTenantId ?? string.Empty,
            BranchId = branchId,
            AccountType = FinanceAccountType.Till,
            AccountName = tillName,
            CurrentBalance = 0m,
            IsActive = true
        };

        await _accountRepo.AddAsync(till, ct);
        await _unitOfWork.SaveChangesAsync(ct);
        return till;
    }

    public async Task<FinanceAccount?> GetTillByIdAsync(Guid tillId, Guid branchId, CancellationToken ct = default)
    {
        RequireBranchFundAccess(branchId);
        if (tillId == Guid.Empty) return null;

        return (await FindAccountsReadOnlyAsync(
            t => t.Id == tillId && t.BranchId == branchId && t.AccountType == FinanceAccountType.Till && !t.IsDeleted, ct))
            .FirstOrDefault();
    }

    public async Task<FinanceAccount> GetOrCreateSafeAsync(Guid branchId, CancellationToken ct = default)
    {
        RequireBranchFundAccess(branchId);
        var existing = (await FindAccountsReadOnlyAsync(
            s => s.BranchId == branchId && s.AccountType == FinanceAccountType.Safe && s.IsActive && !s.IsDeleted, ct))
            .OrderBy(s => s.CreatedAt)
            .FirstOrDefault();
        if (existing != null) return existing;

        var safe = new FinanceAccount
        {
            Id = Uuid7.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId ?? string.Empty,
            BranchId = branchId,
            AccountType = FinanceAccountType.Safe,
            AccountName = "Két Sắt Chi Nhánh",
            CurrentBalance = 0m,
            IsActive = true
        };

        await _accountRepo.AddAsync(safe, ct);
        await _unitOfWork.SaveChangesAsync(ct);
        return safe;
    }

    public async Task<FinanceAccount> ResolveDisbursementAccountAsync(
        Guid branchId,
        string paymentMethod,
        Guid? cashbookAccountId = null,
        CancellationToken ct = default)
    {
        var normalized = (paymentMethod ?? string.Empty).Trim().ToUpperInvariant();
        var isBank = normalized.Contains("BANK")
            || normalized.Contains("TRANSFER")
            || normalized.Contains("VIETQR")
            || normalized == "QR";

        if (!cashbookAccountId.HasValue)
        {
            return isBank
                ? await GetOrCreateBankAccountAsync(branchId, ct: ct)
                : await GetOrCreateSafeAsync(branchId, ct);
        }

        var account = await _cashbookRepo.GetAccountAsNoTrackingAsync(cashbookAccountId.Value, ct)
            ?? await _accountRepo.GetByIdAsync(cashbookAccountId.Value, ct);
        if (account == null || account.IsDeleted || !account.IsActive)
            throw new NotFoundException("Tài khoản quỹ được chọn không tồn tại hoặc đang ngừng hoạt động.");

        var currentTenantId = _tenantContext.CurrentTenantId;
        if (!string.IsNullOrEmpty(currentTenantId) && account.TenantId != currentTenantId)
            throw new NotFoundException("Tài khoản quỹ được chọn không thuộc cửa hàng hiện tại.");

        if (isBank && account.AccountType != FinanceAccountType.Bank)
            throw new BusinessException("INVALID_CASHBOOK_ACCOUNT", "Phương thức chuyển khoản chỉ áp dụng cho tài khoản ngân hàng.");
        if (!isBank && account.AccountType == FinanceAccountType.Bank)
            throw new BusinessException("INVALID_CASHBOOK_ACCOUNT", "Phương thức tiền mặt không áp dụng cho tài khoản ngân hàng.");
        if (account.BranchId.HasValue && branchId != Guid.Empty && account.BranchId.Value != branchId)
            throw new BusinessException("INVALID_CASHBOOK_ACCOUNT", "Tài khoản quỹ được chọn không thuộc chi nhánh thực hiện giao dịch.");
        // Luật 2 két (BR-CB-03): Không cho phép thanh toán lương/NCC/nhập hàng trực tiếp từ Két quầy POS (Till)
        if (account.AccountType == FinanceAccountType.Till)
            throw new BusinessException("TILL_DISBURSEMENT_DENIED", "Két quầy chỉ dùng cho bán hàng trong ca nhân viên. Vui lòng chọn Két sắt chi nhánh hoặc Tài khoản ngân hàng.");

        return account;
    }

    public async Task<FinanceAccount> GetOrCreateBankAccountAsync(
        Guid? branchId = null,
        string? bankName = null,
        string? accountNumber = null,
        string? accountHolderName = null,
        CancellationToken ct = default)
    {
        RequireBranchFundAccess(branchId);
        var existingBanks = await FindAccountsReadOnlyAsync(b => b.AccountType == FinanceAccountType.Bank && !b.IsDeleted, ct);
        if (_branchRepo != null)
        {
            if (!branchId.HasValue)
                throw new BusinessException("BRANCH_REQUIRED", "Cần chọn chi nhánh để xác định tài khoản ngân hàng.");
            var branch = await _branchRepo.GetByIdAsync(branchId.Value, ct);
            if (branch == null || branch.IsDeleted || branch.TenantId != _tenantContext.CurrentTenantId)
                throw new BusinessException("BRANCH_NOT_FOUND", "Không tìm thấy chi nhánh thuộc cửa hàng.");

            var current = existingBanks.FirstOrDefault(b => b.Id == branch.CurrentBankFinanceAccountId
                && b.TenantId == branch.TenantId && b.BranchId == branch.Id && b.IsActive);
            return current ?? throw new BusinessException("BANK_ACCOUNT_NOT_CONFIGURED", "Chi nhánh chưa chọn tài khoản ngân hàng nhận tiền.");
        }

        var matchedBank = existingBanks.FirstOrDefault(b => b.IsActive && b.BranchId == branchId)
            ?? existingBanks.FirstOrDefault(b => b.BranchId == branchId);
        if (matchedBank != null)
        {
            if (!matchedBank.IsActive)
            {
                matchedBank.IsActive = true;
                _accountRepo.Update(matchedBank);
                await _unitOfWork.SaveChangesAsync(ct);
            }
            return matchedBank;
        }

        var resolvedName = string.IsNullOrWhiteSpace(bankName) ? "Tài khoản Ngân hàng cửa hàng" : bankName.Trim();
        var bank = new FinanceAccount
        {
            Id = Uuid7.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId ?? string.Empty,
            BranchId = branchId,
            AccountType = FinanceAccountType.Bank,
            AccountName = resolvedName,
            BankName = resolvedName,
            AccountNumber = string.IsNullOrWhiteSpace(accountNumber) ? null : accountNumber.Trim(),
            AccountHolderName = string.IsNullOrWhiteSpace(accountHolderName) ? "CHỦ HỘ KINH DOANH" : accountHolderName.Trim(),
            CurrentBalance = 0m,
            IsActive = true
        };

        await _accountRepo.AddAsync(bank, ct);
        await _unitOfWork.SaveChangesAsync(ct);
        return bank;
    }

    /// <summary>
    /// Lấy danh sách quỹ đang hoạt động của cửa hàng (Két quầy, Két sắt, Ngân hàng) để hiển thị trên thẻ quỹ và bộ lọc.
    /// Lưu ý: hàm GET chỉ đọc, tuyệt đối không tự tạo bản ghi mới.
    /// </summary>
    public async Task<List<CashAccountResponse>> GetAccountsAsync(Guid? branchId = null, CancellationToken ct = default)
    {
        RequireOwner();
        var accounts = await FindAccountsReadOnlyAsync(a => a.IsActive && !a.IsDeleted, ct);
        var branchMap = _branchRepo != null
            ? (await _branchRepo.GetAllAsync(ct)).ToDictionary(b => b.Id, b => b.Name)
            : new Dictionary<Guid, string>();

        return accounts
            .Where(a => a.IsActive && !a.IsDeleted && IsAccountInBranch(a, branchId))
            .OrderBy(a => a.AccountType)
            .ThenBy(a => a.AccountName)
            .Select(a => CashbookMapper.ToAccountResponse(a, branchMap))
            .ToList();
    }

    private async Task<IReadOnlyList<FinanceAccount>> FindAccountsReadOnlyAsync(
        System.Linq.Expressions.Expression<Func<FinanceAccount, bool>> predicate,
        CancellationToken ct)
    {
        return await _cashbookRepo.FindAccountsAsNoTrackingAsync(predicate, ct)
            ?? await _accountRepo.FindAsync(predicate, ct);
    }

    // =========================================================================
    // 3. PHÂN LOẠI TỰ ĐỘNG & MAPPER CHUNG
    // =========================================================================

    private static EntryClassification InferAutomaticClassification(string sourceType)
    {
        var source = sourceType.ToUpperInvariant();
        if (CashbookSourceTypes.IsInternalTransfer(source))
            return new EntryClassification(source, "Chuyển quỹ nội bộ", false);
        if (source == CashbookSourceTypes.TaxPayment)
            return new EntryClassification(CashbookSourceTypes.TaxPayment, "Nộp thuế nhà nước", false);
        if (source is CashbookSourceTypes.Pos or CashbookSourceTypes.PosSale or CashbookSourceTypes.ExchangeExtra)
            return new EntryClassification(source, "Doanh thu bán hàng POS", true);
        if (source is CashbookSourceTypes.Debt or CashbookSourceTypes.DebtRepayment)
            return new EntryClassification("DEBT_COLLECTION", "Thu nợ khách hàng", false);
        if (source is CashbookSourceTypes.SupplierPayment or CashbookSourceTypes.SupplierApPayment or CashbookSourceTypes.ApPayment)
            return new EntryClassification(CashbookSourceTypes.SupplierPayment, "Thanh toán công nợ NCC", false);
        if (source is CashbookSourceTypes.GoodsReceipt or CashbookSourceTypes.GoodsReceiptCancel or CashbookSourceTypes.GoodsReceiptReturn)
            return new EntryClassification(source, "Nhập / Trả hàng NCC", false);
        if (source == CashbookSourceTypes.PreorderCancelRefund)
            return new EntryClassification(source, "Hoàn tiền hủy đặt trước", false);
        // Chi thối tiền khách chuyển thừa VietQR (không phải doanh thu chịu thuế)
        if (source == CashbookSourceTypes.OverpaymentRefund)
            return new EntryClassification(source, "Hoàn tiền thối thừa VietQR", false);
        if (source is CashbookSourceTypes.ReturnRefund or CashbookSourceTypes.Adjustment)
            return new EntryClassification(source, "Hoàn tiền / Điều chỉnh kiểm kê", false);
        if (source == CashbookSourceTypes.ShiftExpense)
            return new EntryClassification(source, "Chi yêu cầu trong ca POS", false);
        if (source is CashbookSourceTypes.Expense or CashbookSourceTypes.ExpenseReversal or CashbookSourceTypes.Salary or CashbookSourceTypes.SalaryAdvance or CashbookSourceTypes.Payslip)
            return new EntryClassification(source, "Chi phí vận hành / Lương", true);

        return new EntryClassification("OTHER", "Giao dịch khác", false);
    }

    /// <summary>
    /// Chuyển chuỗi CounterpartyType từ request sang enum chuẩn CounterpartyType? để chặn lưu chuỗi sai chính tả vào DB.
    /// </summary>
    private static CounterpartyType? ParseCounterpartyType(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (Enum.TryParse<CounterpartyType>(raw.Trim(), ignoreCase: true, out var parsed) &&
            Enum.IsDefined(typeof(CounterpartyType), parsed))
        {
            return parsed;
        }
        throw new BusinessException("INVALID_COUNTERPARTY_TYPE", "Nhóm đối tượng nộp/nhận tiền không hợp lệ.");
    }

    private static bool IsAccountInBranch(FinanceAccount account, Guid? branchId)
    {
        if (!branchId.HasValue) return true;
        if (account.AccountType == FinanceAccountType.Bank && !account.BranchId.HasValue) return true;
        return account.BranchId == branchId.Value;
    }

    /// <summary>
    /// Tra tên người lập thật từ bảng Users cho 1 bút toán đơn lẻ; trả null nếu không có UserId (không hardcode).
    /// </summary>
    private async Task<string?> ResolveCreatorDisplayNameAsync(CashbookEntry entry, CancellationToken ct)
    {
        if (!entry.CreatedBy.HasValue || entry.CreatedBy.Value == Guid.Empty)
            return null;

        var names = await _cashbookRepo.GetUserNamesByIdsAsync([entry.CreatedBy.Value], ct);
        return ResolveCreatorDisplayName(entry, names);
    }

    /// <summary>
    /// Lấy tên người lập từ map bảng Users (trả null nếu không tìm thấy, tuyệt đối không hardcode nhãn giả).
    /// </summary>
    private static string? ResolveCreatorDisplayName(
        CashbookEntry entry,
        IReadOnlyDictionary<Guid, string>? userNameMap)
    {
        if (entry.CreatedBy.HasValue &&
            userNameMap != null &&
            userNameMap.TryGetValue(entry.CreatedBy.Value, out var fullName) &&
            !string.IsNullOrWhiteSpace(fullName))
        {
            return fullName.Trim();
        }

        return null;
    }

    private void RequireOwner() => TenantRoleGuard.RequireStoreOwner(_tenantContext, "sổ quỹ và tài chính");

    /// <summary>
    /// Cho phép Chủ cửa hàng truy cập quỹ toàn chuỗi; nhân viên (STAFF/EMPLOYEE/CASHIER) chỉ được phép
    /// tra quỹ thuộc đúng chi nhánh mình đang công tác (phục vụ POS/Đổi trả, chặn tuyệt đối chéo chi nhánh).
    /// </summary>
    private void RequireBranchFundAccess(Guid? branchId)
    {
        if (string.Equals(_tenantContext.CurrentRole?.Trim(), SystemRoles.StoreOwner, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var normalizedRole = (_tenantContext.CurrentRole ?? string.Empty).Trim().ToUpperInvariant();
        if (normalizedRole is "STAFF" or "EMPLOYEE" or "CASHIER")
        {
            if (branchId.HasValue && branchId.Value != Guid.Empty &&
                _tenantContext.CurrentBranchId.HasValue && _tenantContext.CurrentBranchId.Value == branchId.Value)
            {
                return;
            }
            throw new UnauthorizedAccessException("Bạn không có quyền truy cập tài khoản quỹ của chi nhánh khác.");
        }

        RequireOwner();
    }

    /// <summary>Lấy các bút toán Sổ quỹ đang hiệu lực (chưa bị xóa và chưa đảo sổ) gắn với một chứng từ gốc.</summary>
    public Task<IReadOnlyList<SourceCashbookEntrySummary>> GetActiveEntriesBySourceAsync(
        string sourceType,
        Guid sourceId,
        CancellationToken ct = default)
    {
        return _cashbookRepo.GetActiveEntriesBySourceAsync(sourceType, sourceId, ct);
    }
}
