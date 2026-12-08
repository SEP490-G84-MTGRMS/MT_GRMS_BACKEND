using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Moq;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.HR.Employees;
using MT_GRMS.Application.HR.Schedules;
using MT_GRMS.Application.HR.Schedules.Dtos;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Enums;
using Xunit;

namespace MT_GRMS.UnitTests;

public class ScheduleApprovalServiceTests
{
    private class FakeUnitOfWork : IUnitOfWork
    {
        public bool SaveChangesCalled { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveChangesCalled = true;
            return Task.FromResult(1);
        }
    }

    private class FakeTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant_test_01";
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public string CurrentRole { get; set; } = "STORE_OWNER";
        public Guid? CurrentBranchId { get; set; } = Guid.NewGuid();

        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }

        public void SetRole(string? role)
        {
            CurrentRole = role ?? string.Empty;
        }
    }

    private class FakeScheduleRepository : IScheduleRepository
    {
        public List<EmployeeSchedule> Schedules { get; } = new();

        public Task<EmployeeSchedule?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Schedules.FirstOrDefault(s => s.Id == id && !s.IsDeleted));
        }

        public Task<IReadOnlyList<EmployeeSchedule>> GetListAsync(ScheduleQueryFilter filter, CancellationToken cancellationToken = default)
        {
            var query = Schedules.Where(s => !s.IsDeleted).AsQueryable();
            if (filter.BranchId.HasValue && filter.BranchId.Value != Guid.Empty)
                query = query.Where(s => s.BranchId == filter.BranchId.Value);
            if (filter.EmployeeId.HasValue && filter.EmployeeId.Value != Guid.Empty)
                query = query.Where(s => s.EmployeeId == filter.EmployeeId.Value);
            return Task.FromResult((IReadOnlyList<EmployeeSchedule>)query.ToList());
        }

        public Task<IReadOnlyList<EmployeeSchedule>> GetActiveSchedulesForEmployeesAsync(
            IEnumerable<Guid> employeeIds,
            DateTime fromDate,
            DateTime toDate,
            CancellationToken cancellationToken = default)
        {
            var idSet = employeeIds.ToHashSet();
            return Task.FromResult((IReadOnlyList<EmployeeSchedule>)Schedules
                .Where(s => idSet.Contains(s.EmployeeId) && s.WorkDate >= fromDate.Date && s.WorkDate <= toDate.Date && !s.IsDeleted)
                .ToList());
        }

        public Task<IReadOnlyList<EmployeeSchedule>> GetByEmployeeAndDateRangeAsync(
            Guid employeeId,
            DateTime fromDate,
            DateTime toDate,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult((IReadOnlyList<EmployeeSchedule>)Schedules
                .Where(s => s.EmployeeId == employeeId && s.WorkDate >= fromDate.Date && s.WorkDate <= toDate.Date && !s.IsDeleted)
                .ToList());
        }

        public Task<IReadOnlyList<EmployeeSchedule>> GetCompletedSchedulesInPeriodAsync(
            IEnumerable<Guid> employeeIds,
            DateTime fromDate,
            DateTime toDate,
            CancellationToken cancellationToken = default)
        {
            var set = employeeIds.ToHashSet();
            return Task.FromResult((IReadOnlyList<EmployeeSchedule>)Schedules
                .Where(s => !s.IsDeleted && set.Contains(s.EmployeeId) && s.WorkDate >= fromDate.Date && s.WorkDate <= toDate.Date && s.Status == ScheduleStatus.Completed)
                .ToList());
        }

        public Task AddRangeAsync(IEnumerable<EmployeeSchedule> schedules, CancellationToken cancellationToken = default)
        {
            Schedules.AddRange(schedules);
            return Task.CompletedTask;
        }

        public Task AddAsync(EmployeeSchedule schedule, CancellationToken cancellationToken = default)
        {
            Schedules.Add(schedule);
            return Task.CompletedTask;
        }

        public void Update(EmployeeSchedule schedule)
        {
            var idx = Schedules.FindIndex(s => s.Id == schedule.Id);
            if (idx >= 0) Schedules[idx] = schedule;
        }

        public void Delete(EmployeeSchedule schedule)
        {
            schedule.IsDeleted = true;
        }
    }

    private class FakeScheduleApprovalRequestRepository : IScheduleApprovalRequestRepository
    {
        public List<ScheduleApprovalRequest> Requests { get; } = new();

        public Task<ScheduleApprovalRequest?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Requests.FirstOrDefault(r => r.Id == id && !r.IsDeleted));
        }

        public Task<ScheduleApprovalRequest?> GetByIdWithDetailsAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Requests.FirstOrDefault(r => r.Id == id && !r.IsDeleted));
        }

        public Task<IReadOnlyList<ScheduleApprovalRequest>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult((IReadOnlyList<ScheduleApprovalRequest>)Requests.Where(r => !r.IsDeleted).ToList());
        }

        public Task<IReadOnlyList<ScheduleApprovalRequest>> FindAsync(Expression<Func<ScheduleApprovalRequest, bool>> predicate, CancellationToken cancellationToken = default)
        {
            var func = predicate.Compile();
            return Task.FromResult((IReadOnlyList<ScheduleApprovalRequest>)Requests.Where(func).Where(r => !r.IsDeleted).ToList());
        }

        public Task<IReadOnlyList<ScheduleApprovalRequest>> GetByScheduleIdAsync(Guid scheduleId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult((IReadOnlyList<ScheduleApprovalRequest>)Requests
                .Where(r => r.ScheduleId == scheduleId && !r.IsDeleted)
                .ToList());
        }

        public Task<IReadOnlyList<ScheduleApprovalRequest>> GetPendingAsync(Guid? branchId, ScheduleRequestType? requestType, CancellationToken cancellationToken = default)
        {
            return GetRequestsAsync(branchId, requestType, ScheduleApprovalStatus.Pending, cancellationToken);
        }

        public Task<IReadOnlyList<ScheduleApprovalRequest>> GetRequestsAsync(Guid? branchId, ScheduleRequestType? requestType, ScheduleApprovalStatus? status, CancellationToken cancellationToken = default)
        {
            var query = Requests.Where(r => !r.IsDeleted);
            if (status.HasValue)
                query = query.Where(r => r.Status == status.Value);
            if (branchId.HasValue)
                query = query.Where(r => r.BranchId == branchId.Value);
            if (requestType.HasValue)
                query = query.Where(r => r.RequestType == requestType.Value);
            return Task.FromResult((IReadOnlyList<ScheduleApprovalRequest>)query.ToList());
        }

        public Task<bool> HasPendingRequestOfTypeAsync(Guid scheduleId, ScheduleRequestType requestType, CancellationToken cancellationToken = default)
        {
            var exists = Requests.Any(r => r.ScheduleId == scheduleId && r.RequestType == requestType && r.Status == ScheduleApprovalStatus.Pending && !r.IsDeleted);
            return Task.FromResult(exists);
        }

        public Task AddAsync(ScheduleApprovalRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.CompletedTask;
        }

        public void Update(ScheduleApprovalRequest request)
        {
            var idx = Requests.FindIndex(r => r.Id == request.Id);
            if (idx >= 0) Requests[idx] = request;
        }

        public void Delete(ScheduleApprovalRequest request)
        {
            request.IsDeleted = true;
        }
    }

    private readonly FakeScheduleRepository _scheduleRepo = new();
    private readonly FakeScheduleApprovalRequestRepository _requestRepo = new();
    private readonly Mock<IEmployeeRepository> _employeeRepoMock = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly FakeTenantContext _tenantContext = new();
    private readonly List<Employee> _employees = new();

    public ScheduleApprovalServiceTests()
    {
        _employeeRepoMock.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => _employees.FirstOrDefault(e => e.Id == id));

        _employeeRepoMock.Setup(r => r.GetByUserIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string uid, CancellationToken _) => _employees.FirstOrDefault(e => e.UserId == uid));
    }

    private ScheduleApprovalService CreateService()
    {
        return new ScheduleApprovalService(
            _requestRepo,
            _scheduleRepo,
            _employeeRepoMock.Object,
            _uow,
            _tenantContext
        );
    }

    [Fact]
    public async Task CreateRequestAsync_WhenValidLeaveRequest_CreatesRequestSuccessfully()
    {
        // Arrange
        var service = CreateService();
        var emp = new Employee
        {
            Id = Guid.NewGuid(),
            UserId = _tenantContext.CurrentUserId.ToString(),
            FullName = "Nguyen Van A",
            EmployeeCode = "NV001",
            TenantId = _tenantContext.CurrentTenantId
        };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date.AddDays(2),
            PlannedStartTime = new TimeSpan(8, 0, 0),
            PlannedEndTime = new TimeSpan(17, 0, 0),
            Status = ScheduleStatus.Published
        };
        _scheduleRepo.Schedules.Add(schedule);

        var dto = new CreateScheduleApprovalRequestDto(
            RequestType: ScheduleRequestType.LeaveRequest,
            Reason: "Xin nghi phep nam vi viec gia dinh",
            LeaveType: LeaveType.AnnualLeave,
            IsPaidLeaveRequested: true
        );

        // Act
        var result = await service.CreateRequestAsync(schedule.Id, emp.UserId, dto);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(ScheduleRequestType.LeaveRequest, result.RequestType);
        Assert.Equal(ScheduleApprovalStatus.Pending, result.Status);
        Assert.Equal(emp.Id, result.EmployeeId);
        Assert.Single(_requestRepo.Requests);
    }

    [Fact]
    public async Task CreateRequestAsync_WhenScheduleLockedToPayslip_ThrowsInvalidOperationException()
    {
        // Arrange
        var service = CreateService();
        var emp = new Employee
        {
            Id = Guid.NewGuid(),
            UserId = _tenantContext.CurrentUserId.ToString(),
            FullName = "Nguyen Van A",
            EmployeeCode = "NV001",
            TenantId = _tenantContext.CurrentTenantId
        };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date.AddDays(-10),
            PlannedStartTime = new TimeSpan(8, 0, 0),
            PlannedEndTime = new TimeSpan(17, 0, 0),
            Status = ScheduleStatus.Published,
            PayslipId = Guid.NewGuid() // CA ĐÃ CHỐT LƯƠNG
        };
        _scheduleRepo.Schedules.Add(schedule);

        var dto = new CreateScheduleApprovalRequestDto(
            RequestType: ScheduleRequestType.CheckInIncident,
            Reason: "Bi loi face id"
        );

        // Act & Assert
        var ex = await Assert.ThrowsAsync<MT_GRMS.Domain.Exceptions.BusinessException>(
            () => service.CreateRequestAsync(schedule.Id, emp.UserId, dto));
        Assert.Equal("PAYSLIP_LOCKED", ex.ErrorCode);
    }

    [Fact]
    public async Task CreateRequestAsync_WhenDuplicatePendingRequestExists_ThrowsInvalidOperationException()
    {
        // Arrange
        var service = CreateService();
        var emp = new Employee
        {
            Id = Guid.NewGuid(),
            UserId = _tenantContext.CurrentUserId.ToString(),
            FullName = "Nguyen Van A",
            EmployeeCode = "NV001",
            TenantId = _tenantContext.CurrentTenantId
        };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date.AddDays(2),
            PlannedStartTime = new TimeSpan(8, 0, 0),
            PlannedEndTime = new TimeSpan(17, 0, 0),
            Status = ScheduleStatus.Published
        };
        _scheduleRepo.Schedules.Add(schedule);

        // Đã có 1 đơn pending cùng loại
        _requestRepo.Requests.Add(new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            ScheduleId = schedule.Id,
            RequestType = ScheduleRequestType.LeaveRequest,
            Status = ScheduleApprovalStatus.Pending,
            EmployeeId = emp.Id,
            TenantId = _tenantContext.CurrentTenantId
        });

        var dto = new CreateScheduleApprovalRequestDto(
            RequestType: ScheduleRequestType.LeaveRequest,
            Reason: "Xin nghi om",
            LeaveType: LeaveType.SickLeave
        );

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateRequestAsync(schedule.Id, emp.UserId, dto));
    }

    [Fact]
    public async Task ReviewRequestAsync_ApproveLeaveRequest_UpdatesScheduleToOnLeave()
    {
        // Arrange
        var service = CreateService();
        var emp = new Employee
        {
            Id = Guid.NewGuid(),
            FullName = "Nguyen Van A",
            EmployeeCode = "NV001",
            TenantId = _tenantContext.CurrentTenantId
        };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date.AddDays(1),
            PlannedStartTime = new TimeSpan(8, 0, 0),
            PlannedEndTime = new TimeSpan(17, 0, 0),
            Status = ScheduleStatus.Published
        };
        _scheduleRepo.Schedules.Add(schedule);

        var request = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = schedule.Id,
            Schedule = schedule,
            EmployeeId = emp.Id,
            RequestType = ScheduleRequestType.LeaveRequest,
            LeaveType = LeaveType.AnnualLeave,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Nghi phep"
        };
        _requestRepo.Requests.Add(request);

        var reviewDto = new ReviewScheduleApprovalRequestDto(
            IsApproved: true,
            ReviewNote: "Dong y cho phep nghi",
            IsPaidLeave: true
        );

        // Act
        var result = await service.ReviewRequestAsync(request.Id, Guid.NewGuid().ToString(), reviewDto);

        // Assert
        Assert.True(result);
        Assert.Equal(ScheduleApprovalStatus.Approved, request.Status);
        Assert.Equal(ScheduleStatus.OnLeave, schedule.Status);
        Assert.True(schedule.IsLeave);
        Assert.True(schedule.IsPaidLeave); // AnnualLeave is paid leave
    }

    [Fact]
    public async Task ReviewRequestAsync_ApproveCrossSwap_SwapsEmployeeIdsCorrectly()
    {
        // Arrange
        var service = CreateService();
        var emp1 = new Employee { Id = Guid.NewGuid(), FullName = "NV A", TenantId = _tenantContext.CurrentTenantId };
        var emp2 = new Employee { Id = Guid.NewGuid(), FullName = "NV B", TenantId = _tenantContext.CurrentTenantId };
        _employees.AddRange(new[] { emp1, emp2 });

        var schedule1 = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp1.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date.AddDays(1),
            PlannedStartTime = new TimeSpan(8, 0, 0),
            PlannedEndTime = new TimeSpan(12, 0, 0),
            Status = ScheduleStatus.Published
        };
        var schedule2 = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp2.Id,
            BranchId = schedule1.BranchId,
            WorkDate = DateTime.UtcNow.Date.AddDays(1),
            PlannedStartTime = new TimeSpan(13, 0, 0),
            PlannedEndTime = new TimeSpan(17, 0, 0),
            Status = ScheduleStatus.Published
        };
        _scheduleRepo.Schedules.AddRange(new[] { schedule1, schedule2 });

        var request = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = schedule1.Id,
            Schedule = schedule1,
            EmployeeId = emp1.Id,
            RequestType = ScheduleRequestType.ShiftSwap,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Doi ca chieu"
        };
        _requestRepo.Requests.Add(request);

        var reviewDto = new ReviewScheduleApprovalRequestDto(
            IsApproved: true,
            ReviewNote: "Duyet doi ca"
        );

        // Act
        var result = await service.ReviewRequestAsync(request.Id, Guid.NewGuid().ToString(), reviewDto);

        // Assert: Chỉ đánh dấu duyệt đơn đổi ca, không tự động đổi EmployeeId của các ca
        Assert.True(result);
        Assert.Equal(ScheduleApprovalStatus.Approved, request.Status);
        Assert.Equal("SHIFT_SWAP", schedule1.ApprovalType);
        Assert.Equal(emp1.Id, schedule1.EmployeeId);
        Assert.Equal(emp2.Id, schedule2.EmployeeId);
    }

    [Fact]
    public async Task CreateRequestAsync_ShiftSwap_WithOnlyScheduleAndReason_CreatesPendingRequest()
    {
        // Arrange
        var service = CreateService();
        var userId = Guid.NewGuid().ToString();
        var emp = new Employee { Id = Guid.NewGuid(), UserId = userId, FullName = "NV Xin Đổi Ca", TenantId = _tenantContext.CurrentTenantId };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date.AddDays(1),
            ShiftName = "Ca Sáng",
            PlannedStartTime = new TimeSpan(8, 0, 0),
            PlannedEndTime = new TimeSpan(12, 0, 0),
            Status = ScheduleStatus.Published
        };
        _scheduleRepo.Schedules.Add(schedule);

        var dto = new CreateScheduleApprovalRequestDto(
            RequestType: ScheduleRequestType.ShiftSwap,
            Reason: "Xin đổi từ Ca Sáng sang Ca Chiều ngày mai do bận việc gia đình"
        );

        // Act
        var created = await service.CreateRequestAsync(schedule.Id, userId, dto);

        // Assert
        Assert.Equal(ScheduleRequestType.ShiftSwap, created.RequestType);
        Assert.Equal(ScheduleApprovalStatus.Pending, created.Status);
        Assert.Equal("Xin đổi từ Ca Sáng sang Ca Chiều ngày mai do bận việc gia đình", created.Reason);
    }

    [Fact]
    public async Task ReviewRequestAsync_ApproveCheckInIncident_UpdatesActualTimesAndMethod()
    {
        // Arrange
        var service = CreateService();
        var emp = new Employee { Id = Guid.NewGuid(), FullName = "NV A", TenantId = _tenantContext.CurrentTenantId };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date,
            PlannedStartTime = new TimeSpan(8, 0, 0),
            PlannedEndTime = new TimeSpan(17, 0, 0),
            Status = ScheduleStatus.Published
        };
        _scheduleRepo.Schedules.Add(schedule);

        DateTime date = DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Unspecified);
        DateTime checkIn = date.AddHours(8).AddMinutes(5);
        DateTime checkOut = date.AddHours(17);

        var request = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = schedule.Id,
            Schedule = schedule,
            EmployeeId = emp.Id,
            RequestType = ScheduleRequestType.CheckInIncident,
            RequestedCheckInTime = checkIn,
            RequestedCheckOutTime = checkOut,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Camera FaceID loi ket noi"
        };
        _requestRepo.Requests.Add(request);

        var reviewDto = new ReviewScheduleApprovalRequestDto(
            IsApproved: true,
            ReviewNote: "Da kiem tra camera loi that",
            ApprovedCheckInTime: checkIn,
            ApprovedCheckOutTime: checkOut
        );

        // Act
        var result = await service.ReviewRequestAsync(request.Id, Guid.NewGuid().ToString(), reviewDto);

        // Assert
        Assert.True(result);
        Assert.Equal(ScheduleApprovalStatus.Approved, request.Status);
        Assert.Equal(checkIn, schedule.CheckInTime);
        Assert.Equal("INCIDENT_EXPLAINED", schedule.CheckInMethod);
    }

    [Fact]
    public async Task ReviewRequestAsync_RejectRequest_MarksStatusRejectedWithoutChangingSchedule()
    {
        // Arrange
        var service = CreateService();
        var emp = new Employee { Id = Guid.NewGuid(), FullName = "NV A", TenantId = _tenantContext.CurrentTenantId };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date.AddDays(1),
            PlannedStartTime = new TimeSpan(8, 0, 0),
            PlannedEndTime = new TimeSpan(17, 0, 0),
            Status = ScheduleStatus.Published
        };
        _scheduleRepo.Schedules.Add(schedule);

        var request = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = schedule.Id,
            Schedule = schedule,
            EmployeeId = emp.Id,
            RequestType = ScheduleRequestType.Overtime,
            RequestedOvertimeMinutes = 120,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Xin lam them 2 tieng"
        };
        _requestRepo.Requests.Add(request);

        var reviewDto = new ReviewScheduleApprovalRequestDto(
            IsApproved: false,
            ReviewNote: "Khong can thiet lam them"
        );

        // Act
        var result = await service.ReviewRequestAsync(request.Id, Guid.NewGuid().ToString(), reviewDto);

        // Assert
        Assert.True(result);
        Assert.Equal(ScheduleApprovalStatus.Rejected, request.Status);
        Assert.Equal("Khong can thiet lam them", request.ReviewNote);
        Assert.Equal(0, schedule.OvertimeMinutes);
    }

    [Fact]
    public async Task UpdateRequestAsync_PendingRequest_UpdatesFields()
    {
        // Arrange
        var service = CreateService();
        var userId = Guid.NewGuid().ToString();
        var emp = new Employee { Id = Guid.NewGuid(), UserId = userId, FullName = "NV A", TenantId = _tenantContext.CurrentTenantId };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date.AddDays(1),
            PlannedStartTime = new TimeSpan(8, 0, 0),
            PlannedEndTime = new TimeSpan(17, 0, 0),
            Status = ScheduleStatus.Published
        };
        _scheduleRepo.Schedules.Add(schedule);

        var request = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = schedule.Id,
            Schedule = schedule,
            EmployeeId = emp.Id,
            Employee = emp,
            RequestType = ScheduleRequestType.LeaveRequest,
            LeaveType = LeaveType.SickLeave,
            IsPaidLeave = false,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Lý do cũ"
        };
        _requestRepo.Requests.Add(request);

        var dto = new CreateScheduleApprovalRequestDto(
            RequestType: ScheduleRequestType.LeaveRequest,
            Reason: "Cập nhật lý do xin nghỉ phép năm",
            LeaveType: LeaveType.AnnualLeave,
            IsPaidLeaveRequested: true
        );

        // Act
        var updated = await service.UpdateRequestAsync(request.Id, userId, isOwnerOrAdmin: false, dto);

        // Assert
        Assert.Equal("Cập nhật lý do xin nghỉ phép năm", updated.Reason);
        Assert.Equal(LeaveType.AnnualLeave, updated.LeaveType);
        Assert.True(updated.IsPaidLeave);
    }

    [Fact]
    public async Task UpdateRequestAsync_NonPendingRequest_ThrowsInvalidOperationException()
    {
        // Arrange
        var service = CreateService();
        var userId = Guid.NewGuid().ToString();
        var emp = new Employee { Id = Guid.NewGuid(), UserId = userId, FullName = "NV A", TenantId = _tenantContext.CurrentTenantId };
        _employees.Add(emp);

        var request = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = Guid.NewGuid(),
            EmployeeId = emp.Id,
            RequestType = ScheduleRequestType.LeaveRequest,
            Status = ScheduleApprovalStatus.Approved,
            Reason = "Đã duyệt"
        };
        _requestRepo.Requests.Add(request);

        var dto = new CreateScheduleApprovalRequestDto(
            RequestType: ScheduleRequestType.LeaveRequest,
            Reason: "Thử sửa lại sau khi đã duyệt",
            LeaveType: LeaveType.SickLeave
        );

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UpdateRequestAsync(request.Id, userId, isOwnerOrAdmin: false, dto));
    }

    [Fact]
    public async Task DeleteRequestAsync_PendingCheckInIncident_DeletesAndRevertsScheduleCheckIn()
    {
        // Arrange
        var service = CreateService();
        var userId = Guid.NewGuid().ToString();
        var emp = new Employee { Id = Guid.NewGuid(), UserId = userId, FullName = "NV A", TenantId = _tenantContext.CurrentTenantId };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date,
            PlannedStartTime = new TimeSpan(8, 0, 0),
            PlannedEndTime = new TimeSpan(17, 0, 0),
            CheckInTime = DateTime.UtcNow.Date.AddHours(8).AddMinutes(10),
            CheckInMethod = "INCIDENT_PENDING",
            LateMinutes = 10,
            Status = ScheduleStatus.InProgress
        };
        _scheduleRepo.Schedules.Add(schedule);

        var request = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = schedule.Id,
            Schedule = schedule,
            EmployeeId = emp.Id,
            RequestType = ScheduleRequestType.CheckInIncident,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Lỗi FaceID"
        };
        _requestRepo.Requests.Add(request);

        // Act
        var deleted = await service.DeleteRequestAsync(request.Id, userId, isOwnerOrAdmin: false);

        // Assert
        Assert.True(deleted);
        Assert.True(request.IsDeleted);
        Assert.Null(schedule.CheckInTime);
        Assert.Null(schedule.CheckInMethod);
        Assert.Equal(0, schedule.LateMinutes);
        Assert.Equal(ScheduleStatus.Published, schedule.Status);
    }

    [Fact]
    public async Task DeleteRequestAsync_NonPendingRequest_ThrowsInvalidOperationException()
    {
        // Arrange
        var service = CreateService();
        var userId = Guid.NewGuid().ToString();
        var emp = new Employee { Id = Guid.NewGuid(), UserId = userId, FullName = "NV A", TenantId = _tenantContext.CurrentTenantId };
        _employees.Add(emp);

        var request = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = Guid.NewGuid(),
            EmployeeId = emp.Id,
            RequestType = ScheduleRequestType.ShiftSwap,
            Status = ScheduleApprovalStatus.Rejected,
            Reason = "Đã bị từ chối"
        };
        _requestRepo.Requests.Add(request);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DeleteRequestAsync(request.Id, userId, isOwnerOrAdmin: false));
    }

    [Fact]
    public async Task CreateRequestAsync_OvertimeWhenLeaveRequestPending_ThrowsInvalidOperationException()
    {
        // Arrange
        var service = CreateService();
        var userId = Guid.NewGuid().ToString();
        var emp = new Employee { Id = Guid.NewGuid(), UserId = userId, FullName = "NV A", TenantId = _tenantContext.CurrentTenantId };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date.AddDays(1),
            PlannedStartTime = new TimeSpan(8, 0, 0),
            PlannedEndTime = new TimeSpan(17, 0, 0),
            Status = ScheduleStatus.Published
        };
        _scheduleRepo.Schedules.Add(schedule);

        _requestRepo.Requests.Add(new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = schedule.Id,
            EmployeeId = emp.Id,
            RequestType = ScheduleRequestType.LeaveRequest,
            LeaveType = LeaveType.AnnualLeave,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Xin nghỉ phép"
        });

        var overtimeDto = new CreateScheduleApprovalRequestDto(
            RequestType: ScheduleRequestType.Overtime,
            Reason: "Đăng ký làm thêm 60 phút",
            RequestedOvertimeMinutes: 60
        );

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateRequestAsync(schedule.Id, userId, overtimeDto));
    }

    [Fact]
    public async Task CreateRequestAsync_LeaveRequestWhenOvertimeExists_ThrowsInvalidOperationException()
    {
        // Arrange
        var service = CreateService();
        var userId = Guid.NewGuid().ToString();
        var emp = new Employee { Id = Guid.NewGuid(), UserId = userId, FullName = "NV A", TenantId = _tenantContext.CurrentTenantId };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date.AddDays(1),
            PlannedStartTime = new TimeSpan(8, 0, 0),
            PlannedEndTime = new TimeSpan(17, 0, 0),
            Status = ScheduleStatus.Published
        };
        _scheduleRepo.Schedules.Add(schedule);

        _requestRepo.Requests.Add(new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = schedule.Id,
            EmployeeId = emp.Id,
            RequestType = ScheduleRequestType.Overtime,
            RequestedOvertimeMinutes = 60,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Đăng ký OT"
        });

        var leaveDto = new CreateScheduleApprovalRequestDto(
            RequestType: ScheduleRequestType.LeaveRequest,
            Reason: "Xin nghỉ phép năm",
            LeaveType: LeaveType.AnnualLeave
        );

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateRequestAsync(schedule.Id, userId, leaveDto));
    }

    [Fact]
    public async Task CreateRequestAsync_LeaveRequestWhenShiftSwapApproved_CreatesPendingRequest()
    {
        // Arrange
        var service = CreateService();
        var userId = Guid.NewGuid().ToString();
        var emp = new Employee { Id = Guid.NewGuid(), UserId = userId, FullName = "NV A", TenantId = _tenantContext.CurrentTenantId };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date.AddDays(1),
            PlannedStartTime = new TimeSpan(8, 0, 0),
            PlannedEndTime = new TimeSpan(17, 0, 0),
            Status = ScheduleStatus.Published
        };
        _scheduleRepo.Schedules.Add(schedule);

        _requestRepo.Requests.Add(new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = schedule.Id,
            EmployeeId = emp.Id,
            RequestType = ScheduleRequestType.ShiftSwap,
            Status = ScheduleApprovalStatus.Approved,
            Reason = "Đổi ca đã được duyệt"
        });

        var leaveDto = new CreateScheduleApprovalRequestDto(
            RequestType: ScheduleRequestType.LeaveRequest,
            Reason: "Có việc đột xuất nên xin nghỉ ca sau khi đã đổi ca",
            LeaveType: LeaveType.AnnualLeave
        );

        // Act
        var created = await service.CreateRequestAsync(schedule.Id, userId, leaveDto);

        // Assert
        Assert.Equal(ScheduleRequestType.LeaveRequest, created.RequestType);
        Assert.Equal(ScheduleApprovalStatus.Pending, created.Status);
    }

    [Fact]
    public async Task CreateRequestAsync_OvertimeExceeding12HoursDailyLimit_ThrowsInvalidOperationException()
    {
        // Arrange
        var service = CreateService();
        var userId = Guid.NewGuid().ToString();
        var emp = new Employee { Id = Guid.NewGuid(), UserId = userId, FullName = "NV A", TenantId = _tenantContext.CurrentTenantId };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date,
            PlannedStartTime = new TimeSpan(8, 0, 0),
            PlannedEndTime = new TimeSpan(16, 0, 0),
            DurationHours = 8.0m,
            Status = ScheduleStatus.Completed
        };
        _scheduleRepo.Schedules.Add(schedule);

        // 8h ca chính + 300 phút (5h) OT = 13h > 12h
        var overtimeDto = new CreateScheduleApprovalRequestDto(
            RequestType: ScheduleRequestType.Overtime,
            Reason: "Đăng ký làm thêm 5 tiếng",
            RequestedOvertimeMinutes: 300
        );

        // Act & Assert
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateRequestAsync(schedule.Id, userId, overtimeDto));
        Assert.Contains("12 giờ/ngày", ex.Message);
    }

    [Fact]
    public async Task ReviewRequestAsync_OvertimeApproved_CalculatesFromEarlyCheckInAndLateCheckOut()
    {
        // Arrange
        var service = CreateService();
        var emp = new Employee { Id = Guid.NewGuid(), FullName = "NV A", TenantId = _tenantContext.CurrentTenantId };
        _employees.Add(emp);

        var workDate = new DateTime(2026, 11, 10);
        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = workDate,
            PlannedStartTime = new TimeSpan(8, 0, 0),
            PlannedEndTime = new TimeSpan(16, 0, 0),
            DurationHours = 8.0m,
            // Đi sớm 30p (07:30) + về muộn 90p (17:30) => 120 phút OT thực tế ngoài khung ca
            CheckInTime = workDate.AddHours(7).AddMinutes(30),
            CheckOutTime = workDate.AddHours(17).AddMinutes(30),
            Status = ScheduleStatus.Completed
        };
        _scheduleRepo.Schedules.Add(schedule);

        var request = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = schedule.Id,
            Schedule = schedule,
            EmployeeId = emp.Id,
            RequestType = ScheduleRequestType.Overtime,
            RequestedOvertimeMinutes = 180,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Xin duyệt OT theo giờ chấm công thực tế"
        };
        _requestRepo.Requests.Add(request);

        var reviewDto = new ReviewScheduleApprovalRequestDto(
            IsApproved: true,
            ReviewNote: "Duyệt OT theo giờ đi sớm về muộn"
        );

        // Act
        var result = await service.ReviewRequestAsync(request.Id, Guid.NewGuid().ToString(), reviewDto);

        // Assert
        Assert.True(result);
        Assert.Equal(120, request.ApprovedOvertimeMinutes);
        Assert.Equal(120, schedule.OvertimeMinutes);
    }

    [Fact]
    public async Task GetRequests_And_ReviewLeave_And_Update_Delete_Lifecycle()
    {
        var service = CreateService();
        var emp = new Employee { Id = Guid.NewGuid(), FullName = "NV Test", TenantId = _tenantContext.CurrentTenantId };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date.AddDays(1),
            Status = ScheduleStatus.Published
        };
        _scheduleRepo.Schedules.Add(schedule);

        var req = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = schedule.Id,
            Schedule = schedule,
            EmployeeId = emp.Id,
            RequestType = ScheduleRequestType.LeaveRequest,
            IsPaidLeave = true,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Xin nghỉ phép"
        };
        _requestRepo.Requests.Add(req);

        // Get by schedule id
        var listBySched = await service.GetRequestsByScheduleIdAsync(schedule.Id, emp.UserId, true);
        Assert.Single(listBySched);

        // Get pending
        var pending = await service.GetPendingRequestsAsync(null, null);
        Assert.Single(pending.Items);

        // Get all
        var all = await service.GetAllRequestsAsync(null, null, null);
        Assert.Single(all.Items);

        // Update request
        var updated = await service.UpdateRequestAsync(req.Id, emp.UserId, true, new CreateScheduleApprovalRequestDto(
            RequestType: ScheduleRequestType.LeaveRequest,
            Reason: "Lý do cập nhật",
            IsPaidLeaveRequested: true
        ));
        Assert.Equal("Lý do cập nhật", updated.Reason);

        // Review reject
        var rejectResult = await service.ReviewRequestAsync(req.Id, Guid.NewGuid().ToString(), new ReviewScheduleApprovalRequestDto(false, "Từ chối"));
        Assert.True(rejectResult);
        Assert.Equal(ScheduleApprovalStatus.Rejected, req.Status);

        // Cannot review again
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReviewRequestAsync(req.Id, Guid.NewGuid().ToString(), new ReviewScheduleApprovalRequestDto(true, "Duyệt lại")));

        // Cannot update non-pending
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UpdateRequestAsync(req.Id, emp.UserId, true, new CreateScheduleApprovalRequestDto(ScheduleRequestType.LeaveRequest, "Lý do")));

        // Cannot delete non-pending
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DeleteRequestAsync(req.Id, emp.UserId, true));

        // Create new pending request for delete test
        var reqToDelete = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            ScheduleId = schedule.Id,
            EmployeeId = emp.Id,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Xóa"
        };
        _requestRepo.Requests.Add(reqToDelete);
        Assert.True(await service.DeleteRequestAsync(reqToDelete.Id, emp.UserId, true));
        Assert.True(reqToDelete.IsDeleted);

        // Review leave approved (PaidLeave)
        var reqLeave = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            ScheduleId = schedule.Id,
            Schedule = schedule,
            EmployeeId = emp.Id,
            RequestType = ScheduleRequestType.LeaveRequest,
            IsPaidLeave = true,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Nghỉ phép hưởng lương"
        };
        _requestRepo.Requests.Add(reqLeave);
        var approveLeave = await service.ReviewRequestAsync(reqLeave.Id, Guid.NewGuid().ToString(), new ReviewScheduleApprovalRequestDto(true, "Đồng ý", IsPaidLeave: true));
        Assert.True(approveLeave);
        Assert.Equal(ScheduleStatus.OnLeave, schedule.Status);
        Assert.True(schedule.IsPaidLeave);
    }

    [Fact]
    public async Task ReviewRequestAsync_CheckInIncident_ApprovesAndResolvesIncident()
    {
        var service = CreateService();
        var emp = new Employee { Id = Guid.NewGuid(), FullName = "NV CheckIn Incident", TenantId = _tenantContext.CurrentTenantId };
        _employees.Add(emp);

        var workDate = DateTime.UtcNow.Date;
        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = workDate,
            PlannedStartTime = TimeSpan.FromHours(8),
            PlannedEndTime = TimeSpan.FromHours(17),
            Status = ScheduleStatus.Published
        };
        _scheduleRepo.Schedules.Add(schedule);

        var requestedCheckIn = workDate.AddHours(8).AddMinutes(15);
        var req = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = schedule.Id,
            Schedule = schedule,
            EmployeeId = emp.Id,
            RequestType = ScheduleRequestType.CheckInIncident,
            RequestedCheckInTime = requestedCheckIn,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Máy FaceID bị lỗi không nhận diện được"
        };
        _requestRepo.Requests.Add(req);

        var reviewerId = Guid.NewGuid().ToString();
        var reviewDto = new ReviewScheduleApprovalRequestDto(true, "Đã xác nhận camera cổng chính");

        var result = await service.ReviewRequestAsync(req.Id, reviewerId, reviewDto);

        Assert.True(result);
        Assert.Equal(ScheduleApprovalStatus.Approved, req.Status);
        Assert.Equal(requestedCheckIn, schedule.CheckInTime);
        Assert.Equal("INCIDENT_EXPLAINED", schedule.CheckInMethod);
        Assert.Equal("INCIDENT_RESOLVED", schedule.ApprovalType);
        Assert.Equal(ScheduleApprovalStatus.Approved, schedule.ApprovalStatus);
        Assert.Equal(15, schedule.LateMinutes);
    }

    [Fact]
    public async Task CreateRequestAsync_CheckOutIncident_WhenPosShiftStillOpen_ThrowsPosShiftStillOpen()
    {
        var userId = Guid.NewGuid();
        var branchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid();
        var emp = new Employee
        {
            Id = Guid.NewGuid(),
            UserId = userId.ToString(),
            FullName = "NV Cashier Open POS",
            TenantId = _tenantContext.CurrentTenantId
        };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            Employee = emp,
            BranchId = branchId,
            WorkDate = DateTime.UtcNow.Date,
            PlannedStartTime = TimeSpan.FromHours(8),
            PlannedEndTime = TimeSpan.FromHours(17),
            CheckInTime = DateTime.UtcNow.Date.AddHours(8),
            Status = ScheduleStatus.InProgress
        };
        _scheduleRepo.Schedules.Add(schedule);

        var shiftRepoMock = new Moq.Mock<MT_GRMS.Application.PosShifts.IShiftRepository>();
        shiftRepoMock
            .Setup(r => r.GetActiveShiftAsync(branchId, null, Moq.It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MT_GRMS.Domain.Entities.Finance.ShiftZReport
            {
                Id = Guid.NewGuid(),
                BranchId = branchId,
                ShiftCode = "CA-POS-009",
                Status = ShiftState.Open,
                OpenedScheduleId = schedule.Id,
                CashierUserId = userId
            });

        var service = new ScheduleApprovalService(
            _requestRepo,
            _scheduleRepo,
            _employeeRepoMock.Object,
            _uow,
            _tenantContext,
            shiftRepository: shiftRepoMock.Object);

        var dto = new CreateScheduleApprovalRequestDto(
            ScheduleRequestType.CheckOutIncident,
            "Xin ra ca",
            RequestedCheckOutTime: DateTime.UtcNow.Date.AddHours(17)
        );

        var ex = await Assert.ThrowsAsync<MT_GRMS.Domain.Exceptions.BusinessException>(() =>
            service.CreateRequestAsync(schedule.Id, userId.ToString(), dto));
        Assert.Equal("POS_SHIFT_STILL_OPEN", ex.ErrorCode);
    }

    [Fact]
    public async Task ReviewRequestAsync_CheckOutIncident_ApprovesAndCompletesSchedule()
    {
        var service = CreateService();
        var emp = new Employee { Id = Guid.NewGuid(), FullName = "NV CheckOut Incident", TenantId = _tenantContext.CurrentTenantId };
        _employees.Add(emp);

        var workDate = DateTime.UtcNow.Date;
        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = workDate,
            PlannedStartTime = TimeSpan.FromHours(8),
            PlannedEndTime = TimeSpan.FromHours(17),
            CheckInTime = workDate.AddHours(8),
            CheckInMethod = "FACE_ID",
            Status = ScheduleStatus.Published
        };
        _scheduleRepo.Schedules.Add(schedule);

        var requestedCheckOut = workDate.AddHours(17);
        var req = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = schedule.Id,
            Schedule = schedule,
            EmployeeId = emp.Id,
            RequestType = ScheduleRequestType.CheckOutIncident,
            RequestedCheckOutTime = requestedCheckOut,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Quên chấm vân tay ra ca"
        };
        _requestRepo.Requests.Add(req);

        var reviewerId = Guid.NewGuid().ToString();
        var reviewDto = new ReviewScheduleApprovalRequestDto(true, "Đồng ý giải trình");

        var result = await service.ReviewRequestAsync(req.Id, reviewerId, reviewDto);

        Assert.True(result);
        Assert.Equal(ScheduleApprovalStatus.Approved, req.Status);
        Assert.Equal(requestedCheckOut, schedule.CheckOutTime);
        Assert.Equal("INCIDENT_EXPLAINED", schedule.CheckOutMethod);
        Assert.Equal("INCIDENT_RESOLVED", schedule.ApprovalType);
        Assert.Equal(ScheduleStatus.Completed, schedule.Status);
        Assert.True(schedule.ActualWorkHours > 0);
    }

    [Fact]
    public async Task ReviewRequestAsync_ShiftSwap_ApprovesShiftSwap()
    {
        var service = CreateService();
        var emp = new Employee { Id = Guid.NewGuid(), FullName = "NV Doi Ca", TenantId = _tenantContext.CurrentTenantId };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date.AddDays(2),
            PlannedStartTime = TimeSpan.FromHours(8),
            PlannedEndTime = TimeSpan.FromHours(16),
            Status = ScheduleStatus.Published
        };
        _scheduleRepo.Schedules.Add(schedule);

        var req = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = schedule.Id,
            Schedule = schedule,
            EmployeeId = emp.Id,
            RequestType = ScheduleRequestType.ShiftSwap,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Đổi ca với bạn cùng phòng"
        };
        _requestRepo.Requests.Add(req);

        var reviewerId = Guid.NewGuid().ToString();
        var reviewDto = new ReviewScheduleApprovalRequestDto(true, "Đã duyệt đổi ca");

        var result = await service.ReviewRequestAsync(req.Id, reviewerId, reviewDto);

        Assert.True(result);
        Assert.Equal(ScheduleApprovalStatus.Approved, req.Status);
        Assert.Equal("SHIFT_SWAP", schedule.ApprovalType);
        Assert.Equal(ScheduleApprovalStatus.Approved, schedule.ApprovalStatus);
    }

    [Fact]
    public async Task CreateRequestAsync_CancelledSchedule_ThrowsInvalidOperationException()
    {
        var service = CreateService();
        var emp = new Employee { Id = Guid.NewGuid(), FullName = "NV Cancelled", TenantId = _tenantContext.CurrentTenantId, UserId = "user_canc" };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date.AddDays(1),
            Status = ScheduleStatus.Cancelled
        };
        _scheduleRepo.Schedules.Add(schedule);

        var dto = new CreateScheduleApprovalRequestDto(
            RequestType: ScheduleRequestType.LeaveRequest,
            Reason: "Xin nghi ca da huy"
        );

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateRequestAsync(schedule.Id, emp.UserId, dto));
        Assert.Contains("Không thể gửi yêu cầu cho ca làm việc đã hủy", ex.Message);
    }

    [Fact]
    public async Task CreateRequestAsync_LeaveRequestOnCompletedSchedule_ThrowsInvalidOperationException()
    {
        var service = CreateService();
        var emp = new Employee { Id = Guid.NewGuid(), FullName = "NV Done", TenantId = _tenantContext.CurrentTenantId, UserId = "user_done" };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date,
            Status = ScheduleStatus.Completed
        };
        _scheduleRepo.Schedules.Add(schedule);

        var dto = new CreateScheduleApprovalRequestDto(
            RequestType: ScheduleRequestType.LeaveRequest,
            Reason: "Xin nghi ca da xong"
        );

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateRequestAsync(schedule.Id, emp.UserId, dto));
        Assert.Contains("Không thể xin nghỉ cho ca đã chấm công, đang làm việc hoặc đã kết thúc", ex.Message);
    }

    [Fact]
    public async Task CreateRequestAsync_ShiftSwapOnCompletedSchedule_ThrowsInvalidOperationException()
    {
        var service = CreateService();
        var emp = new Employee { Id = Guid.NewGuid(), FullName = "NV Done Swap", TenantId = _tenantContext.CurrentTenantId, UserId = "user_swap_done" };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date,
            Status = ScheduleStatus.Completed
        };
        _scheduleRepo.Schedules.Add(schedule);

        var dto = new CreateScheduleApprovalRequestDto(
            RequestType: ScheduleRequestType.ShiftSwap,
            Reason: "Xin doi ca da xong"
        );

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateRequestAsync(schedule.Id, emp.UserId, dto));
        Assert.Contains("Chỉ có thể xin đổi ca khi ca chưa bắt đầu và chưa chấm công", ex.Message);
    }

    [Fact]
    public async Task CreateRequestAsync_CheckInIncidentWhenInProgressWithCheckInTime_CreatesRequestSuccessfully()
    {
        var service = CreateService();
        var emp = new Employee { Id = Guid.NewGuid(), FullName = "NV Checked In", TenantId = _tenantContext.CurrentTenantId, UserId = "user_checked_in" };
        _employees.Add(emp);

        var existingCheckIn = DateTime.UtcNow.AddHours(-1);
        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date,
            Status = ScheduleStatus.InProgress,
            CheckInTime = existingCheckIn,
            CheckInMethod = "FACE_ID"
        };
        _scheduleRepo.Schedules.Add(schedule);

        var dto = new CreateScheduleApprovalRequestDto(
            RequestType: ScheduleRequestType.CheckInIncident,
            Reason: "Khieu nai gio check-in khi ca dang InProgress",
            RequestedCheckInTime: DateTime.UtcNow.AddHours(-2)
        );

        var result = await service.CreateRequestAsync(schedule.Id, emp.UserId, dto);

        Assert.NotNull(result);
        Assert.Equal(ScheduleRequestType.CheckInIncident, result.RequestType);
        Assert.Equal(ScheduleApprovalStatus.Pending, result.Status);
        // Giữ nguyên CheckInTime gốc trong lúc chờ duyệt
        Assert.Equal(existingCheckIn, schedule.CheckInTime);
    }

    [Fact]
    public async Task CreateRequestAsync_CheckOutIncidentWhenCompletedWithCheckInAndCheckOut_CreatesRequestSuccessfully()
    {
        var service = CreateService();
        var emp = new Employee { Id = Guid.NewGuid(), FullName = "NV Checked Out", TenantId = _tenantContext.CurrentTenantId, UserId = "user_checked_out" };
        _employees.Add(emp);

        var existingCheckIn = DateTime.UtcNow.AddHours(-4);
        var existingCheckOut = DateTime.UtcNow;
        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date,
            Status = ScheduleStatus.Completed,
            CheckInTime = existingCheckIn,
            CheckOutTime = existingCheckOut,
            CheckOutMethod = "FACE_ID"
        };
        _scheduleRepo.Schedules.Add(schedule);

        var dto = new CreateScheduleApprovalRequestDto(
            RequestType: ScheduleRequestType.CheckOutIncident,
            Reason: "Khieu nai gio check-out khi ca da Completed",
            RequestedCheckOutTime: DateTime.UtcNow.AddMinutes(30)
        );

        var result = await service.CreateRequestAsync(schedule.Id, emp.UserId, dto);

        Assert.NotNull(result);
        Assert.Equal(ScheduleRequestType.CheckOutIncident, result.RequestType);
        Assert.Equal(ScheduleApprovalStatus.Pending, result.Status);
        // Giữ nguyên CheckOutTime gốc trong lúc chờ duyệt
        Assert.Equal(existingCheckOut, schedule.CheckOutTime);
    }

    [Fact]
    public async Task ReviewRequestAsync_RejectCheckInIncident_RollsBackPendingCheckInAndBlocksResubmission()
    {
        var service = CreateService();
        var emp = new Employee { Id = Guid.NewGuid(), FullName = "NV Reject In", TenantId = _tenantContext.CurrentTenantId, UserId = "user_reject_in" };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            Employee = emp,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = new DateTime(2026, 12, 6),
            PlannedStartTime = new TimeSpan(8, 0, 0),
            PlannedEndTime = new TimeSpan(12, 0, 0),
            Status = ScheduleStatus.InProgress,
            CheckInTime = new DateTime(2026, 12, 6, 8, 15, 0),
            CheckInMethod = "INCIDENT_PENDING",
            LateMinutes = 15
        };
        _scheduleRepo.Schedules.Add(schedule);

        var req = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = schedule.Id,
            Schedule = schedule,
            EmployeeId = emp.Id,
            Employee = emp,
            RequestType = ScheduleRequestType.CheckInIncident,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Xin ghi nhan vao ca"
        };
        _requestRepo.Requests.Add(req);

        bool reviewed = await service.ReviewRequestAsync(
            req.Id,
            "owner_1",
            new ReviewScheduleApprovalRequestDto(IsApproved: false, ReviewNote: "Nhan vien khong co mat tai cua hang"));

        Assert.True(reviewed);
        Assert.Equal(ScheduleApprovalStatus.Rejected, req.Status);
        Assert.Null(schedule.CheckInTime);
        Assert.Null(schedule.CheckInMethod);
        Assert.Equal(0, schedule.LateMinutes);
        Assert.Equal(ScheduleStatus.Published, schedule.Status);
        Assert.Equal(ScheduleApprovalStatus.Rejected, schedule.ApprovalStatus);

        // Phương án 1: chặn nhân viên tự gửi lại đơn CheckInIncident sau khi đã bị từ chối
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateRequestAsync(
                schedule.Id,
                emp.UserId,
                new CreateScheduleApprovalRequestDto(
                    RequestType: ScheduleRequestType.CheckInIncident,
                    Reason: "Gui lai don vao ca",
                    RequestedCheckInTime: new DateTime(2026, 12, 6, 8, 20, 0))));
    }

    [Fact]
    public async Task ReviewRequestAsync_RejectCheckOutIncident_RollsBackPendingCheckOutAndBlocksResubmission()
    {
        var service = CreateService();
        var emp = new Employee { Id = Guid.NewGuid(), FullName = "NV Reject Out", TenantId = _tenantContext.CurrentTenantId, UserId = "user_reject_out" };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            Employee = emp,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = new DateTime(2026, 12, 6),
            PlannedStartTime = new TimeSpan(8, 0, 0),
            PlannedEndTime = new TimeSpan(12, 0, 0),
            Status = ScheduleStatus.InProgress,
            CheckInTime = new DateTime(2026, 12, 6, 8, 0, 0),
            CheckInMethod = "INCIDENT_EXPLAINED",
            CheckOutTime = new DateTime(2026, 12, 6, 12, 0, 0),
            CheckOutMethod = "INCIDENT_PENDING"
        };
        _scheduleRepo.Schedules.Add(schedule);

        var req = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = schedule.Id,
            Schedule = schedule,
            EmployeeId = emp.Id,
            Employee = emp,
            RequestType = ScheduleRequestType.CheckOutIncident,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Xin ghi nhan ra ca"
        };
        _requestRepo.Requests.Add(req);

        bool reviewed = await service.ReviewRequestAsync(
            req.Id,
            "owner_1",
            new ReviewScheduleApprovalRequestDto(IsApproved: false, ReviewNote: "Bo ve som khong bao"));

        Assert.True(reviewed);
        Assert.Equal(ScheduleApprovalStatus.Rejected, req.Status);
        Assert.Null(schedule.CheckOutTime);
        Assert.Null(schedule.CheckOutMethod);
        Assert.Equal(0m, schedule.ActualWorkHours);
        Assert.Equal(ScheduleStatus.InProgress, schedule.Status);

        // Phương án 1: chặn nhân viên tự gửi lại đơn CheckOutIncident sau khi đã bị từ chối
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateRequestAsync(
                schedule.Id,
                emp.UserId,
                new CreateScheduleApprovalRequestDto(
                    RequestType: ScheduleRequestType.CheckOutIncident,
                    Reason: "Gui lai don ra ca",
                    RequestedCheckOutTime: new DateTime(2026, 12, 6, 11, 30, 0))));
    }

    [Fact]
    public async Task ReviewRequestAsync_ApproveCheckOutIncidentEarly_CalculatesEarlyLeaveMinutes()
    {
        var service = CreateService();
        var emp = new Employee { Id = Guid.NewGuid(), FullName = "NV Early Out", TenantId = _tenantContext.CurrentTenantId, UserId = "user_early_out" };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            Employee = emp,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = new DateTime(2026, 12, 6),
            PlannedStartTime = new TimeSpan(8, 0, 0),
            PlannedEndTime = new TimeSpan(12, 0, 0),
            Status = ScheduleStatus.InProgress,
            CheckInTime = new DateTime(2026, 12, 6, 8, 0, 0),
            CheckInMethod = "INCIDENT_EXPLAINED"
        };
        _scheduleRepo.Schedules.Add(schedule);

        var req = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = schedule.Id,
            Schedule = schedule,
            EmployeeId = emp.Id,
            Employee = emp,
            RequestType = ScheduleRequestType.CheckOutIncident,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Xin ve som 30 phut",
            RequestedCheckOutTime = new DateTime(2026, 12, 6, 11, 30, 0)
        };
        _requestRepo.Requests.Add(req);

        bool reviewed = await service.ReviewRequestAsync(
            req.Id,
            "owner_1",
            new ReviewScheduleApprovalRequestDto(IsApproved: true, ReviewNote: "Dong y"));

        Assert.True(reviewed);
        Assert.Equal(ScheduleStatus.Completed, schedule.Status);
        Assert.Equal(30, schedule.EarlyLeaveMinutes);
        Assert.Equal(3.5m, schedule.ActualWorkHours);
    }

    [Fact]
    public async Task UpdateRequestAsync_ChangeRequestType_ThrowsInvalidOperationException()
    {
        var service = CreateService();
        var emp = new Employee { Id = Guid.NewGuid(), FullName = "NV Change Type", TenantId = _tenantContext.CurrentTenantId, UserId = "user_chg_type" };
        _employees.Add(emp);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date.AddDays(1),
            Status = ScheduleStatus.Published
        };
        _scheduleRepo.Schedules.Add(schedule);

        var req = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = schedule.Id,
            Schedule = schedule,
            EmployeeId = emp.Id,
            RequestType = ScheduleRequestType.LeaveRequest,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Xin nghi phep ban dau"
        };
        _requestRepo.Requests.Add(req);

        var updateDto = new CreateScheduleApprovalRequestDto(
            RequestType: ScheduleRequestType.Overtime, // Changed from LeaveRequest
            Reason: "Doi sang xin OT"
        );

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateRequestAsync(req.Id, emp.UserId, false, updateDto));
        Assert.Contains("Không thể thay đổi loại yêu cầu khi chỉnh sửa phiếu", ex.Message);
    }

    [Fact]
    public async Task DeleteRequestAsync_DifferentUserNotOwner_ThrowsUnauthorizedAccessException()
    {
        var service = CreateService();
        var emp1 = new Employee { Id = Guid.NewGuid(), FullName = "NV Owner", TenantId = _tenantContext.CurrentTenantId, UserId = "user_1" };
        var emp2 = new Employee { Id = Guid.NewGuid(), FullName = "NV Other", TenantId = _tenantContext.CurrentTenantId, UserId = "user_2" };
        _employees.Add(emp1);
        _employees.Add(emp2);

        var schedule = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = emp1.Id,
            BranchId = _tenantContext.CurrentBranchId ?? Guid.NewGuid(),
            WorkDate = DateTime.UtcNow.Date.AddDays(1),
            Status = ScheduleStatus.Published
        };
        _scheduleRepo.Schedules.Add(schedule);

        var req = new ScheduleApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.CurrentTenantId,
            ScheduleId = schedule.Id,
            Schedule = schedule,
            EmployeeId = emp1.Id,
            RequestType = ScheduleRequestType.LeaveRequest,
            Status = ScheduleApprovalStatus.Pending,
            Reason = "Xin nghi cua user 1"
        };
        _requestRepo.Requests.Add(req);

        var ex = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.DeleteRequestAsync(req.Id, emp2.UserId, false));
        Assert.Contains("Bạn chỉ được phép xóa phiếu yêu cầu của chính mình", ex.Message);
    }

    [Fact]
    public async Task RepositoryUpdateAndSave_DoesNotDriftLocalWorkDateOrCascadeModifySchedule()
    {
        var dbName = $"R19Bug05_{Guid.NewGuid():N}";
        var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<MT_GRMS.Infrastructure.Persistence.AppDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;

        var scheduleId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var originalWorkDateUtc = new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);

        await using (var seedDb = new MT_GRMS.Infrastructure.Persistence.AppDbContext(options, _tenantContext))
        {
            seedDb.Branches.Add(new MT_GRMS.Domain.Entities.SaaS.Branch
            {
                Id = branchId,
                TenantId = _tenantContext.CurrentTenantId,
                Name = "CN Ba Đình",
                Code = "BD"
            });
            seedDb.Employees.Add(new Employee
            {
                Id = employeeId,
                TenantId = _tenantContext.CurrentTenantId,
                BranchId = branchId,
                EmployeeCode = "NV-AN-01",
                FullName = "Phạm Thị Yến",
                UserId = "usr_nv_an_01"
            });
            seedDb.EmployeeSchedules.Add(new EmployeeSchedule
            {
                Id = scheduleId,
                TenantId = _tenantContext.CurrentTenantId,
                EmployeeId = employeeId,
                BranchId = branchId,
                WorkDate = originalWorkDateUtc.ToLocalTime(),
                ShiftCode = "CA-AN-FULL",
                ShiftName = "Ca Full",
                PlannedStartTime = new TimeSpan(0, 29, 0),
                PlannedEndTime = new TimeSpan(2, 59, 0),
                CheckInTime = new DateTime(2026, 12, 8, 0, 14, 0, DateTimeKind.Unspecified),
                Status = ScheduleStatus.InProgress
            });
            seedDb.ScheduleApprovalRequests.Add(new ScheduleApprovalRequest
            {
                Id = requestId,
                TenantId = _tenantContext.CurrentTenantId,
                ScheduleId = scheduleId,
                EmployeeId = employeeId,
                BranchId = branchId,
                RequestType = ScheduleRequestType.CheckInIncident,
                Status = ScheduleApprovalStatus.Pending,
                Reason = "Quên chấm công"
            });
            await seedDb.SaveChangesAsync();
        }

        await using (var verifyDb = new MT_GRMS.Infrastructure.Persistence.AppDbContext(options, _tenantContext))
        {
            var reqRepo = new MT_GRMS.Infrastructure.Repositories.ScheduleApprovalRequestRepository(verifyDb);
            var loadedReq = await reqRepo.GetByIdWithDetailsAsync(requestId);
            Assert.NotNull(loadedReq);
            Assert.NotNull(loadedReq!.Schedule);
            Assert.Equal(originalWorkDateUtc, loadedReq.Schedule!.WorkDate);
            Assert.Equal(DateTimeKind.Utc, loadedReq.Schedule.WorkDate.Kind);

            // Giả lập Npgsql legacy trả WorkDate dạng Local, cập nhật phiếu nhiều lần liên tiếp không được đánh dấu modified Schedule hay cộng +7h
            loadedReq.Reason = "Cập nhật lý do lần 2";
            reqRepo.Update(loadedReq);
            Assert.Equal(Microsoft.EntityFrameworkCore.EntityState.Unchanged, verifyDb.Entry(loadedReq.Schedule).State);

            await verifyDb.SaveChangesAsync();
            Assert.Equal(originalWorkDateUtc, loadedReq.Schedule.WorkDate);
        }
    }
}
