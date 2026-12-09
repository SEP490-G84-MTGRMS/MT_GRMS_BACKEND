using System;
using System.Collections.Generic;
using System.Data;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.HR.Employees;
using MT_GRMS.Application.HR.Schedules;
using MT_GRMS.Application.HR.Schedules.Dtos;
using MT_GRMS.Application.HR.WorkShifts;
using MT_GRMS.Application.HR.WorkShifts.Dtos;
using MT_GRMS.Application.HR.WorkShifts.Validators;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Application.PosShifts;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using Xunit;

namespace MT_GRMS.UnitTests;

public class EmployeeWorkShiftServiceTests
{
    private readonly Mock<IShiftRepository> _shiftRepo = new();
    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly Mock<ITenantContext> _tenant = new();
    private readonly Mock<IEmployeeRepository> _employeeRepo = new();
    private readonly Mock<IScheduleRepository> _scheduleRepo = new();
    private readonly Mock<ICashbookService> _cashbook = new();
    private readonly Mock<INotificationService> _notifications = new();

    private readonly Guid _branchId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _employeeId = Guid.NewGuid();
    private readonly Guid _tillId = Guid.NewGuid();
    private readonly Guid _safeId = Guid.NewGuid();

    public EmployeeWorkShiftServiceTests()
    {
        _tenant.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");
        _tenant.SetupGet(t => t.CurrentUserId).Returns(_userId);
        _tenant.SetupGet(t => t.CurrentRole).Returns("STAFF");

        _uow.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        _uow.Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<WorkShiftHandoverSummaryDto>>>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<IsolationLevel>()))
            .Returns<Func<CancellationToken, Task<WorkShiftHandoverSummaryDto>>, CancellationToken, IsolationLevel>(
                (op, ct, _) => op(ct));

        _employeeRepo.Setup(r => r.GetByUserIdAsync(_userId.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Employee { Id = _employeeId, FullName = "Nguyễn Văn A", UserId = _userId.ToString() });

        _cashbook.Setup(c => c.GetOrCreateTillAsync(_branchId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FinanceAccount { Id = _tillId, BranchId = _branchId, AccountType = FinanceAccountType.Till, AccountName = "Két quầy chính" });
        _cashbook.Setup(c => c.GetOrCreateSafeAsync(_branchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FinanceAccount { Id = _safeId, BranchId = _branchId, AccountType = FinanceAccountType.Safe, AccountName = "Két sắt chi nhánh" });

        _shiftRepo.Setup(r => r.GetOrCreateBranchTillIdAsync(_branchId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(_tillId);
        _shiftRepo.Setup(r => r.GetBranchSafeAccountIdAsync(_branchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_safeId);
        _shiftRepo.Setup(r => r.GetHistoryAsync(_branchId, It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ShiftZReport>());
    }

    private EmployeeWorkShiftService CreateService(DateTime fixedUtcNow) =>
        new(_shiftRepo.Object, _uow.Object, _tenant.Object, _employeeRepo.Object, _scheduleRepo.Object, _cashbook.Object, _notifications.Object, () => fixedUtcNow);

    [Fact]
    public async Task CheckEligibility_NotCheckedIn_ReturnsNotCheckedIn()
    {
        // 09:00 VN = 02:00 UTC
        var nowUtc = new DateTime(2026, 12, 7, 2, 0, 0, DateTimeKind.Utc);
        var todayVn = new DateTime(2026, 12, 7);

        _scheduleRepo.Setup(r => r.GetListAsync(It.Is<ScheduleQueryFilter>(f => f.FromDate == todayVn), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new EmployeeSchedule
                {
                    Id = Guid.NewGuid(), EmployeeId = _employeeId, BranchId = _branchId,
                    WorkDate = todayVn, ShiftName = "Ca Sáng",
                    PlannedStartTime = new TimeSpan(8, 0, 0), PlannedEndTime = new TimeSpan(12, 0, 0),
                    CheckInTime = null
                }
            });
        _scheduleRepo.Setup(r => r.GetListAsync(It.Is<ScheduleQueryFilter>(f => f.FromDate == todayVn.AddDays(-1)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<EmployeeSchedule>());

        var service = CreateService(nowUtc);
        var result = await service.CheckEligibilityAsync(_branchId, _userId, "STAFF");

        Assert.False(result.IsAllowed);
        Assert.Equal("NOT_CHECKED_IN", result.ReasonCode);
        Assert.False(result.CanOpenShift);
        Assert.False(result.CanCloseShift);
    }

    [Fact]
    public async Task CheckEligibility_ExpiredWithoutOt_BlocksSellButAllowsClose()
    {
        // 12:30 VN = 05:30 UTC (ca 08:00-12:00 + 15p grace = 12:15 -> đã quá giờ)
        var nowUtc = new DateTime(2026, 12, 7, 5, 30, 0, DateTimeKind.Utc);
        var todayVn = new DateTime(2026, 12, 7);

        _scheduleRepo.Setup(r => r.GetListAsync(It.Is<ScheduleQueryFilter>(f => f.FromDate == todayVn), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new EmployeeSchedule
                {
                    Id = Guid.NewGuid(), EmployeeId = _employeeId, BranchId = _branchId,
                    WorkDate = todayVn, ShiftName = "Ca Sáng",
                    PlannedStartTime = new TimeSpan(8, 0, 0), PlannedEndTime = new TimeSpan(12, 0, 0),
                    CheckInTime = todayVn.AddHours(8), OvertimeMinutes = 0
                }
            });
        _scheduleRepo.Setup(r => r.GetListAsync(It.Is<ScheduleQueryFilter>(f => f.FromDate == todayVn.AddDays(-1)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<EmployeeSchedule>());

        var service = CreateService(nowUtc);
        var result = await service.CheckEligibilityAsync(_branchId, _userId, "STAFF");

        Assert.False(result.IsAllowed);
        Assert.Equal("SHIFT_EXPIRED_NEED_OT", result.ReasonCode);
        Assert.False(result.CanOpenShift);
        Assert.False(result.CanSell);
        Assert.True(result.CanCloseShift);
    }

    [Fact]
    public async Task CheckEligibility_WithApprovedOvernightOt_AllowsWork()
    {
        // 00:45 VN ngày 08/12 = 17:45 UTC ngày 07/12; ca tối hôm qua 18:00-23:00 + 120p OT -> EffectiveEnd 01:15 ngày 08/12
        var nowUtc = new DateTime(2026, 12, 7, 17, 45, 0, DateTimeKind.Utc);
        var todayVn = new DateTime(2026, 12, 8);
        var yesterdayVn = new DateTime(2026, 12, 7);

        _scheduleRepo.Setup(r => r.GetListAsync(It.Is<ScheduleQueryFilter>(f => f.FromDate == yesterdayVn), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new EmployeeSchedule
                {
                    Id = Guid.NewGuid(), EmployeeId = _employeeId, BranchId = _branchId,
                    WorkDate = yesterdayVn, ShiftName = "Ca Tối",
                    PlannedStartTime = new TimeSpan(18, 0, 0), PlannedEndTime = new TimeSpan(23, 0, 0),
                    CheckInTime = yesterdayVn.AddHours(18), OvertimeMinutes = 120
                }
            });
        _scheduleRepo.Setup(r => r.GetListAsync(It.Is<ScheduleQueryFilter>(f => f.FromDate == todayVn), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<EmployeeSchedule>());

        var service = CreateService(nowUtc);
        var result = await service.CheckEligibilityAsync(_branchId, _userId, "STAFF");

        Assert.True(result.IsAllowed);
        Assert.True(result.CanSell);
        Assert.Equal(120, result.ApprovedOvertimeMinutes);
    }

    [Fact]
    public async Task OpenWorkShift_ValidCheckedInEmployee_ResolvesRealTillIdAndLinksSchedule()
    {
        var nowUtc = new DateTime(2026, 12, 7, 2, 0, 0, DateTimeKind.Utc);
        var todayVn = new DateTime(2026, 12, 7);
        var scheduleId = Guid.NewGuid();
        var prevShiftId = Guid.NewGuid();

        _scheduleRepo.Setup(r => r.GetListAsync(It.Is<ScheduleQueryFilter>(f => f.FromDate == todayVn), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new EmployeeSchedule
                {
                    Id = scheduleId, EmployeeId = _employeeId, BranchId = _branchId,
                    WorkDate = todayVn, ShiftName = "Ca Sáng",
                    PlannedStartTime = new TimeSpan(8, 0, 0), PlannedEndTime = new TimeSpan(12, 0, 0),
                    CheckInTime = todayVn.AddHours(7).AddMinutes(55)
                }
            });
        _scheduleRepo.Setup(r => r.GetListAsync(It.Is<ScheduleQueryFilter>(f => f.FromDate == todayVn.AddDays(-1)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<EmployeeSchedule>());

        _shiftRepo.Setup(r => r.GetActiveShiftAsync(_branchId, It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ShiftZReport?)null);
        _shiftRepo.Setup(r => r.GetLatestClosedShiftAsync(_branchId, _tillId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShiftZReport { Id = prevShiftId, RetainedFloatAmount = 500_000m });
        _shiftRepo.Setup(r => r.GenerateNextShiftCodeAsync(_branchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("CA-20261207-01");

        ShiftZReport? addedShift = null;
        _shiftRepo.Setup(r => r.AddShiftAsync(It.IsAny<ShiftZReport>(), It.IsAny<CancellationToken>()))
            .Callback<ShiftZReport, CancellationToken>((s, _) => addedShift = s)
            .Returns(Task.CompletedTask);

        var service = CreateService(nowUtc);
        var summary = await service.OpenWorkShiftAsync(
            _userId,
            "STAFF",
            new OpenEmployeeWorkShiftRequest(_branchId, 500_000m, Notes: "Nhận két đủ"));

        Assert.NotNull(addedShift);
        Assert.Equal(_tillId, summary.TillId);
        Assert.Equal(scheduleId, summary.OpenedScheduleId);
        Assert.Equal(prevShiftId, addedShift!.PrevShiftId);
        Assert.Equal(500_000m, summary.OpeningFloat);
        Assert.Equal(500_000m, summary.ExpectedCash);
        Assert.Equal(ShiftState.Open, summary.Status);
    }

    [Fact]
    public async Task CloseWorkShift_WithPendingMovement_ThrowsPendingCashMovements()
    {
        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId, BranchId = _branchId, TillId = _tillId, CashierUserId = _userId,
            Status = ShiftState.Open, OpeningFloat = 500_000m,
            CashMovements = new List<ShiftCashMovement>
            {
                new() { Id = Guid.NewGuid(), ShiftId = shiftId, MovementType = CashMovementType.OUT, Category = CashMovementCategory.EXPENSE, Amount = 300_000m, Status = CashMovementStatus.PendingApproval }
            }
        };
        _shiftRepo.Setup(r => r.GetByIdAsync(shiftId, It.IsAny<CancellationToken>())).ReturnsAsync(shift);

        var service = CreateService(DateTime.UtcNow);
        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.CloseWorkShiftAsync(shiftId, _userId, "STORE_OWNER", new CloseEmployeeWorkShiftRequest(500_000m, 500_000m, 0m)));

        Assert.Equal("PENDING_CASH_MOVEMENTS", ex.ErrorCode);
    }

    [Fact]
    public async Task CloseWorkShift_WithDiscrepancyWithoutNote_ThrowsDiscrepancyReasonRequired()
    {
        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId, BranchId = _branchId, TillId = _tillId, CashierUserId = _userId,
            Status = ShiftState.Open, OpeningFloat = 500_000m
        };
        _shiftRepo.Setup(r => r.GetByIdAsync(shiftId, It.IsAny<CancellationToken>())).ReturnsAsync(shift);
        _shiftRepo.Setup(r => r.GetShiftSalesMetricsAsync(shiftId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((1_000_000m, 200_000m, 5));

        var service = CreateService(DateTime.UtcNow);
        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.CloseWorkShiftAsync(shiftId, _userId, "STORE_OWNER", new CloseEmployeeWorkShiftRequest(1_450_000m, 500_000m, 950_000m, Notes: null)));

        Assert.Equal("DISCREPANCY_REASON_REQUIRED", ex.ErrorCode);
    }

    [Fact]
    public async Task CloseWorkShift_ValidAllocation_Calculates4BlocksAndClosesShift()
    {
        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId, BranchId = _branchId, TillId = _tillId, CashierUserId = _userId,
            ShiftCode = "CA-20261207-02", ShiftName = "Ca Sáng",
            Status = ShiftState.Open, OpeningFloat = 500_000m,
            CashMovements = new List<ShiftCashMovement>
            {
                new() { Id = Guid.NewGuid(), ShiftId = shiftId, MovementType = CashMovementType.IN, Category = CashMovementCategory.CASH_DEPOSIT, Amount = 100_000m, Status = CashMovementStatus.Recorded },
                new() { Id = Guid.NewGuid(), ShiftId = shiftId, MovementType = CashMovementType.OUT, Category = CashMovementCategory.EXPENSE, Amount = 50_000m, Status = CashMovementStatus.Recorded },
                new() { Id = Guid.NewGuid(), ShiftId = shiftId, MovementType = CashMovementType.OUT, Category = CashMovementCategory.RETURN_REFUND, Amount = 30_000m, Status = CashMovementStatus.Recorded }
            }
        };
        _shiftRepo.Setup(r => r.GetByIdAsync(shiftId, It.IsAny<CancellationToken>())).ReturnsAsync(shift);
        _shiftRepo.Setup(r => r.GetShiftSalesMetricsAsync(shiftId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((820_000m, 530_000m, 3));

        // ExpectedCash = 500k + 820k + 100k - 50k - 30k = 1_340_000
        var service = CreateService(new DateTime(2026, 12, 7, 5, 0, 0, DateTimeKind.Utc));
        var summary = await service.CloseWorkShiftAsync(
            shiftId,
            _userId,
            "STORE_OWNER",
            new CloseEmployeeWorkShiftRequest(1_340_000m, 500_000m, 840_000m, Notes: "Bàn giao đủ"));

        Assert.Equal(ShiftState.Closed, summary.Status);
        Assert.Equal(HandoverStatus.PENDING, summary.HandoverStatus);
        Assert.Equal(3, summary.TotalOrdersCount);
        Assert.Equal(1_350_000m, summary.TotalSales);
        Assert.Equal(1, summary.CashInCount);
        Assert.Equal(100_000m, summary.TotalCashIn);
        Assert.Equal(1, summary.CashOutCount);
        Assert.Equal(50_000m, summary.TotalCashOut);
        Assert.Equal(1, summary.ReturnOrdersCount);
        Assert.Equal(30_000m, summary.TotalCashRefunds);
        Assert.Equal(1_340_000m, summary.ExpectedCash);
        Assert.Equal(840_000m, summary.NetCashInShift);
        Assert.Equal(0m, summary.Discrepancy);
        Assert.Equal(500_000m, summary.RetainedFloatAmount);
        Assert.Equal(840_000m, summary.DroppedToSafeAmount);
        Assert.Equal(_safeId, shift.DestinationFundId);
    }

    [Fact]
    public async Task CloseWorkShift_WithDiscrepancyAndNote_NotifiesOwner()
    {
        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId, BranchId = _branchId, TillId = _tillId, CashierUserId = _userId,
            ShiftCode = "CA-20261207-03", ShiftName = "Ca Chiều",
            Status = ShiftState.Open, OpeningFloat = 500_000m
        };
        _shiftRepo.Setup(r => r.GetByIdAsync(shiftId, It.IsAny<CancellationToken>())).ReturnsAsync(shift);
        _shiftRepo.Setup(r => r.GetShiftSalesMetricsAsync(shiftId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((1_000_000m, 0m, 2));

        var service = CreateService(new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc));
        var summary = await service.CloseWorkShiftAsync(
            shiftId,
            _userId,
            "STORE_OWNER",
            new CloseEmployeeWorkShiftRequest(1_450_000m, 500_000m, 950_000m, Notes: "Thiếu 50k tiền thối"));

        Assert.Equal(-50_000m, summary.Discrepancy);
        Assert.Equal(_safeId, shift.DestinationFundId);
        _notifications.Verify(
            n => n.NotifyTenantOwnersAsync(
                "tenant-1",
                "SHIFT_DISCREPANCY",
                It.Is<string>(t => t.Contains("CA-20261207-03")),
                It.Is<string>(m => m.Contains("Thiếu 50k tiền thối")),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public void Validators_RejectInvalidBoundsAndAllocationMismatch()
    {
        var openValidator = new OpenEmployeeWorkShiftRequestValidator();
        var closeValidator = new CloseEmployeeWorkShiftRequestValidator();

        var invalidOpen = openValidator.Validate(new OpenEmployeeWorkShiftRequest(
            Guid.Empty,
            1_000_000_000_000m,
            ShiftName: new string('A', 151),
            Notes: new string('B', 501)));
        Assert.False(invalidOpen.IsValid);
        Assert.Contains(invalidOpen.Errors, e => e.PropertyName == nameof(OpenEmployeeWorkShiftRequest.BranchId));
        Assert.Contains(invalidOpen.Errors, e => e.PropertyName == nameof(OpenEmployeeWorkShiftRequest.OpeningFloat));
        Assert.Contains(invalidOpen.Errors, e => e.PropertyName == nameof(OpenEmployeeWorkShiftRequest.ShiftName));
        Assert.Contains(invalidOpen.Errors, e => e.PropertyName == nameof(OpenEmployeeWorkShiftRequest.Notes));

        var invalidClose = closeValidator.Validate(new CloseEmployeeWorkShiftRequest(
            1_000_000m,
            400_000m,
            500_000m,
            Notes: new string('C', 1001)));
        Assert.False(invalidClose.IsValid);
        Assert.Contains(invalidClose.Errors, e => e.ErrorMessage.Contains("bằng tiền mặt thực đếm"));
        Assert.Contains(invalidClose.Errors, e => e.PropertyName == nameof(CloseEmployeeWorkShiftRequest.Notes));

        var validClose = closeValidator.Validate(new CloseEmployeeWorkShiftRequest(
            1_000_000m,
            500_000m,
            500_000m,
            Notes: "Bàn giao đủ"));
        Assert.True(validClose.IsValid);
    }

    [Fact]
    public async Task GetHandoverSummaryAsync_ReturnsVietnamUtcPlus7WithoutPlus7Drift()
    {
        var shiftId = Guid.NewGuid();
        var openedUtc = new DateTime(2026, 12, 7, 18, 59, 7, DateTimeKind.Utc);
        var closedUtc = new DateTime(2026, 12, 7, 19, 18, 31, DateTimeKind.Utc);
        var expectedOpenedVn = new DateTime(2026, 12, 8, 1, 59, 7, DateTimeKind.Unspecified);
        var expectedClosedVn = new DateTime(2026, 12, 8, 2, 18, 31, DateTimeKind.Unspecified);

        // Mô phỏng Npgsql (EnableLegacyTimestampBehavior=true) đọc cột timestamptz thành DateTimeKind.Local
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = "tenant-1",
            BranchId = _branchId,
            TillId = _tillId,
            ShiftCode = "CA-20261208-04",
            ShiftName = "Ca Đêm - Sáng",
            CashierUserId = _userId,
            Status = ShiftState.Closed,
            OpeningFloat = 1_000_000m,
            ExpectedCash = 1_000_000m,
            OpenedAtUtc = openedUtc.ToLocalTime(),
            ClosedAtUtc = closedUtc.ToLocalTime(),
        };

        _shiftRepo.Setup(r => r.GetByIdAsync(shiftId, It.IsAny<CancellationToken>())).ReturnsAsync(shift);

        var service = CreateService(new DateTime(2026, 12, 7, 19, 30, 0, DateTimeKind.Utc));
        var summary = await service.GetHandoverSummaryAsync(shiftId);

        Assert.Equal(DateTimeKind.Unspecified, summary.OpenedAtUtc.Kind);
        Assert.Equal(expectedOpenedVn, summary.OpenedAtUtc);
        Assert.NotNull(summary.ClosedAtUtc);
        Assert.Equal(DateTimeKind.Unspecified, summary.ClosedAtUtc!.Value.Kind);
        Assert.Equal(expectedClosedVn, summary.ClosedAtUtc.Value);
    }

    [Fact]
    public async Task GetBranchTillsForOpenAsync_MarksOccupiedTillAndReturnsSuggestedFloatForFreeTill()
    {
        var till1Id = Guid.NewGuid();
        var till2Id = Guid.NewGuid();
        var till1 = new FinanceAccount { Id = till1Id, BranchId = _branchId, AccountType = FinanceAccountType.Till, AccountName = "Két quầy 1", AccountNumber = "TILL-01", IsActive = true };
        var till2 = new FinanceAccount { Id = till2Id, BranchId = _branchId, AccountType = FinanceAccountType.Till, AccountName = "Két quầy 2", AccountNumber = "TILL-02", IsActive = true };

        _shiftRepo.Setup(r => r.GetBranchTillsAsync(_branchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { till1, till2 });
        _shiftRepo.Setup(r => r.GetActiveShiftsByBranchAsync(_branchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new ShiftZReport
                {
                    Id = Guid.NewGuid(),
                    BranchId = _branchId,
                    TillId = till1Id,
                    ShiftCode = "CA-20261208-01",
                    CashierUserId = _userId,
                    Status = ShiftState.Open,
                    ParticipantsJson = "[{\"FullName\":\"Nguyễn Văn A\"}]"
                }
            });
        _shiftRepo.Setup(r => r.GetLatestClosedShiftAsync(_branchId, till2Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShiftZReport { Id = Guid.NewGuid(), TillId = till2Id, RetainedFloatAmount = 350_000m });

        var service = CreateService(DateTime.UtcNow);
        var tills = await service.GetBranchTillsForOpenAsync(_branchId);

        Assert.Equal(2, tills.Count);
        Assert.True(tills[0].IsOccupied);
        Assert.Equal("CA-20261208-01", tills[0].OccupiedByShiftCode);
        Assert.Equal("Nguyễn Văn A", tills[0].OccupiedByCashierName);
        Assert.Null(tills[0].SuggestedOpeningFloat);

        Assert.False(tills[1].IsOccupied);
        Assert.Equal(350_000m, tills[1].SuggestedOpeningFloat);
    }

    [Fact]
    public async Task OpenWorkShift_SecondEmployeeSelectsOccupiedTill_ThrowsTillAlreadyInUse()
    {
        var nowUtc = new DateTime(2026, 12, 8, 2, 0, 0, DateTimeKind.Utc);
        var todayVn = new DateTime(2026, 12, 8);
        var userB = Guid.NewGuid();
        var empB = Guid.NewGuid();
        var till1Id = Guid.NewGuid();

        _employeeRepo.Setup(r => r.GetByUserIdAsync(userB.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Employee { Id = empB, FullName = "Trần Thị B", UserId = userB.ToString() });
        _scheduleRepo.Setup(r => r.GetListAsync(It.Is<ScheduleQueryFilter>(f => f.EmployeeId == empB && f.FromDate == todayVn), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new EmployeeSchedule
                {
                    Id = Guid.NewGuid(), EmployeeId = empB, BranchId = _branchId,
                    WorkDate = todayVn, ShiftName = "Ca Sáng",
                    PlannedStartTime = new TimeSpan(8, 0, 0), PlannedEndTime = new TimeSpan(12, 0, 0),
                    CheckInTime = todayVn.AddHours(8)
                }
            });
        _scheduleRepo.Setup(r => r.GetListAsync(It.Is<ScheduleQueryFilter>(f => f.EmployeeId == empB && f.FromDate == todayVn.AddDays(-1)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<EmployeeSchedule>());

        _shiftRepo.Setup(r => r.GetBranchTillsAsync(_branchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new FinanceAccount { Id = till1Id, BranchId = _branchId, AccountType = FinanceAccountType.Till, AccountName = "Két quầy 1", IsActive = true } });
        _shiftRepo.Setup(r => r.GetActiveShiftAsync(_branchId, null, userB, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ShiftZReport?)null);
        _shiftRepo.Setup(r => r.GetActiveShiftAsync(_branchId, till1Id, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShiftZReport { Id = Guid.NewGuid(), BranchId = _branchId, TillId = till1Id, ShiftCode = "CA-20261208-01", CashierUserId = _userId, Status = ShiftState.Open });

        var service = CreateService(nowUtc);
        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.OpenWorkShiftAsync(userB, "STAFF", new OpenEmployeeWorkShiftRequest(_branchId, 500_000m, TillId: till1Id)));

        Assert.Equal("TILL_ALREADY_IN_USE", ex.ErrorCode);
    }

    [Fact]
    public async Task OpenWorkShift_TwoEmployeesOnDifferentTills_BothOpenIndependently()
    {
        var nowUtc = new DateTime(2026, 12, 8, 2, 0, 0, DateTimeKind.Utc);
        var todayVn = new DateTime(2026, 12, 8);
        var userB = Guid.NewGuid();
        var empB = Guid.NewGuid();
        var till1Id = Guid.NewGuid();
        var till2Id = Guid.NewGuid();

        _employeeRepo.Setup(r => r.GetByUserIdAsync(userB.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Employee { Id = empB, FullName = "Trần Thị B", UserId = userB.ToString() });
        _scheduleRepo.Setup(r => r.GetListAsync(It.Is<ScheduleQueryFilter>(f => f.EmployeeId == empB && f.FromDate == todayVn), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new EmployeeSchedule
                {
                    Id = Guid.NewGuid(), EmployeeId = empB, BranchId = _branchId,
                    WorkDate = todayVn, ShiftName = "Ca Sáng",
                    PlannedStartTime = new TimeSpan(8, 0, 0), PlannedEndTime = new TimeSpan(12, 0, 0),
                    CheckInTime = todayVn.AddHours(8)
                }
            });
        _scheduleRepo.Setup(r => r.GetListAsync(It.Is<ScheduleQueryFilter>(f => f.EmployeeId == empB && f.FromDate == todayVn.AddDays(-1)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<EmployeeSchedule>());

        _shiftRepo.Setup(r => r.GetBranchTillsAsync(_branchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new FinanceAccount { Id = till1Id, BranchId = _branchId, AccountType = FinanceAccountType.Till, AccountName = "Két quầy 1", IsActive = true },
                new FinanceAccount { Id = till2Id, BranchId = _branchId, AccountType = FinanceAccountType.Till, AccountName = "Két quầy 2", IsActive = true }
            });
        _shiftRepo.Setup(r => r.GetActiveShiftAsync(_branchId, null, userB, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ShiftZReport?)null);
        _shiftRepo.Setup(r => r.GetActiveShiftAsync(_branchId, till2Id, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ShiftZReport?)null);
        _shiftRepo.Setup(r => r.GenerateNextShiftCodeAsync(_branchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("CA-20261208-02");

        var service = CreateService(nowUtc);
        var summary = await service.OpenWorkShiftAsync(userB, "STAFF", new OpenEmployeeWorkShiftRequest(_branchId, 300_000m, TillId: till2Id));

        Assert.Equal(till2Id, summary.TillId);
        Assert.Equal("Két quầy 2", summary.TillName);
        Assert.Equal(userB, summary.CashierUserId);
        Assert.Equal("CA-20261208-02", summary.ShiftCode);
    }

    [Fact]
    public async Task CloseWorkShift_DifferentEmployeeCannotCloseAnothersShift_ThrowsShiftCloseForbidden()
    {
        var nowUtc = new DateTime(2026, 12, 8, 2, 0, 0, DateTimeKind.Utc);
        var todayVn = new DateTime(2026, 12, 8);
        var userB = Guid.NewGuid();
        var empB = Guid.NewGuid();
        var shiftAId = Guid.NewGuid();

        _employeeRepo.Setup(r => r.GetByUserIdAsync(userB.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Employee { Id = empB, FullName = "Trần Thị B", UserId = userB.ToString() });
        _scheduleRepo.Setup(r => r.GetListAsync(It.Is<ScheduleQueryFilter>(f => f.EmployeeId == empB && f.FromDate == todayVn), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new EmployeeSchedule
                {
                    Id = Guid.NewGuid(), EmployeeId = empB, BranchId = _branchId,
                    WorkDate = todayVn, ShiftName = "Ca Sáng",
                    PlannedStartTime = new TimeSpan(8, 0, 0), PlannedEndTime = new TimeSpan(12, 0, 0),
                    CheckInTime = todayVn.AddHours(8)
                }
            });
        _scheduleRepo.Setup(r => r.GetListAsync(It.Is<ScheduleQueryFilter>(f => f.EmployeeId == empB && f.FromDate == todayVn.AddDays(-1)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<EmployeeSchedule>());

        _shiftRepo.Setup(r => r.GetByIdAsync(shiftAId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShiftZReport
            {
                Id = shiftAId,
                BranchId = _branchId,
                TillId = _tillId,
                CashierUserId = _userId, // Ca của NV A
                Status = ShiftState.Open,
                OpeningFloat = 500_000m
            });

        var service = CreateService(nowUtc);
        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.CloseWorkShiftAsync(shiftAId, userB, "STAFF", new CloseEmployeeWorkShiftRequest(500_000m, 500_000m, 0m)));

        Assert.Equal("SHIFT_CLOSE_FORBIDDEN", ex.ErrorCode);
    }

    [Fact]
    public async Task GetActiveWorkShiftAsync_IsolatesByCashierUserId()
    {
        var userB = Guid.NewGuid();
        var shiftA = new ShiftZReport
        {
            Id = Guid.NewGuid(),
            BranchId = _branchId,
            TillId = _tillId,
            ShiftCode = "CA-20261208-01",
            CashierUserId = _userId,
            Status = ShiftState.Open,
            OpeningFloat = 500_000m,
            OpenedAtUtc = new DateTime(2026, 12, 8, 8, 0, 0)
        };

        _shiftRepo.Setup(r => r.GetActiveShiftAsync(_branchId, null, _userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(shiftA);
        _shiftRepo.Setup(r => r.GetActiveShiftAsync(_branchId, null, userB, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ShiftZReport?)null);

        var service = CreateService(DateTime.UtcNow);
        var resultA = await service.GetActiveWorkShiftAsync(_branchId, _userId);
        var resultB = await service.GetActiveWorkShiftAsync(_branchId, userB);

        Assert.NotNull(resultA);
        Assert.Equal(_userId, resultA!.CashierUserId);
        Assert.Null(resultB);
    }

    [Fact]
    public async Task OpenWorkShiftAsync_OpeningDiscrepancyWithoutNote_ThrowsOpeningDiscrepancyReasonRequired()
    {
        var nowUtc = new DateTime(2026, 12, 9, 2, 0, 0, DateTimeKind.Utc); // 09:00 VN
        var todayVn = new DateTime(2026, 12, 9);
        var till = new FinanceAccount
        {
            Id = _tillId,
            BranchId = _branchId,
            AccountType = FinanceAccountType.Till,
            AccountName = "Két quầy 1",
            CurrentBalance = 1_500_000m,
            IsActive = true
        };

        _employeeRepo.Setup(r => r.GetByUserIdAsync(_userId.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Employee { Id = _employeeId, FullName = "Nguyễn Văn A", UserId = _userId.ToString() });
        _scheduleRepo.Setup(r => r.GetListAsync(It.Is<ScheduleQueryFilter>(f => f.FromDate == todayVn), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new EmployeeSchedule
                {
                    Id = Guid.NewGuid(), EmployeeId = _employeeId, BranchId = _branchId,
                    WorkDate = todayVn, ShiftName = "Ca Sáng",
                    PlannedStartTime = new TimeSpan(8, 0, 0), PlannedEndTime = new TimeSpan(12, 0, 0),
                    CheckInTime = todayVn.AddHours(8)
                }
            });
        _scheduleRepo.Setup(r => r.GetListAsync(It.Is<ScheduleQueryFilter>(f => f.FromDate == todayVn.AddDays(-1)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<EmployeeSchedule>());
        _shiftRepo.Setup(r => r.GetBranchTillsAsync(_branchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { till });
        _shiftRepo.Setup(r => r.GetLatestClosedShiftAsync(_branchId, _tillId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShiftZReport
            {
                Id = Guid.NewGuid(),
                BranchId = _branchId,
                TillId = _tillId,
                Status = ShiftState.Closed,
                CashbookPostingStatus = CashbookPostingStatus.Posted,
                RetainedFloatAmount = 1_500_000m
            });

        var service = CreateService(nowUtc);
        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.OpenWorkShiftAsync(_userId, "STAFF", new OpenEmployeeWorkShiftRequest(_branchId, 0m, _tillId, Notes: null)));

        Assert.Equal("OPENING_DISCREPANCY_REASON_REQUIRED", ex.ErrorCode);
        Assert.Equal(1_500_000m, till.CurrentBalance); // Không ghi đè số dư két
    }

    [Fact]
    public async Task OpenWorkShiftAsync_OpeningDiscrepancyWithNote_SavesTaggedNoteAndNotifiesOwner()
    {
        var nowUtc = new DateTime(2026, 12, 9, 2, 0, 0, DateTimeKind.Utc); // 09:00 VN
        var todayVn = new DateTime(2026, 12, 9);
        var till = new FinanceAccount
        {
            Id = _tillId,
            BranchId = _branchId,
            AccountType = FinanceAccountType.Till,
            AccountName = "Két quầy 1",
            CurrentBalance = 1_500_000m,
            IsActive = true
        };

        _employeeRepo.Setup(r => r.GetByUserIdAsync(_userId.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Employee { Id = _employeeId, FullName = "Nguyễn Văn A", UserId = _userId.ToString() });
        _scheduleRepo.Setup(r => r.GetListAsync(It.Is<ScheduleQueryFilter>(f => f.FromDate == todayVn), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new EmployeeSchedule
                {
                    Id = Guid.NewGuid(), EmployeeId = _employeeId, BranchId = _branchId,
                    WorkDate = todayVn, ShiftName = "Ca Sáng",
                    PlannedStartTime = new TimeSpan(8, 0, 0), PlannedEndTime = new TimeSpan(12, 0, 0),
                    CheckInTime = todayVn.AddHours(8)
                }
            });
        _scheduleRepo.Setup(r => r.GetListAsync(It.Is<ScheduleQueryFilter>(f => f.FromDate == todayVn.AddDays(-1)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<EmployeeSchedule>());
        _shiftRepo.Setup(r => r.GetBranchTillsAsync(_branchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { till });
        _shiftRepo.Setup(r => r.GetLatestClosedShiftAsync(_branchId, _tillId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShiftZReport
            {
                Id = Guid.NewGuid(),
                BranchId = _branchId,
                TillId = _tillId,
                Status = ShiftState.Closed,
                CashbookPostingStatus = CashbookPostingStatus.Posted,
                RetainedFloatAmount = 1_500_000m
            });
        _shiftRepo.Setup(r => r.GenerateNextShiftCodeAsync(_branchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("CA-20261209-01");

        ShiftZReport? savedShift = null;
        _shiftRepo.Setup(r => r.AddShiftAsync(It.IsAny<ShiftZReport>(), It.IsAny<CancellationToken>()))
            .Callback<ShiftZReport, CancellationToken>((s, _) => savedShift = s)
            .Returns(Task.CompletedTask);

        var service = CreateService(nowUtc);
        var result = await service.OpenWorkShiftAsync(
            _userId,
            "STAFF",
            new OpenEmployeeWorkShiftRequest(_branchId, 1_000_000m, _tillId, Notes: "Chủ đã lấy 500k đi đổi tiền lẻ"));

        Assert.NotNull(savedShift);
        Assert.Equal(1_000_000m, result.OpeningFloat);
        Assert.Equal(1_500_000m, till.CurrentBalance); // Số dư két vẫn giữ nguyên
        Assert.Contains("[Lệch đầu ca", savedShift!.Notes);
        Assert.Contains("Chủ đã lấy 500k đi đổi tiền lẻ", savedShift.Notes);
        _notifications.Verify(
            n => n.NotifyTenantOwnersAsync(
                "tenant-1",
                "SHIFT_OPENING_DISCREPANCY",
                It.Is<string>(t => t.Contains("CA-20261209-01")),
                It.Is<string>(m => m.Contains("Chủ đã lấy 500k đi đổi tiền lẻ")),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
