using System.Linq.Expressions;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Expenses;
using MT_GRMS.Application.Expenses.Dtos;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using Xunit;

namespace MT_GRMS.UnitTests;

public class ExpenseServiceTests
{
    private class FakeTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-test-01";
        public Guid CurrentUserId { get; set; } = Guid.Parse("11111111-1111-1111-1111-111111111111");
        public Guid? CurrentBranchId { get; set; } = Guid.Parse("22222222-2222-2222-2222-222222222222");
        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }
        public string CurrentRole { get; set; } = "STORE_OWNER";
        public void SetRole(string? role) => CurrentRole = role?.Trim() ?? string.Empty;
    }

    private class FakeUnitOfWork : IUnitOfWork
    {
        public int SaveChangesCount { get; private set; }
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveChangesCount++;
            return Task.FromResult(1);
        }
    }

    private class FakeExpenseRepository : IExpenseRepository
    {
        public List<ExpenseVoucher> Items { get; } = new();
        public decimal ShiftExpenseSum { get; set; }
        public decimal DailyExpenseSum { get; set; }
        public int RecentVouchersCount { get; set; }
        public decimal SameVendorDailySum { get; set; }

        public Task<ExpenseVoucher?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Items.FirstOrDefault(x => x.Id == id));

        public Task<IReadOnlyList<ExpenseVoucher>> GetAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult((IReadOnlyList<ExpenseVoucher>)Items.ToList());

        public Task<IReadOnlyList<ExpenseVoucher>> FindAsync(Expression<Func<ExpenseVoucher, bool>> predicate, CancellationToken cancellationToken = default) =>
            Task.FromResult((IReadOnlyList<ExpenseVoucher>)Items.AsQueryable().Where(predicate).ToList());

        public Task AddAsync(ExpenseVoucher entity, CancellationToken cancellationToken = default)
        {
            if (entity.Id == Guid.Empty) entity.Id = Guid.NewGuid();
            Items.Add(entity);
            return Task.CompletedTask;
        }

        public void Update(ExpenseVoucher entity) { }
        public void Delete(ExpenseVoucher entity) => Items.Remove(entity);

        public Task<decimal> GetShiftExpenseSumAsync(Guid branchId, DateTime shiftStartUtc, CancellationToken ct = default) =>
            Task.FromResult(ShiftExpenseSum);

        public Task<decimal> GetDailyExpenseSumAsync(Guid branchId, DateTime dateUtc, CancellationToken ct = default) =>
            Task.FromResult(DailyExpenseSum);

        public Task<int> GetRecentVouchersCountAsync(Guid branchId, Guid createdByUserId, DateTime sinceUtc, decimal minAmount, CancellationToken ct = default) =>
            Task.FromResult(RecentVouchersCount);

        public Task<decimal> GetSameVendorDailySumAsync(Guid branchId, string beneficiaryName, string category, DateTime dateUtc, CancellationToken ct = default) =>
            Task.FromResult(SameVendorDailySum);
    }

    private class FakeCashbookService : ICashbookService
    {
        public bool ShouldThrowInsufficientBalance { get; set; }
        public decimal DisbursedAmount { get; private set; }

        public Task<CashbookEntryResponse> DisburseCashAsync(Guid accountId, FinanceAccountType accountType, decimal amount, string sourceType, Guid? sourceId, string referenceCode, string description, CancellationToken ct = default)
        {
            if (ShouldThrowInsufficientBalance)
            {
                throw new InsufficientStockException("Tài khoản không đủ số dư để chi.");
            }

            DisbursedAmount += amount;
            return Task.FromResult(new CashbookEntryResponse(Guid.NewGuid(), "CB-01", accountId, accountType.ToString(), null, "Payment", amount, 100_000m, sourceType, sourceId, referenceCode, "HASH-01", description, DateTime.UtcNow));
        }

        public Task<ShiftResponse> OpenShiftAsync(OpenShiftRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ShiftResponse> CloseShiftZReportAsync(CloseShiftRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> ProcessCashDropAsync(CashDropRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public decimal ReceivedAmount { get; private set; }
        public string? LastReceivedReferenceCode { get; private set; }
        public int ManualReceiptCalls { get; private set; }
        public string? LastManualReceiptCategoryCode { get; private set; }
        public int ManualPaymentCalls { get; private set; }
        public string? LastManualPaymentCategoryCode { get; private set; }

        public Task<CashbookEntryResponse> CreateReceiptAsync(CreateReceiptRequest request, CancellationToken ct = default)
        {
            ManualReceiptCalls++;
            LastManualReceiptCategoryCode = request.CategoryCode;
            ReceivedAmount += request.Amount;
            return Task.FromResult(new CashbookEntryResponse(Guid.NewGuid(), "CB-MREC", request.AccountId, "Bank", null, "Receipt", request.Amount, request.Amount, "MANUAL", null, request.ReferenceCode ?? "", "", request.Description ?? "", DateTime.UtcNow));
        }

        public Task<CashbookEntryResponse> CreatePaymentAsync(CreatePaymentRequest request, CancellationToken ct = default)
        {
            ManualPaymentCalls++;
            LastManualPaymentCategoryCode = request.CategoryCode;
            DisbursedAmount += request.Amount;
            return Task.FromResult(new CashbookEntryResponse(Guid.NewGuid(), "CB-MPAY", request.AccountId, "Bank", null, "Payment", request.Amount, 0m, "MANUAL", null, request.ReferenceCode ?? "", "", request.Description ?? "", DateTime.UtcNow));
        }

        public Task<CashbookEntryResponse> ReceiveCashAsync(Guid accountId, FinanceAccountType accountType, decimal amount, string sourceType, Guid? sourceId, string referenceCode, string description, CancellationToken ct = default)
        {
            ReceivedAmount += amount;
            LastReceivedReferenceCode = referenceCode;
            return Task.FromResult(new CashbookEntryResponse(Guid.NewGuid(), "CB-REC-01", accountId, accountType.ToString(), null, "Receipt", amount, 500_000m, sourceType, sourceId, referenceCode, "HASH-REC-01", description, DateTime.UtcNow));
        }
        public Task<List<CashbookEntryResponse>> GetEntriesAsync(Guid? accountId, Guid? branchId, DateTime? fromDate, DateTime? toDate, int page = 1, int pageSize = 50, CashbookEntryType? entryType = null, string? sourceType = null, string? keyword = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<FinanceAccount> GetOrCreateTillAsync(Guid branchId, string tillName, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<FinanceAccount> GetOrCreateSafeAsync(Guid branchId, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private readonly FakeExpenseRepository _expenseRepo = new();
    private readonly FakeCashbookService _cashbookService = new();
    private readonly FakeTenantContext _tenantContext = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly ExpenseService _service;

    public ExpenseServiceTests()
    {
        _service = new ExpenseService(
            _expenseRepo,
            _cashbookService,
            _tenantContext,
            _unitOfWork
        );
    }

    [Fact]
    public async Task CreateExpenseAsync_WhenAmountUnderT1Threshold_ShouldAutoApprove()
    {
        var branchId = Guid.NewGuid();
        var request = new CreateExpenseRequest(
            branchId,
            "Tiệm tạp hóa Cô Ba",
            "Văn phòng phẩm",
            450_000m,
            FinanceAccountType.Till,
            Guid.NewGuid(),
            true,
            "HD001",
            "0101234567",
            null,
            "Mua hóa đơn in nhiệt",
            DueDate: new DateOnly(2026, 11, 22)
        );

        var response = await _service.CreateExpenseAsync(request);

        Assert.NotNull(response);
        Assert.Equal(ExpenseVoucherStatus.Approved.ToString(), response.Status);
        Assert.False(response.IsFlaggedAsSuspiciousSplit);
        Assert.NotNull(response.ApprovedAtUtc);
        Assert.Equal(request.DueDate, response.DueDate);
    }

    [Fact]
    public async Task CreateExpenseAsync_WhenOwnerCreatesLargeOrBankExpense_AutoApprovesImmediately()
    {
        var branchId = Guid.NewGuid();
        var largeRequest = new CreateExpenseRequest(
            branchId,
            "Công ty Sửa chữa Điện",
            "Bảo trì thiết bị",
            500_001m,
            FinanceAccountType.Till,
            Guid.NewGuid(),
            true,
            "HD002",
            "0109876543",
            null,
            "Sửa tủ mát trưng bày"
        );
        var bankRequest = new CreateExpenseRequest(
            branchId,
            "VNPT Internet",
            "Tiện ích viễn thông",
            200_000m,
            FinanceAccountType.Bank,
            Guid.NewGuid(),
            true,
            "INV-NET",
            "0100109106",
            null,
            "Cước mạng tháng này"
        );

        var largeRes = await _service.CreateExpenseAsync(largeRequest);
        var bankRes = await _service.CreateExpenseAsync(bankRequest);

        Assert.Equal(ExpenseVoucherStatus.Approved.ToString(), largeRes.Status);
        Assert.NotNull(largeRes.ApprovedAtUtc);
        Assert.Equal(ExpenseVoucherStatus.Approved.ToString(), bankRes.Status);
        Assert.NotNull(bankRes.ApprovedAtUtc);
    }

    [Fact]
    public async Task CreateExpenseAsync_WhenNatureIsSuspense_EntersUnresolvedTriageInbox()
    {
        var request = new CreateExpenseRequest(
            Guid.NewGuid(),
            "Chưa rõ đối tượng",
            "Khoản chi chưa phân loại",
            350_000m,
            FinanceAccountType.Bank,
            Guid.NewGuid(),
            false,
            null,
            null,
            null,
            "Giao dịch cần phân loại",
            Nature: FinancialNature.Suspense
        );

        var response = await _service.CreateExpenseAsync(request);

        Assert.Equal(ExpenseVoucherStatus.Unresolved.ToString(), response.Status);
        Assert.Equal(FinancialNature.Suspense, response.Nature);
    }

    [Fact]
    public async Task ResolveTriageAsync_SepayBankOut_AndBankIn_AndDismissPersonal_BehaveAccurately()
    {
        var bankAccountId = Guid.NewGuid();
        var outVoucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            VoucherCode = "BANK-OUT-9001",
            ReferenceCode = "SEPAY-OUT-9001",
            BeneficiaryName = "MBBank",
            Category = "Chuyển khoản ngân hàng (Tiền RA) - Chờ phân loại",
            Amount = 6_000_000m,
            Status = ExpenseVoucherStatus.Unresolved,
            Nature = FinancialNature.Suspense,
            PaymentSourceType = FinanceAccountType.Bank,
            PaymentSourceAccountId = bankAccountId,
            ExpenseDate = DateTime.UtcNow
        };
        var inVoucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            VoucherCode = "BANK-IN-9002",
            ReferenceCode = "SEPAY-IN-9002",
            BeneficiaryName = "MBBank",
            Category = "Chuyển khoản ngân hàng (Tiền VÀO) - Chờ phân loại",
            Amount = 1_500_000m,
            Status = ExpenseVoucherStatus.Unresolved,
            Nature = FinancialNature.Suspense,
            PaymentSourceType = FinanceAccountType.Bank,
            PaymentSourceAccountId = bankAccountId,
            ExpenseDate = DateTime.UtcNow
        };
        var personalVoucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            VoucherCode = "BANK-OUT-9003",
            ReferenceCode = "SEPAY-OUT-9003",
            BeneficiaryName = "MBBank",
            Category = "Chuyển khoản ngân hàng (Tiền RA) - Chờ phân loại",
            Amount = 2_000_000m,
            Status = ExpenseVoucherStatus.Unresolved,
            Nature = FinancialNature.Suspense,
            PaymentSourceType = FinanceAccountType.Bank,
            PaymentSourceAccountId = bankAccountId,
            ExpenseDate = DateTime.UtcNow
        };
        _expenseRepo.Items.AddRange(new[] { outVoucher, inVoucher, personalVoucher });

        // 1. Bank OUT classified as Operating Expense -> Paid + disbursed from Bank Cashbook + tax deductible (Bank >= 5M)
        var resolvedOut = await _service.ResolveTriageAsync(outVoucher.Id, new ResolveTriageRequest(
            FinancialNature.OperatingExpense, true, "Thuê mặt bằng", "Tiền thuê tháng 11"));
        Assert.Equal(ExpenseVoucherStatus.Paid.ToString(), resolvedOut.Status);
        Assert.True(resolvedOut.IsTaxDeductible);
        Assert.Equal(6_000_000m, _cashbookService.DisbursedAmount);

        // 2. Bank IN classified as OFF_POS_SALE -> Paid (OtherIncome) + taxable manual receipt in Cashbook
        var resolvedIn = await _service.ResolveTriageAsync(inVoucher.Id, new ResolveTriageRequest(
            FinancialNature.OtherIncome, true, "Thu bán sỉ ngoài POS", "Khách chuyển khoản mua sỉ",
            ResolutionAction: "CLASSIFY", ReceiptCategoryCode: "OFF_POS_SALE"));
        Assert.Equal(ExpenseVoucherStatus.Paid.ToString(), resolvedIn.Status);
        Assert.Equal(FinancialNature.OtherIncome, resolvedIn.Nature);
        Assert.Equal(1, _cashbookService.ManualReceiptCalls);
        Assert.Equal("OFF_POS_SALE", _cashbookService.LastManualReceiptCategoryCode);

        // 3. Personal bank transfer dismissed -> Cancelled, ZERO impact on Cashbook
        var disbursedBefore = _cashbookService.DisbursedAmount;
        var receiptsBefore = _cashbookService.ManualReceiptCalls;
        var dismissed = await _service.ResolveTriageAsync(personalVoucher.Id, new ResolveTriageRequest(
            FinancialNature.Suspense, false, null, "Chuyển tiền cho người thân",
            ResolutionAction: "DISMISS_PERSONAL"));
        Assert.Equal(ExpenseVoucherStatus.Cancelled.ToString(), dismissed.Status);
        Assert.Equal(disbursedBefore, _cashbookService.DisbursedAmount);
        Assert.Equal(receiptsBefore, _cashbookService.ManualReceiptCalls);
    }

    [Fact]
    public async Task ApproveExpenseAsync_WhenPendingApproval_ShouldChangeStatusToApproved()
    {
        var voucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            Amount = 1_000_000m,
            Status = ExpenseVoucherStatus.PendingApproval
        };
        _expenseRepo.Items.Add(voucher);

        var request = new ApproveExpenseRequest(voucher.Id, "Đồng ý chi mua đồ bảo hộ");
        var response = await _service.ApproveExpenseAsync(request);

        Assert.Equal(ExpenseVoucherStatus.Approved.ToString(), response.Status);
        Assert.NotNull(response.ApprovedAtUtc);
        Assert.NotNull(response.ApprovedByUserId);
    }

    [Fact]
    public async Task ApproveExpenseAsync_WhenAlreadyApproved_ShouldReturnVoucherIdempotently()
    {
        var voucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            Amount = 1_000_000m,
            Status = ExpenseVoucherStatus.Approved
        };
        _expenseRepo.Items.Add(voucher);

        var request = new ApproveExpenseRequest(voucher.Id, "Duyệt lại");
        var response = await _service.ApproveExpenseAsync(request);
        Assert.NotNull(response);
        Assert.Equal(ExpenseVoucherStatus.Approved.ToString(), response.Status);
    }

    [Fact]
    public async Task ApproveExpenseAsync_WhenDraftStatus_ShouldApproveSuccessfully()
    {
        var voucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            Amount = 5_000_000m,
            Status = ExpenseVoucherStatus.Draft
        };
        _expenseRepo.Items.Add(voucher);

        var request = new ApproveExpenseRequest(voucher.Id, "Phê duyệt phiếu nháp");
        var response = await _service.ApproveExpenseAsync(request);
        Assert.NotNull(response);
        Assert.Equal(ExpenseVoucherStatus.Approved.ToString(), response.Status);
        Assert.NotNull(response.ApprovedAtUtc);
    }

    [Fact]
    public async Task ApproveExpenseAsync_WhenHasExistingNote_ShouldAppendApprovalNoteWithoutOverwriting()
    {
        var voucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            Amount = 2_000_000m,
            Status = ExpenseVoucherStatus.PendingApproval,
            Note = "Tiền điện tháng 11 theo hóa đơn EVN"
        };
        _expenseRepo.Items.Add(voucher);

        var request = new ApproveExpenseRequest(voucher.Id, "Đã duyệt hợp lệ");
        var response = await _service.ApproveExpenseAsync(request);

        Assert.NotNull(response);
        Assert.Contains("Tiền điện tháng 11 theo hóa đơn EVN", response.Note);
        Assert.Contains("Đã duyệt hợp lệ", response.Note);
    }

    [Fact]
    public async Task DisburseExpenseAsync_WhenAlreadyApproved_ShouldAppendDisbursementNote()
    {
        var voucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            VoucherCode = "EXP-APP-02",
            Category = "Tiền nước",
            BeneficiaryName = "Sawaco",
            Amount = 450_000m,
            Status = ExpenseVoucherStatus.Approved,
            Note = "Đã duyệt chi tiền nước"
        };
        _expenseRepo.Items.Add(voucher);
        _cashbookService.ShouldThrowInsufficientBalance = false;

        var request = new DisburseExpenseRequest(voucher.Id, FinanceAccountType.Till, Guid.NewGuid(), "Đã chi tiền mặt tại quầy");
        var response = await _service.DisburseExpenseAsync(request);

        Assert.Equal(ExpenseVoucherStatus.Paid.ToString(), response.Status);
        Assert.Contains("Đã duyệt chi tiền nước", response.Note);
        Assert.Contains("Đã chi tiền mặt tại quầy", response.Note);
    }

    [Fact]
    public async Task DisburseExpenseAsync_WhenDraftOrPendingApproval_ShouldAutoApproveAndDisburse()
    {
        var voucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            VoucherCode = "EXP-AUTO-01",
            Category = "Tiền điện kho",
            BeneficiaryName = "EVN",
            Amount = 800_000m,
            Status = ExpenseVoucherStatus.Draft
        };
        _expenseRepo.Items.Add(voucher);
        _cashbookService.ShouldThrowInsufficientBalance = false;

        var request = new DisburseExpenseRequest(voucher.Id, FinanceAccountType.Till, Guid.NewGuid(), "Chi trả 1-click");
        var response = await _service.DisburseExpenseAsync(request);

        Assert.Equal(ExpenseVoucherStatus.Paid.ToString(), response.Status);
        Assert.NotNull(response.PaidAtUtc);
        Assert.Equal(800_000m, _cashbookService.DisbursedAmount);
    }

    [Fact]
    public async Task DisburseExpenseAsync_WhenInsufficientCash_ShouldMarkPaymentFailed()
    {
        var voucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            Amount = 2_000_000m,
            Status = ExpenseVoucherStatus.Approved
        };
        _expenseRepo.Items.Add(voucher);

        _cashbookService.ShouldThrowInsufficientBalance = true;

        var request = new DisburseExpenseRequest(voucher.Id, FinanceAccountType.Till, Guid.NewGuid(), null);
        await Assert.ThrowsAsync<InsufficientStockException>(() => _service.DisburseExpenseAsync(request));

        Assert.Equal(ExpenseVoucherStatus.PaymentFailed, voucher.Status);
    }

    [Fact]
    public async Task DisburseExpenseAsync_WhenSufficientCash_ShouldChangeStatusToPaidAndDeductCash()
    {
        var voucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            VoucherCode = "EXP-999",
            Category = "Tiếp khách",
            BeneficiaryName = "Quán cơm",
            Amount = 400_000m,
            Status = ExpenseVoucherStatus.Approved
        };
        _expenseRepo.Items.Add(voucher);

        _cashbookService.ShouldThrowInsufficientBalance = false;

        var request = new DisburseExpenseRequest(voucher.Id, FinanceAccountType.Till, Guid.NewGuid(), null);
        var response = await _service.DisburseExpenseAsync(request);

        Assert.Equal(ExpenseVoucherStatus.Paid.ToString(), response.Status);
        Assert.NotNull(response.PaidAtUtc);
        Assert.Equal(400_000m, _cashbookService.DisbursedAmount);
    }

    [Fact]
    public async Task GetExpenseByIdAndList_ShouldWorkCorrectly()
    {
        var branchId = Guid.NewGuid();
        var voucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            VoucherCode = "EXP-777",
            BranchId = branchId,
            Amount = 100_000m,
            Status = ExpenseVoucherStatus.Approved,
            CreatedAt = DateTime.UtcNow
        };
        _expenseRepo.Items.Add(voucher);

        var byId = await _service.GetExpenseByIdAsync(voucher.Id);
        Assert.NotNull(byId);
        Assert.Equal("EXP-777", byId.VoucherCode);

        var list = await _service.GetExpensesAsync(branchId, null, null, 1, 10);
        Assert.Single(list);
    }

    [Fact]
    public async Task GetExpenseSummaryAsync_ShouldCalculateKPIsAccurately()
    {
        var branchId = Guid.NewGuid();
        _expenseRepo.Items.Add(new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            Amount = 1_000_000m,
            Status = ExpenseVoucherStatus.Paid,
            IsTaxDeductible = true,
            CreatedAt = DateTime.UtcNow
        });
        _expenseRepo.Items.Add(new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            Amount = 600_000m,
            Status = ExpenseVoucherStatus.PendingApproval,
            IsTaxDeductible = false,
            IsFlaggedAsSuspiciousSplit = true,
            CreatedAt = DateTime.UtcNow
        });

        var summary = await _service.GetExpenseSummaryAsync(branchId, null, null);

        Assert.Equal(1_600_000m, summary.TotalAmount);
        Assert.Equal(2, summary.TotalCount);
        Assert.Equal(1_000_000m, summary.PaidAmount);
        Assert.Equal(1, summary.PaidCount);
        Assert.Equal(600_000m, summary.PendingApprovalAmount);
        Assert.Equal(1, summary.PendingApprovalCount);
        Assert.Equal(600_000m, summary.SuspiciousAmount);
        Assert.Equal(1, summary.SuspiciousCount);
        Assert.Equal(1_000_000m, summary.TaxDeductibleAmount);
        Assert.Equal(1, summary.TaxDeductibleCount);
        Assert.Equal(600_000m, summary.NonTaxDeductibleAmount);
        Assert.Equal(1, summary.NonTaxDeductibleCount);
    }

    [Fact]
    public async Task ApproveExpenseAsync_WhenFlaggedAsSuspiciousAndNoteIsEmpty_ShouldThrowBusinessException()
    {
        var voucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            Amount = 450_000m,
            Status = ExpenseVoucherStatus.PendingApproval,
            IsFlaggedAsSuspiciousSplit = true,
            SuspiciousReason = "Cảnh báo xé nhỏ chi phí cùng vendor trong ngày"
        };
        _expenseRepo.Items.Add(voucher);

        // Duyệt nhưng để trống ghi chú -> Ném lỗi NOTE_REQUIRED_FOR_SUSPICIOUS_EXPENSE
        var request = new ApproveExpenseRequest(voucher.Id, "");
        var ex = await Assert.ThrowsAsync<BusinessException>(() => _service.ApproveExpenseAsync(request));

        Assert.Equal("NOTE_REQUIRED_FOR_SUSPICIOUS_EXPENSE", ex.ErrorCode);
    }

    [Fact]
    public async Task ApproveExpenseAsync_WhenFlaggedAsSuspiciousAndNoteProvided_ShouldApproveSuccessfully()
    {
        var voucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            Amount = 450_000m,
            Status = ExpenseVoucherStatus.PendingApproval,
            IsFlaggedAsSuspiciousSplit = true,
            SuspiciousReason = "Cảnh báo xé nhỏ chi phí cùng vendor trong ngày"
        };
        _expenseRepo.Items.Add(voucher);

        // Chủ hộ giải trình rõ lý do -> Phê duyệt thành công
        var request = new ApproveExpenseRequest(voucher.Id, "Đã kiểm tra hóa đơn đỏ đính kèm, mua gấp do hết vật tư");
        var response = await _service.ApproveExpenseAsync(request);

        Assert.Equal(ExpenseVoucherStatus.Approved.ToString(), response.Status);
        Assert.Equal("Đã kiểm tra hóa đơn đỏ đính kèm, mua gấp do hết vật tư", response.Note);
    }

    [Fact]
    public async Task ApproveExpenseAsync_WhenUserHasUnauthorizedRole_ShouldThrowUnauthorizedAccessException()
    {
        _tenantContext.SetRole("Cashier");
        var voucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            Amount = 100_000m,
            Status = ExpenseVoucherStatus.PendingApproval
        };
        _expenseRepo.Items.Add(voucher);

        var request = new ApproveExpenseRequest(voucher.Id, "Duyệt chi");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _service.ApproveExpenseAsync(request));
    }

    [Fact]
    public async Task RejectExpenseAsync_WhenPendingApproval_ShouldCancelAndRecordReason()
    {
        var voucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            Amount = 1_500_000m,
            Status = ExpenseVoucherStatus.PendingApproval,
            BeneficiaryName = "NCC Điện Máy",
            Category = "Sửa chữa"
        };
        _expenseRepo.Items.Add(voucher);

        var request = new RejectExpenseRequest(voucher.Id, "Không có hóa đơn hợp lệ");
        var response = await _service.RejectExpenseAsync(request);

        Assert.Equal(ExpenseVoucherStatus.Cancelled.ToString(), response.Status);
        Assert.Contains("Không có hóa đơn hợp lệ", response.Note);
    }

    [Fact]
    public async Task CancelExpenseAsync_WhenPaid_ShouldExecuteReversalEntryAndSetStatusReversed()
    {
        var sourceAccountId = Guid.NewGuid();
        var voucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            VoucherCode = "EXP-20261102-001",
            Amount = 2_000_000m,
            Status = ExpenseVoucherStatus.Paid,
            PaymentSourceType = FinanceAccountType.Till,
            PaymentSourceAccountId = sourceAccountId,
            BeneficiaryName = "Nhà Cung Cấp A",
            Category = "Tiền điện"
        };
        _expenseRepo.Items.Add(voucher);

        var request = new CancelExpenseRequest(voucher.Id, "Nhầm lẫn số tiền thực tế");
        var response = await _service.CancelExpenseAsync(request);

        Assert.Equal(ExpenseVoucherStatus.Reversed.ToString(), response.Status);
        Assert.Equal(2_000_000m, _cashbookService.ReceivedAmount);
        Assert.Equal("REV-EXP-20261102-001", _cashbookService.LastReceivedReferenceCode);
        Assert.Contains("ĐÃ ĐẢO BÚT TOÁN HOÀN TIỀN", response.Note);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("vbscript:msgbox(1)")]
    [InlineData("http://insecure.example.com/bill.png")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("data:image/svg+xml,<svg onload=alert(1)>")]
    [InlineData("data:image/png;base64,not-valid-base64!!!")]
    [InlineData("/uploads/../etc/passwd")]
    public async Task CreateExpenseAsync_WithUnsafeAttachmentUrl_ShouldThrowInvalidAttachmentUrl(string unsafeUrl)
    {
        var request = new CreateExpenseRequest(
            Guid.NewGuid(),
            "NCC A",
            "Văn phòng phẩm",
            100_000m,
            FinanceAccountType.Till,
            Guid.NewGuid(),
            true,
            null,
            null,
            unsafeUrl,
            "Test XSS"
        );

        var ex = await Assert.ThrowsAsync<BusinessException>(() => _service.CreateExpenseAsync(request));
        Assert.Equal("INVALID_ATTACHMENT_URL", ex.ErrorCode);
    }

    [Theory]
    [InlineData("https://cdn.example.com/bill.png")]
    [InlineData("/uploads/expenses/bill.png")]
    [InlineData("data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=")]
    public async Task CreateExpenseAsync_WithSafeAttachmentUrl_ShouldSucceed(string safeUrl)
    {
        var request = new CreateExpenseRequest(
            Guid.NewGuid(),
            "NCC A",
            "Văn phòng phẩm",
            100_000m,
            FinanceAccountType.Till,
            Guid.NewGuid(),
            true,
            null,
            null,
            safeUrl,
            "Chứng từ hợp lệ"
        );

        var response = await _service.CreateExpenseAsync(request);
        Assert.Equal(safeUrl, response.EvidenceAttachmentUrl);
    }

    [Fact]
    public async Task CreateExpenseAsync_WhenCashPaymentAtLeast5M_ShouldForceIsTaxDeductibleFalse()
    {
        var request = new CreateExpenseRequest(
            Guid.NewGuid(),
            "Chủ nhà cho thuê",
            "Thuê mặt bằng",
            6_000_000m,
            FinanceAccountType.Till,
            Guid.NewGuid(),
            true,
            "HD-RENT-01",
            "0101234567",
            null,
            "Trả tiền mặt thuê mặt bằng"
        );

        var response = await _service.CreateExpenseAsync(request);

        Assert.False(response.IsTaxDeductible);
    }

    [Fact]
    public async Task CreateExpenseAsync_WhenBankPaymentAtLeast5M_ShouldPreserveIsTaxDeductibleTrue()
    {
        var request = new CreateExpenseRequest(
            Guid.NewGuid(),
            "Chủ nhà cho thuê",
            "Thuê mặt bằng",
            6_000_000m,
            FinanceAccountType.Bank,
            Guid.NewGuid(),
            true,
            "HD-RENT-02",
            "0101234567",
            null,
            "Chuyển khoản thuê mặt bằng"
        );

        var response = await _service.CreateExpenseAsync(request);

        Assert.True(response.IsTaxDeductible);
    }

    [Fact]
    public async Task CreateExpenseAsync_WhenOwnerSalary_ShouldForceFalseExceptMandatoryInsurance()
    {
        var salaryReq = new CreateExpenseRequest(
            Guid.NewGuid(),
            "Chủ hộ Nguyễn Văn A",
            "Lương chủ hộ",
            10_000_000m,
            FinanceAccountType.Bank,
            Guid.NewGuid(),
            true,
            "PC-LUONG-01",
            null,
            null,
            "Trả lương tháng 10 cho chủ hộ"
        );
        var insuranceReq = new CreateExpenseRequest(
            Guid.NewGuid(),
            "BHXH Quận 1",
            "Bảo hiểm bắt buộc chủ hộ",
            2_000_000m,
            FinanceAccountType.Bank,
            Guid.NewGuid(),
            true,
            "GNT-BHXH-01",
            null,
            null,
            "Đóng BHXH bắt buộc cho chủ hộ"
        );

        var salaryRes = await _service.CreateExpenseAsync(salaryReq);
        var insuranceRes = await _service.CreateExpenseAsync(insuranceReq);

        Assert.False(salaryRes.IsTaxDeductible);
        Assert.True(insuranceRes.IsTaxDeductible);
    }

    [Fact]
    public async Task DisburseExpenseAsync_WhenPayingAtLeast5MViaCash_ShouldForceIsTaxDeductibleFalse()
    {
        var voucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            VoucherCode = "EXP-ART6-01",
            Category = "Thuê mặt bằng",
            BeneficiaryName = "Chủ nhà",
            Amount = 5_000_000m,
            Nature = FinancialNature.OperatingExpense,
            IsTaxDeductible = true,
            PaymentSourceType = FinanceAccountType.Bank,
            Status = ExpenseVoucherStatus.Approved
        };
        _expenseRepo.Items.Add(voucher);

        var response = await _service.DisburseExpenseAsync(
            new DisburseExpenseRequest(voucher.Id, FinanceAccountType.Till, Guid.NewGuid(), "Chi tiền mặt"));

        Assert.Equal(ExpenseVoucherStatus.Paid.ToString(), response.Status);
        Assert.False(response.IsTaxDeductible);
    }
}
