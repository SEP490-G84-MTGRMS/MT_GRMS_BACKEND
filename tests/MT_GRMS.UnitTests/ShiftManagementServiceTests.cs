using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.PosShifts;
using MT_GRMS.Application.PosShifts.Dtos;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using Xunit;

namespace MT_GRMS.UnitTests;

public class ShiftManagementServiceTests
{
    private class FakeTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant_test_mart";
        public Guid CurrentUserId { get; set; } = Guid.Parse("11111111-1111-1111-1111-111111111111");
        public Guid? CurrentBranchId { get; set; } = Guid.Parse("22222222-2222-2222-2222-222222222222");
        public string CurrentRole { get; set; } = "STAFF";

        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }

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

    private class FakeShiftRepository : IShiftRepository
    {
        public List<ShiftZReport> Shifts { get; } = new();
        public List<ShiftCashMovement> CashMovements { get; } = new();

        public decimal MockCashSales { get; set; } = 0m;
        public decimal MockBankRevenue { get; set; } = 0m;
        public int MockOrdersCount { get; set; } = 0;

        public Task<ShiftZReport?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            var shift = Shifts.FirstOrDefault(s => s.Id == id);
            return Task.FromResult(shift);
        }

        public Task<ShiftZReport?> GetActiveShiftAsync(Guid branchId, Guid? tillId = null, Guid? cashierUserId = null, CancellationToken cancellationToken = default)
        {
            var shift = Shifts.FirstOrDefault(s => s.BranchId == branchId && (s.Status == ShiftState.Open || s.Status == ShiftState.Closing) &&
                (!tillId.HasValue || tillId.Value == Guid.Empty || s.TillId == tillId.Value) &&
                (!cashierUserId.HasValue || cashierUserId.Value == Guid.Empty || s.CashierUserId == cashierUserId.Value));
            return Task.FromResult(shift);
        }

        public Task<IReadOnlyList<ShiftZReport>> GetActiveShiftsByBranchAsync(Guid branchId, CancellationToken cancellationToken = default)
        {
            var list = Shifts
                .Where(s => s.BranchId == branchId && (s.Status == ShiftState.Open || s.Status == ShiftState.Closing))
                .OrderByDescending(s => s.OpenedAtUtc)
                .ToList();
            return Task.FromResult<IReadOnlyList<ShiftZReport>>(list);
        }

        public Task<ShiftZReport?> GetLatestClosedShiftAsync(Guid branchId, Guid? tillId = null, CancellationToken cancellationToken = default)
        {
            var shift = Shifts
                .Where(s => s.BranchId == branchId && s.Status == ShiftState.Closed &&
                    (!tillId.HasValue || tillId.Value == Guid.Empty || s.TillId == tillId.Value))
                .OrderByDescending(s => s.ClosedAtUtc ?? s.OpenedAtUtc)
                .FirstOrDefault();
            return Task.FromResult(shift);
        }

        public Task<IReadOnlyList<ShiftZReport>> GetHistoryAsync(Guid branchId, DateTime? fromUtc = null, DateTime? toUtc = null, CancellationToken cancellationToken = default)
        {
            var list = Shifts.Where(s => s.BranchId == branchId).OrderByDescending(s => s.OpenedAtUtc).ToList();
            return Task.FromResult<IReadOnlyList<ShiftZReport>>(list);
        }

        public Task AddShiftAsync(ShiftZReport shift, CancellationToken cancellationToken = default)
        {
            if (shift.Id == Guid.Empty) shift.Id = Guid.NewGuid();
            Shifts.Add(shift);
            return Task.CompletedTask;
        }

        public Task AddCashMovementAsync(ShiftCashMovement movement, CancellationToken cancellationToken = default)
        {
            if (movement.Id == Guid.Empty) movement.Id = Guid.NewGuid();
            CashMovements.Add(movement);
            var shift = Shifts.FirstOrDefault(s => s.Id == movement.ShiftId);
            shift?.CashMovements.Add(movement);
            return Task.CompletedTask;
        }

        public Task<(decimal CashSales, decimal BankRevenue, int OrdersCount)> GetShiftSalesMetricsAsync(Guid shiftId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult((MockCashSales, MockBankRevenue, MockOrdersCount));
        }

        public Task<string> GenerateNextShiftCodeAsync(Guid branchId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult($"CA-{DateTime.UtcNow:yyyyMMdd}-{Shifts.Count + 1:D2}");
        }

        public Tenant? PaymentConfig { get; set; }

        public Task<ShiftCashMovement?> GetCashMovementByIdAsync(Guid movementId, CancellationToken cancellationToken = default)
        {
            var movement = CashMovements.FirstOrDefault(m => m.Id == movementId);
            if (movement != null && movement.Shift == null)
            {
                movement.Shift = Shifts.FirstOrDefault(s => s.Id == movement.ShiftId);
            }
            return Task.FromResult(movement);
        }

        public Task<IReadOnlyList<ShiftCashMovement>> GetPendingMovementsAsync(Guid? branchId, CancellationToken cancellationToken = default)
        {
            var list = CashMovements
                .Where(m => (m.Status == CashMovementStatus.PendingApproval || (m.Category == CashMovementCategory.CASH_DRAW && !m.IsConfirmedByOwner)))
                .ToList();
            return Task.FromResult<IReadOnlyList<ShiftCashMovement>>(list);
        }

        public Task<Tenant?> GetPaymentConfigAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(PaymentConfig);
        }

        public Task SavePaymentConfigAsync(Tenant config, CancellationToken cancellationToken = default)
        {
            PaymentConfig = config;
            return Task.CompletedTask;
        }

        public Task<Guid?> ResolveBranchIdAsync(string? branchIdOrCode, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(branchIdOrCode))
            {
                return Task.FromResult<Guid?>(Guid.NewGuid());
            }
            if (Guid.TryParse(branchIdOrCode, out var g) && g != Guid.Empty)
            {
                return Task.FromResult<Guid?>(g);
            }
            return Task.FromResult<Guid?>(Guid.NewGuid());
        }

        public List<Employee> Employees { get; } = new();
        public List<EmployeeSchedule> Schedules { get; } = new();
        public bool AutoProvideValidSchedule { get; set; } = true;

        public Task<Employee?> GetEmployeeByUserIdAsync(string userId, CancellationToken cancellationToken = default)
        {
            var emp = Employees.FirstOrDefault(e => e.UserId == userId || e.Id.ToString() == userId);
            if (emp == null && AutoProvideValidSchedule)
            {
                emp = new Employee
                {
                    Id = Guid.NewGuid(),
                    UserId = userId,
                    FullName = "Test Cashier",
                    Status = EmployeeStatus.Active
                };
            }
            return Task.FromResult(emp);
        }

        public Task<IReadOnlyList<EmployeeSchedule>> GetCashierSchedulesAsync(Guid employeeId, Guid branchId, DateTime workDate, CancellationToken cancellationToken = default)
        {
            var matched = Schedules.Where(s => s.EmployeeId == employeeId).ToList();
            if (matched.Count == 0 && AutoProvideValidSchedule)
            {
                matched.Add(new EmployeeSchedule
                {
                    EmployeeId = employeeId,
                    BranchId = branchId,
                    WorkDate = workDate.Date,
                    PlannedStartTime = TimeSpan.Zero,
                    PlannedEndTime = new TimeSpan(23, 59, 59),
                    CheckInTime = DateTime.UtcNow.AddMinutes(-5),
                    Status = ScheduleStatus.Scheduled
                });
            }
            return Task.FromResult<IReadOnlyList<EmployeeSchedule>>(matched);
        }

        public Task<IReadOnlyList<EmployeeSchedule>> GetBranchCashierSchedulesAsync(Guid branchId, DateTime workDate, CancellationToken cancellationToken = default)
        {
            var matched = Schedules.Where(s => s.BranchId == branchId && s.WorkDate.Date == workDate.Date).ToList();
            return Task.FromResult<IReadOnlyList<EmployeeSchedule>>(matched);
        }
    }

    private readonly FakeTenantContext _tenantContext;
    private readonly FakeUnitOfWork _unitOfWork;
    private readonly FakeShiftRepository _shiftRepository;
    private readonly ShiftService _service;

    public ShiftManagementServiceTests()
    {
        _tenantContext = new FakeTenantContext();
        _unitOfWork = new FakeUnitOfWork();
        _shiftRepository = new FakeShiftRepository();
        _service = new ShiftService(_shiftRepository, _unitOfWork, _tenantContext);
    }

    [Fact]
    public async Task AddCashMovement_CashIn_IncreasesTotalCashInAndExpectedCash()
    {
        // Arrange
        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            OpeningFloat = 1_000_000m,
            ExpectedCash = 1_000_000m,
            Status = ShiftState.Open
        };
        _shiftRepository.Shifts.Add(shift);

        var request = new CashMovementRequest(
            MovementType: CashMovementType.IN,
            Category: CashMovementCategory.CASH_DEPOSIT,
            Amount: 300_000m,
            Reason: "Đổi tiền lẻ nạp thêm két",
            CreatedByName: "Thu ngân Yến"
        );

        // Act
        var result = await _service.AddCashMovementAsync(shiftId, request);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(CashMovementType.IN, result.MovementType);
        Assert.Equal(300_000m, result.Amount);
        Assert.Equal(300_000m, shift.TotalCashIn);
        Assert.Equal(0m, shift.TotalCashOut);
        Assert.Equal(1_300_000m, shift.ExpectedCash);
    }

    [Fact]
    public async Task AddCashMovement_DerivesMovementTypeFromCategoryInsteadOfTrustingClient()
    {
        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            OpeningFloat = 1_000_000m,
            ExpectedCash = 1_000_000m,
            Status = ShiftState.Open
        };
        _shiftRepository.Shifts.Add(shift);

        // Client gửi sai OUT nhưng CASH_DEPOSIT bắt buộc phải là IN.
        var request = new CashMovementRequest(
            CashMovementType.OUT,
            CashMovementCategory.CASH_DEPOSIT,
            200_000m,
            "Nạp tiền lẻ");

        var result = await _service.AddCashMovementAsync(shiftId, request);

        Assert.Equal(CashMovementType.IN, result.MovementType);
        Assert.Equal(200_000m, shift.TotalCashIn);
        Assert.Equal(0m, shift.TotalCashOut);
        Assert.Equal(1_200_000m, shift.ExpectedCash);
    }

    [Fact]
    public async Task AddCashMovement_DebtCollectionCannotBeCreatedManually()
    {
        var request = new CashMovementRequest(
            CashMovementType.IN,
            CashMovementCategory.DEBT_COLLECT,
            200_000m,
            "Thu nợ khách hàng");

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.AddCashMovementAsync(Guid.NewGuid(), request));

        Assert.Equal("INVALID_MANUAL_CASH_CATEGORY", ex.ErrorCode);
    }

    [Fact]
    public async Task AddCashMovement_CashOut_IncreasesTotalCashOutAndDecreasesExpectedCash()
    {
        // Arrange
        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            OpeningFloat = 1_000_000m,
            ExpectedCash = 1_000_000m,
            Status = ShiftState.Open
        };
        _shiftRepository.Shifts.Add(shift);

        var request = new CashMovementRequest(
            MovementType: CashMovementType.OUT,
            Category: CashMovementCategory.EXPENSE,
            Amount: 150_000m,
            Reason: "Mua túi bóng và nước rửa tay",
            CreatedByName: "Thu ngân Yến"
        );

        // Act
        var result = await _service.AddCashMovementAsync(shiftId, request);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(CashMovementType.OUT, result.MovementType);
        Assert.Equal(150_000m, result.Amount);
        Assert.Equal(150_000m, shift.TotalCashOut);
        Assert.Equal(0m, shift.TotalCashIn);
        Assert.Equal(850_000m, shift.ExpectedCash);
    }

    [Fact]
    public async Task AddCashMovement_WhenExpenseExceedsDrawerCash_ThrowsBusinessException()
    {
        // Arrange
        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            OpeningFloat = 200_000m,
            ExpectedCash = 200_000m,
            Status = ShiftState.Open
        };
        _shiftRepository.Shifts.Add(shift);

        var request = new CashMovementRequest(
            MovementType: CashMovementType.OUT,
            Category: CashMovementCategory.EXPENSE,
            Amount: 500_000m, // Vượt quá 200.000 đ
            Reason: "Chi quá tiền két",
            CreatedByName: "Thu ngân A"
        );

        // Act & Assert
        var ex = await Assert.ThrowsAsync<BusinessException>(() => _service.AddCashMovementAsync(shiftId, request));
        Assert.Equal("EXCEED_DRAWER_CASH", ex.ErrorCode);
    }

    [Fact]
    public async Task AddCashMovement_WhenShiftClosed_ThrowsBusinessException()
    {
        // Arrange
        var shiftId = Guid.NewGuid();
        _shiftRepository.Shifts.Add(new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            Status = ShiftState.Closed
        });

        var request = new CashMovementRequest(CashMovementType.IN, CashMovementCategory.CASH_DEPOSIT, 100_000m, "Nạp muộn");

        // Act & Assert
        var ex = await Assert.ThrowsAsync<BusinessException>(() => _service.AddCashMovementAsync(shiftId, request));
        Assert.Equal("SHIFT_NOT_OPEN", ex.ErrorCode);
    }

    [Fact]
    public async Task AddCashMovement_WhenStaffActsOnAnotherCashiersShift_RejectsWithoutMutation()
    {
        var shiftId = Guid.NewGuid();
        var otherCashierId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = _tenantContext.CurrentBranchId!.Value,
            CashierUserId = otherCashierId,
            OpeningFloat = 1_000_000m,
            ExpectedCash = 1_000_000m,
            Status = ShiftState.Open
        };
        _shiftRepository.Shifts.Add(shift);

        var exception = await Assert.ThrowsAsync<BusinessException>(() => _service.AddCashMovementAsync(
            shiftId,
            new CashMovementRequest(CashMovementType.OUT, CashMovementCategory.EXPENSE, 100_000m, "Chi không thuộc ca của tôi"),
            _tenantContext.CurrentUserId));

        Assert.Equal("SHIFT_ACTOR_DENIED", exception.ErrorCode);
        Assert.Equal(0m, shift.TotalCashOut);
        Assert.Empty(_shiftRepository.CashMovements);
    }

    [Fact]
    public async Task ConfirmHandover_Confirmed_SetsStatusConfirmed()
    {
        _tenantContext.CurrentRole = "STORE_OWNER";
        // Arrange
        var shiftId = Guid.NewGuid();
        _shiftRepository.Shifts.Add(new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            Status = ShiftState.Closed,
            HandoverStatus = HandoverStatus.PENDING
        });

        var request = new ConfirmHandoverRequest(HandoverStatus.CONFIRMED);

        // Act
        var result = await _service.ConfirmHandoverAsync(shiftId, request, "cashier_nam");

        // Assert
        Assert.NotNull(result);
        Assert.Equal(HandoverStatus.CONFIRMED, result.HandoverStatus);
    }

    [Fact]
    public async Task ConfirmHandover_Disputed_SetsStatusDisputedAndAppendsReason()
    {
        _tenantContext.CurrentRole = "STORE_OWNER";
        // Arrange
        var shiftId = Guid.NewGuid();
        _shiftRepository.Shifts.Add(new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            Status = ShiftState.Closed,
            HandoverStatus = HandoverStatus.PENDING,
            Notes = "Giao ca lúc 14h"
        });

        var request = new ConfirmHandoverRequest(
            HandoverStatus.DISPUTED,
            DisputeReason: "Két thực tế thiếu 50,000đ so với số tiền ghi trên biên bản"
        );

        // Act
        var result = await _service.ConfirmHandoverAsync(shiftId, request, "cashier_nam");

        // Assert
        Assert.NotNull(result);
        Assert.Equal(HandoverStatus.DISPUTED, result.HandoverStatus);
        Assert.Contains("[KHIẾU NẠI BÀN GIAO]", result.Notes);
        Assert.Contains("thiếu 50,000đ", result.Notes);
    }

    [Fact]
    public async Task AddCashMovement_WhenExpenseExceedsThreshold_SetsStatusPendingApprovalAndDoesNotAffectExpectedCash()
    {
        // Arrange
        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            OpeningFloat = 1_000_000m,
            ExpectedCash = 1_000_000m,
            Status = ShiftState.Open
        };
        _shiftRepository.Shifts.Add(shift);

        // Act: Chi 350.000đ (vượt hạn mức mặc định 200.000đ)
        var request = new CashMovementRequest(
            CashMovementType.OUT,
            CashMovementCategory.EXPENSE,
            350_000m,
            "Sửa bóng đèn quầy thu ngân",
            "Thu ngân A"
        );
        var result = await _service.AddCashMovementAsync(shiftId, request);

        // Assert
        Assert.Equal(CashMovementStatus.PendingApproval, result.Status);
        Assert.Equal(0m, shift.TotalCashOut);
        Assert.Equal(1_000_000m, shift.ExpectedCash); // Chưa bị trừ
    }

    [Fact]
    public async Task AddCashMovement_WhenExpenseWithinThreshold_SetsStatusRecordedAndReducesExpectedCash()
    {
        // Arrange
        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            OpeningFloat = 1_000_000m,
            ExpectedCash = 1_000_000m,
            Status = ShiftState.Open
        };
        _shiftRepository.Shifts.Add(shift);

        // Act: Chi 150.000đ (nhỏ hơn hạn mức mặc định 200.000đ)
        var request = new CashMovementRequest(
            CashMovementType.OUT,
            CashMovementCategory.EXPENSE,
            150_000m,
            "Mua giấy in bill",
            "Thu ngân A"
        );
        var result = await _service.AddCashMovementAsync(shiftId, request);

        // Assert
        Assert.Equal(CashMovementStatus.Recorded, result.Status);
        Assert.Equal(150_000m, shift.TotalCashOut);
        Assert.Equal(850_000m, shift.ExpectedCash); // Đã trừ
    }

    [Fact]
    public async Task ApproveCashMovement_WhenPending_UpdatesStatusToRecordedAndDeductsCash()
    {
        // Arrange
        _tenantContext.SetRole("STORE_OWNER");
        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            OpeningFloat = 1_000_000m,
            ExpectedCash = 1_000_000m,
            Status = ShiftState.Open
        };
        _shiftRepository.Shifts.Add(shift);

        var movementId = Guid.NewGuid();
        var movement = new ShiftCashMovement
        {
            Id = movementId,
            ShiftId = shiftId,
            Shift = shift,
            MovementType = CashMovementType.OUT,
            Category = CashMovementCategory.EXPENSE,
            Amount = 350_000m,
            Reason = "Sửa đèn",
            Status = CashMovementStatus.PendingApproval
        };
        _shiftRepository.CashMovements.Add(movement);

        // Act
        var result = await _service.ApproveCashMovementAsync(movementId, "Chủ shop Nguyễn Văn A");

        // Assert
        Assert.Equal(CashMovementStatus.Recorded, result.Status);
        Assert.Equal("Chủ shop Nguyễn Văn A", result.ApprovedBy);
        Assert.Equal(350_000m, shift.TotalCashOut);
        Assert.Equal(650_000m, shift.ExpectedCash);

        var second = new ShiftCashMovement
        {
            Id = Guid.NewGuid(), ShiftId = shiftId, Shift = shift,
            Category = CashMovementCategory.EXPENSE, MovementType = CashMovementType.OUT,
            Amount = 700_000m, Status = CashMovementStatus.PendingApproval
        };
        _shiftRepository.CashMovements.Add(second);
        var error = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.ApproveCashMovementAsync(second.Id, "Chủ shop Nguyễn Văn A"));
        Assert.Equal("EXCEED_DRAWER_CASH", error.ErrorCode);
        Assert.Equal(CashMovementStatus.PendingApproval, second.Status);
        Assert.Equal(350_000m, shift.TotalCashOut);
    }

    [Fact]
    public async Task RejectCashMovement_WhenPending_UpdatesStatusToRejectedAndKeepsReason()
    {
        // Arrange
        _tenantContext.SetRole("STORE_OWNER");
        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            OpeningFloat = 1_000_000m,
            ExpectedCash = 1_000_000m,
            Status = ShiftState.Open
        };
        _shiftRepository.Shifts.Add(shift);

        var movementId = Guid.NewGuid();
        var movement = new ShiftCashMovement
        {
            Id = movementId,
            ShiftId = shiftId,
            Shift = shift,
            MovementType = CashMovementType.OUT,
            Category = CashMovementCategory.EXPENSE,
            Amount = 500_000m,
            Reason = "Mua đồ không rõ nguồn gốc",
            Status = CashMovementStatus.PendingApproval
        };
        _shiftRepository.CashMovements.Add(movement);

        // Act
        var result = await _service.RejectCashMovementAsync(movementId, "Chủ Shop", "Chi không hợp lệ");

        // Assert
        Assert.Equal(CashMovementStatus.Rejected, result.Status);
        Assert.Equal("Chi không hợp lệ", result.RejectionReason);
        Assert.Equal(0m, shift.TotalCashOut); // Không trừ két
    }

    [Fact]
    public async Task ApproveCashMovement_WhenActorIsStaff_RejectsWithoutChangingPendingMovement()
    {
        _tenantContext.SetRole("STAFF");
        var movementId = Guid.NewGuid();
        var movement = new ShiftCashMovement
        {
            Id = movementId,
            ShiftId = Guid.NewGuid(),
            MovementType = CashMovementType.OUT,
            Category = CashMovementCategory.EXPENSE,
            Amount = 300_000m,
            Reason = "Chi cần duyệt",
            Status = CashMovementStatus.PendingApproval
        };
        _shiftRepository.CashMovements.Add(movement);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _service.ApproveCashMovementAsync(movementId, "Nhân viên"));

        Assert.Equal(CashMovementStatus.PendingApproval, movement.Status);
        Assert.Null(movement.ApprovedAtUtc);
    }

    [Fact]
    public async Task ForceCloseShift_ByOwnerWithReason_ClosesShift_AndSetsForceCloseReason()
    {
        // Arrange (REQ-SHIFT-SHARED-05)
        var shiftId = Guid.NewGuid();
        var ownerUserId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            OpeningFloat = 2_000_000m,
            ExpectedCash = 2_000_000m,
            Status = ShiftState.Open
        };
        _shiftRepository.Shifts.Add(shift);

        // Act
        var result = await _service.ForceCloseShiftAsync(
            shiftId,
            ownerUserId,
            new ForceCloseShiftRequest(2_000_000m, 1_500_000m, 500_000m, "Nhân viên về hết, chủ kiểm đếm đóng ca"));

        // Assert
        Assert.Equal(ShiftState.ForceClosed, result.Status);
        Assert.Equal(ownerUserId, result.ClosedByUserId);
        Assert.Equal("Nhân viên về hết, chủ kiểm đếm đóng ca", result.ForceCloseReason);
    }

    [Fact]
    public async Task ForceCloseShift_WithoutReason_ThrowsReasonRequired()
    {
        // Arrange (REQ-SHIFT-SHARED-05)
        var shiftId = Guid.NewGuid();

        // Act & Assert
        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.ForceCloseShiftAsync(
                shiftId,
                Guid.NewGuid(),
                new ForceCloseShiftRequest(2_000_000m, 1_500_000m, 500_000m, "")));

        Assert.Equal("REASON_REQUIRED", ex.ErrorCode);
    }

    [Fact]
    public async Task RecordParticipantAsync_AddsOrUpdatesParticipant()
    {
        // Arrange (REQ-SHIFT-SHARED-02)
        var shiftId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        _shiftRepository.Shifts.Add(new ShiftZReport { Id = shiftId, Status = ShiftState.Open });

        // Act 1: Thêm mới người tham gia
        await _service.RecordParticipantAsync(shiftId, userId, "cashier1", "Thu Ngân Một");
        var p1 = (await _service.GetShiftByIdAsync(shiftId))!.Participants!.Single();

        Assert.NotNull(p1);
        Assert.Equal("Thu Ngân Một", p1.FullName);

        // Act 2: Cập nhật hoạt động
        await _service.RecordParticipantAsync(shiftId, userId, "cashier1", "Thu Ngân Một Updated");
        var p2 = (await _service.GetShiftByIdAsync(shiftId))!.Participants!.Single();

        Assert.NotNull(p2);
        Assert.Equal("Thu Ngân Một Updated", p2.FullName);
    }

    [Fact]
    public async Task GetShiftHistoryAsync_ReturnsShiftsWithParticipantSnapshot()
    {
        // Arrange (REQ-SHIFT-HIST-01)
        _tenantContext.SetRole("STORE_OWNER");
        var branchId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant_test_mart",
            BranchId = branchId,
            ShiftCode = "CA-20261108-01",
            ShiftName = "Ca Sáng",
            CashierUserId = Guid.NewGuid(),
            Status = ShiftState.Closed,
            OpenedAtUtc = DateTime.UtcNow.AddHours(-4),
            ClosedAtUtc = DateTime.UtcNow,
            OpeningFloat = 1_000_000m,
            ActualCashCounted = 2_500_000m,
            HandoverStatus = HandoverStatus.PENDING
        };
        shift.ParticipantsJson = JsonSerializer.Serialize(new[] { new ShiftParticipantDto(
            Guid.NewGuid(), shift.Id, Guid.NewGuid(), "thu_ngan_1", "Nguyễn Thu Ngân",
            DateTime.UtcNow.AddHours(-4), DateTime.UtcNow.AddMinutes(-10)) });
        _shiftRepository.Shifts.Add(shift);

        // Act
        var result = await _service.GetShiftHistoryAsync(branchId);

        // Assert
        Assert.NotNull(result);
        Assert.Single(result);
        var item = result.First();
        Assert.Equal("CA-20261108-01", item.ShiftCode);
        Assert.Equal("Nguyễn Thu Ngân", Assert.Single(item.Participants!).FullName);
        Assert.Empty(item.CloseConfirmations!);
    }

    [Fact]
    public async Task ConfirmHandoverAsync_Confirmed_UpdatesStatusSuccessfully()
    {
        _tenantContext.CurrentRole = "STORE_OWNER";
        // Arrange (REQ-SHIFT-HIST-02)
        var shift = new ShiftZReport
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant_test_mart",
            BranchId = Guid.NewGuid(),
            ShiftCode = "CA-20261108-02",
            ShiftName = "Ca Chiều",
            CashierUserId = Guid.NewGuid(),
            Status = ShiftState.Closed,
            OpeningFloat = 1_000_000m,
            ActualCashCounted = 3_000_000m,
            HandoverStatus = HandoverStatus.PENDING
        };
        _shiftRepository.Shifts.Add(shift);

        var request = new ConfirmHandoverRequest(HandoverStatus.CONFIRMED, null);

        // Act
        var result = await _service.ConfirmHandoverAsync(shift.Id, request, "cashier_next_user");

        // Assert
        Assert.Equal(HandoverStatus.CONFIRMED, result.HandoverStatus);
    }

    [Fact]
    public async Task ConfirmHandoverAsync_Disputed_SetsStatusAndNotes()
    {
        _tenantContext.CurrentRole = "STORE_OWNER";
        // Arrange (REQ-SHIFT-HIST-02)
        var shift = new ShiftZReport
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant_test_mart",
            BranchId = Guid.NewGuid(),
            ShiftCode = "CA-20261108-03",
            ShiftName = "Ca Tối",
            CashierUserId = Guid.NewGuid(),
            Status = ShiftState.Closed,
            OpeningFloat = 1_000_000m,
            ActualCashCounted = 2_800_000m,
            HandoverStatus = HandoverStatus.PENDING
        };
        _shiftRepository.Shifts.Add(shift);

        var request = new ConfirmHandoverRequest(HandoverStatus.DISPUTED, "Thiếu 200.000đ tiền mặt trong két");

        // Act
        var result = await _service.ConfirmHandoverAsync(shift.Id, request, "cashier_next_user");

        // Assert
        Assert.Equal(HandoverStatus.DISPUTED, result.HandoverStatus);
        Assert.Contains("Thiếu 200.000đ tiền mặt trong két", result.Notes);
    }

    [Fact]
    public async Task ConfirmHandoverAsync_WhenShiftIsOpen_IsRejected()
    {
        _tenantContext.CurrentRole = "STORE_OWNER";
        var shift = new ShiftZReport { Id = Guid.NewGuid(), TenantId = "tenant_test_mart", Status = ShiftState.Open, ShiftName = "Ca sáng" };
        _shiftRepository.Shifts.Add(shift);

        var error = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.ConfirmHandoverAsync(shift.Id, new ConfirmHandoverRequest(HandoverStatus.CONFIRMED, null), "owner"));

        Assert.Equal("SHIFT_NOT_CLOSED", error.ErrorCode);
        Assert.NotEqual(HandoverStatus.CONFIRMED, shift.HandoverStatus);
    }

    [Fact]
    public async Task ConfirmHandoverAsync_WhenAlreadyConfirmed_IsRejected()
    {
        _tenantContext.CurrentRole = "STORE_OWNER";
        var shift = new ShiftZReport { Id = Guid.NewGuid(), TenantId = "tenant_test_mart", Status = ShiftState.Closed, HandoverStatus = HandoverStatus.CONFIRMED };
        _shiftRepository.Shifts.Add(shift);

        var error = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.ConfirmHandoverAsync(shift.Id, new ConfirmHandoverRequest(HandoverStatus.CONFIRMED, null), "owner"));

        Assert.Equal("HANDOVER_ALREADY_CONFIRMED", error.ErrorCode);
    }

    [Fact]
    public async Task ConfirmHandoverAsync_DisputeWithoutReason_IsRejected()
    {
        _tenantContext.CurrentRole = "STORE_OWNER";
        var shift = new ShiftZReport { Id = Guid.NewGuid(), TenantId = "tenant_test_mart", Status = ShiftState.Closed, HandoverStatus = HandoverStatus.PENDING };
        _shiftRepository.Shifts.Add(shift);

        var error = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.ConfirmHandoverAsync(shift.Id, new ConfirmHandoverRequest(HandoverStatus.DISPUTED, " "), "owner"));

        Assert.Equal("DISPUTE_REASON_REQUIRED", error.ErrorCode);
        Assert.Equal(HandoverStatus.PENDING, shift.HandoverStatus);
    }

    [Fact]
    public async Task CheckCashierShiftEligibility_WhenStoreOwnerRole_ReturnsAllowedAndExempt()
    {
        // Arrange
        var branchId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        // Act
        var result = await _service.CheckCashierShiftEligibilityAsync(branchId, userId, "STORE_OWNER");

        // Assert
        Assert.True(result.IsAllowed);
        Assert.True(result.IsExempt);
        Assert.Null(result.Reason);
    }

    [Fact]
    public async Task CheckCashierShiftEligibility_WhenNoEmployeeProfile_ReturnsNotAllowed()
    {
        // Arrange
        var branchId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        _shiftRepository.AutoProvideValidSchedule = false;

        // Act
        var result = await _service.CheckCashierShiftEligibilityAsync(branchId, userId, "EMPLOYEE");

        // Assert
        Assert.False(result.IsAllowed);
        Assert.False(result.IsExempt);
        Assert.Contains("Không tìm thấy hồ sơ nhân viên", result.Reason);
    }

    [Fact]
    public async Task CheckCashierShiftEligibility_WhenNoScheduleToday_ReturnsNotAllowed()
    {
        // Arrange
        var branchId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        _shiftRepository.AutoProvideValidSchedule = false;
        var emp = new Employee
        {
            Id = Guid.NewGuid(),
            UserId = userId.ToString(),
            FullName = "Nguyễn Văn Minh",
            Status = EmployeeStatus.Active
        };
        _shiftRepository.Employees.Add(emp);

        // Act
        var result = await _service.CheckCashierShiftEligibilityAsync(branchId, userId, "EMPLOYEE");

        // Assert
        Assert.False(result.IsAllowed);
        Assert.False(result.IsExempt);
        Assert.Contains("Bạn không có lịch làm việc trong ca hiện tại", result.Reason);
    }

    [Fact]
    public async Task CheckCashierShiftEligibility_WhenHasValidSchedule_ReturnsAllowed()
    {
        // Arrange
        var branchId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        _shiftRepository.AutoProvideValidSchedule = false;
        var emp = new Employee
        {
            Id = Guid.NewGuid(),
            UserId = userId.ToString(),
            FullName = "Phạm Thị Yến",
            Status = EmployeeStatus.Active
        };
        _shiftRepository.Employees.Add(emp);

        var nowVn = DateTime.UtcNow.AddHours(7);
        _shiftRepository.Schedules.Add(new EmployeeSchedule
        {
            EmployeeId = emp.Id,
            BranchId = branchId,
            WorkDate = nowVn.Date,
            PlannedStartTime = TimeSpan.Zero,
            PlannedEndTime = new TimeSpan(23, 59, 59),
            CheckInTime = DateTime.UtcNow.AddMinutes(-5),
            Status = ScheduleStatus.Scheduled
        });

        // Act
        var result = await _service.CheckCashierShiftEligibilityAsync(branchId, userId, "EMPLOYEE");

        // Assert
        Assert.True(result.IsAllowed);
        Assert.False(result.IsExempt);
    }

    [Fact]
    public async Task CancelCashMovementAsync_ValidationsAndSuccess()
    {
        var shiftId = Guid.NewGuid();
        var movId = Guid.NewGuid();

        // 1. Not found
        var exNotFound = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.CancelCashMovementAsync(Guid.NewGuid(), Guid.NewGuid()));
        Assert.Equal("MOVEMENT_NOT_FOUND", exNotFound.ErrorCode);

        // Add movement with Recorded status
        var creatorId = Guid.NewGuid();
        var movement = new ShiftCashMovement
        {
            Id = movId,
            ShiftId = shiftId,
            Category = CashMovementCategory.EXPENSE,
            Amount = 50000m,
            Status = CashMovementStatus.Recorded,
            CreatedBy = creatorId
        };
        _shiftRepository.CashMovements.Add(movement);

        // 2. Invalid status
        var exStatus = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.CancelCashMovementAsync(movId, creatorId));
        Assert.Equal("INVALID_STATUS", exStatus.ErrorCode);

        // 3. Another staff member cannot cancel someone else's movement (CB-13)
        movement.Status = CashMovementStatus.PendingApproval;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            _service.CancelCashMovementAsync(movId, Guid.NewGuid()));

        // 4. Valid cancellation by creator
        var cancelled = await _service.CancelCashMovementAsync(movId, creatorId);
        Assert.Equal(CashMovementStatus.Cancelled, cancelled.Status);
    }

    [Fact]
    public async Task ConfirmCashDropAsync_ValidationsAndSuccess()
    {
        var movId = Guid.NewGuid();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            _service.ConfirmCashDropAsync(movId, "Staff"));
        _tenantContext.SetRole("STORE_OWNER");

        // 1. Not found
        var exNotFound = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.ConfirmCashDropAsync(Guid.NewGuid(), "Store Owner"));
        Assert.Equal("MOVEMENT_NOT_FOUND", exNotFound.ErrorCode);

        // 2. Invalid category
        var movement = new ShiftCashMovement
        {
            Id = movId,
            ShiftId = Guid.NewGuid(),
            Category = CashMovementCategory.EXPENSE,
            Amount = 100000m,
            Status = CashMovementStatus.Recorded
        };
        _shiftRepository.CashMovements.Add(movement);

        var exCat = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.ConfirmCashDropAsync(movId, "Store Owner"));
        Assert.Equal("INVALID_CATEGORY", exCat.ErrorCode);

        // 3. Success with CASH_DRAW
        movement.Category = CashMovementCategory.CASH_DRAW;
        var shift = new ShiftZReport { Id = movement.ShiftId, BranchId = Guid.NewGuid() };
        _shiftRepository.Shifts.Add(shift);
        var safe = new FinanceAccount { Id = Guid.NewGuid() };
        var cashbook = new Mock<ICashbookService>();
        cashbook.Setup(x => x.GetOrCreateSafeAsync(shift.BranchId, It.IsAny<CancellationToken>())).ReturnsAsync(safe);
        var service = new ShiftService(_shiftRepository, _unitOfWork, _tenantContext, cashbook.Object);
        var confirmed = await service.ConfirmCashDropAsync(movId, "Store Owner");
        await service.ConfirmCashDropAsync(movId, "Store Owner");
        Assert.True(confirmed.IsConfirmedByOwner);
        Assert.Equal("Store Owner", confirmed.ApprovedBy);
        cashbook.Verify(x => x.ReceiveCashAsync(safe.Id, FinanceAccountType.Safe, movement.Amount,
            "CASH_DROP", movId, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetPendingMovementsSummaryAsync_AndSettings_ShouldWork()
    {
        _tenantContext.SetRole("STORE_OWNER");
        var branchId = Guid.NewGuid();
        _shiftRepository.CashMovements.Add(new ShiftCashMovement
        {
            Id = Guid.NewGuid(),
            ShiftId = Guid.NewGuid(),
            Category = CashMovementCategory.EXPENSE,
            Amount = 500000m,
            Status = CashMovementStatus.PendingApproval
        });
        _shiftRepository.CashMovements.Add(new ShiftCashMovement
        {
            Id = Guid.NewGuid(),
            ShiftId = Guid.NewGuid(),
            Category = CashMovementCategory.CASH_DRAW,
            Amount = 2000000m,
            Status = CashMovementStatus.Recorded,
            IsConfirmedByOwner = false
        });

        // 1. GetPendingMovementsSummaryAsync
        var summary = await _service.GetPendingMovementsSummaryAsync(branchId);
        Assert.NotNull(summary);
        Assert.Equal(1, summary.PendingApprovalsCount);
        Assert.Equal(1, summary.UnconfirmedDropsCount);

        // 2. GetCashMovementSettingsAsync
        var settings = await _service.GetCashMovementSettingsAsync();
        Assert.Equal(200_000m, settings.CashOutApprovalThreshold);
        Assert.Equal(0m, settings.CashOutShiftTotalLimit);

        // 3. UpdateCashMovementSettingsAsync negative
        var exNeg = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.UpdateCashMovementSettingsAsync(new UpdateCashMovementSettingsRequest(-1, 0)));
        Assert.Equal("INVALID_THRESHOLD", exNeg.ErrorCode);

        // 4. UpdateCashMovementSettingsAsync success
        _shiftRepository.PaymentConfig = new Tenant { Id = _tenantContext.CurrentTenantId };
        var updated = await _service.UpdateCashMovementSettingsAsync(new UpdateCashMovementSettingsRequest(300000, 500000));
        Assert.Equal(300000m, updated.CashOutApprovalThreshold);
        Assert.Equal(500000m, updated.CashOutShiftTotalLimit);
        Assert.Equal(updated, await _service.GetCashMovementSettingsAsync());
    }

    [Fact]
    public async Task GetShiftById_AndCurrentShift_ShouldWork()
    {
        var branchId = Guid.NewGuid();
        var shiftId = Guid.NewGuid();

        // 1. Not found
        var notFound = await _service.GetShiftByIdAsync(shiftId);
        Assert.Null(notFound);

        var curNotFound = await _service.GetCurrentShiftAsync(branchId);
        Assert.Null(curNotFound);

        // 2. Found
        var shift = new ShiftZReport
        {
            Id = shiftId,
            BranchId = branchId,
            TenantId = _tenantContext.CurrentTenantId,
            ShiftCode = "CA-TEST",
            OpenedAtUtc = DateTime.UtcNow,
            CashierUserId = _tenantContext.CurrentUserId,
            OpeningFloat = 1000000m,
            Status = ShiftState.Open
        };
        _shiftRepository.Shifts.Add(shift);

        var found = await _service.GetShiftByIdAsync(shiftId);
        Assert.NotNull(found);
        Assert.Equal(shiftId, found.Id);

        var curFound = await _service.GetCurrentShiftAsync(branchId);
        Assert.NotNull(curFound);
        Assert.Equal(shiftId, curFound.Id);
    }

    [Fact]
    public async Task ResolveBranchIdAsync_ShouldDelegateToRepository()
    {
        var resolved = await _service.ResolveBranchIdAsync("BRANCH_01");
        Assert.NotNull(resolved);
    }

    [Fact]
    public async Task GetShiftHistoryAsync_ShouldReturnRecordedParticipantsOnly()
    {
        var branchId = Guid.NewGuid();
        var shiftId = Guid.NewGuid();
        var shiftTime = DateTime.UtcNow;
        var shiftDateVn = shiftTime.AddHours(7).Date;

        _tenantContext.SetRole("STORE_OWNER");
        var recordedParticipant = new ShiftParticipantDto(Guid.NewGuid(), shiftId, Guid.NewGuid(),
            "cashier", "Recorded cashier", shiftTime, shiftTime.AddHours(4));
        var shift = new ShiftZReport
        {
            Id = shiftId,
            BranchId = branchId,
            TenantId = _tenantContext.CurrentTenantId,
            ShiftCode = "CA-HIST-01",
            OpenedAtUtc = shiftTime,
            ClosedAtUtc = shiftTime.AddHours(4),
            CashierUserId = recordedParticipant.UserId,
            OpeningFloat = 500_000m,
            Status = ShiftState.Closed,
            ParticipantsJson = JsonSerializer.Serialize(new[] { recordedParticipant })
        };
        _shiftRepository.Shifts.Add(shift);

        var employeeId = Guid.NewGuid();
        var userGuid = Guid.NewGuid();
        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            WorkDate = shiftDateVn,
            Employee = new MT_GRMS.Domain.Entities.HR.Employee
            {
                Id = employeeId,
                UserId = userGuid.ToString(),
                FullName = "Nguyen Van A",
                EmployeeCode = "NV01",
                Status = EmployeeStatus.Active
            }
        };
        _shiftRepository.Schedules.Add(schedule);

        var history = await _service.GetShiftHistoryAsync(branchId, shiftTime.AddDays(-1), shiftTime.AddDays(1));
        Assert.NotEmpty(history);
        var historyShift = history.FirstOrDefault(h => h.Id == shiftId);
        Assert.NotNull(historyShift);
        Assert.Equal(recordedParticipant, Assert.Single(historyShift.Participants!));
    }

    [Fact]
    public async Task ForceCloseShift_EdgeCases_ShouldValidateReasonAndState()
    {
        var ownerId = Guid.NewGuid();
        var cashierId = Guid.NewGuid();
        var branchId = Guid.NewGuid();

        // 1. Empty reason
        await Assert.ThrowsAsync<BusinessException>(() =>
            _service.ForceCloseShiftAsync(Guid.NewGuid(), ownerId, new ForceCloseShiftRequest(500_000m, 500_000m, 0m, "")));

        // 2. Allocation mismatch
        await Assert.ThrowsAsync<BusinessException>(() =>
            _service.ForceCloseShiftAsync(Guid.NewGuid(), ownerId, new ForceCloseShiftRequest(500_000m, 200_000m, 100_000m, "Emergency")));

        // 3. Shift not found
        await Assert.ThrowsAsync<BusinessException>(() =>
            _service.ForceCloseShiftAsync(Guid.NewGuid(), ownerId, new ForceCloseShiftRequest(500_000m, 300_000m, 200_000m, "Emergency")));

        // 4. Shift already closed
        var closedShift = new ShiftZReport
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            TenantId = _tenantContext.CurrentTenantId,
            ShiftCode = "CA-ALREADYCLOSED",
            OpenedAtUtc = DateTime.UtcNow,
            CashierUserId = cashierId,
            OpeningFloat = 500_000m,
            Status = ShiftState.Closed
        };
        _shiftRepository.Shifts.Add(closedShift);

        var exClosed = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.ForceCloseShiftAsync(closedShift.Id, ownerId, new ForceCloseShiftRequest(500_000m, 300_000m, 200_000m, "Emergency")));
        Assert.Equal("SHIFT_ALREADY_CLOSED", exClosed.ErrorCode);

        // 5. Cannot force close own shift (owner is cashier)
        var ownShift = new ShiftZReport
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            TenantId = _tenantContext.CurrentTenantId,
            ShiftCode = "CA-OWNSHIFT",
            OpenedAtUtc = DateTime.UtcNow,
            CashierUserId = ownerId,
            OpeningFloat = 500_000m,
            Status = ShiftState.Open
        };
        _shiftRepository.Shifts.Add(ownShift);

        var exOwn = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.ForceCloseShiftAsync(ownShift.Id, ownerId, new ForceCloseShiftRequest(500_000m, 300_000m, 200_000m, "Emergency")));
        Assert.Equal("CANNOT_FORCE_CLOSE_OWN_SHIFT", exOwn.ErrorCode);
    }


    [Fact]
    public async Task CheckCashierShiftEligibilityAsync_StaffWithoutEmployeeProfile_ReturnsNotAllowed()
    {
        var branchId = Guid.NewGuid();
        var staffUserId = Guid.NewGuid();
        _shiftRepository.AutoProvideValidSchedule = false;

        var result = await _service.CheckCashierShiftEligibilityAsync(branchId, staffUserId, "STAFF");

        Assert.False(result.IsAllowed);
        Assert.False(result.IsExempt);
        Assert.NotNull(result.Reason);
        Assert.Contains("Không tìm thấy hồ sơ nhân viên", result.Reason);
    }

    [Fact]
    public async Task CheckCashierShiftEligibilityAsync_StaffWithNoSchedules_ReturnsNotAllowed()
    {
        var branchId = Guid.NewGuid();
        var staffUserId = Guid.NewGuid();
        _shiftRepository.AutoProvideValidSchedule = false;
        _shiftRepository.Employees.Add(new Employee
        {
            Id = Guid.NewGuid(),
            UserId = staffUserId.ToString(),
            FullName = "Nguyen Van Staff",
            Status = EmployeeStatus.Active,
            SalaryType = SalaryType.Hourly
        });

        var result = await _service.CheckCashierShiftEligibilityAsync(branchId, staffUserId, "STAFF");

        Assert.False(result.IsAllowed);
        Assert.NotNull(result.Reason);
        Assert.Contains("Bạn không có lịch làm việc trong ca hiện tại", result.Reason);
    }

    [Fact]
    public async Task CheckCashierShiftEligibilityAsync_StaffOutsideShiftWindow_ReturnsNotAllowed()
    {
        var branchId = Guid.NewGuid();
        var staffUserId = Guid.NewGuid();
        var empId = Guid.NewGuid();
        _shiftRepository.AutoProvideValidSchedule = false;
        _shiftRepository.Employees.Add(new Employee
        {
            Id = empId,
            UserId = staffUserId.ToString(),
            FullName = "Tran Thi Thu Ngan",
            Status = EmployeeStatus.Active,
            SalaryType = SalaryType.Monthly
        });

        // Set schedule window far from current VN time
        var nowVn = DateTime.UtcNow.AddHours(7);
        var offsetHours = (nowVn.Hour + 8) % 24;
        _shiftRepository.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = empId,
            BranchId = branchId,
            WorkDate = nowVn.Date,
            PlannedStartTime = TimeSpan.FromHours(offsetHours),
            PlannedEndTime = TimeSpan.FromHours(Math.Min(offsetHours + 2, 23)).Add(TimeSpan.FromMinutes(59)),
            CheckInTime = DateTime.UtcNow,
            Status = ScheduleStatus.Scheduled
        });

        var result = await _service.CheckCashierShiftEligibilityAsync(branchId, staffUserId, "STAFF");

        Assert.False(result.IsAllowed);
        Assert.Contains("lịch làm việc hợp lệ", result.Reason);
    }

    [Fact]
    public async Task CheckCashierShiftEligibilityAsync_StaffCanWorkAfterClosingEarlierShiftAndReportsHistory()
    {
        var branchId = Guid.NewGuid();
        var staffUserId = Guid.NewGuid();
        var empId = Guid.NewGuid();
        _shiftRepository.AutoProvideValidSchedule = false;
        _shiftRepository.Employees.Add(new Employee
        {
            Id = empId,
            UserId = staffUserId.ToString(),
            FullName = "Le Van Closed",
            Status = EmployeeStatus.Active,
            SalaryType = SalaryType.Monthly
        });

        var nowVn = DateTime.UtcNow.AddHours(7);
        var schedId = Guid.NewGuid();
        _shiftRepository.Schedules.Add(new EmployeeSchedule
        {
            Id = schedId,
            EmployeeId = empId,
            BranchId = branchId,
            WorkDate = nowVn.Date,
            PlannedStartTime = TimeSpan.Zero,
            PlannedEndTime = new TimeSpan(23, 59, 59),
            CheckInTime = DateTime.UtcNow,
            ShiftName = "Ca Toàn Thời Gian",
            Status = ScheduleStatus.Scheduled
        });

        _shiftRepository.Shifts.Add(new ShiftZReport
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            Status = ShiftState.Closed,
            OpenedAtUtc = nowVn.Date.AddHours(-7),
            ClosedAtUtc = DateTime.UtcNow,
            OpenedScheduleId = schedId,
            ClosedScheduleId = schedId,
            ClosedByUserId = staffUserId
        });

        var result = await _service.CheckCashierShiftEligibilityAsync(branchId, staffUserId, "STAFF");

        Assert.True(result.IsAllowed);
        Assert.True(result.HasClosedShiftToday);
        Assert.Equal(schedId, result.ActiveSchedule?.ScheduleId);
    }

    [Fact]
    public async Task AddCashMovementAsync_AmountZero_ThrowsBusinessException()
    {
        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = Guid.NewGuid(),
            Status = ShiftState.Open,
            CashierUserId = _tenantContext.CurrentUserId
        };
        _shiftRepository.Shifts.Add(shift);

        var request = new CashMovementRequest(CashMovementType.OUT, CashMovementCategory.CASH_DRAW, 0m, "Rut tien");

        var ex = await Assert.ThrowsAsync<BusinessException>(() => _service.AddCashMovementAsync(shiftId, request));
        Assert.Equal("INVALID_AMOUNT", ex.ErrorCode);
    }

    [Fact]
    public async Task AddCashMovementAsync_EmptyReason_ThrowsBusinessException()
    {
        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = Guid.NewGuid(),
            Status = ShiftState.Open,
            CashierUserId = _tenantContext.CurrentUserId
        };
        _shiftRepository.Shifts.Add(shift);

        var request = new CashMovementRequest(CashMovementType.OUT, CashMovementCategory.CASH_DRAW, 100_000m, "   ");

        var ex = await Assert.ThrowsAsync<BusinessException>(() => _service.AddCashMovementAsync(shiftId, request));
        Assert.Equal("REQUIRED_REASON", ex.ErrorCode);
    }

    [Fact]
    public async Task AddCashMovementAsync_ReasonTooLong_ThrowsBusinessException()
    {
        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = Guid.NewGuid(),
            Status = ShiftState.Open,
            CashierUserId = _tenantContext.CurrentUserId
        };
        _shiftRepository.Shifts.Add(shift);

        var request = new CashMovementRequest(CashMovementType.OUT, CashMovementCategory.CASH_DRAW, 100_000m, new string('A', 501));

        var ex = await Assert.ThrowsAsync<BusinessException>(() => _service.AddCashMovementAsync(shiftId, request));
        Assert.Equal("REASON_TOO_LONG", ex.ErrorCode);
    }

    [Fact]
    public async Task ConfirmHandoverAsync_UnauthorizedRole_ThrowsUnauthorizedAccessException()
    {
        _tenantContext.CurrentRole = "STAFF";

        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = Guid.NewGuid(),
            Status = ShiftState.Closed
        };
        _shiftRepository.Shifts.Add(shift);

        var request = new ConfirmHandoverRequest(HandoverStatus.CONFIRMED);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            _service.ConfirmHandoverAsync(shiftId, request, _tenantContext.CurrentUserId.ToString()));
    }

    [Fact]
    public async Task ConfirmHandoverAsync_ShiftNotClosed_ThrowsBusinessException()
    {
        _tenantContext.CurrentRole = "STORE_OWNER";

        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = Guid.NewGuid(),
            Status = ShiftState.Open // Not Closed
        };
        _shiftRepository.Shifts.Add(shift);

        var request = new ConfirmHandoverRequest(HandoverStatus.CONFIRMED);

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.ConfirmHandoverAsync(shiftId, request, _tenantContext.CurrentUserId.ToString()));
        Assert.Equal("SHIFT_NOT_CLOSED", ex.ErrorCode);
    }

    [Fact]
    public async Task ConfirmHandoverAsync_DisputeWithoutReason_ThrowsBusinessException()
    {
        _tenantContext.CurrentRole = "STORE_OWNER";

        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = Guid.NewGuid(),
            Status = ShiftState.Closed
        };
        _shiftRepository.Shifts.Add(shift);

        var request = new ConfirmHandoverRequest(HandoverStatus.DISPUTED, DisputeReason: null);

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.ConfirmHandoverAsync(shiftId, request, _tenantContext.CurrentUserId.ToString()));
        Assert.Equal("DISPUTE_REASON_REQUIRED", ex.ErrorCode);
    }

    [Fact]
    public async Task RejectCashMovementAsync_EmptyReason_ThrowsBusinessException()
    {
        _tenantContext.SetRole("STORE_OWNER");
        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.RejectCashMovementAsync(Guid.NewGuid(), "Admin", "   "));
        Assert.Equal("REQUIRED_REASON", ex.ErrorCode);
    }

    [Fact]
    public async Task GetShiftHistoryAsync_ForOpenShift_ComputesLiveTotalCashSalesAndExpectedCash()
    {
        _tenantContext.SetRole("STORE_OWNER");
        var branchId = Guid.NewGuid();
        var shiftId = Guid.NewGuid();
        _shiftRepository.Shifts.Add(new ShiftZReport
        {
            Id = shiftId,
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = branchId,
            ShiftCode = "CA-20261125-LIVE",
            Status = ShiftState.Open,
            OpeningFloat = 1_000_000m,
            TotalCashIn = 150_000m,
            TotalCashOut = 25_000m,
            TotalCashSales = 0m,
            ExpectedCash = 1_125_000m,
            OpenedAtUtc = DateTime.UtcNow
        });
        _shiftRepository.MockCashSales = 50_000m;
        _shiftRepository.MockBankRevenue = 120_000m;
        _shiftRepository.MockOrdersCount = 2;

        var history = await _service.GetShiftHistoryAsync(branchId);

        var dto = Assert.Single(history);
        Assert.Equal(50_000m, dto.TotalCashSales);
        Assert.Equal(120_000m, dto.TotalBankRevenue);
        Assert.Equal(2, dto.TotalOrdersCount);
        Assert.Equal(1_175_000m, dto.ExpectedCash);
    }

    [Fact]
    public async Task CheckCashierShiftEligibility_NotCheckedIn_ReturnsNotCheckedInReasonCode()
    {
        _shiftRepository.AutoProvideValidSchedule = false;
        var branchId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var employee = new Employee { Id = Guid.NewGuid(), UserId = userId.ToString(), FullName = "Nguyễn Văn An", Status = EmployeeStatus.Active };
        _shiftRepository.Employees.Add(employee);

        var nowVn = DateTime.UtcNow.AddHours(7);
        _shiftRepository.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employee.Id,
            BranchId = branchId,
            WorkDate = nowVn.Date,
            PlannedStartTime = TimeSpan.Zero,
            PlannedEndTime = new TimeSpan(23, 59, 59),
            CheckInTime = null,
            Status = ScheduleStatus.Published
        });

        var result = await _service.CheckCashierShiftEligibilityAsync(branchId, userId, "EMPLOYEE");

        Assert.False(result.IsAllowed);
        Assert.False(result.CanOpenShift);
        Assert.False(result.CanSell);
        Assert.False(result.CanCloseShift);
        Assert.Equal("NOT_CHECKED_IN", result.ReasonCode);
    }

    [Fact]
    public async Task CheckCashierShiftEligibility_ExpiredWithoutOt_BlocksSellAndOpen_AllowsClose()
    {
        _shiftRepository.AutoProvideValidSchedule = false;
        var branchId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var employee = new Employee { Id = Guid.NewGuid(), UserId = userId.ToString(), FullName = "Nguyễn Văn An", Status = EmployeeStatus.Active };
        _shiftRepository.Employees.Add(employee);

        // Ca đã kết thúc từ 2 tiếng trước (quá 15p grace), chưa có OT và chưa Check-out
        var nowVn = DateTime.UtcNow.AddHours(7);
        var endedStart = nowVn.AddHours(-6);
        var endedAt = nowVn.AddHours(-2);
        _shiftRepository.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employee.Id,
            BranchId = branchId,
            WorkDate = endedStart.Date,
            PlannedStartTime = endedStart.TimeOfDay,
            PlannedEndTime = endedAt.TimeOfDay,
            IsCheckInNextDay = endedAt.Date > endedStart.Date,
            CheckInTime = endedStart,
            CheckOutTime = null,
            OvertimeMinutes = 0,
            Status = ScheduleStatus.InProgress
        });

        var result = await _service.CheckCashierShiftEligibilityAsync(branchId, userId, "EMPLOYEE");

        Assert.False(result.IsAllowed);
        Assert.False(result.CanOpenShift);
        Assert.False(result.CanSell);
        Assert.True(result.CanCloseShift);
        Assert.Equal("SHIFT_EXPIRED_NEED_OT", result.ReasonCode);
    }

    [Fact]
    public async Task CheckCashierShiftEligibility_WithApprovedOvertime_AllowsSellAndOpen()
    {
        _shiftRepository.AutoProvideValidSchedule = false;
        var branchId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var employee = new Employee { Id = Guid.NewGuid(), UserId = userId.ToString(), FullName = "Nguyễn Văn An", Status = EmployeeStatus.Active };
        _shiftRepository.Employees.Add(employee);

        // Ca gốc kết thúc từ 1 tiếng trước, nhưng Chủ đã duyệt OT +120 phút -> vẫn còn trong khung hợp lệ
        var nowVn = DateTime.UtcNow.AddHours(7);
        var startVn = nowVn.AddHours(-5);
        var plannedEndVn = nowVn.AddHours(-1);
        _shiftRepository.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employee.Id,
            BranchId = branchId,
            WorkDate = startVn.Date,
            PlannedStartTime = startVn.TimeOfDay,
            PlannedEndTime = plannedEndVn.TimeOfDay,
            IsCheckInNextDay = plannedEndVn.Date > startVn.Date,
            CheckInTime = startVn,
            CheckOutTime = null,
            OvertimeMinutes = 120,
            Status = ScheduleStatus.InProgress
        });

        var result = await _service.CheckCashierShiftEligibilityAsync(branchId, userId, "EMPLOYEE");

        Assert.True(result.IsAllowed);
        Assert.True(result.CanOpenShift);
        Assert.True(result.CanSell);
        Assert.True(result.CanCloseShift);
        Assert.Equal(120, result.ApprovedOvertimeMinutes);
        Assert.NotNull(result.EffectiveEndAtVn);
    }

    [Fact]
    public async Task GetShiftHistoryAsync_WhenCallerIsStaff_ReturnsOnlyOwnShifts_WhileOwnerSeesAll()
    {
        var branchId = Guid.NewGuid();
        var staffA = Guid.NewGuid();
        var staffB = Guid.NewGuid();

        _shiftRepository.Shifts.Add(new ShiftZReport
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = branchId,
            ShiftCode = "CA-20261209-01",
            CashierUserId = staffA,
            Status = ShiftState.Closed,
            OpenedAtUtc = DateTime.UtcNow.AddHours(-4)
        });
        _shiftRepository.Shifts.Add(new ShiftZReport
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = branchId,
            ShiftCode = "CA-20261209-02",
            CashierUserId = staffB,
            Status = ShiftState.Closed,
            OpenedAtUtc = DateTime.UtcNow.AddHours(-2)
        });

        // Nhân viên B chỉ được xem lịch sử ca của chính mình
        _tenantContext.SetRole("STAFF");
        _tenantContext.CurrentUserId = staffB;
        var staffHistory = await _service.GetShiftHistoryAsync(branchId);
        var ownShift = Assert.Single(staffHistory);
        Assert.Equal("CA-20261209-02", ownShift.ShiftCode);

        // Chủ cửa hàng xem được toàn bộ ca trong chi nhánh
        _tenantContext.SetRole("STORE_OWNER");
        var ownerHistory = await _service.GetShiftHistoryAsync(branchId);
        Assert.Equal(2, ownerHistory.Count);
    }
}

