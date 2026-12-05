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
/// Bộ unit test kiểm chứng thiết kế 2 két (TILL / SAFE) + BANK và Sổ quỹ kiểu KiotViet:
/// - Két quầy (Till) chặn lập phiếu thu/chi thủ công và chặn đi vòng qua /transfers
/// - Chuyển tiền 2 két (SETUP 2 chiều khi không có ca mở/chờ bàn giao; TILL_TOP_UP 1 chiều Safe -> Till khi có ca nhân viên mở)
/// - Chống ghi trùng giữa TILL_TOP_UP và kết chuyển ca ShiftCashbookPoster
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
        public HashSet<Guid> EmployeeShiftIds { get; } = [];
        public Dictionary<Guid, string> UserNames { get; } = [];

        public Task<FinanceAccount?> GetAccountWithLockAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult(Accounts.FirstOrDefault(a => a.Id == accountId));

        public Task<ShiftZReport?> GetActiveShiftByTillIdAsync(Guid tillId, CancellationToken ct = default) =>
            Task.FromResult(Shifts.FirstOrDefault(s => s.TillId == tillId && s.Status == ShiftState.Open));

        public Task<ShiftZReport?> GetLastClosedShiftByTillIdAsync(Guid tillId, CancellationToken ct = default) =>
            Task.FromResult(Shifts.Where(s => s.TillId == tillId && s.Status == ShiftState.Closed).OrderByDescending(s => s.ClosedAtUtc).FirstOrDefault());

        public Task<List<ShiftZReport>> GetBranchShiftsForDrawerCheckAsync(Guid branchId, CancellationToken ct = default) =>
            Task.FromResult(Shifts.Where(s => s.BranchId == branchId && !s.IsDeleted &&
                (s.Status == ShiftState.Open || s.Status == ShiftState.Closing ||
                 (s.Status == ShiftState.Closed && s.HandoverStatus == HandoverStatus.PENDING))).ToList());

        public Task<bool> IsEmployeeShiftAsync(ShiftZReport shift, string tenantId, CancellationToken ct = default) =>
            Task.FromResult(EmployeeShiftIds.Contains(shift.Id) || shift.OpenedScheduleId.HasValue);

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
        => new(cashbookRepo, accountRepo, shiftRepo, tenant, new FakeUnitOfWork());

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
    public async Task TransferFundsAsync_BlocksTillToPreventBypassingTwoDrawerRules()
    {
        var branchId = Guid.NewGuid();
        var tenant = new FakeTenantContext { CurrentBranchId = branchId };
        var cashbookRepo = new FakeCashbookRepo();
        var accountRepo = new FakeGenericRepo<FinanceAccount>();
        var shiftRepo = new FakeGenericRepo<ShiftZReport>();

        var till = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Till, AccountName = "Két quầy", CurrentBalance = 1_000_000m, IsActive = true };
        var safe = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Safe, AccountName = "Két sắt", CurrentBalance = 5_000_000m, IsActive = true };
        cashbookRepo.Accounts.AddRange([till, safe]);
        accountRepo.Items.AddRange([till, safe]);

        var service = CreateService(cashbookRepo, accountRepo, shiftRepo, tenant);

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.TransferFundsAsync(new TransferFundRequest(safe.Id, till.Id, 200_000m, "Đi vòng")));

        Assert.Equal("DRAWER_TRANSFER_REQUIRED", ex.ErrorCode);
    }

    [Fact]
    public async Task TransferBetweenDrawers_Setup_AllowsTwoWayWhenNoOpenOrPendingShift_AndBlocksWhenShiftOpen()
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

        var service = CreateService(cashbookRepo, accountRepo, shiftRepo, tenant);

        // 1. Setup chiều Safe -> Till
        var ctx = await service.GetDrawerTransferContextAsync(branchId);
        Assert.Equal("SETUP", ctx.Mode);
        Assert.True(ctx.CanTransfer);
        Assert.True(ctx.AllowReverseDirection);

        var setupIn = await service.TransferBetweenDrawersAsync(new DrawerTransferRequest(
            branchId, safe.Id, till.Id, 1_000_000m, "SETUP", Note: "Cấp tiền lẻ đầu ngày"));

        Assert.Equal(4_000_000m, safe.CurrentBalance);
        Assert.Equal(1_500_000m, till.CurrentBalance);
        Assert.Null(setupIn.ShiftId);
        Assert.Equal(setupIn.OperationId, setupIn.Payment.OperationId);
        Assert.Equal(setupIn.OperationId, setupIn.Receipt.OperationId);
        Assert.False(setupIn.Payment.IsTaxApplicable);

        // 2. Setup chiều ngược Till -> Safe
        var setupOut = await service.TransferBetweenDrawersAsync(new DrawerTransferRequest(
            branchId, till.Id, safe.Id, 300_000m, "SETUP", Note: "Thu hồi bớt về két sắt"));
        Assert.Equal(4_300_000m, safe.CurrentBalance);
        Assert.Equal(1_200_000m, till.CurrentBalance);

        // 3. Khi có ca nhân viên đang mở, SETUP bị chặn
        var openShift = new ShiftZReport
        {
            Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId,
            TillId = till.Id, ShiftCode = "CA-01", Status = ShiftState.Open, OpenedScheduleId = Guid.NewGuid()
        };
        cashbookRepo.Shifts.Add(openShift);
        shiftRepo.Items.Add(openShift);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.TransferBetweenDrawersAsync(
            new DrawerTransferRequest(branchId, safe.Id, till.Id, 100_000m, "SETUP")));
        Assert.Equal("UNSETTLED_SHIFT", ex.ErrorCode);
    }

    [Fact]
    public async Task TransferBetweenDrawers_TillTopUp_OnlyAllowsSafeToTill_AndAvoidsDoublePostOnHandover()
    {
        var branchId = Guid.NewGuid();
        var tenant = new FakeTenantContext { CurrentBranchId = branchId };
        var cashbookRepo = new FakeCashbookRepo();
        var accountRepo = new FakeGenericRepo<FinanceAccount>();
        var shiftRepo = new FakeGenericRepo<ShiftZReport>();

        var safe = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Safe, AccountName = "Két sắt", CurrentBalance = 5_000_000m, IsActive = true };
        var till = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Till, AccountName = "Két quầy", CurrentBalance = 500_000m, IsActive = true };
        var openShift = new ShiftZReport
        {
            Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, TillId = till.Id,
            ShiftCode = "CA-EMP-01", Status = ShiftState.Open, OpeningFloat = 500_000m, ExpectedCash = 500_000m,
            OpenedScheduleId = Guid.NewGuid()
        };
        cashbookRepo.Accounts.AddRange([safe, till]);
        accountRepo.Items.AddRange([safe, till]);
        cashbookRepo.Shifts.Add(openShift);
        shiftRepo.Items.Add(openShift);

        var service = CreateService(cashbookRepo, accountRepo, shiftRepo, tenant);

        var ctx = await service.GetDrawerTransferContextAsync(branchId);
        Assert.Equal("TILL_TOP_UP", ctx.Mode);
        Assert.False(ctx.AllowReverseDirection);
        Assert.Equal(openShift.Id, ctx.ActiveShiftId);

        // Chặn chiều ngược Till -> Safe trong lúc bù két giữa ca
        var exReverse = await Assert.ThrowsAsync<BusinessException>(() => service.TransferBetweenDrawersAsync(
            new DrawerTransferRequest(branchId, till.Id, safe.Id, 100_000m, "TILL_TOP_UP", openShift.Id)));
        Assert.Equal("INVALID_DIRECTION", exReverse.ErrorCode);

        // Bù két 400k từ Safe -> Till thành công và gắn ShiftId + OperationId
        var topUp = await service.TransferBetweenDrawersAsync(new DrawerTransferRequest(
            branchId, safe.Id, till.Id, 400_000m, "TILL_TOP_UP", openShift.Id, "Bù tiền lẻ giờ cao điểm"));

        Assert.Equal(4_600_000m, safe.CurrentBalance);
        Assert.Equal(900_000m, till.CurrentBalance);
        Assert.Equal(openShift.Id, topUp.ShiftId);
        Assert.Equal(400_000m, openShift.TotalCashIn);
        Assert.Equal(900_000m, openShift.ExpectedCash);

        var movement = Assert.Single(cashbookRepo.ShiftMovements);
        Assert.Equal(CashMovementType.IN, movement.MovementType);
        Assert.Equal(CashMovementCategory.CASH_DEPOSIT, movement.Category);
        Assert.NotNull(movement.PostedAtUtc);

        // Mô phỏng chốt ca và xác nhận bàn giao qua ShiftService -> ShiftCashbookPoster: KHÔNG được post trùng khoản nạp 400k này
        openShift.Status = ShiftState.Closed;
        openShift.HandoverStatus = HandoverStatus.PENDING;
        openShift.CashbookPostingStatus = CashbookPostingStatus.NotPosted;
        openShift.ActualCashCounted = 900_000m;
        openShift.RetainedFloatAmount = 500_000m;
        openShift.DroppedToSafeAmount = 400_000m;

        var shiftRepoMock = new Mock<IShiftRepository>();
        shiftRepoMock.Setup(r => r.GetByIdAsync(openShift.Id, It.IsAny<CancellationToken>())).ReturnsAsync(openShift);
        var shiftService = new ShiftService(shiftRepoMock.Object, new FakeUnitOfWork(), tenant, service);

        await shiftService.ConfirmHandoverAsync(openShift.Id, new ConfirmHandoverRequest(HandoverStatus.CONFIRMED), "owner-1");

        Assert.DoesNotContain(cashbookRepo.Items, e => e.SourceType == "SHIFT_CASH_IN");
        Assert.Equal(500_000m, till.CurrentBalance);
        Assert.Equal(5_000_000m, safe.CurrentBalance);
    }

    [Fact]
    public async Task Summary_FiltersByFundTypeAndDate_AndExcludesInternalTransfersFromRevenueTotals()
    {
        var branchId = Guid.NewGuid();
        var tenant = new FakeTenantContext { CurrentBranchId = branchId };
        var cashbookRepo = new FakeCashbookRepo();
        var accountRepo = new FakeGenericRepo<FinanceAccount>();
        var shiftRepo = new FakeGenericRepo<ShiftZReport>();

        var safe = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Safe, AccountName = "Két sắt", CurrentBalance = 4_000_000m, IsActive = true };
        var till = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Till, AccountName = "Két quầy", CurrentBalance = 1_000_000m, IsActive = true };
        var bank = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Bank, AccountName = "Ngân hàng", CurrentBalance = 8_000_000m, IsActive = true };
        cashbookRepo.Accounts.AddRange([safe, till, bank]);
        accountRepo.Items.AddRange([safe, till, bank]);

        var d1 = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);
        var transferOperationId = Guid.NewGuid();
        cashbookRepo.Items.AddRange([
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, AccountId = safe.Id, Account = safe, BranchId = branchId, EntryType = CashbookEntryType.Receipt, Amount = 5_000_000m, BalanceAfter = 5_000_000m, CategoryCode = "OFF_POS_SALE", IsTaxApplicable = true, SourceType = "MANUAL", OccurredAtUtc = d1 },
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, AccountId = safe.Id, Account = safe, BranchId = branchId, EntryType = CashbookEntryType.Payment, Amount = 1_000_000m, BalanceAfter = 4_000_000m, CategoryCode = "DRAWER_SETUP", IsTaxApplicable = false, SourceType = "INTERNAL_TRANSFER", OperationId = transferOperationId, OccurredAtUtc = d1 },
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, AccountId = till.Id, Account = till, BranchId = branchId, EntryType = CashbookEntryType.Receipt, Amount = 1_000_000m, BalanceAfter = 1_000_000m, CategoryCode = "DRAWER_SETUP", IsTaxApplicable = false, SourceType = "INTERNAL_TRANSFER", OperationId = transferOperationId, OccurredAtUtc = d1 },
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, AccountId = bank.Id, Account = bank, BranchId = branchId, EntryType = CashbookEntryType.Payment, Amount = 2_000_000m, BalanceAfter = 8_000_000m, CategoryCode = "UTILITY_ELECTRIC", IsTaxApplicable = true, SourceType = "MANUAL", OccurredAtUtc = d1 }
        ]);

        var service = CreateService(cashbookRepo, accountRepo, shiftRepo, tenant);

        var cashSummary = await service.GetSummaryAsync(new CashbookSummaryQuery(branchId, "CASH", d1.Date, d1.Date));
        Assert.Equal(5_000_000m, cashSummary.TotalClosingBalance); // Safe 4M + Till 1M
        Assert.Equal(5_000_000m, cashSummary.TotalReceipts);       // Chuyển nội bộ 1M không cộng ảo vào Tổng thu
        Assert.Equal(0m, cashSummary.TotalPayments);

        var bankSummary = await service.GetSummaryAsync(new CashbookSummaryQuery(branchId, "BANK", d1.Date, d1.Date));
        Assert.Equal(8_000_000m, bankSummary.TotalClosingBalance);
        Assert.Equal(0m, bankSummary.TotalReceipts);
        Assert.Equal(2_000_000m, bankSummary.TotalPayments);
    }

    [Fact]
    public async Task PnLReport_IncludesManualCashbookExpenses_ExcludingOwnerDrawAndAssetPurchase()
    {
        var tenant = new FakeTenantContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"PnLManualOpex_{Guid.NewGuid()}")
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        await using var db = new AppDbContext(options, tenant);

        var branchId = Guid.NewGuid();
        var safe = new FinanceAccount { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountType = FinanceAccountType.Safe, AccountName = "Két sắt", IsActive = true };
        db.FinanceAccounts.Add(safe);

        var txTime = new DateTime(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc);
        db.CashbookEntries.AddRange([
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountId = safe.Id, Account = safe, EntryCode = "PC-01", EntryType = CashbookEntryType.Payment, Amount = 900_000m, BalanceAfter = 100_000m, SourceType = "MANUAL", CategoryCode = "UTILITY_ELECTRIC", CategoryName = "Chi phí điện", IsTaxApplicable = true, OccurredAtUtc = txTime },
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountId = safe.Id, Account = safe, EntryCode = "PC-02", EntryType = CashbookEntryType.Payment, Amount = 400_000m, BalanceAfter = 0m, SourceType = "MANUAL", CategoryCode = "OTHER_PAYMENT", CategoryName = "Tiếp khách", IsTaxApplicable = false, OccurredAtUtc = txTime },
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, AccountId = safe.Id, Account = safe, EntryCode = "PC-03", EntryType = CashbookEntryType.Payment, Amount = 5_000_000m, BalanceAfter = 0m, SourceType = "MANUAL", CategoryCode = "OWNER_DRAW", CategoryName = "Rút vốn chủ", IsTaxApplicable = false, OccurredAtUtc = txTime }
        ]);
        await db.SaveChangesAsync();

        var repo = new PnLReportRepository(db);
        var from = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc);

        var expenses = await repo.GetOperatingExpensesAsync(branchId, from, to);
        var trend = await repo.GetDailyTrendAsync(branchId, from, to);

        Assert.Equal(2, expenses.Count);
        Assert.Equal(1_300_000m, expenses.Sum(x => x.Amount));
        Assert.DoesNotContain(expenses, x => x.Category == "Rút vốn chủ");
        Assert.Equal(1_300_000m, trend.Sum(t => t.Expenses));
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
