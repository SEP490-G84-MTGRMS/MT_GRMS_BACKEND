using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;
using MT_GRMS.Application.Admin.Repositories;
using MT_GRMS.Application.Branches;
using MT_GRMS.Application.Branches.Dtos;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.PosShifts;
using MT_GRMS.Application.PosShifts.Dtos;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using Xunit;

namespace MT_GRMS.UnitTests;

/// <summary>
/// Bộ unit test kiểm chứng thiết kế 2 két (TILL / SAFE) + BANK và Sổ quỹ:
/// - Két quầy (Till) chặn lập phiếu thu/chi thủ công
/// - Chuyển quỹ nội bộ hợp nhất qua TransferFundsAsync (Safe / Till / Bank), tự động đồng bộ ca mở cả 2 chiều
/// - Chống ghi trùng và không sinh bút toán điều chỉnh thừa khi bàn giao ca qua ShiftCashbookPoster
/// - Lọc tổng hợp Sổ quỹ, đồng bộ chi phí P&L và tự động tạo 2 két khi tạo chi nhánh
/// </summary>
public class TwoDrawerCashbookTests
{
    private sealed class FakeTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-two-drawer";
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public Guid? CurrentBranchId { get; set; } = Guid.NewGuid();
        public string CurrentRole { get; set; } = "STORE_OWNER";

        public void SetContext(string tenantId, Guid userId, Guid? branchId)
            => (CurrentTenantId, CurrentUserId, CurrentBranchId) = (tenantId, userId, branchId);

        public void SetRole(string? role) => CurrentRole = role?.Trim() ?? string.Empty;
    }

    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(1);
    }

    private class FakeGenericRepo<T> : IRepository<T> where T : class, ITenantEntity
    {
        public List<T> Items { get; } = [];
        public Task<T?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Items.FirstOrDefault(x => x.Id == id));
        public Task<IReadOnlyList<T>> GetAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<T>>(Items.ToList());
        public Task<IReadOnlyList<T>> FindAsync(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<T>>(Items.AsQueryable().Where(predicate).ToList());
        public Task AddAsync(T entity, CancellationToken cancellationToken = default)
        {
            if (entity.Id == Guid.Empty) entity.Id = Uuid7.NewGuid();
            Items.Add(entity);
            return Task.CompletedTask;
        }
        public void Update(T entity) { }
        public void Delete(T entity) => Items.Remove(entity);
    }

    private sealed class FakeCashbookRepo : FakeGenericRepo<CashbookEntry>, ICashbookRepository
    {
        public List<FinanceAccount> Accounts { get; } = [];
        public List<ShiftZReport> Shifts { get; } = [];
        public List<ShiftCashMovement> ShiftMovements { get; } = [];
        public Dictionary<Guid, string> UserNames { get; } = [];

        public Task<FinanceAccount?> GetAccountWithLockAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult(Accounts.FirstOrDefault(a => a.Id == accountId));

        public Task<List<ShiftZReport>> GetBranchShiftsForDrawerCheckAsync(Guid branchId, CancellationToken ct = default) =>
            Task.FromResult(Shifts.Where(s => s.BranchId == branchId && !s.IsDeleted &&
                (s.Status == ShiftState.Open || s.Status == ShiftState.Closing ||
                 ((s.Status == ShiftState.Closed || s.Status == ShiftState.ForceClosed) && s.HandoverStatus != HandoverStatus.CONFIRMED))).ToList());

        public Task AddShiftCashMovementAsync(ShiftCashMovement movement, CancellationToken ct = default)
        {
            ShiftMovements.Add(movement);
            var parentShift = Shifts.FirstOrDefault(s => s.Id == movement.ShiftId);
            parentShift?.CashMovements.Add(movement);
            return Task.CompletedTask;
        }

        public Task<Dictionary<Guid, string>> GetUserNamesByIdsAsync(IEnumerable<Guid> userIds, CancellationToken ct = default)
        {
            var matched = userIds
                .Distinct()
                .Where(id => UserNames.ContainsKey(id))
                .ToDictionary(id => id, id => UserNames[id]);
            return Task.FromResult(matched);
        }
    }

    private static CashbookService CreateService(
        FakeCashbookRepo cashbookRepo,
        FakeGenericRepo<FinanceAccount> accountRepo,
        FakeGenericRepo<ShiftZReport> shiftRepo,
        FakeTenantContext tenant)
    {
        _ = shiftRepo;
        return new(cashbookRepo, accountRepo, tenant, new FakeUnitOfWork());
    }

    [Fact]
    public async Task ManualVouchers_BlockedOnTill_AllowedOnSafeAndBankWithKiotVietMetadata()
    {
        var branchId = Guid.NewGuid();
        var tenant = new FakeTenantContext { CurrentBranchId = branchId };
        var cashbookRepo = new FakeCashbookRepo();
        var accountRepo = new FakeGenericRepo<FinanceAccount>();
        var shiftRepo = new FakeGenericRepo<ShiftZReport>();

        var till = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Till, AccountName = "Két quầy", CurrentBalance = 500_000m, IsActive = true };
        var safe = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Safe, AccountName = "Két sắt", CurrentBalance = 5_000_000m, IsActive = true };
        var bank = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Bank, AccountName = "VCB", CurrentBalance = 10_000_000m, IsActive = true };
        cashbookRepo.Accounts.AddRange([till, safe, bank]);
        accountRepo.Items.AddRange([till, safe, bank]);

        var service = CreateService(cashbookRepo, accountRepo, shiftRepo, tenant);

        // 1. Lập phiếu thu/chi trực tiếp trên Két quầy Till phải bị chặn
        var exReceiptTill = await Assert.ThrowsAsync<BusinessException>(() => service.CreateReceiptAsync(
            new CreateReceiptRequest(till.Id, 100_000m, "Thu ngoài POS", "Ghi chú", null, "OFF_POS_SALE", true)));
        Assert.Equal("TILL_MANUAL_VOUCHER_DENIED", exReceiptTill.ErrorCode);

        var exPayTill = await Assert.ThrowsAsync<BusinessException>(() => service.CreatePaymentAsync(
            new CreatePaymentRequest(till.Id, 100_000m, "Chi phí điện", "Hóa đơn điện", "HD-01", "UTILITY_ELECTRIC", true)));
        Assert.Equal("TILL_MANUAL_VOUCHER_DENIED", exPayTill.ErrorCode);

        // 2. Chi dịch vụ cố định (tiền điện) trực tiếp từ Két sắt Safe với cờ tính thuế & đối tượng nhận
        var payment = await service.CreatePaymentAsync(new CreatePaymentRequest(
            safe.Id,
            1_200_000m,
            "Chi phí điện",
            "Thanh toán tiền điện T11",
            "EVN-2026-11",
            "UTILITY_ELECTRIC",
            true,
            CounterpartyType: "SUPPLIER",
            CounterpartyName: "EVN TP.HCM"));

        Assert.Equal(3_800_000m, safe.CurrentBalance);
        Assert.Equal("MANUAL", payment.SourceType);
        Assert.Null(payment.SourceId);
        Assert.Equal("Chi phí điện", payment.Category);
        Assert.Equal("SUPPLIER", payment.CounterpartyType);
        Assert.Equal("EVN TP.HCM", payment.CounterpartyName);
        Assert.True(payment.IsTaxApplicable);

        // 3. Thu ngoài POS qua Ngân hàng lưu đúng thông tin tính thuế và đối tượng khách hàng
        var receipt = await service.CreateReceiptAsync(new CreateReceiptRequest(
            bank.Id,
            300_000m,
            "Thu bán hàng ngoài POS",
            "Khách chuyển khoản lẻ",
            "OFF-01",
            "OFF_POS_SALE",
            true,
            CounterpartyType: "CUSTOMER",
            CounterpartyName: "Anh Hùng"));

        Assert.Equal(10_300_000m, bank.CurrentBalance);
        Assert.Equal("Thu bán hàng ngoài POS", receipt.Category);
        Assert.Equal("Anh Hùng", receipt.CounterpartyName);
        Assert.True(receipt.IsTaxApplicable);
    }

    [Fact]
    public async Task TransferFundsAsync_AllowsTwoWayBetweenSafeTillBank_WhenNoOpenShift_AndBlocksTwoTills()
    {
        var branchId = Guid.NewGuid();
        var tenant = new FakeTenantContext { CurrentBranchId = branchId };
        var cashbookRepo = new FakeCashbookRepo();
        var accountRepo = new FakeGenericRepo<FinanceAccount>();
        var shiftRepo = new FakeGenericRepo<ShiftZReport>();

        var safe = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Safe, AccountName = "Két sắt", CurrentBalance = 5_000_000m, IsActive = true };
        var till = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Till, AccountName = "Két quầy 1", CurrentBalance = 500_000m, IsActive = true };
        var till2 = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Till, AccountName = "Két quầy 2", CurrentBalance = 500_000m, IsActive = true };
        var bank = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Bank, AccountName = "Vietcombank", CurrentBalance = 2_000_000m, IsActive = true };
        cashbookRepo.Accounts.AddRange([safe, till, till2, bank]);
        accountRepo.Items.AddRange([safe, till, till2, bank]);

        var service = CreateService(cashbookRepo, accountRepo, shiftRepo, tenant);

        // 1. Chuyển 2 chiều Safe <-> Till không cần truyền purpose hay shiftId
        var toTill = await service.TransferFundsAsync(new TransferFundRequest(safe.Id, till.Id, 1_000_000m, "Cấp tiền lẻ đầu ngày"));
        Assert.Equal(4_000_000m, safe.CurrentBalance);
        Assert.Equal(1_500_000m, till.CurrentBalance);
        Assert.Null(toTill.Payment.ShiftId);
        Assert.Equal(toTill.Payment.OperationId, toTill.Receipt.OperationId);
        Assert.False(toTill.Payment.IsTaxApplicable);

        var toSafe = await service.TransferFundsAsync(new TransferFundRequest(till.Id, safe.Id, 300_000m, "Thu hồi bớt về két sắt"));
        Assert.Equal(4_300_000m, safe.CurrentBalance);
        Assert.Equal(1_200_000m, till.CurrentBalance);
        Assert.Null(toSafe.Payment.ShiftId);

        // 2. Chuyển Safe -> Bank qua cùng 1 API duy nhất
        await service.TransferFundsAsync(new TransferFundRequest(safe.Id, bank.Id, 1_000_000m, "Nộp ngân hàng"));
        Assert.Equal(3_300_000m, safe.CurrentBalance);
        Assert.Equal(3_000_000m, bank.CurrentBalance);

        // 3. Chặn chuyển trực tiếp giữa 2 két quầy với nhau
        var pairEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.TransferFundsAsync(new TransferFundRequest(till.Id, till2.Id, 100_000m, "Chuyển chéo 2 két quầy")));
        Assert.Equal("INVALID_TRANSFER_PAIR", pairEx.ErrorCode);

        // 4. Vượt số dư trả mã INSUFFICIENT_FUNDS (không rơi về InsufficientStockException của kho)
        var fundsEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.TransferFundsAsync(new TransferFundRequest(safe.Id, bank.Id, 99_000_000m, "Vượt số dư")));
        Assert.Equal("INSUFFICIENT_FUNDS", fundsEx.ErrorCode);
        Assert.IsNotType<InsufficientStockException>(fundsEx);
    }

    [Fact]
    public async Task TransferFundsAsync_BlocksTillWhenShiftClosingOrUnconfirmedHandover()
    {
        var branchId = Guid.NewGuid();
        var tenant = new FakeTenantContext { CurrentBranchId = branchId };
        var cashbookRepo = new FakeCashbookRepo();
        var accountRepo = new FakeGenericRepo<FinanceAccount>();
        var shiftRepo = new FakeGenericRepo<ShiftZReport>();

        var safe = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Safe, AccountName = "Két sắt", CurrentBalance = 5_000_000m, IsActive = true };
        var till = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Till, AccountName = "Két quầy", CurrentBalance = 500_000m, IsActive = true };
        cashbookRepo.Accounts.AddRange([safe, till]);
        accountRepo.Items.AddRange([safe, till]);

        var closingShift = new ShiftZReport
        {
            Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId,
            TillId = till.Id, ShiftCode = "CA-CLOSING", Status = ShiftState.Closing
        };
        cashbookRepo.Shifts.Add(closingShift);

        var service = CreateService(cashbookRepo, accountRepo, shiftRepo, tenant);

        var closingEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.TransferFundsAsync(new TransferFundRequest(safe.Id, till.Id, 100_000m, "Đang chốt ca")));
        Assert.Equal("SHIFT_CLOSING_BLOCKED", closingEx.ErrorCode);

        closingShift.Status = ShiftState.Closed;
        closingShift.HandoverStatus = HandoverStatus.PENDING;

        var pendingEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.TransferFundsAsync(new TransferFundRequest(safe.Id, till.Id, 100_000m, "Chưa bàn giao")));
        Assert.Equal("UNCONFIRMED_SHIFT_BLOCKED", pendingEx.ErrorCode);
    }

    [Fact]
    public async Task TransferFundsAsync_WithOpenShift_AllowsDepositBlocksWithdraw_AndSyncsHandoverWithoutBug1()
    {
        var branchId = Guid.NewGuid();
        var tenant = new FakeTenantContext { CurrentBranchId = branchId };
        var cashbookRepo = new FakeCashbookRepo();
        var accountRepo = new FakeGenericRepo<FinanceAccount>();
        var shiftRepo = new FakeGenericRepo<ShiftZReport>();

        var safe = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Safe, AccountName = "Két sắt", CurrentBalance = 5_000_000m, IsActive = true };
        var till = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Till, AccountName = "Két quầy", CurrentBalance = 500_000m, IsActive = true };
        // Ca mở bởi Chủ cửa hàng (OpenedScheduleId == null) vẫn được nạp tiền lẻ từ Sổ quỹ
        var openShift = new ShiftZReport
        {
            Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, TillId = till.Id,
            ShiftCode = "CA-OWNER-01", Status = ShiftState.Open, OpeningFloat = 500_000m, ExpectedCash = 500_000m
        };
        cashbookRepo.Accounts.AddRange([safe, till]);
        accountRepo.Items.AddRange([safe, till]);
        cashbookRepo.Shifts.Add(openShift);
        shiftRepo.Items.Add(openShift);

        var service = CreateService(cashbookRepo, accountRepo, shiftRepo, tenant);

        // 1. Nạp thêm 400k từ Két sắt -> Két quầy trong ca đang mở thành công và đồng bộ ca
        var deposit = await service.TransferFundsAsync(new TransferFundRequest(safe.Id, till.Id, 400_000m, "Bù tiền lẻ giờ cao điểm"));
        Assert.Equal(4_600_000m, safe.CurrentBalance);
        Assert.Equal(900_000m, till.CurrentBalance);
        Assert.Equal(openShift.Id, deposit.Payment.ShiftId);
        Assert.Equal(openShift.Id, deposit.Receipt.ShiftId);
        Assert.Equal(400_000m, openShift.TotalCashIn);
        Assert.Equal(900_000m, openShift.ExpectedCash);

        // 2. Q2-B: Chặn chiều rút từ Két quầy -> Két sắt trên Sổ quỹ khi ca đang mở (buộc rút qua Quản lý ca POS)
        var withdrawEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.TransferFundsAsync(new TransferFundRequest(till.Id, safe.Id, 150_000m, "Rút giữa ca")));
        Assert.Equal("TILL_WITHDRAW_IN_SHIFT_BLOCKED", withdrawEx.ErrorCode);

        // 3. Mô phỏng nhân viên rút két nộp chủ 150k qua Quản lý ca POS (ConfirmCashDropCoreAsync chỉ cộng Safe & gắn PostedAtUtc, chưa trừ Till)
        var posDropMovement = new ShiftCashMovement
        {
            Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, ShiftId = openShift.Id,
            MovementType = CashMovementType.OUT, Category = CashMovementCategory.CASH_DRAW,
            Amount = 150_000m, Reason = "Rút két nộp chủ từ POS", Status = CashMovementStatus.Recorded,
            IsConfirmedByOwner = true, ConfirmedByOwnerAtUtc = DateTime.UtcNow, PostedAtUtc = DateTime.UtcNow
        };
        openShift.CashMovements.Add(posDropMovement);
        openShift.TotalCashOut += 150_000m;
        openShift.ExpectedCash -= 150_000m;
        await service.ReceiveCashAsync(safe.Id, FinanceAccountType.Safe, 150_000m, "CASH_DROP", posDropMovement.Id, "DROP-POS", "Nhận tiền rút két từ POS");
        Assert.Equal(4_750_000m, safe.CurrentBalance);
        Assert.Equal(900_000m, till.CurrentBalance); // Till chưa trừ khoản 150k cho tới khi bàn giao cuối ca

        // 4. Chốt ca & bàn giao qua ShiftService -> ShiftCashbookPoster:
        //    - KHÔNG post trùng khoản nạp 400k (SHIFT_CASH_IN)
        //    - KHÔNG sinh bút toán ADJUSTMENT giả (OPEN-ADJ / ADJ) — kiểm chứng Bug #1 đã sạch 100%
        //    - VẪN ghi đúng vế trừ CASH_DROP (DROP-OUT) 150k trên Till cho khoản rút két POS
        openShift.Status = ShiftState.Closed;
        openShift.HandoverStatus = HandoverStatus.PENDING;
        openShift.CashbookPostingStatus = CashbookPostingStatus.NotPosted;
        openShift.ActualCashCounted = 750_000m;
        openShift.RetainedFloatAmount = 500_000m;
        openShift.DroppedToSafeAmount = 250_000m;

        var shiftRepoMock = new Mock<IShiftRepository>();
        shiftRepoMock.Setup(r => r.GetByIdAsync(openShift.Id, It.IsAny<CancellationToken>())).ReturnsAsync(openShift);
        var shiftService = new ShiftService(shiftRepoMock.Object, new FakeUnitOfWork(), tenant, service);

        await shiftService.ConfirmHandoverAsync(openShift.Id, new ConfirmHandoverRequest(HandoverStatus.CONFIRMED), "owner-1");

        Assert.DoesNotContain(cashbookRepo.Items, e => e.SourceType == "SHIFT_CASH_IN");
        Assert.DoesNotContain(cashbookRepo.Items, e => e.SourceType == "ADJUSTMENT");
        Assert.Contains(cashbookRepo.Items, e => e.AccountId == till.Id && e.SourceType == "CASH_DROP" && e.Amount == 150_000m && e.EntryType == CashbookEntryType.Payment);
        Assert.Equal(500_000m, till.CurrentBalance);
        Assert.Equal(5_000_000m, safe.CurrentBalance);
    }

    [Fact]
    public async Task CashbookRules_Q1A_FutureDate_Q3B_CrossBranch_And_InvalidFilter_AreRejected()
    {
        var branch1 = Guid.NewGuid();
        var branch2 = Guid.NewGuid();
        var tenant = new FakeTenantContext { CurrentBranchId = branch1 };
        var cashbookRepo = new FakeCashbookRepo();
        var accountRepo = new FakeGenericRepo<FinanceAccount>();
        var shiftRepo = new FakeGenericRepo<ShiftZReport>();

        var safe1 = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branch1, AccountType = FinanceAccountType.Safe, AccountName = "Két sắt CN1", CurrentBalance = 5_000_000m, IsActive = true };
        var safe2 = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branch2, AccountType = FinanceAccountType.Safe, AccountName = "Két sắt CN2", CurrentBalance = 3_000_000m, IsActive = true };
        var sharedBank = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = null, AccountType = FinanceAccountType.Bank, AccountName = "Ngân hàng chung", CurrentBalance = 1_000_000m, IsActive = true };
        cashbookRepo.Accounts.AddRange([safe1, safe2, sharedBank]);
        accountRepo.Items.AddRange([safe1, safe2, sharedBank]);

        var service = CreateService(cashbookRepo, accountRepo, shiftRepo, tenant);

        // Q3-B: Chặn chuyển quỹ khác chi nhánh (CN1 -> CN2)
        var crossEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.TransferFundsAsync(new TransferFundRequest(safe1.Id, safe2.Id, 500_000m, "Chuyển khác CN")));
        Assert.Equal("CROSS_BRANCH_TRANSFER_BLOCKED", crossEx.ErrorCode);

        // Q3-B: Cho phép chuyển với Ngân hàng dùng chung (BranchId == null)
        var toBank = await service.TransferFundsAsync(new TransferFundRequest(safe1.Id, sharedBank.Id, 500_000m, "Nộp ngân hàng chung"));
        Assert.Equal(4_500_000m, safe1.CurrentBalance);
        Assert.Equal(1_500_000m, sharedBank.CurrentBalance);
        Assert.Equal(500_000m, toBank.Payment.Amount);

        // Q1-A: Chặn lập phiếu với thời gian tương lai
        var futureEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.CreatePaymentAsync(new CreatePaymentRequest(
                safe1.Id, 100_000m, "Chi phí điện", "Tiền điện", "EVN-1", "UTILITY_ELECTRIC", true,
                OccurredAtUtc: DateTime.UtcNow.AddDays(2))));
        Assert.Equal("FUTURE_DATE_NOT_ALLOWED", futureEx.ErrorCode);

        // Checklist 8.5: Chặn tham số lọc không hợp lệ thay vì fallback im lặng
        var filterEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.GetEntriesPageAsync(new CashbookEntryQuery(FundType: "UNKNOWN_FUND")));
        Assert.Equal("INVALID_FILTER", filterEx.ErrorCode);
    }

    [Fact]
    public async Task DashboardRepository_CashbookFlows_FollowsThreeBucketWhitelistAndSymmetricVoidExclusion()
    {
        var tenant = new FakeTenantContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"DashboardCashbookFlows_{Guid.NewGuid()}")
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        await using var db = new AppDbContext(options, tenant);

        var branchId = Guid.NewGuid();
        var safe = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Safe, AccountName = "Két sắt", IsActive = true };
        db.FinanceAccounts.Add(safe);

        var txTime = new DateTime(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc);
        var voidedOrigId = Guid.NewGuid();
        db.CashbookEntries.AddRange([
            // Rổ (6): Chi phí vận hành (bao gồm điện, chi khác không tính thuế, lương, chi ca)
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountId = safe.Id, Account = safe, EntryCode = "PC-01", EntryType = CashbookEntryType.Payment, Amount = 900_000m, BalanceAfter = 100_000m, SourceType = "MANUAL", CategoryCode = "UTILITY_ELECTRIC", CategoryName = "Chi phí điện", IsTaxApplicable = true, OccurredAtUtc = txTime },
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountId = safe.Id, Account = safe, EntryCode = "PC-02", EntryType = CashbookEntryType.Payment, Amount = 400_000m, BalanceAfter = 0m, SourceType = "MANUAL", CategoryCode = "OTHER_PAYMENT", CategoryName = "Tiếp khách", IsTaxApplicable = false, OccurredAtUtc = txTime },
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountId = safe.Id, Account = safe, EntryCode = "CB-SAL", EntryType = CashbookEntryType.Payment, Amount = 3_000_000m, BalanceAfter = 0m, SourceType = "SALARY", CategoryCode = "SALARY", IsTaxApplicable = false, OccurredAtUtc = txTime },
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountId = safe.Id, Account = safe, EntryCode = "CB-SHF", EntryType = CashbookEntryType.Payment, Amount = 50_000m, BalanceAfter = 0m, SourceType = "SHIFT_EXPENSE", CategoryCode = "OTHER_PAYMENT", IsTaxApplicable = false, OccurredAtUtc = txTime },
            // Rổ (1) & (7)
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountId = safe.Id, Account = safe, EntryCode = "PT-OFF", EntryType = CashbookEntryType.Receipt, Amount = 1_200_000m, BalanceAfter = 1_200_000m, SourceType = "MANUAL", CategoryCode = "OFF_POS_SALE", CategoryName = "Thu bán hàng ngoài POS", IsTaxApplicable = true, OccurredAtUtc = txTime },
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountId = safe.Id, Account = safe, EntryCode = "PT-INT", EntryType = CashbookEntryType.Receipt, Amount = 250_000m, BalanceAfter = 1_450_000m, SourceType = "MANUAL", CategoryCode = "BANK_INTEREST", CategoryName = "Thu lãi tiền gửi ngân hàng", IsTaxApplicable = false, OccurredAtUtc = txTime },
            // Bị loại: Rút vốn, nộp thuế, nạp vốn, chuyển quỹ, SePay chưa khớp đơn
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountId = safe.Id, Account = safe, EntryCode = "PC-03", EntryType = CashbookEntryType.Payment, Amount = 5_000_000m, BalanceAfter = 0m, SourceType = "MANUAL", CategoryCode = "OWNER_DRAW", CategoryName = "Rút vốn chủ", IsTaxApplicable = false, OccurredAtUtc = txTime },
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountId = safe.Id, Account = safe, EntryCode = "PC-TAX", EntryType = CashbookEntryType.Payment, Amount = 2_000_000m, BalanceAfter = 0m, SourceType = "MANUAL", CategoryCode = "TAX_PAYMENT", CategoryName = "Nộp thuế nhà nước", IsTaxApplicable = false, OccurredAtUtc = txTime },
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountId = safe.Id, Account = safe, EntryCode = "PT-DEP", EntryType = CashbookEntryType.Receipt, Amount = 10_000_000m, BalanceAfter = 0m, SourceType = "MANUAL", CategoryCode = "OWNER_DEPOSIT", CategoryName = "Chủ nạp thêm vốn", IsTaxApplicable = false, OccurredAtUtc = txTime },
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountId = safe.Id, Account = safe, EntryCode = "SP-OUT", EntryType = CashbookEntryType.Payment, Amount = 600_000m, BalanceAfter = 0m, SourceType = "SEPAY_WEBHOOK", CategoryCode = "OTHER_PAYMENT", IsTaxApplicable = false, OccurredAtUtc = txTime },
            // Cặp đảo khác kỳ: gốc ở T12, đảo ở T1 năm sau -> phải loại đối xứng khỏi T12!
            new CashbookEntry { Id = voidedOrigId, TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountId = safe.Id, Account = safe, EntryCode = "PC-VOID", EntryType = CashbookEntryType.Payment, Amount = 700_000m, BalanceAfter = 0m, SourceType = "MANUAL", CategoryCode = "UTILITY_WATER", CategoryName = "Chi phí nước", IsTaxApplicable = true, OccurredAtUtc = txTime },
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountId = safe.Id, Account = safe, EntryCode = "CB-REV", EntryType = CashbookEntryType.Receipt, Amount = 700_000m, BalanceAfter = 700_000m, SourceType = "COMPENSATING", ReversedEntryId = voidedOrigId, CategoryCode = "UTILITY_WATER", IsTaxApplicable = true, OccurredAtUtc = new DateTime(2027, 1, 2, 0, 0, 0, DateTimeKind.Utc) }
        ]);
        await db.SaveChangesAsync();

        var repo = new StoreOwnerDashboardRepository(db);
        var from = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var flows = await repo.GetCashbookPnlFlowsAsync(branchId, new HashSet<Guid> { branchId }, from, to);

        Assert.Equal(1_200_000m, flows.OffPosSales);
        Assert.Equal(250_000m, flows.OtherIncome);
        Assert.Equal(4, flows.ExpenseBreakdown.Count);
        Assert.Equal(4_350_000m, flows.ExpenseBreakdown.Sum(x => x.Amount));
        Assert.DoesNotContain(flows.ExpenseBreakdown, x => x.Label is "Rút vốn chủ" or "Nộp thuế nhà nước" or "Chi phí nước");
    }

    [Fact]
    public async Task BranchService_CreateBranch_AutoProvisionsTillAndSafeDrawers()
    {
        var tenant = new FakeTenantContext { CurrentTenantId = "tenant-branch-01" };
        var branchRepo = new Mock<IBranchRepository>();
        branchRepo.Setup(r => r.ExistsByCodeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        branchRepo.Setup(r => r.CountTotalAsync(It.IsAny<CancellationToken>())).ReturnsAsync(0);
        branchRepo.Setup(r => r.AddAsync(It.IsAny<Branch>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        var tenantRepo = new Mock<ITenantRepository>();
        tenantRepo.Setup(r => r.GetByIdAsync(tenant.CurrentTenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant { Id = tenant.CurrentTenantId, CurrentPlan = "PRO", ExtraBranches = 0 });

        var planRepo = new Mock<ISubscriptionPlanRepository>();
        var financeAccountRepo = new FakeGenericRepo<FinanceAccount>();
        var service = new BranchService(branchRepo.Object, new FakeUnitOfWork(), tenant, tenantRepo.Object, planRepo.Object, financeAccountRepo);

        var dto = await service.CreateBranchAsync(new CreateBranchRequest("CN02", "Chi nhánh 2", "123 Lê Lợi", "0901234567"));

        Assert.Equal(2, financeAccountRepo.Items.Count);
        Assert.Contains(financeAccountRepo.Items, a => a.BranchId == dto.Id && a.AccountType == FinanceAccountType.Till && a.CurrentBalance == 0m);
        Assert.Contains(financeAccountRepo.Items, a => a.BranchId == dto.Id && a.AccountType == FinanceAccountType.Safe && a.CurrentBalance == 0m);
    }

    [Fact]
    public async Task GetEntriesPage_ReturnsAccountNameAndCreatedByNameFromBackend()
    {
        var branchId = Guid.NewGuid();
        var creatorId = Guid.NewGuid();
        var tenant = new FakeTenantContext { CurrentBranchId = branchId, CurrentUserId = creatorId };
        var cashbookRepo = new FakeCashbookRepo();
        var accountRepo = new FakeGenericRepo<FinanceAccount>();
        var shiftRepo = new FakeGenericRepo<ShiftZReport>();

        var bank = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            AccountType = FinanceAccountType.Bank,
            AccountName = "VCB chính",
            BankName = "Vietcombank",
            AccountNumber = "0123456789",
            CurrentBalance = 15_000_000m,
            IsActive = true
        };
        accountRepo.Items.Add(bank);
        cashbookRepo.Accounts.Add(bank);
        cashbookRepo.UserNames[creatorId] = "Nguyễn Văn Chủ";

        cashbookRepo.Items.Add(new CashbookEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            AccountId = bank.Id,
            EntryCode = "PT-BE-001",
            EntryType = CashbookEntryType.Receipt,
            Amount = 2_000_000m,
            BalanceAfter = 15_000_000m,
            SourceType = "MANUAL",
            CategoryCode = "OWNER_DEPOSIT",
            CategoryName = "Chủ nạp thêm vốn",
            IsTaxApplicable = false,
            Description = "Nạp vốn ngân hàng",
            OccurredAtUtc = DateTime.UtcNow,
            CreatedBy = creatorId
        });

        var service = CreateService(cashbookRepo, accountRepo, shiftRepo, tenant);
        var page = await service.GetEntriesPageAsync(
            new CashbookEntryQuery(BranchId: branchId, Page: 1, PageSize: 10), CancellationToken.None);

        var item = Assert.Single(page.Items);
        Assert.Equal("Vietcombank - TK 0123456789", item.AccountName);
        Assert.Equal("Nguyễn Văn Chủ", item.CreatedByName);
        Assert.Equal("Chủ nạp thêm vốn", item.Category);
    }

    [Fact]
    public async Task CreateReceipt_InvalidCounterpartyType_ThrowsBusinessException()
    {
        var branchId = Guid.NewGuid();
        var tenant = new FakeTenantContext { CurrentBranchId = branchId };
        var cashbookRepo = new FakeCashbookRepo();
        var accountRepo = new FakeGenericRepo<FinanceAccount>();
        var shiftRepo = new FakeGenericRepo<ShiftZReport>();

        var safe = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            AccountType = FinanceAccountType.Safe,
            AccountName = "Két sắt",
            CurrentBalance = 1_000_000m,
            IsActive = true
        };
        accountRepo.Items.Add(safe);
        cashbookRepo.Accounts.Add(safe);

        var service = CreateService(cashbookRepo, accountRepo, shiftRepo, tenant);
        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateReceiptAsync(
            new CreateReceiptRequest(
                safe.Id, 200_000m, "Chủ nạp thêm vốn", "Test sai enum", null,
                "OWNER_DEPOSIT", false,
                CounterpartyType: "TYPO_PARTY")));

        Assert.Equal("INVALID_COUNTERPARTY_TYPE", ex.ErrorCode);
    }
}
