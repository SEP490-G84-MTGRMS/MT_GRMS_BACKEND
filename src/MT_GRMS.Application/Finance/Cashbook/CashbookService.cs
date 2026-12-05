using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Application.Tax;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Cashbook;

/// <summary>
/// Dịch vụ Sổ quỹ hai két (CashbookService - phần lõi):
/// - Quản lý 2 két vật lý mỗi chi nhánh: Két quầy (Till) cho ca nhân viên và Két sắt (Safe) cho Chủ cửa hàng, cùng Tài khoản Ngân hàng (Bank).
/// - Đảm bảo mọi biến động số dư trên FinanceAccounts đều đi kèm một bút toán nối tiếp trong CashbookEntries.
/// </summary>
public partial class CashbookService : ICashbookService
{
    /// <summary>
    /// Kết quả phân loại thuế &amp; nghiệp vụ cho một bút toán Sổ quỹ.
    /// </summary>
    private sealed record EntryClassification(
        string CategoryCode,
        string CategoryName,
        CashbookTaxTreatment TaxTreatment);

    private readonly ICashbookRepository _cashbookRepo;
    private readonly IRepository<FinanceAccount> _accountRepo;
    private readonly IRepository<ShiftZReport> _shiftRepo;
    private readonly ITenantContext _tenantContext;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IRepository<ExpenseVoucher>? _expenseVoucherRepo;
    private readonly IRepository<Branch>? _branchRepo;
    private readonly IHouseholdTaxRepository? _taxRepository;
    private readonly NotificationOutbox? _notificationOutbox;

    public CashbookService(
        ICashbookRepository cashbookRepo,
        IRepository<FinanceAccount> accountRepo,
        IRepository<ShiftZReport> shiftRepo,
        ITenantContext tenantContext,
        IUnitOfWork unitOfWork,
        IRepository<ExpenseVoucher>? expenseVoucherRepo = null,
        IHouseholdTaxRepository? taxRepository = null,
        IRepository<Branch>? branchRepo = null,
        NotificationOutbox? notificationOutbox = null)
    {
        _cashbookRepo = cashbookRepo;
        _accountRepo = accountRepo;
        _shiftRepo = shiftRepo;
        _tenantContext = tenantContext;
        _unitOfWork = unitOfWork;
        _expenseVoucherRepo = expenseVoucherRepo;
        _taxRepository = taxRepository;
        _branchRepo = branchRepo;
        _notificationOutbox = notificationOutbox;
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
            var entry = await RecordCashMovementAsync(
                account, entryType, amount, sourceType, sourceId, referenceCode, description, classification,
                operationId: null, shiftId: null, counterpartyType: null, counterpartyName: null,
                customEntryCode: null, occurredAtUtc: null, token);
            await _unitOfWork.SaveChangesAsync(token);
            var creatorName = await ResolveCreatorDisplayNameAsync(entry, token);
            return MapEntryResponse(entry, account, creatorName);
        }, ct);
    }

    /// <summary>
    /// Hàm lõi duy nhất được phép thay đổi FinanceAccount.CurrentBalance và thêm bản ghi CashbookEntry.
    /// Quy tắc Poka-yoke: mọi tài khoản quỹ đang chi không được phép vượt quá số dư hiện có.
    /// </summary>
    private async Task<CashbookEntry> RecordCashMovementAsync(
        FinanceAccount account,
        CashbookEntryType entryType,
        decimal amount,
        string sourceType,
        Guid? sourceId,
        string referenceCode,
        string description,
        EntryClassification? classification,
        Guid? operationId,
        Guid? shiftId,
        string? counterpartyType,
        string? counterpartyName,
        string? customEntryCode,
        DateTime? occurredAtUtc,
        CancellationToken ct)
    {
        if (!account.IsActive || account.IsDeleted)
        {
            throw new BusinessException("ACCOUNT_INACTIVE", "Tài khoản quỹ đã ngừng hoạt động, không thể ghi sổ.");
        }

        var isPayment = entryType == CashbookEntryType.Payment;
        if (isPayment && account.CurrentBalance < amount)
        {
            throw new InsufficientStockException(
                $"Tài khoản không đủ số dư để chi (Còn {account.CurrentBalance:N0}đ, Yêu cầu {amount:N0}đ).");
        }

        account.CurrentBalance += isPayment ? -amount : amount;
        account.UpdatedAt = DateTime.UtcNow;

        return await BuildAndAddEntryAsync(
            account, account.BranchId, entryType, amount, sourceType, sourceId,
            referenceCode, description, classification, operationId, shiftId,
            counterpartyType, counterpartyName, customEntryCode, occurredAtUtc, ct);
    }

    private async Task<CashbookEntry> BuildAndAddEntryAsync(
        FinanceAccount account,
        Guid? branchId,
        CashbookEntryType entryType,
        decimal amount,
        string sourceType,
        Guid? sourceId,
        string referenceCode,
        string description,
        EntryClassification? classification,
        Guid? operationId,
        Guid? shiftId,
        string? counterpartyType,
        string? counterpartyName,
        string? customEntryCode,
        DateTime? occurredAtUtc,
        CancellationToken ct)
    {
        classification ??= await ResolveAutomaticClassificationAsync(sourceType, entryType, sourceId, ct);

        var entryCode = !string.IsNullOrWhiteSpace(customEntryCode)
            ? customEntryCode.Trim()
            : $"CB-{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Random.Shared.Next(1000, 9999)}";
        if (entryCode.Length > 50)
        {
            entryCode = entryCode[..50];
        }

        var entry = new CashbookEntry
        {
            Id = Uuid7.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EntryCode = entryCode,
            AccountId = account.Id,
            BranchId = branchId,
            OperationId = operationId,
            ShiftId = shiftId,
            EntryType = entryType,
            Amount = amount,
            BalanceAfter = account.CurrentBalance,
            SourceType = sourceType,
            CategoryCode = classification.CategoryCode,
            CategoryName = classification.CategoryName,
            CounterpartyType = string.IsNullOrWhiteSpace(counterpartyType) ? null : counterpartyType.Trim(),
            CounterpartyName = string.IsNullOrWhiteSpace(counterpartyName) ? null : counterpartyName.Trim(),
            TaxTreatment = classification.TaxTreatment,
            SourceId = sourceId,
            ReversedEntryId = sourceType is "COMPENSATING" or "REVERSAL" ? sourceId : null,
            ReferenceCode = referenceCode,
            Description = description,
            OccurredAtUtc = occurredAtUtc ?? DateTime.UtcNow,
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
        RequireOwner();
        var existing = (await _accountRepo.FindAsync(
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

    public async Task<FinanceAccount> GetOrCreateSafeAsync(Guid branchId, CancellationToken ct = default)
    {
        RequireOwner();
        var existing = (await _accountRepo.FindAsync(
            s => s.BranchId == branchId && s.AccountType == FinanceAccountType.Safe && s.IsActive && !s.IsDeleted, ct))
            .OrderBy(s => s.CreatedAt)
            .FirstOrDefault();
        if (existing != null) return existing;

        var safe = new FinanceAccount
        {
            Id = Guid.NewGuid(),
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

        var account = await _accountRepo.GetByIdAsync(cashbookAccountId.Value, ct);
        if (account == null || account.IsDeleted || !account.IsActive)
            throw new NotFoundException("Tài khoản quỹ được chọn không tồn tại hoặc đang ngừng hoạt động.");

        var currentTenantId = _tenantContext.CurrentTenantId;
        if (!string.IsNullOrEmpty(currentTenantId) && account.TenantId != currentTenantId)
            throw new NotFoundException("Tài khoản quỹ được chọn không thuộc cửa hàng hiện tại.");

        if (isBank && account.AccountType != FinanceAccountType.Bank)
            throw new BusinessException("INVALID_CASHBOOK_ACCOUNT", "Phương thức chuyển khoản chỉ áp dụng cho tài khoản ngân hàng.");
        if (!isBank && account.AccountType == FinanceAccountType.Bank)
            throw new BusinessException("INVALID_CASHBOOK_ACCOUNT", "Phương thức tiền mặt không áp dụng cho tài khoản ngân hàng.");
        if (account.AccountType != FinanceAccountType.Bank && account.BranchId.HasValue && branchId != Guid.Empty && account.BranchId.Value != branchId)
            throw new BusinessException("INVALID_CASHBOOK_ACCOUNT", "Tài khoản quỹ được chọn không thuộc chi nhánh của phiếu lương.");

        return account;
    }

    public async Task<FinanceAccount> GetOrCreateBankAccountAsync(
        Guid? branchId = null,
        string? bankName = null,
        string? accountNumber = null,
        string? accountHolderName = null,
        CancellationToken ct = default)
    {
        RequireOwner();
        var existingBanks = await _accountRepo.FindAsync(b => b.AccountType == FinanceAccountType.Bank && !b.IsDeleted, ct);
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
            Id = Guid.NewGuid(),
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
        var accounts = await _accountRepo.GetAllAsync(ct);
        var branchMap = _branchRepo != null
            ? (await _branchRepo.GetAllAsync(ct)).ToDictionary(b => b.Id, b => b.Name)
            : new Dictionary<Guid, string>();

        return accounts
            .Where(a => a.IsActive && !a.IsDeleted && IsAccountInBranch(a, branchId))
            .OrderBy(a => a.AccountType)
            .ThenBy(a => a.AccountName)
            .Select(a => MapAccountResponse(a, branchMap))
            .ToList();
    }

    // =========================================================================
    // 3. CÁC HÀM MỞ / CHỐT CA CỔ ĐIỂN (GIỮ TƯƠNG THÍCH CHO TEST ĐỘC LẬP)
    // =========================================================================

    public async Task<ShiftResponse> OpenShiftAsync(OpenShiftRequest request, CancellationToken ct = default)
    {
        RequireOwner();
        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var till = await _cashbookRepo.GetAccountWithLockAsync(request.TillId, token)
                ?? throw new NotFoundException($"Không tìm thấy két quầy với Id: {request.TillId}");
            if (till.AccountType != FinanceAccountType.Till || !till.BranchId.HasValue || !till.IsActive || till.IsDeleted)
                throw new BusinessException("INVALID_TILL", "Két quầy không hợp lệ hoặc không còn hoạt động.");

            var activeShifts = await _shiftRepo.FindAsync(
                s => s.BranchId == till.BranchId.Value &&
                     (s.Status == ShiftState.Open || s.Status == ShiftState.Closing) && !s.IsDeleted, token);
            if (activeShifts.Any())
                throw new BusinessException("ACTIVE_SHIFT_EXISTS", "Chi nhánh đang có ca làm việc chưa chốt. Vui lòng chốt ca trước.");

            // Lấy số tiền đầu ca dự kiến trực tiếp từ số dư thực tế đang nằm trong Két quầy
            var expectedOpeningFloat = till.CurrentBalance;
            var lastClosed = await _cashbookRepo.GetLastClosedShiftByTillIdAsync(request.TillId, token);
            if (expectedOpeningFloat == 0m && lastClosed != null)
            {
                expectedOpeningFloat = lastClosed.RetainedFloatAmount;
            }

            var shift = new ShiftZReport
            {
                TenantId = _tenantContext.CurrentTenantId ?? string.Empty,
                BranchId = till.BranchId.Value,
                TillId = request.TillId,
                CashierUserId = _tenantContext.CurrentUserId != Guid.Empty ? _tenantContext.CurrentUserId : Guid.NewGuid(),
                OpeningFloat = expectedOpeningFloat,
                ExpectedCash = expectedOpeningFloat,
                ActualCashCounted = request.CountedFloat,
                Discrepancy = request.CountedFloat - expectedOpeningFloat,
                Status = ShiftState.Open,
                Notes = request.Notes
            };

            await _shiftRepo.AddAsync(shift, token);
            till.CurrentBalance = request.CountedFloat;
            till.UpdatedAt = DateTime.UtcNow;
            await _unitOfWork.SaveChangesAsync(token);

            return MapShiftResponse(shift);
        }, ct);
    }

    public async Task<ShiftResponse> CloseShiftZReportAsync(CloseShiftRequest request, CancellationToken ct = default)
    {
        RequireOwner();
        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var shift = await _shiftRepo.GetByIdAsync(request.ShiftId, token)
                ?? throw new NotFoundException($"Không tìm thấy ca làm việc: {request.ShiftId}");
            if (shift.Status is ShiftState.Closed or ShiftState.ForceClosed)
                throw new BusinessException("SHIFT_ALREADY_CLOSED", "Ca làm việc này đã được chốt trước đó.");

            var till = await _cashbookRepo.GetAccountWithLockAsync(shift.TillId, token)
                ?? throw new NotFoundException($"Không tìm thấy két quầy: {shift.TillId}");

            shift.ExpectedCash = shift.OpeningFloat + shift.TotalCashIn - shift.TotalCashOut;
            shift.ActualCashCounted = request.ActualCashCounted;
            shift.Discrepancy = request.ActualCashCounted - shift.ExpectedCash;
            shift.RetainedFloatAmount = request.RetainedFloatAmount;
            shift.DroppedToSafeAmount = Math.Max(0m, request.ActualCashCounted - request.RetainedFloatAmount);
            shift.ClosedAtUtc = DateTime.UtcNow;
            shift.Status = ShiftState.Closed;
            shift.Notes = request.Notes;

            decimal discrepancy = shift.Discrepancy ?? 0m;
            till.CurrentBalance = request.ActualCashCounted;
            if (discrepancy > 2000m)
            {
                await BuildAndAddEntryAsync(till, till.BranchId, CashbookEntryType.Receipt, discrepancy, "CASH_OVER_SUSPENSE",
                    shift.Id, "SHF-" + shift.Id.ToString()[..8], "Thừa tiền chốt ca chờ chủ xử lý",
                    null, null, shift.Id, "EMPLOYEE", null, null, null, token);
            }
            else if (discrepancy < -2000m)
            {
                await BuildAndAddEntryAsync(till, till.BranchId, CashbookEntryType.Payment, Math.Abs(discrepancy), "CASH_SHORTAGE_PENDING",
                    shift.Id, "SHF-" + shift.Id.ToString()[..8], "Thiếu tiền chốt ca chờ xử lý bồi hoàn",
                    null, null, shift.Id, "EMPLOYEE", null, null, null, token);
            }

            if (shift.DroppedToSafeAmount > 0m && till.BranchId.HasValue)
            {
                var safe = await GetOrCreateSafeAsync(till.BranchId.Value, token);
                var lockedSafe = await _cashbookRepo.GetAccountWithLockAsync(safe.Id, token) ?? safe;
                till.CurrentBalance = request.RetainedFloatAmount;
                lockedSafe.CurrentBalance += shift.DroppedToSafeAmount;

                // Cặp bút toán bàn giao cuối ca (TILL -> SAFE) dùng chung OperationId và ShiftId
                var handoverOpId = Uuid7.NewGuid();
                var dropRef = "SHF-DROP-" + shift.Id.ToString()[..8];
                await BuildAndAddEntryAsync(till, till.BranchId, CashbookEntryType.Payment, shift.DroppedToSafeAmount,
                    "CASH_DROP", shift.Id, dropRef, "Bàn giao tiền chốt ca sang két sắt",
                    null, handoverOpId, shift.Id, "INTERNAL", lockedSafe.AccountName, null, null, token);
                await BuildAndAddEntryAsync(lockedSafe, till.BranchId, CashbookEntryType.Receipt, shift.DroppedToSafeAmount,
                    "CASH_DROP", shift.Id, dropRef, "Nhận tiền bàn giao chốt ca từ két quầy",
                    null, handoverOpId, shift.Id, "INTERNAL", till.AccountName, null, null, token);
            }
            else
            {
                till.CurrentBalance = request.RetainedFloatAmount;
            }

            if (Math.Abs(discrepancy) > 2000m && _notificationOutbox != null)
                await _notificationOutbox.EnqueueShiftDiscrepancyAsync(shift, discrepancy, token);

            await _unitOfWork.SaveChangesAsync(token);
            return MapShiftResponse(shift);
        }, ct);
    }

    public async Task<bool> ProcessCashDropAsync(CashDropRequest request, CancellationToken ct = default)
    {
        RequireOwner();
        if (request.Amount <= 0m)
            throw new BusinessException("INVALID_AMOUNT", "Số tiền cash drop phải lớn hơn 0.");

        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var shift = await _shiftRepo.GetByIdAsync(request.ShiftId, token)
                ?? throw new NotFoundException("Không tìm thấy ca làm việc.");
            var till = await _cashbookRepo.GetAccountWithLockAsync(shift.TillId, token)
                ?? throw new NotFoundException("Không tìm thấy két quầy.");

            if (!till.IsActive || till.IsDeleted)
                throw new BusinessException("ACCOUNT_INACTIVE", "Tài khoản quỹ đã ngừng hoạt động, không thể ghi sổ.");
            if (till.CurrentBalance < request.Amount)
                throw new InsufficientStockException($"Két quầy không đủ tiền để cash drop (Hiện có: {till.CurrentBalance:N0}đ).");

            var safe = await GetOrCreateSafeAsync(till.BranchId ?? Guid.Empty, token);
            var lockedSafe = await _cashbookRepo.GetAccountWithLockAsync(safe.Id, token) ?? safe;
            if (!lockedSafe.IsActive || lockedSafe.IsDeleted)
                throw new BusinessException("ACCOUNT_INACTIVE", "Tài khoản quỹ đã ngừng hoạt động, không thể ghi sổ.");

            till.CurrentBalance -= request.Amount;
            lockedSafe.CurrentBalance += request.Amount;
            shift.DroppedToSafeAmount += request.Amount;

            var dropOpId = Uuid7.NewGuid();
            var refCode = "CD-" + shift.Id.ToString()[..8];
            await BuildAndAddEntryAsync(till, till.BranchId, CashbookEntryType.Payment, request.Amount,
                "CASH_DROP", shift.Id, refCode, "Cash drop chuyển tiền két quầy sang két sắt",
                null, dropOpId, shift.Id, "INTERNAL", lockedSafe.AccountName, null, null, token);
            await BuildAndAddEntryAsync(lockedSafe, till.BranchId, CashbookEntryType.Receipt, request.Amount,
                "CASH_DROP", shift.Id, refCode, "Nhận cash drop từ két quầy",
                null, dropOpId, shift.Id, "INTERNAL", till.AccountName, null, null, token);

            await _unitOfWork.SaveChangesAsync(token);
            return true;
        }, ct);
    }

    // =========================================================================
    // 4. PHÂN LOẠI TỰ ĐỘNG & MAPPER CHUNG
    // =========================================================================

    private async Task<EntryClassification> ResolveAutomaticClassificationAsync(
        string sourceType,
        CashbookEntryType entryType,
        Guid? sourceId,
        CancellationToken ct)
    {
        var source = sourceType.ToUpperInvariant();
        if (source is "EXPENSE" or "EXPENSE_REVERSAL" && sourceId.HasValue && _expenseVoucherRepo != null)
        {
            var voucher = await _expenseVoucherRepo.GetByIdAsync(sourceId.Value, ct);
            if (voucher != null)
            {
                var treatment = voucher.IsTaxDeductible
                    ? CashbookTaxTreatment.DeductibleExpense
                    : CashbookTaxTreatment.NonDeductibleExpense;
                return new EntryClassification(source, voucher.Category, treatment);
            }
        }

        return InferAutomaticClassification(sourceType, entryType);
    }

    private static EntryClassification InferAutomaticClassification(string sourceType, CashbookEntryType entryType)
    {
        var source = sourceType.ToUpperInvariant();
        if (source is "INTERNAL_TRANSFER" or "CASH_DROP" or "BANK_DEPOSIT" or "SHIFT_OPENING_FLOAT" or "SHIFT_CASH_IN")
            return new EntryClassification(source, "Chuyển quỹ nội bộ", CashbookTaxTreatment.InternalTransfer);
        if (source == "TAX_PAYMENT")
            return new EntryClassification("TAX_PAYMENT", "Nộp thuế nhà nước", CashbookTaxTreatment.TaxPayment);
        if (source is "POS" or "POS_SALE" or "PREORDER_DEPOSIT" or "PREORDER_PICKUP" or "EXCHANGE_EXTRA" or "BUSINESS_DAY_CLOSE")
            return new EntryClassification(source, "Doanh thu bán hàng POS", CashbookTaxTreatment.TaxableRevenue);
        if (source is "DEBT" or "DEBT_REPAYMENT")
            return new EntryClassification("DEBT_COLLECTION", "Thu nợ khách hàng", CashbookTaxTreatment.NonTaxableReceipt);
        if (source is "SUPPLIER_PAYMENT" or "AP_PAYMENT")
            return new EntryClassification("SUPPLIER_PAYMENT", "Thanh toán công nợ NCC", CashbookTaxTreatment.NonDeductibleExpense);
        if (source is "RETURN_REFUND" or "PREORDER_CANCEL_REFUND" or "ADJUSTMENT")
            return new EntryClassification(source, "Hoàn tiền / Điều chỉnh kiểm kê", CashbookTaxTreatment.NonTaxableReceipt);
        if (source == "SHIFT_EXPENSE")
            return new EntryClassification(source, "Chi yêu cầu trong ca POS", CashbookTaxTreatment.NonDeductibleExpense);
        if (source is "EXPENSE" or "EXPENSE_REVERSAL" or "SALARY" or "SALARY_ADVANCE" or "PAYSLIP")
            return new EntryClassification(source, "Chi phí vận hành / Lương", CashbookTaxTreatment.DeductibleExpense);

        return new EntryClassification("REVIEW_REQUIRED", $"Chờ phân loại ({sourceType}/{entryType})", CashbookTaxTreatment.ReviewRequired);
    }

    private static bool IsAccountInBranch(FinanceAccount account, Guid? branchId)
    {
        if (!branchId.HasValue) return true;
        if (account.AccountType == FinanceAccountType.Bank && !account.BranchId.HasValue) return true;
        return account.BranchId == branchId.Value;
    }

    /// <summary>
    /// Chuẩn hóa tên hiển thị của một tài khoản quỹ (Két quầy / Két sắt / Ngân hàng).
    /// Dùng chung cho cả API /cashbook/accounts và /cashbook/entries để tên quỹ ở dropdown và trên bảng khớp 100%.
    /// </summary>
    private static string FormatAccountDisplayName(FinanceAccount account)
    {
        if (account.AccountType == FinanceAccountType.Bank)
        {
            if (!string.IsNullOrWhiteSpace(account.BankName) && !string.IsNullOrWhiteSpace(account.AccountNumber))
            {
                return $"{account.BankName} - TK {account.AccountNumber}";
            }

            if (!string.IsNullOrWhiteSpace(account.AccountName))
            {
                return account.AccountName;
            }

            return account.BankName ?? "Tài khoản ngân hàng";
        }

        return !string.IsNullOrWhiteSpace(account.AccountName)
            ? account.AccountName
            : (account.AccountType == FinanceAccountType.Till ? "Két quầy" : "Két sắt");
    }

    private static CashAccountResponse MapAccountResponse(FinanceAccount account, IReadOnlyDictionary<Guid, string> branchMap)
    {
        var branchName = account.BranchId.HasValue && branchMap.TryGetValue(account.BranchId.Value, out var name)
            ? name
            : (account.AccountType == FinanceAccountType.Bank ? "Toàn hệ thống" : "Chi nhánh chính");

        if (account.AccountType == FinanceAccountType.Bank)
        {
            return new CashAccountResponse(
                account.Id, account.BranchId, branchName,
                FormatAccountDisplayName(account),
                "BANK", account.BankName, account.AccountNumber,
                account.CurrentBalance, account.CurrentBalance, account.IsActive, "VND", false,
                account.BankCode, account.AccountHolderName, account.IsDefaultForVietQr);
        }

        return new CashAccountResponse(
            account.Id, account.BranchId, branchName, FormatAccountDisplayName(account),
            "CASH", null, null, account.CurrentBalance, account.CurrentBalance,
            account.IsActive, account.Currency, account.AccountType == FinanceAccountType.Safe);
    }

    private static ShiftResponse MapShiftResponse(ShiftZReport s) =>
        new(
            s.Id, s.TillId, s.CashierUserId,
            s.OpeningFloat, s.TotalCashIn, s.TotalCashOut, s.ExpectedCash,
            s.ActualCashCounted, s.Discrepancy, s.RetainedFloatAmount, s.DroppedToSafeAmount,
            s.Status.ToString(), s.CreatedAt, s.ClosedAtUtc);

    /// <summary>
    /// Tra tên người lập cho 1 bút toán đơn lẻ (dùng sau khi tạo phiếu / chuyển quỹ / hủy phiếu).
    /// </summary>
    private async Task<string> ResolveCreatorDisplayNameAsync(CashbookEntry entry, CancellationToken ct)
    {
        if (!entry.CreatedBy.HasValue || entry.CreatedBy.Value == Guid.Empty)
        {
            return ResolveCreatorDisplayName(entry, null);
        }

        var names = await _cashbookRepo.GetUserNamesByIdsAsync([entry.CreatedBy.Value], ct);
        return ResolveCreatorDisplayName(entry, names);
    }

    /// <summary>
    /// Suy ra tên người lập phiếu từ map bảng Users; chỉ fallback sang nhãn mặc định khi bút toán sinh tự động không có UserId.
    /// </summary>
    private static string ResolveCreatorDisplayName(
        CashbookEntry entry,
        IReadOnlyDictionary<Guid, string>? userNameMap)
    {
        if (entry.CreatedBy.HasValue &&
            userNameMap != null &&
            userNameMap.TryGetValue(entry.CreatedBy.Value, out var fullName) &&
            !string.IsNullOrWhiteSpace(fullName))
        {
            return fullName;
        }

        return string.Equals(entry.SourceType, "MANUAL", StringComparison.OrdinalIgnoreCase)
            ? "Chủ cửa hàng"
            : "Hệ thống";
    }

    /// <summary>
    /// Chuyển đổi thực thể CashbookEntry sang DTO đầy đủ dữ liệu hiển thị (AccountName, Category, CreatedByName)
    /// để Frontend không phải tự suy luận hay nối bảng.
    /// </summary>
    private static CashbookEntryResponse MapEntryResponse(
        CashbookEntry e,
        FinanceAccount? account = null,
        string? createdByName = null)
    {
        var resolvedAccount = account ?? e.Account;
        var resolvedType = resolvedAccount?.AccountType ?? FinanceAccountType.Safe;
        var accountName = resolvedAccount != null
            ? FormatAccountDisplayName(resolvedAccount)
            : (resolvedType == FinanceAccountType.Till
                ? "Két quầy"
                : resolvedType == FinanceAccountType.Bank
                    ? "Tài khoản ngân hàng"
                    : "Két sắt");

        // Nếu cột CategoryName trong DB bị trống (dữ liệu cũ), Backend tự suy luận thống nhất từ SourceType
        var categoryLabel = !string.IsNullOrWhiteSpace(e.CategoryName)
            ? e.CategoryName.Trim()
            : InferAutomaticClassification(e.SourceType, e.EntryType).CategoryName;

        var resolvedCreator = !string.IsNullOrWhiteSpace(createdByName)
            ? createdByName
            : ResolveCreatorDisplayName(e, null);

        return new CashbookEntryResponse(
            e.Id, e.EntryCode, e.AccountId, resolvedType.ToString(), e.BranchId,
            e.EntryType.ToString(), e.Amount, e.BalanceAfter,
            e.SourceType, e.SourceId, e.ReferenceCode, e.Description, e.OccurredAtUtc,
            e.CategoryCode, e.TaxTreatment, false,
            e.OperationId, e.ShiftId, categoryLabel, e.CounterpartyType, e.CounterpartyName,
            accountName, resolvedCreator);
    }

    private void RequireOwner() => TenantRoleGuard.RequireStoreOwner(_tenantContext, "sổ quỹ và tài chính");
}
