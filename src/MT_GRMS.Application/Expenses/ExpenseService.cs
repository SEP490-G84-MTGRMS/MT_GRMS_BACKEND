using Microsoft.Extensions.Configuration;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Application.Expenses.Dtos;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Expenses;

public class ExpenseService : IExpenseService
{
    private readonly IExpenseRepository _expenseRepo;
    private readonly ICashbookService _cashbookService;
    private readonly ITenantContext _tenantContext;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICloudinaryService? _cloudinaryService;
    private readonly NotificationOutbox? _notificationOutbox;
    private readonly Tax.TaxPolicy _taxPolicy;

    // Định mức thẩm quyền theo BR-17-06 / TT 152/2025/TT-BTC
    private const decimal T1_AutoApprovalThreshold = 500_000m; // Ngưỡng tự duyệt chi dưới 500k
    private const decimal C1_ShiftCapLimit = 500_000m; // Hạn mức trần ca chi vặt
    private const decimal C2_DailyCumulativeLimit = 20_000_000m; // Hạn mức ngày 20 triệu
    private static readonly string[] TaxBlacklistKeywords =
    [
        "phạt",
        "vi phạm",
        "cá nhân",
        "từ thiện",
        "phong bì",
        "không hóa đơn",
        "rút vốn",
        "tiếp khách không chứng từ",
    ];

    private static bool IsTaxBlacklisted(string? category, string? beneficiaryName, string? note)
    {
        var combined = $"{category} {beneficiaryName} {note}".ToLowerInvariant();
        return TaxBlacklistKeywords.Any(kw => combined.Contains(kw, StringComparison.Ordinal));
    }

    /// <summary>
    /// Detects Store Owner or household family member salary/compensation (non-deductible per Art. 6(2)(c) Decree 68/2026,
    /// except mandatory social/health insurance contributions).
    /// </summary>
    private static bool IsOwnerOrFamilySalary(string? category, string? beneficiaryName, string? note)
    {
        var text = $"{category} {beneficiaryName} {note}".ToLowerInvariant();
        if (text.Contains("bảo hiểm bắt buộc", StringComparison.Ordinal) ||
            text.Contains("bhxh", StringComparison.Ordinal) ||
            text.Contains("bhyt", StringComparison.Ordinal) ||
            text.Contains("bhtn", StringComparison.Ordinal))
        {
            return false;
        }

        var hasSalaryKeyword = text.Contains("lương", StringComparison.Ordinal) ||
                               text.Contains("thù lao", StringComparison.Ordinal) ||
                               text.Contains("tiền công", StringComparison.Ordinal) ||
                               text.Contains("salary", StringComparison.Ordinal);
        var hasOwnerKeyword = text.Contains("chủ hộ", StringComparison.Ordinal) ||
                              text.Contains("chủ tiệm", StringComparison.Ordinal) ||
                              text.Contains("chủ cửa hàng", StringComparison.Ordinal) ||
                              text.Contains("thành viên hộ", StringComparison.Ordinal) ||
                              text.Contains("owner", StringComparison.Ordinal);
        return hasSalaryKeyword && hasOwnerKeyword;
    }

    private bool EvaluateTaxDeductibility(
        bool requestedDeductible,
        FinancialNature nature,
        decimal amount,
        FinanceAccountType paymentSourceType,
        string? category,
        string? beneficiaryName,
        string? note)
    {
        if (!requestedDeductible || nature != FinancialNature.OperatingExpense) return false;
        if (IsTaxBlacklisted(category, beneficiaryName, note)) return false;
        if (IsOwnerOrFamilySalary(category, beneficiaryName, note)) return false;
        if (amount >= _taxPolicy.EffectiveCashlessExpenseThreshold && paymentSourceType != FinanceAccountType.Bank) return false;
        return true;
    }

    public ExpenseService(
        IExpenseRepository expenseRepo,
        ICashbookService cashbookService,
        ITenantContext tenantContext,
        IUnitOfWork unitOfWork,
        Tax.ITaxPeriodLockGuard? taxPeriodLockGuard = null,
        ICloudinaryService? cloudinaryService = null,
        NotificationOutbox? notificationOutbox = null,
        IConfiguration? configuration = null)
    {
        _expenseRepo = expenseRepo;
        _cashbookService = cashbookService;
        _tenantContext = tenantContext;
        _unitOfWork = unitOfWork;
        _ = taxPeriodLockGuard;
        _cloudinaryService = cloudinaryService;
        _notificationOutbox = notificationOutbox;
        _taxPolicy = Tax.TaxPolicy.Load(configuration);
    }

    public async Task<ExpenseVoucherResponse> CreateExpenseAsync(CreateExpenseRequest request, CancellationToken ct = default)
    {
        RequireOwner();
        if (request.Amount <= 0)
        {
            throw new BusinessException("INVALID_AMOUNT", "Số tiền chi phí phải lớn hơn 0.");
        }

        if (string.IsNullOrWhiteSpace(request.BeneficiaryName) || request.BeneficiaryName.Trim().Length > 200)
        {
            throw new BusinessException("INVALID_BENEFICIARY", "Tên người thụ hưởng/nhà cung cấp không được để trống và tối đa 200 ký tự.");
        }

        if (string.IsNullOrWhiteSpace(request.Category) || request.Category.Trim().Length > 100)
        {
            throw new BusinessException("INVALID_CATEGORY", "Danh mục chi phí không được để trống và tối đa 100 ký tự.");
        }

        if (!Enum.IsDefined(typeof(FinanceAccountType), request.PaymentSourceType))
        {
            throw new BusinessException("INVALID_PAYMENT_SOURCE", "Loại nguồn chi thanh toán không hợp lệ.");
        }

        if (!string.IsNullOrWhiteSpace(request.SellerTaxCode) && request.SellerTaxCode.Trim().Length > 50)
        {
            throw new BusinessException("INVALID_TAX_CODE", "Mã số thuế bên bán không vượt quá 50 ký tự.");
        }

        ValidateEvidenceAttachmentUrl(request.EvidenceAttachmentUrl);

        EnsureNatureInScope(request.Nature);

        if (request.Nature == FinancialNature.OwnerDraw || request.Nature == FinancialNature.TaxPayment)
        {
            ValidateFinancialManagementRole("thực hiện rút vốn hoặc nộp thuế");
        }

        if (request.BranchId.HasValue)
        {
            var exists = await _expenseRepo.BranchExistsAsync(request.BranchId.Value, ct);
            if (!exists)
            {
                throw new NotFoundException($"Không tìm thấy chi nhánh với mã {request.BranchId.Value}.");
            }
        }

        var expenseDate = request.ExpenseDate.HasValue
            ? NormalizeDateToUtc(request.ExpenseDate.Value, isEndOfDay: false)
            : DateTime.UtcNow;

        var voucherCode = $"EXP-{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Random.Shared.Next(100, 999)}";
        var resolvedEvidenceUrl = await CloudinaryDataUrlHelper.ResolveImageUrlAsync(
            _cloudinaryService,
            request.EvidenceAttachmentUrl,
            "mtgrms/expenses",
            voucherCode,
            ct);

        var effectiveTaxDeductible = EvaluateTaxDeductibility(
            request.IsTaxDeductible,
            request.Nature,
            request.Amount,
            request.PaymentSourceType,
            request.Category,
            request.BeneficiaryName,
            request.Note);

        var voucher = new ExpenseVoucher
        {
            VoucherCode = voucherCode,
            BranchId = request.BranchId,
            BeneficiaryName = request.BeneficiaryName,
            Category = request.Category,
            Amount = request.Amount,
            PaymentSourceType = request.PaymentSourceType,
            PaymentSourceAccountId = request.PaymentSourceAccountId,
            IsTaxDeductible = effectiveTaxDeductible,
            InvoiceNumber = request.InvoiceNumber,
            SellerTaxCode = request.SellerTaxCode,
            EvidenceAttachmentUrl = resolvedEvidenceUrl,
            ExpenseDate = expenseDate,
            DueDate = request.DueDate,
            Note = request.Note,
            Nature = request.Nature,
            ReferenceCode = request.ReferenceCode,
            Status = ExpenseVoucherStatus.Draft
        };

        // Quyết định trạng thái phê duyệt ban đầu:
        // - Mục chưa rõ bản chất (Suspense) luôn vào Triage Inbox (Unresolved) để chủ phân loại.
        // - Khi chính Chủ cửa hàng (STORE_OWNER) tự tạo phiếu chi rõ bản chất -> tự động duyệt luôn (Approved),
        //   không bắt chủ tự duyệt lại phiếu do chính mình tạo.
        if (request.Nature == FinancialNature.Suspense)
        {
            voucher.Status = ExpenseVoucherStatus.Unresolved;
            voucher.SuspiciousReason = "Phiếu mục không rõ - chờ chủ phân loại trong Triage Inbox.";
        }
        else
        {
            voucher.Status = ExpenseVoucherStatus.Approved;
            voucher.ApprovedByUserId = _tenantContext.CurrentUserId != Guid.Empty ? _tenantContext.CurrentUserId : Guid.NewGuid();
            voucher.ApprovedAtUtc = DateTime.UtcNow;
        }

        await _expenseRepo.AddAsync(voucher, ct);
        await _unitOfWork.SaveChangesAsync(ct);

        return await MapVoucherWithBranchNameAsync(voucher, ct);
    }

    public async Task<ExpenseVoucherResponse> ApproveExpenseAsync(ApproveExpenseRequest request, CancellationToken ct = default)
    {
        RequireOwner();
        ValidateFinancialManagementRole("phê duyệt phiếu chi");

        var voucher = await _expenseRepo.GetByIdAsync(request.ExpenseId, ct)
            ?? throw new NotFoundException("Không tìm thấy phiếu chi.");

        // Idempotent: Nếu đã duyệt hoặc đã thanh toán thành công thì không báo lỗi 422
        if (voucher.Status == ExpenseVoucherStatus.Approved || voucher.Status == ExpenseVoucherStatus.Paid)
        {
            return await MapVoucherWithBranchNameAsync(voucher, ct);
        }

        if (voucher.Status != ExpenseVoucherStatus.PendingApproval &&
            voucher.Status != ExpenseVoucherStatus.Draft &&
            voucher.Status != ExpenseVoucherStatus.PaymentFailed &&
            voucher.Status != ExpenseVoucherStatus.Unresolved)
        {
            throw new BusinessException("INVALID_STATUS", $"Phiếu chi đang ở trạng thái '{voucher.Status}', không thể phê duyệt.");
        }

        // Kiểm toán tiệm 1 chủ solo: Nếu phiếu bị cảnh báo xé nhỏ hạn mức thì bắt buộc phải nhập lý do/ghi chú giải trình khi duyệt
        if (voucher.IsFlaggedAsSuspiciousSplit && string.IsNullOrWhiteSpace(request.Note))
        {
            throw new BusinessException("NOTE_REQUIRED_FOR_SUSPICIOUS_EXPENSE", "Phiếu chi bị gắn cờ nghi vấn xé nhỏ hạn mức. Bắt buộc nhập ghi chú giải trình khi phê duyệt.");
        }

        voucher.Status = ExpenseVoucherStatus.Approved;
        voucher.ApprovedByUserId = _tenantContext.CurrentUserId != Guid.Empty ? _tenantContext.CurrentUserId : Guid.NewGuid();
        voucher.ApprovedAtUtc = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(request.Note))
        {
            voucher.Note = string.IsNullOrWhiteSpace(voucher.Note)
                ? request.Note.Trim()
                : $"{voucher.Note} | {request.Note.Trim()}";
        }

        await _unitOfWork.SaveChangesAsync(ct);
        return await MapVoucherWithBranchNameAsync(voucher, ct);
    }

    public async Task<ExpenseVoucherResponse> RejectExpenseAsync(RejectExpenseRequest request, CancellationToken ct = default)
    {
        RequireOwner();
        ValidateFinancialManagementRole("từ chối phê duyệt phiếu chi");

        var voucher = await _expenseRepo.GetByIdAsync(request.ExpenseId, ct)
            ?? throw new NotFoundException("Không tìm thấy phiếu chi.");

        if (voucher.Status != ExpenseVoucherStatus.PendingApproval &&
            voucher.Status != ExpenseVoucherStatus.Draft &&
            voucher.Status != ExpenseVoucherStatus.Unresolved)
        {
            throw new BusinessException("INVALID_STATUS", $"Phiếu chi đang ở trạng thái '{voucher.Status}', không thể từ chối duyệt.");
        }

        voucher.Status = ExpenseVoucherStatus.Cancelled;
        var reasonText = string.IsNullOrWhiteSpace(request.Reason) ? "Không có lý do cụ thể" : request.Reason.Trim();
        voucher.Note = string.IsNullOrWhiteSpace(voucher.Note)
            ? $"[TỪ CHỐI DUYỆT]: {reasonText}"
            : $"{voucher.Note} | [TỪ CHỐI DUYỆT]: {reasonText}";

        await _unitOfWork.SaveChangesAsync(ct);
        return await MapVoucherWithBranchNameAsync(voucher, ct);
    }

    public async Task<ExpenseVoucherResponse> CancelExpenseAsync(CancelExpenseRequest request, CancellationToken ct = default)
    {
        RequireOwner();

        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var voucher = await _expenseRepo.GetByIdAsync(request.ExpenseId, token)
                ?? throw new NotFoundException("Không tìm thấy phiếu chi.");

            if (string.IsNullOrWhiteSpace(request.Reason))
            {
                throw new BusinessException("REASON_REQUIRED", "Bắt buộc phải nhập lý do khi hủy phiếu chi.");
            }

            if (voucher.Status == ExpenseVoucherStatus.Paid)
            {
                // Bút toán đảo (Reversal Entry): Hoàn tiền lại vào tài khoản nguồn
                if (!voucher.PaymentSourceAccountId.HasValue)
                {
                    throw new BusinessException("MISSING_PAYMENT_SOURCE", "Phiếu chi thiếu thông tin tài khoản nguồn để thực hiện bút toán đảo hoàn tiền.");
                }

                var reversalRefCode = "REV-" + voucher.VoucherCode;
                var reversalDesc = $"Bút toán đảo: Hoàn tiền phiếu chi {voucher.VoucherCode} đã thanh toán do bị hủy - Lý do: {request.Reason.Trim()}";

                await _cashbookService.ReceiveCashAsync(
                    voucher.PaymentSourceAccountId.Value,
                    voucher.PaymentSourceType,
                    voucher.Amount,
                    "EXPENSE_REVERSAL",
                    voucher.Id,
                    reversalRefCode,
                    reversalDesc,
                    token
                );

                voucher.Status = ExpenseVoucherStatus.Reversed;
                voucher.Note = string.IsNullOrWhiteSpace(voucher.Note)
                    ? $"[ĐÃ ĐẢO BÚT TOÁN HOÀN TIỀN]: {request.Reason.Trim()}"
                    : $"{voucher.Note} | [ĐÃ ĐẢO BÚT TOÁN HOÀN TIỀN]: {request.Reason.Trim()}";
            }
            else if (voucher.Status == ExpenseVoucherStatus.Draft ||
                     voucher.Status == ExpenseVoucherStatus.PendingApproval ||
                     voucher.Status == ExpenseVoucherStatus.Approved ||
                     voucher.Status == ExpenseVoucherStatus.PaymentFailed ||
                     voucher.Status == ExpenseVoucherStatus.Unresolved)
            {
                voucher.Status = ExpenseVoucherStatus.Cancelled;
                voucher.Note = string.IsNullOrWhiteSpace(voucher.Note)
                    ? $"[ĐÃ HỦY]: {request.Reason.Trim()}"
                    : $"{voucher.Note} | [ĐÃ HỦY]: {request.Reason.Trim()}";
            }
            else
            {
                throw new BusinessException("INVALID_STATUS", $"Phiếu chi đang ở trạng thái '{voucher.Status}', không thể hủy.");
            }

            await _unitOfWork.SaveChangesAsync(token);
            return await MapVoucherWithBranchNameAsync(voucher, token);
        }, ct);
    }

    public async Task<ExpenseVoucherResponse> DisburseExpenseAsync(DisburseExpenseRequest request, CancellationToken ct = default)
    {
        RequireOwner();
        ValidateFinancialManagementRole("xuất quỹ chi trả phiếu chi");

        var result = await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var voucher = await _expenseRepo.GetByIdAsync(request.ExpenseId, token)
                ?? throw new NotFoundException("Không tìm thấy phiếu chi.");

            // Idempotent: Nếu đã xuất quỹ thành công từ trước thì trả về luôn không thực hiện trừ quỹ kép
            if (voucher.Status == ExpenseVoucherStatus.Paid)
            {
                return (Voucher: await MapVoucherWithBranchNameAsync(voucher, token), Failure: (InsufficientStockException?)null);
            }

            // Tự động phê duyệt cho Chủ cửa hàng / Quản lý nếu phiếu đang ở Draft, PendingApproval hoặc Unresolved (1-click payment flow)
            if (voucher.Status == ExpenseVoucherStatus.Draft ||
                voucher.Status == ExpenseVoucherStatus.PendingApproval ||
                voucher.Status == ExpenseVoucherStatus.Unresolved)
            {
                if (voucher.IsFlaggedAsSuspiciousSplit && string.IsNullOrWhiteSpace(request.Note))
                {
                    throw new BusinessException("NOTE_REQUIRED_FOR_SUSPICIOUS_EXPENSE", "Phiếu chi bị gắn cờ nghi vấn xé nhỏ hạn mức. Bắt buộc nhập ghi chú giải trình khi phê duyệt và xuất quỹ.");
                }

                voucher.Status = ExpenseVoucherStatus.Approved;
                voucher.ApprovedByUserId = _tenantContext.CurrentUserId != Guid.Empty ? _tenantContext.CurrentUserId : Guid.NewGuid();
                voucher.ApprovedAtUtc = DateTime.UtcNow;
            }
            else if (voucher.Status != ExpenseVoucherStatus.Approved && voucher.Status != ExpenseVoucherStatus.PaymentFailed)
            {
                throw new BusinessException("INVALID_STATUS", $"Phiếu chi đang ở trạng thái '{voucher.Status}', không thể xuất quỹ chi trả.");
            }

            // Cập nhật/bổ sung ghi chú giải trình hoặc thanh toán nếu có (áp dụng cho mọi trường hợp xuất quỹ)
            if (!string.IsNullOrWhiteSpace(request.Note))
            {
                voucher.Note = string.IsNullOrWhiteSpace(voucher.Note)
                    ? request.Note.Trim()
                    : $"{voucher.Note} | {request.Note.Trim()}";
            }

            voucher.PaymentSourceType = request.PaymentSourceType;
            voucher.PaymentSourceAccountId = request.PaymentSourceAccountId;
            if (voucher.IsTaxDeductible &&
                !EvaluateTaxDeductibility(
                    true,
                    voucher.Nature,
                    voucher.Amount,
                    request.PaymentSourceType,
                    voucher.Category,
                    voucher.BeneficiaryName,
                    voucher.Note))
            {
                voucher.IsTaxDeductible = false;
            }

            try
            {
                await _cashbookService.DisburseCashAsync(
                    request.PaymentSourceAccountId,
                    request.PaymentSourceType,
                    voucher.Amount,
                    "EXPENSE",
                    voucher.Id,
                    voucher.VoucherCode,
                    $"Chi phí: {voucher.Category} - {voucher.BeneficiaryName}",
                    token
                );

                voucher.Status = ExpenseVoucherStatus.Paid;
                voucher.PaidAtUtc = DateTime.UtcNow;
            }
            catch (InsufficientStockException failure)
            {
                if (voucher.Status != ExpenseVoucherStatus.PaymentFailed)
                    await QueueNotificationAsync(voucher, BusinessNotificationTypes.ExpensePaymentFailed, "Phiếu chi chưa xuất được quỹ", token);
                voucher.Status = ExpenseVoucherStatus.PaymentFailed;
                await _unitOfWork.SaveChangesAsync(token);
                return (Voucher: await MapVoucherWithBranchNameAsync(voucher, token), Failure: failure);
            }

            await _unitOfWork.SaveChangesAsync(token);
            return (Voucher: await MapVoucherWithBranchNameAsync(voucher, token), Failure: (InsufficientStockException?)null);
        }, ct);

        if (result.Failure != null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(result.Failure);

        return result.Voucher;
    }

    private Task QueueNotificationAsync(ExpenseVoucher voucher, string type, string title, CancellationToken ct) =>
        _notificationOutbox?.EnqueueAsync(voucher.TenantId, voucher.Id, new BusinessNotification(
            type, title, $"Phiếu chi {voucher.VoucherCode}.",
            $"/store-owner/expenses?branchId={voucher.BranchId?.ToString() ?? "ALL"}&search={Uri.EscapeDataString(voucher.VoucherCode)}"), ct) ?? Task.CompletedTask;

    public async Task<ExpenseVoucherResponse> GetExpenseByIdAsync(Guid expenseId, CancellationToken ct = default)
    {
        RequireOwner();
        var voucher = await _expenseRepo.GetByIdAsync(expenseId, ct)
            ?? throw new NotFoundException("Không tìm thấy phiếu chi.");

        var branchNames = await ResolveBranchNamesAsync([voucher], ct);
        return MapVoucherResponse(voucher, branchNames);
    }

    public async Task<List<ExpenseVoucherResponse>> GetExpensesAsync(Guid? branchId, DateTime? fromDate, DateTime? toDate, int page = 1, int pageSize = 50, CancellationToken ct = default)
    {
        var paged = await GetExpensesPageAsync(branchId, fromDate, toDate, page, pageSize, null, null, null, null, ct);
        return paged.Items.ToList();
    }

    public Task<PagedResult<ExpenseVoucherResponse>> GetExpensesPageAsync(
        Guid? branchId,
        DateTime? fromDate,
        DateTime? toDate,
        int page = 1,
        int pageSize = 50,
        string? keyword = null,
        string? category = null,
        string? status = null,
        string? quickStatus = null,
        CancellationToken ct = default)
        => GetExpensesPageAsync(branchId, fromDate, toDate, page, pageSize, keyword, category, status, quickStatus, isTaxDeductible: null, ct);

    public async Task<PagedResult<ExpenseVoucherResponse>> GetExpensesPageAsync(
        Guid? branchId,
        DateTime? fromDate,
        DateTime? toDate,
        int page,
        int pageSize,
        string? keyword,
        string? category,
        string? status,
        string? quickStatus,
        bool? isTaxDeductible,
        CancellationToken ct = default)
    {
        RequireOwner();
        var safePage = Math.Max(1, page);
        var safePageSize = Math.Clamp(pageSize, 1, 200);
        DateTime? fromUtc = fromDate.HasValue ? NormalizeDateToUtc(fromDate.Value, isEndOfDay: false) : null;
        DateTime? toUtc = toDate.HasValue ? NormalizeDateToUtc(toDate.Value, isEndOfDay: true) : null;

        var vouchers = await _expenseRepo.FindAsync(e =>
            (!branchId.HasValue || e.BranchId == branchId.Value) &&
            (!fromUtc.HasValue || e.ExpenseDate >= fromUtc.Value) &&
            (!toUtc.HasValue || e.ExpenseDate <= toUtc.Value) &&
            e.Nature != FinancialNature.TaxPayment &&
            e.Nature != FinancialNature.OwnerDraw &&
            e.Nature != FinancialNature.InternalTransfer &&
            e.Nature != FinancialNature.OtherIncome &&
            !(e.Status == ExpenseVoucherStatus.Unresolved && e.Nature == FinancialNature.Suspense && e.ReferenceCode != null && e.ReferenceCode.StartsWith("SEPAY-")), ct);

        IEnumerable<ExpenseVoucher> query = vouchers;

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var q = keyword.Trim();
            query = query.Where(v =>
                (v.VoucherCode != null && v.VoucherCode.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (v.InvoiceNumber != null && v.InvoiceNumber.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (v.BeneficiaryName != null && v.BeneficiaryName.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (v.Note != null && v.Note.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrWhiteSpace(category))
        {
            var cat = category.Trim();
            query = query.Where(v => string.Equals(v.Category, cat, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var st = status.Trim();
            if (string.Equals(st, "Pending", StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(v =>
                    v.Status != ExpenseVoucherStatus.Paid &&
                    v.Status != ExpenseVoucherStatus.Cancelled &&
                    v.Status != ExpenseVoucherStatus.Reversed);
            }
            else if (string.Equals(st, "Cancelled", StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(v =>
                    v.Status == ExpenseVoucherStatus.Cancelled ||
                    v.Status == ExpenseVoucherStatus.Reversed);
            }
            else
            {
                query = query.Where(v => string.Equals(v.Status.ToString(), st, StringComparison.OrdinalIgnoreCase));
            }
        }

        if (!string.IsNullOrWhiteSpace(quickStatus) && !string.Equals(quickStatus, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            var qs = quickStatus.Trim().ToUpperInvariant();
            if (qs == "PENDING_APPROVAL")
            {
                query = query.Where(v =>
                    v.Status == ExpenseVoucherStatus.PendingApproval ||
                    v.Status == ExpenseVoucherStatus.Draft ||
                    v.Status == ExpenseVoucherStatus.Unresolved ||
                    (v.Status != ExpenseVoucherStatus.Paid && v.Status != ExpenseVoucherStatus.Cancelled && v.Status != ExpenseVoucherStatus.Reversed && v.IsFlaggedAsSuspiciousSplit));
            }
            else if (qs == "PENDING_PAYMENT")
            {
                query = query.Where(v =>
                    v.Status != ExpenseVoucherStatus.Paid &&
                    v.Status != ExpenseVoucherStatus.Cancelled &&
                    v.Status != ExpenseVoucherStatus.Reversed);
            }
            else if (qs == "PAID")
            {
                query = query.Where(v => v.Status == ExpenseVoucherStatus.Paid);
            }
            else if (qs == "SUSPICIOUS")
            {
                query = query.Where(v => v.IsFlaggedAsSuspiciousSplit);
            }
        }

        if (isTaxDeductible.HasValue)
        {
            query = query.Where(v => v.IsTaxDeductible == isTaxDeductible.Value);
        }

        var ordered = query.OrderByDescending(e => e.CreatedAt).ToList();
        var pageEntities = ordered
            .Skip((safePage - 1) * safePageSize)
            .Take(safePageSize)
            .ToList();
        var branchNames = await ResolveBranchNamesAsync(pageEntities, ct);
        var items = pageEntities
            .Select(v => MapVoucherResponse(v, branchNames))
            .ToList();

        return new PagedResult<ExpenseVoucherResponse>
        {
            Items = items,
            Page = safePage,
            PageSize = safePageSize,
            TotalItems = ordered.Count,
        };
    }

    public async Task<ExpenseSummaryResponse> GetExpenseSummaryAsync(Guid? branchId, DateTime? fromDate, DateTime? toDate, CancellationToken ct = default)
    {
        RequireOwner();
        DateTime? fromUtc = fromDate.HasValue ? NormalizeDateToUtc(fromDate.Value, isEndOfDay: false) : null;
        DateTime? toUtc = toDate.HasValue ? NormalizeDateToUtc(toDate.Value, isEndOfDay: true) : null;

        var vouchers = await _expenseRepo.FindAsync(e =>
            (!branchId.HasValue || e.BranchId == branchId.Value) &&
            (!fromUtc.HasValue || e.ExpenseDate >= fromUtc.Value) &&
            (!toUtc.HasValue || e.ExpenseDate <= toUtc.Value) &&
            e.Nature != FinancialNature.TaxPayment &&
            e.Nature != FinancialNature.OwnerDraw &&
            e.Nature != FinancialNature.InternalTransfer &&
            e.Nature != FinancialNature.OtherIncome &&
            !(e.Status == ExpenseVoucherStatus.Unresolved && e.Nature == FinancialNature.Suspense && e.ReferenceCode != null && e.ReferenceCode.StartsWith("SEPAY-")), ct);

        var activeVouchers = vouchers
            .Where(v => v.Status != ExpenseVoucherStatus.Cancelled && v.Status != ExpenseVoucherStatus.Reversed)
            .ToList();

        var totalAmount = activeVouchers.Sum(v => v.Amount);
        var totalCount = activeVouchers.Count;

        var paidVouchers = activeVouchers.Where(v => v.Status == ExpenseVoucherStatus.Paid).ToList();
        var pendingVouchers = activeVouchers.Where(v => v.Status != ExpenseVoucherStatus.Paid).ToList();
        var suspiciousVouchers = activeVouchers.Where(v => v.IsFlaggedAsSuspiciousSplit).ToList();
        var taxDeductibleVouchers = activeVouchers.Where(v => v.IsTaxDeductible).ToList();
        var nonTaxDeductibleVouchers = activeVouchers.Where(v => !v.IsTaxDeductible).ToList();

        var todayVn = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        var overdueCount = pendingVouchers.Count(v => v.DueDate.HasValue && v.DueDate.Value < todayVn);

        return new ExpenseSummaryResponse(
            TotalAmount: totalAmount,
            TotalCount: totalCount,
            PaidAmount: paidVouchers.Sum(v => v.Amount),
            PaidCount: paidVouchers.Count,
            PendingApprovalAmount: pendingVouchers.Sum(v => v.Amount),
            PendingApprovalCount: pendingVouchers.Count,
            SuspiciousAmount: suspiciousVouchers.Sum(v => v.Amount),
            SuspiciousCount: suspiciousVouchers.Count,
            TaxDeductibleAmount: taxDeductibleVouchers.Sum(v => v.Amount),
            TaxDeductibleCount: taxDeductibleVouchers.Count,
            NonTaxDeductibleAmount: nonTaxDeductibleVouchers.Sum(v => v.Amount),
            NonTaxDeductibleCount: nonTaxDeductibleVouchers.Count,
            OverdueCount: overdueCount
        );
    }

    public async Task<List<ExpenseVoucherResponse>> GetPendingTriageAsync(Guid? branchId, CancellationToken ct = default)
    {
        RequireOwner();
        ValidateFinancialManagementRole("xem danh sách Triage Inbox");

        var vouchers = await _expenseRepo.FindAsync(e =>
            (!branchId.HasValue || e.BranchId == branchId.Value) &&
            (e.Status == ExpenseVoucherStatus.Unresolved || e.Nature == FinancialNature.Suspense),
            ct
        );

        var list = vouchers.OrderByDescending(e => e.CreatedAt).ToList();
        var branchNames = await ResolveBranchNamesAsync(list, ct);
        return list
            .Select(v => MapVoucherResponse(v, branchNames))
            .ToList();
    }

    public async Task<ExpenseVoucherResponse> ResolveTriageAsync(Guid voucherId, ResolveTriageRequest request, CancellationToken ct = default)
    {
        RequireOwner();
        ValidateFinancialManagementRole("xử lý mục tài chính trong Triage Inbox");
        if (string.IsNullOrWhiteSpace(request.ResolutionNote))
        {
            throw new BusinessException("REASON_REQUIRED", "Bắt buộc nhập ghi chú giải trình khi xử lý Triage.");
        }

        var noteText = request.ResolutionNote.Trim();
        var isDismissPersonal = string.Equals(request.ResolutionAction, "DISMISS_PERSONAL", StringComparison.OrdinalIgnoreCase);

        if (!isDismissPersonal)
        {
            EnsureNatureInScope(request.Nature);
        }

        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var voucher = await _expenseRepo.GetByIdAsync(voucherId, token)
                ?? throw new NotFoundException("Không tìm thấy phiếu chi/mục cần xử lý trong Triage Inbox.");

            if (voucher.Status != ExpenseVoucherStatus.Unresolved && voucher.Nature != FinancialNature.Suspense)
            {
                throw new BusinessException("INVALID_STATUS", "Phiếu này không ở trạng thái Chờ xử lý (Unresolved).");
            }

            var approverId = _tenantContext.CurrentUserId != Guid.Empty ? _tenantContext.CurrentUserId : Guid.NewGuid();
            var isSepayOut = !string.IsNullOrWhiteSpace(voucher.ReferenceCode) &&
                             voucher.ReferenceCode.StartsWith("SEPAY-OUT-", StringComparison.OrdinalIgnoreCase);
            var isSepayIn = !string.IsNullOrWhiteSpace(voucher.ReferenceCode) &&
                            voucher.ReferenceCode.StartsWith("SEPAY-IN-", StringComparison.OrdinalIgnoreCase);

            if (isDismissPersonal)
            {
                voucher.IsTaxDeductible = false;
                voucher.Status = ExpenseVoucherStatus.Cancelled;
                voucher.ApprovedByUserId = approverId;
                voucher.ApprovedAtUtc = DateTime.UtcNow;
                voucher.Note = string.IsNullOrWhiteSpace(voucher.Note)
                    ? $"[TRIAGE BỎ QUA - GIAO DỊCH CÁ NHÂN]: {noteText}"
                    : $"{voucher.Note} | [TRIAGE BỎ QUA - GIAO DỊCH CÁ NHÂN]: {noteText}";

                await _unitOfWork.SaveChangesAsync(token);
                return await MapVoucherWithBranchNameAsync(voucher, token);
            }

            if (!string.IsNullOrWhiteSpace(request.Category))
            {
                voucher.Category = request.Category.Trim();
            }

            if (isSepayIn)
            {
                var receiptCategoryCode = string.IsNullOrWhiteSpace(request.ReceiptCategoryCode)
                    ? "OWNER_DEPOSIT"
                    : request.ReceiptCategoryCode.Trim().ToUpperInvariant();
                var taxTreatment = receiptCategoryCode switch
                {
                    "OFF_POS_SALE" => CashbookTaxTreatment.TaxableRevenue,
                    "BANK_INTEREST" or "OWNER_DEPOSIT" or "INTERNAL_REIMBURSEMENT" => CashbookTaxTreatment.NonTaxableReceipt,
                    _ => request.IsTaxDeductible ? CashbookTaxTreatment.TaxableRevenue : CashbookTaxTreatment.NonTaxableReceipt
                };

                if (voucher.PaymentSourceAccountId.HasValue)
                {
                    await _cashbookService.CreateReceiptAsync(
                        new CreateReceiptRequest(
                            voucher.PaymentSourceAccountId.Value,
                            voucher.Amount,
                            voucher.Category,
                            $"[SePay Triage] {noteText}",
                            voucher.VoucherCode,
                            receiptCategoryCode,
                            taxTreatment),
                        token);
                }

                voucher.Nature = FinancialNature.OtherIncome;
                voucher.IsTaxDeductible = false;
                voucher.Status = ExpenseVoucherStatus.Paid;
                voucher.ApprovedByUserId = approverId;
                voucher.ApprovedAtUtc = DateTime.UtcNow;
                voucher.PaidAtUtc = voucher.ExpenseDate;
                voucher.Note = string.IsNullOrWhiteSpace(voucher.Note)
                    ? $"[TRIAGE TIỀN VÀO -> {receiptCategoryCode}]: {noteText}"
                    : $"{voucher.Note} | [TRIAGE TIỀN VÀO -> {receiptCategoryCode}]: {noteText}";

                await _unitOfWork.SaveChangesAsync(token);
                return await MapVoucherWithBranchNameAsync(voucher, token);
            }

            voucher.Nature = request.Nature;
            voucher.IsTaxDeductible = EvaluateTaxDeductibility(
                request.IsTaxDeductible,
                request.Nature,
                voucher.Amount,
                voucher.PaymentSourceType,
                voucher.Category,
                voucher.BeneficiaryName,
                $"{voucher.Note} {noteText}");
            voucher.ApprovedByUserId = approverId;
            voucher.ApprovedAtUtc = DateTime.UtcNow;

            if (isSepayOut)
            {
                if (voucher.PaymentSourceAccountId.HasValue)
                {
                    if (voucher.Nature == FinancialNature.OwnerDraw)
                    {
                        await _cashbookService.CreatePaymentAsync(
                            new CreatePaymentRequest(
                                voucher.PaymentSourceAccountId.Value,
                                voucher.Amount,
                                voucher.Category,
                                $"[SePay Triage - Rút vốn] {noteText}",
                                voucher.VoucherCode,
                                "OWNER_DRAW",
                                CashbookTaxTreatment.NonDeductibleExpense),
                            token);
                    }
                    else
                    {
                        await _cashbookService.DisburseCashAsync(
                            voucher.PaymentSourceAccountId.Value,
                            FinanceAccountType.Bank,
                            voucher.Amount,
                            "EXPENSE",
                            voucher.Id,
                            voucher.VoucherCode,
                            $"[SePay Triage] {voucher.Category} - {noteText}",
                            token);
                    }
                }

                voucher.Status = ExpenseVoucherStatus.Paid;
                voucher.PaidAtUtc = voucher.ExpenseDate;
                voucher.Note = string.IsNullOrWhiteSpace(voucher.Note)
                    ? $"[TRIAGE TIỀN RA -> {voucher.Nature}]: {noteText}"
                    : $"{voucher.Note} | [TRIAGE TIỀN RA -> {voucher.Nature}]: {noteText}";
            }
            else
            {
                voucher.Status = ExpenseVoucherStatus.Approved;
                voucher.Note = string.IsNullOrWhiteSpace(voucher.Note)
                    ? $"[TRIAGE ĐÃ XỬ LÝ]: {noteText}"
                    : $"{voucher.Note} | [TRIAGE ĐÃ XỬ LÝ]: {noteText}";
            }

            await _unitOfWork.SaveChangesAsync(token);
            return await MapVoucherWithBranchNameAsync(voucher, token);
        }, ct);
    }

    public async Task<ExpenseVoucherResponse> UpdateTaxDeductibilityAsync(
        Guid expenseId,
        bool isTaxDeductible,
        CancellationToken ct = default)
    {
        RequireOwner();
        ValidateFinancialManagementRole("cập nhật phân loại chi phí trừ thuế");

        var voucher = await _expenseRepo.GetByIdAsync(expenseId, ct)
            ?? throw new NotFoundException("Không tìm thấy phiếu chi phí.");

        if (isTaxDeductible)
        {
            if (voucher.Nature != FinancialNature.OperatingExpense)
            {
                throw new BusinessException(
                    "NON_OPERATING_EXPENSE",
                    "Khoản chi rút vốn hoặc nộp thuế không thuộc chi phí sản xuất kinh doanh được trừ.");
            }

            if (voucher.Status == ExpenseVoucherStatus.Paid &&
                voucher.Amount >= _taxPolicy.EffectiveCashlessExpenseThreshold &&
                voucher.PaymentSourceType != FinanceAccountType.Bank)
            {
                throw new BusinessException(
                    "CASH_OVER_5M_NOT_DEDUCTIBLE",
                    "Khoản chi từ 5.000.000 đ trở lên đã thanh toán bằng tiền mặt không đủ điều kiện trừ thuế theo Điều 6 Nghị định 68/2026/NĐ-CP.");
            }
        }

        voucher.IsTaxDeductible = isTaxDeductible;
        await _unitOfWork.SaveChangesAsync(ct);
        return await MapVoucherWithBranchNameAsync(voucher, ct);
    }

    private static void ValidateEvidenceAttachmentUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return;
        }

        var trimmed = rawUrl.Trim();
        if (IsSafeImageDataUrl(trimmed))
        {
            return;
        }

        if (trimmed.StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.Contains("..", StringComparison.Ordinal) &&
            !trimmed.Contains('\\') &&
            !trimmed.Any(char.IsControl))
        {
            return;
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
            uri.Scheme == Uri.UriSchemeHttps &&
            !string.IsNullOrWhiteSpace(uri.Host))
        {
            return;
        }

        throw new BusinessException(
            "INVALID_ATTACHMENT_URL",
            "Đường dẫn chứng từ không hợp lệ. Chỉ chấp nhận ảnh hợp lệ (png/jpg/webp/gif), đường dẫn /uploads/ hoặc HTTPS an toàn.");
    }

    private static bool IsSafeImageDataUrl(string trimmed)
    {
        const string marker = ";base64,";
        var markerIndex = trimmed.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (markerIndex <= 0)
        {
            return false;
        }

        var prefix = trimmed[..markerIndex].ToLowerInvariant();
        if (prefix is not ("data:image/png" or "data:image/jpeg" or "data:image/jpg" or "data:image/webp" or "data:image/gif"))
        {
            return false;
        }

        var payload = trimmed[(markerIndex + marker.Length)..].Trim();
        if (payload.Length == 0)
        {
            return false;
        }

        var buffer = new byte[(payload.Length * 3 / 4) + 4];
        return Convert.TryFromBase64String(payload, buffer, out var bytesWritten) && bytesWritten > 0;
    }

    private static DateTime NormalizeDateToUtc(DateTime raw, bool isEndOfDay)
    {
        if (raw.Kind == DateTimeKind.Utc)
        {
            return isEndOfDay && raw.TimeOfDay == TimeSpan.Zero ? raw.AddDays(1).AddTicks(-1) : raw;
        }

        if (raw.Kind == DateTimeKind.Local)
        {
            var utc = raw.ToUniversalTime();
            return isEndOfDay && raw.TimeOfDay == TimeSpan.Zero ? utc.AddDays(1).AddTicks(-1) : utc;
        }

        // Unspecified timestamps represent Vietnam local time (+07:00).
        var effectiveVn = isEndOfDay && raw.TimeOfDay == TimeSpan.Zero
            ? raw.Date.AddDays(1).AddTicks(-1)
            : raw;
        return DateTime.SpecifyKind(effectiveVn.AddHours(-7), DateTimeKind.Utc);
    }

    private async Task<ExpenseVoucherResponse> MapVoucherWithBranchNameAsync(ExpenseVoucher voucher, CancellationToken ct)
    {
        var branchNames = await ResolveBranchNamesAsync([voucher], ct);
        return MapVoucherResponse(voucher, branchNames);
    }

    /// <summary>
    /// Rejects financial natures that are out of scope (bottle/container deposit and its refund).
    /// </summary>
    private static void EnsureNatureInScope(FinancialNature nature)
    {
        if (nature == FinancialNature.Deposit || nature == FinancialNature.RefundDeposit)
        {
            throw new BusinessException("FEATURE_OUT_OF_SCOPE", "Nghiệp vụ thu/hoàn cọc vỏ bình/két nằm ngoài phạm vi hệ thống.");
        }
    }

    private void ValidateFinancialManagementRole(string actionDescription = "thực hiện thao tác tài chính này") => RequireOwner();

    private void RequireOwner() => TenantRoleGuard.RequireStoreOwner(_tenantContext, "chi phí và phiếu chi");

    private async Task<Dictionary<Guid, string>> ResolveBranchNamesAsync(IEnumerable<ExpenseVoucher> vouchers, CancellationToken ct)
    {
        var ids = vouchers.Where(v => v.BranchId.HasValue).Select(v => v.BranchId!.Value).Distinct().ToList();
        return ids.Count == 0
            ? new Dictionary<Guid, string>()
            : await _expenseRepo.GetBranchNamesAsync(ids, ct);
    }

    private static ExpenseVoucherResponse MapVoucherResponse(ExpenseVoucher v) => MapVoucherResponse(v, null);

    private static ExpenseVoucherResponse MapVoucherResponse(ExpenseVoucher v, Dictionary<Guid, string>? branchNames)
    {
        string? branchName = null;
        if (v.BranchId.HasValue && branchNames != null && branchNames.TryGetValue(v.BranchId.Value, out var resolved))
        {
            branchName = resolved;
        }
        return new(v.Id, v.VoucherCode, v.BranchId, v.BeneficiaryName, v.Category, v.Amount, v.Status.ToString(), v.PaymentSourceType.ToString(), v.PaymentSourceAccountId, v.IsTaxDeductible, v.InvoiceNumber, v.SellerTaxCode, v.EvidenceAttachmentUrl, v.IsFlaggedAsSuspiciousSplit, v.SuspiciousReason, v.ApprovedByUserId, v.ApprovedAtUtc, v.PaidAtUtc, v.ExpenseDate, v.Note, v.Nature, v.ReferenceCode, v.RefundedAmount, v.IsSettled, v.DueDate, branchName);
    }
}
