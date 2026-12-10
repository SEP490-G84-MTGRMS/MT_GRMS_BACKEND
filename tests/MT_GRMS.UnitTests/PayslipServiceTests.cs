using Moq;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Branches;
using MT_GRMS.Application.HR.AttendancePolicies;
using MT_GRMS.Application.HR.Employees;
using MT_GRMS.Application.HR.Employees.Dtos;
using MT_GRMS.Application.HR.Payslips;
using MT_GRMS.Application.HR.Payslips.Dtos;
using MT_GRMS.Application.HR.Schedules;
using MT_GRMS.Application.HR.Schedules.Dtos;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using Xunit;
using Moq;

namespace MT_GRMS.UnitTests;

public class PayslipServiceTests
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

    private class FakePayslipRepository : IPayslipRepository
    {
        public List<Payslip> Payslips { get; } = new();
        public List<CashbookEntryResponse> CashbookEntries { get; } = new();

        public Task<Payslip?> GetByIdAsync(Guid id, CancellationToken ct = default)
        {
            return Task.FromResult(Payslips.FirstOrDefault(p => p.Id == id && !p.IsDeleted));
        }

        public Task<Payslip?> GetByEmployeeAndPeriodAsync(Guid employeeId, string periodMonth, CancellationToken ct = default)
        {
            return Task.FromResult(Payslips.FirstOrDefault(p => p.EmployeeId == employeeId && p.PeriodMonth == periodMonth && !p.IsDeleted));
        }

        public Task<IReadOnlyList<Payslip>> GetByPeriodAndBranchAsync(string periodMonth, Guid? branchId, CancellationToken ct = default)
        {
            var query = Payslips.Where(p => p.PeriodMonth == periodMonth && !p.IsDeleted);
            if (branchId.HasValue && branchId.Value != Guid.Empty)
            {
                query = query.Where(p => p.BranchId == branchId.Value);
            }
            return Task.FromResult<IReadOnlyList<Payslip>>(query.ToList());
        }

        public Task<(IReadOnlyList<Payslip> Items, int TotalCount)> GetPagedListAsync(PayslipQueryFilter filter, CancellationToken ct = default)
        {
            var query = Payslips.Where(p => !p.IsDeleted).AsQueryable();

            if (!string.IsNullOrWhiteSpace(filter.PeriodMonth))
                query = query.Where(p => p.PeriodMonth == filter.PeriodMonth);

            if (filter.BranchId.HasValue && filter.BranchId.Value != Guid.Empty)
                query = query.Where(p => p.BranchId == filter.BranchId.Value);

            if (filter.Status.HasValue)
                query = query.Where(p => p.Status == filter.Status.Value);

            var total = query.Count();
            var items = query.Skip((filter.Page - 1) * filter.PageSize).Take(filter.PageSize).ToList();
            return Task.FromResult(((IReadOnlyList<Payslip>)items, total));
        }

        public Task<int> GetMaxSequenceByPeriodMonthAsync(string periodMonth, CancellationToken ct = default)
        {
            var max = Payslips
                .Where(p => p.PeriodMonth == periodMonth)
                .Select(p =>
                {
                    if (string.IsNullOrWhiteSpace(p.PayslipCode)) return 0;
                    var idx = p.PayslipCode.LastIndexOf('-');
                    return idx >= 0 && int.TryParse(p.PayslipCode.AsSpan(idx + 1), out var seq) ? seq : 0;
                })
                .DefaultIfEmpty(0)
                .Max();
            return Task.FromResult(max);
        }

        public Task AddAsync(Payslip payslip, CancellationToken ct = default)
        {
            Payslips.Add(payslip);
            return Task.CompletedTask;
        }

        public void Update(Payslip payslip)
        {
            var idx = Payslips.FindIndex(p => p.Id == payslip.Id);
            if (idx >= 0) Payslips[idx] = payslip;
        }

        public void Delete(Payslip payslip)
        {
            payslip.IsDeleted = true;
        }
    }

    private class FakeEmployeeRepository : IEmployeeRepository
    {
        public List<Employee> Employees { get; } = new();

        public Task<IReadOnlyList<Employee>> GetEmployeesForPayrollAsync(Guid? branchId, CancellationToken cancellationToken = default)
        {
            var query = Employees.Where(e => !e.IsDeleted);
            if (branchId.HasValue && branchId.Value != Guid.Empty)
                query = query.Where(e => e.BranchId == branchId.Value);

            return Task.FromResult<IReadOnlyList<Employee>>(query.ToList());
        }

        public Task<Employee?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult(Employees.FirstOrDefault(e => e.Id == id && !e.IsDeleted));

        public Task<Employee?> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default)
            => Task.FromResult(Employees.FirstOrDefault(e => e.UserId == userId && !e.IsDeleted));

        public Task<(IReadOnlyList<Employee> Items, int TotalCount)> GetPagedListAsync(EmployeeQueryFilter filter, CancellationToken cancellationToken = default)
            => Task.FromResult(((IReadOnlyList<Employee>)Employees, Employees.Count));

        public Task<string?> GetMaxSequentialCodeAsync(string prefix, int totalLength, CancellationToken cancellationToken = default)
            => Task.FromResult<string?>("NV0005");

        public Task<bool> ExistsAsync(System.Linq.Expressions.Expression<Func<Employee, bool>> predicate, CancellationToken cancellationToken = default)
            => Task.FromResult(Employees.AsQueryable().Any(predicate));

        public Task<IReadOnlyList<Employee>> GetDeletedDuplicatesAsync(string tenantId, string citizenId, string phone, string? employeeCode = null, Guid? excludeId = null, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Employee>>(Array.Empty<Employee>());

        public Task AddAsync(Employee employee, CancellationToken cancellationToken = default)
        {
            Employees.Add(employee);
            return Task.CompletedTask;
        }

        public void Update(Employee employee)
        {
            var idx = Employees.FindIndex(e => e.Id == employee.Id);
            if (idx >= 0) Employees[idx] = employee;
        }

        public Task<bool> HasWorkOrPayrollHistoryAsync(Guid employeeId, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private class FakeScheduleRepository : IScheduleRepository
    {
        public List<EmployeeSchedule> Schedules { get; } = new();

        public Task<IReadOnlyList<EmployeeSchedule>> GetCompletedSchedulesInPeriodAsync(
            IEnumerable<Guid> employeeIds,
            DateTime fromDate,
            DateTime toDate,
            CancellationToken cancellationToken = default)
        {
            var set = employeeIds.ToHashSet();
            var list = Schedules
                .Where(s => !s.IsDeleted
                            && set.Contains(s.EmployeeId)
                            && s.WorkDate >= fromDate.Date
                            && s.WorkDate <= toDate.Date
                            && (s.Status == ScheduleStatus.Completed
                                || (s.Status == ScheduleStatus.OnLeave && s.ApprovalStatus == ScheduleApprovalStatus.Approved)
                                || ((s.ApprovalType == "PAID_LEAVE" || s.ApprovalType == "UNPAID_LEAVE") && s.ApprovalStatus == ScheduleApprovalStatus.Approved)))
                .ToList();
            return Task.FromResult<IReadOnlyList<EmployeeSchedule>>(list);
        }

        public Task<EmployeeSchedule?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult(Schedules.FirstOrDefault(s => s.Id == id && !s.IsDeleted));

        public Task<IReadOnlyList<EmployeeSchedule>> GetListAsync(ScheduleQueryFilter filter, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<EmployeeSchedule>>(Schedules);

        public Task<IReadOnlyList<EmployeeSchedule>> GetActiveSchedulesForEmployeesAsync(
            IEnumerable<Guid> employeeIds,
            DateTime fromDate,
            DateTime toDate,
            CancellationToken cancellationToken = default)
        {
            var idList = employeeIds.ToList();
            var list = Schedules
                .Where(s => idList.Contains(s.EmployeeId)
                            && s.WorkDate >= fromDate.Date
                            && s.WorkDate <= toDate.Date
                            && s.Status != ScheduleStatus.Cancelled
                            && !s.IsDeleted)
                .ToList();
            return Task.FromResult<IReadOnlyList<EmployeeSchedule>>(list);
        }

        public Task<IReadOnlyList<EmployeeSchedule>> GetByEmployeeAndDateRangeAsync(
            Guid employeeId,
            DateTime fromDate,
            DateTime toDate,
            CancellationToken cancellationToken = default)
        {
            var list = Schedules
                .Where(s => s.EmployeeId == employeeId
                            && s.WorkDate >= fromDate.Date
                            && s.WorkDate <= toDate.Date
                            && !s.IsDeleted)
                .ToList();
            return Task.FromResult<IReadOnlyList<EmployeeSchedule>>(list);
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

    private class FakeAttendancePolicyRepository : IBranchRepository
    {
        public List<Branch> Policies { get; } = new();

        public Task<Branch?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult(Policies.FirstOrDefault(p => p.Id == id && !p.IsDeleted));

        public Task<IReadOnlyList<Branch>> GetAllAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Branch>>(Policies.Where(p => !p.IsDeleted).ToList());

        public Task<IReadOnlyList<Branch>> FindAsync(System.Linq.Expressions.Expression<Func<Branch, bool>> predicate, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Branch>>(Policies.AsQueryable().Where(predicate).ToList());

        public Task<Branch?> FirstOrDefaultAsync(System.Linq.Expressions.Expression<Func<Branch, bool>> predicate, CancellationToken cancellationToken = default)
            => Task.FromResult(Policies.AsQueryable().FirstOrDefault(predicate));

        public Task<bool> ExistsAsync(System.Linq.Expressions.Expression<Func<Branch, bool>> predicate, CancellationToken cancellationToken = default)
            => Task.FromResult(Policies.AsQueryable().Any(predicate));

        public Task<int> CountAsync(System.Linq.Expressions.Expression<Func<Branch, bool>>? predicate = null, CancellationToken cancellationToken = default)
            => Task.FromResult(predicate == null ? Policies.Count : Policies.AsQueryable().Count(predicate));

        public Task AddAsync(Branch entity, CancellationToken cancellationToken = default)
        {
            Policies.Add(entity);
            return Task.CompletedTask;
        }

        public Task AddRangeAsync(IEnumerable<Branch> entities, CancellationToken cancellationToken = default)
        {
            Policies.AddRange(entities);
            return Task.CompletedTask;
        }

        public void Update(Branch entity)
        {
            var idx = Policies.FindIndex(p => p.Id == entity.Id);
            if (idx >= 0) Policies[idx] = entity;
        }

        public void Delete(Branch entity) => entity.IsDeleted = true;

        public Task<(IReadOnlyList<Branch> Items, int TotalCount)> GetPagedListAsync(string? keyword, string? branchCode, string? status, IReadOnlyList<string>? branchCodes, IReadOnlyList<string>? branchNames, IReadOnlyList<string>? addresses, IReadOnlyList<string>? phones, int pageIndex, int pageSize, CancellationToken cancellationToken = default)
            => Task.FromResult(((IReadOnlyList<Branch>)Policies, Policies.Count));

        public Task<bool> ExistsByCodeAsync(string code, CancellationToken cancellationToken = default)
            => Task.FromResult(Policies.Any(b => b.BranchCode == code && !b.IsDeleted));

        public Task<int> CountActiveAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(Policies.Count(b => !b.IsDeleted));

        public Task<int> CountTotalAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(Policies.Count(b => !b.IsDeleted));

        public Task<MT_GRMS.Application.Branches.Dtos.BranchDetailDto?> GetBranchDetailAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult<MT_GRMS.Application.Branches.Dtos.BranchDetailDto?>(null);
    }

    private (PayslipService service, FakePayslipRepository payslipRepo, FakeEmployeeRepository empRepo, FakeScheduleRepository schedRepo, FakeAttendancePolicyRepository policyRepo, FakeTenantContext tenantContext, FakeUnitOfWork uow) CreateService()
    {
        var payslipRepo = new FakePayslipRepository();
        var empRepo = new FakeEmployeeRepository();
        var schedRepo = new FakeScheduleRepository();
        var policyRepo = new FakeAttendancePolicyRepository();
        var tenantContext = new FakeTenantContext();
        var uow = new FakeUnitOfWork();

        var cashbook = new Mock<ICashbookService>();
        cashbook.Setup(x => x.ResolveDisbursementAccountAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid branchId, string method, Guid? _, CancellationToken _) => new FinanceAccount
            {
                Id = Guid.NewGuid(), BranchId = branchId,
                AccountType = method.Contains("BANK") || method.Contains("TRANSFER") || method.Contains("VIETQR") ? FinanceAccountType.Bank : FinanceAccountType.Safe,
                AccountName = "Test account"
            });
        cashbook.Setup(x => x.DisburseCashAsync(It.IsAny<Guid>(), It.IsAny<FinanceAccountType>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid accountId, FinanceAccountType accountType, decimal amount, string sourceType, Guid? sourceId, string referenceCode, string description, CancellationToken _) =>
            {
                var entry = new CashbookEntryResponse(Guid.NewGuid(), $"PC-{payslipRepo.CashbookEntries.Count + 1}", accountId, accountType.ToString(), null, "Payment", amount, 0m, sourceType, sourceId, referenceCode, description, DateTime.UtcNow);
                payslipRepo.CashbookEntries.Add(entry);
                return entry;
            });
        cashbook.Setup(x => x.GetEntriesAsync(It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CashbookEntryType?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid? _, Guid? _, DateTime? _, DateTime? _, int _, int _, CashbookEntryType? _, string? sourceType, string? _, CancellationToken _) =>
                payslipRepo.CashbookEntries.Where(e => e.SourceType == sourceType).ToList());
        var service = new PayslipService(payslipRepo, empRepo, schedRepo, policyRepo, tenantContext, uow, cashbook.Object);
        return (service, payslipRepo, empRepo, schedRepo, policyRepo, tenantContext, uow);
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_MonthlySalary_CalculatesStandardWorkDaysAndSocialInsurance()
    {
        // Arrange
        var (service, payslipRepo, empRepo, schedRepo, policyRepo, tenantContext, uow) = CreateService();
        var branchId = Guid.NewGuid();

        var employee = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV0001",
            FullName = "Nguyen Van A",
            SalaryType = SalaryType.Monthly,
            BaseRate = 10_400_000m,
            HasLaborContract = true,
            Status = EmployeeStatus.Active
        };
        empRepo.Employees.Add(employee);

        var shift = new ShiftConfig
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            ShiftName = "Ca Hanh Chinh",
            ShiftCode = "HC",
            StartTime = new TimeSpan(8, 0, 0),
            EndTime = new TimeSpan(17, 0, 0),
            DurationHours = 8.0m
        };

        // Add 26 completed shifts in 2026-11 (weekdays), each 8.0 hours
        for (int day = 1; day <= 26; day++)
        {
            var date = new DateTime(2026, 11, day);
            var sched = new EmployeeSchedule
            {
                Id = Guid.NewGuid(),
                EmployeeId = employee.Id,
                BranchId = branchId,
                ShiftConfigId = shift.Id,
                WorkDate = date,
                Status = ScheduleStatus.Completed,
                ActualWorkHours = 8.0m
            };
            schedRepo.Schedules.Add(sched);
        }

        // Act
        var result = await service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));

        // Assert
        Assert.Single(result);
        var payslip = result[0];
        Assert.Equal("NV0001", payslip.EmployeeCode);
        Assert.Equal(26m, payslip.WorkedDays);
        Assert.Equal(10_400_000m, payslip.BaseSalaryEarned);
        // BHXH 10.5% for Monthly: 10,400,000 * 10.5% = 1,092,000
        Assert.Equal(1_092_000m, payslip.SocialInsurance);
        // Net salary = 10,400,000 - 1,092,000 = 9,308,000
        Assert.Equal(9_308_000m, payslip.NetSalary);
        Assert.Equal(PayslipStatus.Unpaid, payslip.Status);
        Assert.True(uow.SaveChangesCalled);
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_MonthlySalary_UsesAssignedShiftsAsStandardDays()
    {
        var (service, _, empRepo, schedRepo, _, _, _) = CreateService();
        var branchId = Guid.NewGuid();

        var employee = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV_STD",
            FullName = "Tran Van B",
            SalaryType = SalaryType.Monthly,
            BaseRate = 10_000_000m,
            HasLaborContract = false,
            Status = EmployeeStatus.Active
        };
        empRepo.Employees.Add(employee);

        // 20 ca được giao trong tháng: 18 ca Completed (8h), 2 ca Published (chưa làm)
        for (int day = 1; day <= 20; day++)
        {
            schedRepo.Schedules.Add(new EmployeeSchedule
            {
                Id = Guid.NewGuid(),
                EmployeeId = employee.Id,
                BranchId = branchId,
                WorkDate = new DateTime(2026, 11, day),
                DurationHours = 8.0m,
                Status = day <= 18 ? ScheduleStatus.Completed : ScheduleStatus.Published,
                ActualWorkHours = day <= 18 ? 8.0m : 0m
            });
        }

        var result = await service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));

        Assert.Single(result);
        var payslip = result[0];
        // Tháng 11/2026 có 30 ngày, 5 Chủ nhật => công chuẩn lịch = 25 ngày; assignedShiftCount = 20 => StandardDays = max(25, 20) = 25
        Assert.Equal(25m, payslip.StandardDays);
        Assert.Equal(18m, payslip.WorkedDays);
        // 18 / 25 * 10,000,000 = 7,200,000
        Assert.Equal(7_200_000m, payslip.BaseSalaryEarned);
    }

    [Theory]
    [InlineData(2026, 9, 26)]  // 30 ngày - 4 Chủ nhật = 26
    [InlineData(2026, 5, 26)]  // 31 ngày - 5 Chủ nhật = 26
    [InlineData(2026, 2, 24)]  // Tháng 2/2026: 28 ngày - 4 Chủ nhật = 24
    [InlineData(2026, 12, 27)] // 31 ngày - 4 Chủ nhật = 27
    public void CalculateCalendarStandardDays_MatchesActualMonthCalendar(int year, int month, int expectedDays)
    {
        Assert.Equal(expectedDays, PayslipService.CalculateCalendarStandardDays(year, month));
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_HourlySalary_NoInsurance_CalculatesHourlyWages()
    {
        // Arrange
        var (service, payslipRepo, empRepo, schedRepo, policyRepo, tenantContext, uow) = CreateService();
        var branchId = Guid.NewGuid();

        var employee = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV0002",
            FullName = "Tran Thi B",
            SalaryType = SalaryType.Hourly,
            BaseRate = 30_000m,
            Status = EmployeeStatus.Active
        };
        empRepo.Employees.Add(employee);

        var shift = new ShiftConfig
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            ShiftName = "Ca Part-time",
            ShiftCode = "PT",
            StartTime = new TimeSpan(18, 0, 0),
            EndTime = new TimeSpan(22, 0, 0),
            DurationHours = 4.0m
        };

        // 10 shifts of 4 hours = 40 hours
        for (int day = 1; day <= 10; day++)
        {
            schedRepo.Schedules.Add(new EmployeeSchedule
            {
                Id = Guid.NewGuid(),
                EmployeeId = employee.Id,
                BranchId = branchId,
                ShiftConfigId = shift.Id,
                WorkDate = new DateTime(2026, 11, day),
                Status = ScheduleStatus.Completed,
                ActualWorkHours = 4.0m
            });
        }

        // Act
        var result = await service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));

        // Assert
        Assert.Single(result);
        var payslip = result[0];
        Assert.Equal(40.0m, payslip.TotalWorkHours);
        Assert.Equal(1_200_000m, payslip.BaseSalaryEarned); // 40h * 30,000
        Assert.Equal(0m, payslip.SocialInsurance); // Part-time: 0 BHXH
        Assert.Equal(1_200_000m, payslip.NetSalary);
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_ApprovedOvertime_CalculatesWeekdayAndWeekendOt()
    {
        // Arrange
        var (service, payslipRepo, empRepo, schedRepo, policyRepo, tenantContext, uow) = CreateService();
        var branchId = Guid.NewGuid();

        var employee = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV0003",
            FullName = "Le Van C",
            SalaryType = SalaryType.Monthly,
            BaseRate = 10_400_000m, // Standard hourly rate = 10,400,000 / (26 * 8) = 50,000 VND
            Status = EmployeeStatus.Active
        };
        empRepo.Employees.Add(employee);

        // Schedule 1: Wednesday 2026-11-04 (Weekday) with 2h OT approved (120 minutes)
        var sched1 = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employee.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 4), // Wednesday
            Status = ScheduleStatus.Completed,
            ActualWorkHours = 8.0m,
            OvertimeMinutes = 120,
            ApprovalStatus = ScheduleApprovalStatus.Approved
        };
        schedRepo.Schedules.Add(sched1);

        // Schedule 2: Sunday 2026-11-08 (Weekend) with 2h OT approved (120 minutes)
        var sched2 = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employee.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 8), // Sunday
            Status = ScheduleStatus.Completed,
            ActualWorkHours = 8.0m,
            OvertimeMinutes = 120,
            ApprovalStatus = ScheduleApprovalStatus.Approved
        };
        schedRepo.Schedules.Add(sched2);

        // Act
        var result = await service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));

        // Assert
        Assert.Single(result);
        var payslip = result[0];
        Assert.Equal(4.0m, payslip.OtHours);
        // 2026-11 có standardDays = 25 => hourlyRate = 10,400,000 / (25 * 8) = 52,000
        // Weekday: 2h * 52,000 * 1.5 = 156,000
        // Sunday: 2h * 52,000 * 2.0 = 208,000
        // Total OT Pay = 364,000
        Assert.Equal(364_000m, payslip.OvertimePay);
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_AdvanceDebtDeduction_EnforcesZeroFloor()
    {
        // Arrange
        var (service, payslipRepo, empRepo, schedRepo, policyRepo, tenantContext, uow) = CreateService();
        var branchId = Guid.NewGuid();

        var employee = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV0004",
            FullName = "Pham Van D",
            SalaryType = SalaryType.Hourly,
            BaseRate = 20_000m,
            DebtAmount = 1_000_000m, // Advance debt of 1,000,000 VND
            Status = EmployeeStatus.Active
        };
        empRepo.Employees.Add(employee);

        // 1 shift of 4 hours -> BaseSalaryEarned = 4h * 20,000 = 80,000 VND
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employee.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 2),
            Status = ScheduleStatus.Completed,
            ActualWorkHours = 4.0m
        });

        // Act
        var result = await service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));

        // Assert
        Assert.Single(result);
        var payslip = result[0];
        Assert.Equal(80_000m, payslip.BaseSalaryEarned);
        // Advance deduction can only deduct up to available earnings (80,000)
        Assert.Equal(80_000m, payslip.AdvanceDeduction);
        Assert.Equal(0m, payslip.NetSalary); // Never negative
        Assert.Equal(920_000m, payslip.RemainingDebt);
    }

    [Fact]
    public async Task PayPayslip_UnpaidPayslip_MarksPaidAndGeneratesCashbookEntry()
    {
        // Arrange
        var (service, payslipRepo, empRepo, schedRepo, policyRepo, tenantContext, uow) = CreateService();
        var branchId = Guid.NewGuid();

        var payslip = new Payslip
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant_test_01",
            BranchId = branchId,
            EmployeeId = Guid.NewGuid(),
            PayslipCode = "PL-202611-0001",
            PeriodMonth = "2026-11",
            NetSalary = 5_000_000m,
            Status = PayslipStatus.Unpaid
        };
        payslipRepo.Payslips.Add(payslip);

        var payRequest = new PayPayslipRequest(
            PaymentMethod: "BANK_TRANSFER",
            Note: "Tra luong T11 qua VCB"
        );

        // Act
        var result = await service.PayPayslipAsync(payslip.Id, payRequest);

        // Assert
        Assert.Equal(PayslipStatus.Paid, result.Status);
        Assert.Equal("BANK_TRANSFER", result.PaymentMethod);
        Assert.NotNull(result.PaidAt);
        Assert.Equal(tenantContext.CurrentUserId.ToString(), result.PaidBy);

        // Cashbook check
        Assert.Single(payslipRepo.CashbookEntries);
        var tx = payslipRepo.CashbookEntries[0];
        Assert.Equal("Payment", tx.EntryType);
        Assert.Equal(5_000_000m, tx.Amount);
        Assert.Equal("SALARY", tx.SourceType);
        Assert.Equal(payslip.Id, tx.SourceId);
        Assert.StartsWith("PC-", tx.EntryCode);
        Assert.True(uow.SaveChangesCalled);
    }

    [Fact]
    public async Task PayPayslip_AlreadyPaid_ThrowsBusinessException()
    {
        // Arrange
        var (service, payslipRepo, empRepo, schedRepo, policyRepo, tenantContext, uow) = CreateService();

        var payslip = new Payslip
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant_test_01",
            EmployeeId = Guid.NewGuid(),
            PayslipCode = "PL-202611-0001",
            PeriodMonth = "2026-11",
            NetSalary = 5_000_000m,
            Status = PayslipStatus.Paid
        };
        payslipRepo.Payslips.Add(payslip);

        var payRequest = new PayPayslipRequest(PaymentMethod: "CASH");

        // Act & Assert
        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.PayPayslipAsync(payslip.Id, payRequest));
        Assert.Contains("đã được thanh toán", ex.Message);
    }

    [Fact]
    public async Task PayPayslip_UnpaidWithoutApproval_SucceedsAndLocksAllSchedulesInPeriod()
    {
        var (service, payslipRepo, _, schedRepo, _, _, _) = CreateService();
        var branchId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var payslip = new Payslip
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant_test_01",
            BranchId = branchId,
            EmployeeId = employeeId,
            PayslipCode = "PL-202611-0099",
            PeriodMonth = "2026-11",
            NetSalary = 5_000_000m,
            Status = PayslipStatus.Unpaid
        };
        payslipRepo.Payslips.Add(payslip);

        var s1 = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employeeId,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 5),
            Status = ScheduleStatus.Completed
        };
        var s2 = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employeeId,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 10),
            Status = ScheduleStatus.Cancelled
        };
        schedRepo.Schedules.Add(s1);
        schedRepo.Schedules.Add(s2);

        var result = await service.PayPayslipAsync(payslip.Id, new PayPayslipRequest("CASH"));

        Assert.Equal(PayslipStatus.Paid, result.Status);
        Assert.Equal(payslip.Id, s1.PayslipId);
        Assert.Equal(payslip.Id, s2.PayslipId);
    }

    [Fact]
    public async Task AdvanceSalary_UnfinalizedPayslip_IncreasesDebtAndUpdatesDeduction()
    {
        var (service, payslipRepo, empRepo, _, _, _, _) = CreateService();
        var employee = new Employee
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant_test_01",
            EmployeeCode = "NV010",
            FullName = "Nguyen Van Tam Ung",
            DebtAmount = 0m
        };
        empRepo.Employees.Add(employee);

        var payslip = new Payslip
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant_test_01",
            BranchId = Guid.NewGuid(),
            EmployeeId = employee.Id,
            Employee = employee,
            PayslipCode = "PL-202611-0110",
            PeriodMonth = "2026-11",
            TotalEarnings = 10_000_000m,
            SocialInsurance = 1_050_000m,
            TotalDeductions = 1_050_000m,
            NetSalary = 8_950_000m,
            Status = PayslipStatus.Unpaid
        };
        payslipRepo.Payslips.Add(payslip);

        var result = await service.AdvanceSalaryAsync(
            payslip.Id,
            new SalaryAdvanceRequest(Amount: 2_000_000m, PaymentMethod: "CASH", Note: "Tam ung giua thang"));

        Assert.Equal(2_000_000m, employee.DebtAmount);
        Assert.Equal(2_000_000m, result.AdvanceDeduction);
        Assert.Equal(3_050_000m, result.TotalDeductions);
        Assert.Equal(6_950_000m, result.NetSalary);
        Assert.Single(payslipRepo.CashbookEntries);
        Assert.Equal("SALARY_ADVANCE", payslipRepo.CashbookEntries[0].SourceType);
    }

    [Fact]
    public async Task AdvanceSalary_ExceedsEarnedSalary_ThrowsBusinessException()
    {
        var (service, payslipRepo, empRepo, _, _, _, _) = CreateService();

        var employee = new Employee
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant_test_01",
            BranchId = Guid.NewGuid(),
            EmployeeCode = "NV111",
            FullName = "Tran Thi B",
            Status = EmployeeStatus.Active,
            DebtAmount = 0m
        };
        empRepo.Employees.Add(employee);

        var payslip = new Payslip
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant_test_01",
            BranchId = employee.BranchId,
            EmployeeId = employee.Id,
            Employee = employee,
            PayslipCode = "PL-202611-0111",
            PeriodMonth = "2026-11",
            TotalEarnings = 5_000_000m,
            SocialInsurance = 500_000m,
            AdvanceDeduction = 1_000_000m,
            TotalDeductions = 1_500_000m,
            NetSalary = 3_500_000m,
            Status = PayslipStatus.Unpaid
        };
        payslipRepo.Payslips.Add(payslip);

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.AdvanceSalaryAsync(
                payslip.Id,
                new SalaryAdvanceRequest(Amount: 4_000_000m, PaymentMethod: "CASH")));

        Assert.Contains("không được vượt quá tiền lương đã làm được còn lại", ex.Message);
    }

    [Fact]
    public async Task DeletePayslip_PaidPayslip_ThrowsBusinessException()
    {
        // Arrange
        var (service, payslipRepo, empRepo, schedRepo, policyRepo, tenantContext, uow) = CreateService();

        var payslip = new Payslip
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant_test_01",
            EmployeeId = Guid.NewGuid(),
            PayslipCode = "PL-202611-0001",
            PeriodMonth = "2026-11",
            Status = PayslipStatus.Paid
        };
        payslipRepo.Payslips.Add(payslip);

        // Act & Assert
        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.DeletePayslipAsync(payslip.Id));
        Assert.Contains("Không được phép xóa phiếu lương đã ở trạng thái", ex.Message);
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_ShiftSalary_NoInsurance_CalculatesShiftPay()
    {
        // Arrange (REQ-PAY-01 Scenario 2: Part-time Shift)
        var (service, payslipRepo, empRepo, schedRepo, policyRepo, tenantContext, uow) = CreateService();
        var branchId = Guid.NewGuid();

        var employee = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV_SHIFT",
            FullName = "Nguyen Shift",
            SalaryType = SalaryType.Shift,
            BaseRate = 150_000m,
            Status = EmployeeStatus.Active
        };
        empRepo.Employees.Add(employee);

        var shift = new ShiftConfig
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            ShiftName = "Ca Toi",
            ShiftCode = "TOI",
            StartTime = new TimeSpan(18, 0, 0),
            EndTime = new TimeSpan(22, 0, 0),
            DurationHours = 4.0m
        };

        // 20 completed shifts
        for (int day = 1; day <= 20; day++)
        {
            schedRepo.Schedules.Add(new EmployeeSchedule
            {
                Id = Guid.NewGuid(),
                EmployeeId = employee.Id,
                BranchId = branchId,
                ShiftConfigId = shift.Id,
                WorkDate = new DateTime(2026, 11, day),
                Status = ScheduleStatus.Completed,
                ActualWorkHours = 4.0m
            });
        }

        // Act
        var result = await service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));

        // Assert
        Assert.Single(result);
        var payslip = result[0];
        Assert.Equal(20, payslip.TotalShifts);
        Assert.Equal(3_000_000m, payslip.BaseSalaryEarned); // 20 ca * 150,000 VND
        Assert.Equal(0m, payslip.SocialInsurance);
        Assert.Equal(3_000_000m, payslip.NetSalary);
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_ExistingPaidPayslip_PreservesAndDoesNotOverwrite()
    {
        // Arrange (REQ-PAY-03 Scenario 1: Chặn ghi đè phiếu Paid)
        var (service, payslipRepo, empRepo, schedRepo, policyRepo, tenantContext, uow) = CreateService();
        var branchId = Guid.NewGuid();

        var employee = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV_PAID",
            FullName = "Nguyen Paid",
            SalaryType = SalaryType.Monthly,
            BaseRate = 10_000_000m,
            Status = EmployeeStatus.Active
        };
        empRepo.Employees.Add(employee);

        var existingPaidPayslip = new Payslip
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant_test_01",
            BranchId = branchId,
            EmployeeId = employee.Id,
            Employee = employee,
            PayslipCode = "PL-202611-0001",
            PeriodMonth = "2026-11",
            NetSalary = 9_000_000m,
            Status = PayslipStatus.Paid
        };
        payslipRepo.Payslips.Add(existingPaidPayslip);

        // Act: Generate batch again for this month
        var result = await service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));

        // Assert: Existing paid payslip is preserved without mutation
        Assert.Single(result);
        var payslip = result[0];
        Assert.Equal(PayslipStatus.Paid, payslip.Status);
        Assert.Equal(9_000_000m, payslip.NetSalary);
        Assert.Equal("PL-202611-0001", payslip.PayslipCode);
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_OnlyGeneratesForEmployeesWithSchedulesInPeriod()
    {
        // Arrange
        var (service, payslipRepo, empRepo, schedRepo, policyRepo, tenantContext, uow) = CreateService();
        var branchId = Guid.NewGuid();

        var empWithSchedule = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV_HAS_SCHED",
            FullName = "Co Ca Lam",
            SalaryType = SalaryType.Monthly,
            BaseRate = 8_000_000m,
            Status = EmployeeStatus.Active
        };
        var empWithoutSchedule = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV_NO_SCHED",
            FullName = "Khong Co Ca",
            SalaryType = SalaryType.Monthly,
            BaseRate = 8_000_000m,
            Status = EmployeeStatus.Active
        };
        empRepo.Employees.Add(empWithSchedule);
        empRepo.Employees.Add(empWithoutSchedule);

        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = empWithSchedule.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 10),
            Status = ScheduleStatus.Completed,
            ActualWorkHours = 8.0m
        });

        // Act
        var result = await service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));

        // Assert: Chỉ tạo phiếu lương cho nhân viên có ca làm trong tháng
        Assert.Single(result);
        Assert.Equal(empWithSchedule.Id, result[0].EmployeeId);
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_ManualPaidLeaveAndUnpaidLeave_DoesNotDoubleCountPaidLeaveAndCountsUnpaidLeave()
    {
        var (service, payslipRepo, empRepo, schedRepo, policyRepo, tenantContext, uow) = CreateService();
        var branchId = Guid.NewGuid();

        var employee = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV_LEAVE",
            FullName = "Tran Nghi Phep",
            SalaryType = SalaryType.Shift,
            BaseRate = 200_000m,
            Status = EmployeeStatus.Active
        };
        empRepo.Employees.Add(employee);

        // 1 ca đi làm bình thường
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employee.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 1),
            DurationHours = 8.0m,
            ActualWorkHours = 8.0m,
            Status = ScheduleStatus.Completed,
            ApprovalType = "WORKING",
            ApprovalStatus = ScheduleApprovalStatus.Approved
        });

        // 1 ca nghỉ phép có lương chấm công tay (Status = Completed, ActualWorkHours = DurationHours, ApprovalType = PAID_LEAVE)
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employee.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 2),
            DurationHours = 8.0m,
            ActualWorkHours = 8.0m,
            IsLeave = true,
            IsPaidLeave = true,
            Status = ScheduleStatus.Completed,
            ApprovalType = "PAID_LEAVE",
            CheckInMethod = "MANUAL_PAID_LEAVE",
            ApprovalStatus = ScheduleApprovalStatus.Approved
        });

        // 1 ca nghỉ không lương chấm công tay (Status = Cancelled, ApprovalType = UNPAID_LEAVE)
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employee.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 3),
            DurationHours = 8.0m,
            ActualWorkHours = 0.0m,
            IsLeave = true,
            IsPaidLeave = false,
            Status = ScheduleStatus.Cancelled,
            ApprovalType = "UNPAID_LEAVE",
            CheckInMethod = "MANUAL_UNPAID_LEAVE",
            ApprovalStatus = ScheduleApprovalStatus.Approved
        });

        var result = await service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));

        Assert.Single(result);
        var payslip = result[0];
        Assert.Equal(1, payslip.TotalShifts);
        Assert.Equal(8.0m, payslip.TotalWorkHours);
        Assert.Equal(1m, payslip.PaidLeaveDays);
        Assert.Equal(1m, payslip.UnpaidLeaveDays);
        // 1 ca làm + 1 ca phép có lương = 2 * 200,000 = 400,000 (không bị nhân đôi thành 600,000)
        Assert.Equal(400_000m, payslip.BaseSalaryEarned);
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_WithConversionRules_AppliesPolicyWorkUnitsAndLocksSchedulesOnPay()
    {
        var (service, payslipRepo, empRepo, schedRepo, policyRepo, tenantContext, uow) = CreateService();
        var branchId = Guid.NewGuid();

        policyRepo.Policies.Add(new Branch
        {
            Id = branchId,
            StandardDayHours = 8.0m,
            IsConvertHoursToDays = true,
            ConversionRulesJson = "[{\"type\":\"range\",\"fromHours\":1,\"fromMinutes\":0,\"toHours\":4,\"toMinutes\":30,\"workUnits\":0.5},{\"type\":\"gte\",\"fromHours\":4,\"fromMinutes\":30,\"workUnits\":1.0}]"
        });

        var employee = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV_CONV",
            FullName = "Le Quy Doi",
            SalaryType = SalaryType.Monthly,
            BaseRate = 7_800_000m, // 300,000 VND / công (26 công)
            Status = EmployeeStatus.Active
        };
        empRepo.Employees.Add(employee);

        var s1 = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employee.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 5),
            DurationHours = 4.0m,
            ActualWorkHours = 3.5m, // 3.5h thuộc [1h..4h30) => 0.5 công
            Status = ScheduleStatus.Completed
        };
        var s2 = new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employee.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 6),
            DurationHours = 8.0m,
            ActualWorkHours = 6.0m, // 6.0h >= 4h30 => 1.0 công
            Status = ScheduleStatus.Completed
        };
        schedRepo.Schedules.Add(s1);
        schedRepo.Schedules.Add(s2);

        var generated = await service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));
        Assert.Single(generated);
        Assert.Equal(1.5m, generated[0].WorkedDays); // 0.5 + 1.0 = 1.5 công

        await service.PayPayslipAsync(generated[0].Id, new PayPayslipRequest("CASH", "Chi luong"));
        Assert.Equal(generated[0].Id, s1.PayslipId);
        Assert.Equal(generated[0].Id, s2.PayslipId);
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_WhenPolicyNotConfigured_UsesDefaultConversionRulesAndCapsDailyWorkWithOtAt12Hours()
    {
        var (service, payslipRepo, empRepo, schedRepo, policyRepo, tenantContext, uow) = CreateService();
        var branchId = Guid.NewGuid();

        var employee = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV_DEFAULT_POLICY",
            FullName = "Tran Mac Dinh",
            SalaryType = SalaryType.Monthly,
            BaseRate = 10_400_000m, // 26 * 8 = 208h => 50,000 VND/h
            Status = EmployeeStatus.Active
        };
        empRepo.Employees.Add(employee);

        // Ca 1 (Thứ 5 - 05/11/2026): Ca 4h => Mặc định 0.5 công
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employee.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 5),
            DurationHours = 4.0m,
            ActualWorkHours = 4.0m,
            Status = ScheduleStatus.Completed
        });

        // Ca 2 (Chủ nhật - 08/11/2026): Ca 8h + OT 360 phút (6h), nhưng giới hạn 12h/ngày nên OT chỉ tính tối đa 4h
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employee.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 8),
            DurationHours = 8.0m,
            ActualWorkHours = 8.0m,
            OvertimeMinutes = 360, // 6h raw, capped to 4h (8h + 4h = 12h)
            ApprovalStatus = ScheduleApprovalStatus.Approved,
            Status = ScheduleStatus.Completed
        });

        var generated = await service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));

        Assert.Single(generated);
        var payslip = generated[0];
        Assert.Equal(1.5m, payslip.WorkedDays); // 0.5 (ca 4h) + 1.0 (ca 8h)
        Assert.Equal(4.0m, payslip.OtHours); // Capped at 4h instead of 6h
        // 2026-11 có standardDays = 25 => hourlyRate = 10,400,000 / (25 * 8) = 52,000
        // OT Sunday (200% default): 4h * 52,000 * 2.0 = 416,000
        Assert.Equal(416_000m, payslip.OvertimePay);
    }

    [Fact]
    public async Task HourlyEmployee_WhenPayrollCalculated_UsesExactWorkHoursAndPaidLeaveDurationHours()
    {
        // Arrange
        var payslipRepo = new FakePayslipRepository();
        var empRepo = new FakeEmployeeRepository();
        var schedRepo = new FakeScheduleRepository();
        var policyRepo = new FakeAttendancePolicyRepository();
        var uow = new FakeUnitOfWork();
        var tenantContext = new FakeTenantContext();
        var service = new PayslipService(payslipRepo, empRepo, schedRepo, policyRepo, tenantContext, uow);

        var branchId = Guid.NewGuid();
        var hourlyEmp = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            TenantId = "tenant_test_01",
            FullName = "Nguyen Hourly",
            SalaryType = SalaryType.Hourly,
            BaseRate = 50_000m, // 50,000 đ/giờ
            Status = EmployeeStatus.Active
        };
        empRepo.Employees.Add(hourlyEmp);

        // Nhân viên làm thực tế 15.25 giờ (không làm tròn block 30p) + 1 ca nghỉ phép có lương 4 giờ
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = hourlyEmp.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 2),
            DurationHours = 8.0m,
            ActualWorkHours = 8.0m,
            Status = ScheduleStatus.Completed
        });
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = hourlyEmp.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 3),
            DurationHours = 7.25m,
            ActualWorkHours = 7.25m, // 8.0 + 7.25 = 15.25h
            Status = ScheduleStatus.Completed
        });
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = hourlyEmp.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 4),
            DurationHours = 4.0m, // Ca part-time 4h nghỉ phép có lương (không tính thành 8h)
            ActualWorkHours = 0m,
            Status = ScheduleStatus.OnLeave,
            IsLeave = true,
            IsPaidLeave = true,
            ApprovalType = "PAID_LEAVE",
            ApprovalStatus = ScheduleApprovalStatus.Approved
        });

        // Act
        var result = await service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));

        // Assert
        Assert.Single(result);
        var payslip = result[0];
        Assert.Equal(15.25m, payslip.TotalWorkHours);
        Assert.Equal(1m, payslip.PaidLeaveDays);
        // (15.25h làm thực tế + 4.0h ca nghỉ phép có lương) * 50,000 = 962,500 đ
        Assert.Equal(962_500m, payslip.BaseSalaryEarned);
        Assert.Equal(962_500m, payslip.NetSalary);
    }

    [Fact]
    public async Task ShiftEmployee_With4HourShiftAndApprovedOt_UsesShiftDurationForHourlyRate()
    {
        var (service, _, empRepo, schedRepo, _, _, _) = CreateService();
        var branchId = Guid.NewGuid();

        var shiftEmp = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV0097",
            FullName = "Tran Shift 4H",
            SalaryType = SalaryType.Shift,
            BaseRate = 200_000m, // 200,000 đ/ca (ca 4h => đơn giá giờ = 50,000 đ/h, không chia 8h)
            OtWeekday = "150%",
            Status = EmployeeStatus.Active
        };
        empRepo.Employees.Add(shiftEmp);

        // Thứ 2 (ngày thường), ca 4h, làm thêm 2h OT đã duyệt
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = shiftEmp.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 2),
            DurationHours = 4.0m,
            ActualWorkHours = 4.0m,
            OvertimeMinutes = 120,
            Status = ScheduleStatus.Completed,
            ApprovalStatus = ScheduleApprovalStatus.Approved
        });

        var result = await service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));

        Assert.Single(result);
        var payslip = result[0];
        Assert.Equal(200_000m, payslip.BaseSalaryEarned);
        Assert.Equal(2.0m, payslip.OtHours);
        // 2h * (200,000 / 4h) * 1.5 = 150,000 đ (nếu chia nhầm 8h sẽ chỉ ra 75,000 đ)
        Assert.Equal(150_000m, payslip.OvertimePay);
        Assert.Equal(350_000m, payslip.NetSalary);
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_ShiftEmployeeWithOvertimeShift_DoesNotDoubleCountBaseShift()
    {
        var context = CreateService();
        var branchId = Guid.NewGuid();

        var shiftEmp = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV_SHIFT_OT",
            FullName = "Nguyen Shift OT",
            SalaryType = SalaryType.Shift,
            BaseRate = 200_000m,
            OtWeekday = "150%",
            Status = EmployeeStatus.Active
        };
        context.empRepo.Employees.Add(shiftEmp);

        // 1 ca thường 8h
        context.schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = shiftEmp.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 2),
            DurationHours = 8.0m,
            ActualWorkHours = 8.0m,
            Status = ScheduleStatus.Completed
        });

        // 1 ca OVERTIME_SHIFT 4h ngày thường (ActualWorkHours = 0, OvertimeMinutes = 240)
        context.schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = shiftEmp.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 3),
            DurationHours = 4.0m,
            ActualWorkHours = 0m,
            OvertimeMinutes = 240,
            ApprovalType = "OVERTIME_SHIFT",
            ApprovalStatus = ScheduleApprovalStatus.Approved,
            Status = ScheduleStatus.Completed
        });

        var result = await context.service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));

        var payslip = Assert.Single(result);
        // Chỉ đếm 1 ca thường vào lương cơ bản, không đếm trùng ca OVERTIME_SHIFT
        Assert.Equal(1, payslip.TotalShifts);
        Assert.Equal(200_000m, payslip.BaseSalaryEarned);
        Assert.Equal(4.0m, payslip.OtHours);
        // 4h * (200,000 / 4h) * 1.5 = 300,000 đ
        Assert.Equal(300_000m, payslip.OvertimePay);
        Assert.Equal(500_000m, payslip.NetSalary);
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_MonthlyWithTwoShiftsPerDayAndOvertimeShift_CountsStandardDaysByDistinctRegularDates()
    {
        var context = CreateService();
        var branchId = Guid.NewGuid();

        var monthlyEmp = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV_MONTH_2SHIFTS",
            FullName = "Tran Monthly MultiShift",
            SalaryType = SalaryType.Monthly,
            BaseRate = 10_000_000m,
            Status = EmployeeStatus.Active
        };
        context.empRepo.Employees.Add(monthlyEmp);

        // Tháng 11/2026 có 25 ngày không phải Chủ nhật.
        // Phân 2 ca 4h mỗi ngày trên đúng 25 ngày thường (= 50 ca) + 1 ca OVERTIME_SHIFT Chủ nhật.
        int regularDaysAdded = 0;
        for (int day = 1; day <= 30; day++)
        {
            var workDate = new DateTime(2026, 11, day);
            if (workDate.DayOfWeek == DayOfWeek.Sunday)
            {
                continue;
            }

            regularDaysAdded++;
            context.schedRepo.Schedules.Add(new EmployeeSchedule
            {
                Id = Guid.NewGuid(),
                EmployeeId = monthlyEmp.Id,
                BranchId = branchId,
                WorkDate = workDate,
                DurationHours = 4.0m,
                ActualWorkHours = 4.0m,
                Status = ScheduleStatus.Completed
            });
            context.schedRepo.Schedules.Add(new EmployeeSchedule
            {
                Id = Guid.NewGuid(),
                EmployeeId = monthlyEmp.Id,
                BranchId = branchId,
                WorkDate = workDate,
                DurationHours = 4.0m,
                ActualWorkHours = 4.0m,
                Status = ScheduleStatus.Completed
            });
        }

        // Thêm 1 ca OVERTIME_SHIFT vào Chủ nhật 01/11/2026
        context.schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = monthlyEmp.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 1),
            DurationHours = 4.0m,
            ActualWorkHours = 0m,
            OvertimeMinutes = 240,
            ApprovalType = "OVERTIME_SHIFT",
            ApprovalStatus = ScheduleApprovalStatus.Approved,
            Status = ScheduleStatus.Completed
        });

        var result = await context.service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));

        var payslip = Assert.Single(result);
        Assert.Equal(25, regularDaysAdded);
        // StandardDays phải giữ nguyên 25 ngày (không bị đội thành 51 ca làm mất 50% lương tháng)
        Assert.Equal(25m, payslip.StandardDays);
        Assert.Equal(25m, payslip.WorkedDays);
        Assert.Equal(10_000_000m, payslip.BaseSalaryEarned);
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_MonthlyWithCustomInsuranceBase_CalculatesInsuranceFromConfiguredBase()
    {
        var (service, _, empRepo, schedRepo, _, _, _) = CreateService();
        var branchId = Guid.NewGuid();

        var employee = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV0098",
            FullName = "Monthly Contract Custom Insurance",
            SalaryType = SalaryType.Monthly,
            BaseRate = 10_400_000m,
            HasLaborContract = true,
            InsuranceBaseSalary = 5_000_000m,
            Status = EmployeeStatus.Active
        };
        empRepo.Employees.Add(employee);

        for (int day = 1; day <= 26; day++)
        {
            schedRepo.Schedules.Add(new EmployeeSchedule
            {
                Id = Guid.NewGuid(),
                EmployeeId = employee.Id,
                BranchId = branchId,
                WorkDate = new DateTime(2026, 11, day),
                Status = ScheduleStatus.Completed,
                ActualWorkHours = 8.0m
            });
        }

        var result = await service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));
        var payslip = Assert.Single(result);

        Assert.Equal(10_400_000m, payslip.BaseSalaryEarned);
        Assert.Equal(5_000_000m, payslip.InsuranceBaseSalary);
        Assert.Equal(525_000m, payslip.SocialInsurance); // 10.5% * 5,000,000
        Assert.Equal(400_000m, payslip.BhxhAmount);
        Assert.Equal(75_000m, payslip.BhytAmount);
        Assert.Equal(50_000m, payslip.BhtnAmount);
        Assert.Equal(9_875_000m, payslip.NetSalary);
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_MonthlyWithoutLaborContract_HasZeroSocialInsurance()
    {
        var (service, _, empRepo, schedRepo, _, _, _) = CreateService();
        var branchId = Guid.NewGuid();

        var employee = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV0099",
            FullName = "Monthly Without Contract",
            SalaryType = SalaryType.Monthly,
            BaseRate = 10_400_000m,
            HasLaborContract = false,
            Status = EmployeeStatus.Active
        };
        empRepo.Employees.Add(employee);

        for (int day = 1; day <= 26; day++)
        {
            schedRepo.Schedules.Add(new EmployeeSchedule
            {
                Id = Guid.NewGuid(),
                EmployeeId = employee.Id,
                BranchId = branchId,
                WorkDate = new DateTime(2026, 11, day),
                Status = ScheduleStatus.Completed,
                ActualWorkHours = 8.0m
            });
        }

        var result = await service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));
        var payslip = Assert.Single(result);

        Assert.Equal(10_400_000m, payslip.BaseSalaryEarned);
        Assert.Equal(0m, payslip.SocialInsurance);
        Assert.Equal(10_400_000m, payslip.NetSalary);
    }

    [Fact]
    public async Task GetPayslipsPaged_And_GetById_ShouldWork()
    {
        var (service, payslipRepo, _, _, _, _, _) = CreateService();
        var id = Guid.NewGuid();
        var payslip = new Payslip
        {
            Id = id,
            PayslipCode = "PL-001",
            EmployeeId = Guid.NewGuid(),
            PeriodMonth = "2026-11",
            Status = PayslipStatus.Unpaid,
            Employee = new Employee { FullName = "Test Emp", SalaryType = SalaryType.Monthly }
        };
        payslipRepo.Payslips.Add(payslip);

        // Paged
        var paged = await service.GetPayslipsPagedAsync(new PayslipQueryFilter { PeriodMonth = "2026-11" });
        Assert.Single(paged.Items);

        // Get by ID
        var detail = await service.GetPayslipByIdAsync(id);
        Assert.NotNull(detail);
        Assert.Equal("PL-001", detail.PayslipCode);

        // Get by ID Not found
        await Assert.ThrowsAsync<NotFoundException>(() => service.GetPayslipByIdAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task AdvanceSalaryAsync_Validation_And_Success()
    {
        var (service, payslipRepo, empRepo, _, _, _, _) = CreateService();
        var emp = new Employee { Id = Guid.NewGuid(), FullName = "Emp Advance", SalaryType = SalaryType.Monthly, DebtAmount = 0 };
        empRepo.Employees.Add(emp);

        var payslip = new Payslip
        {
            Id = Guid.NewGuid(),
            PayslipCode = "PL-ADV",
            EmployeeId = emp.Id,
            PeriodMonth = "2026-11",
            Status = PayslipStatus.Unpaid,
            TotalEarnings = 10_000_000m,
            SocialInsurance = 1_000_000m,
            AdvanceDeduction = 0,
            Employee = emp
        };
        payslipRepo.Payslips.Add(payslip);

        // Invalid amount
        await Assert.ThrowsAsync<BusinessException>(() =>
            service.AdvanceSalaryAsync(payslip.Id, new SalaryAdvanceRequest(0)));

        // Not found
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.AdvanceSalaryAsync(Guid.NewGuid(), new SalaryAdvanceRequest(500_000m)));

        // Exceeds max advanceable (max is 9M)
        await Assert.ThrowsAsync<BusinessException>(() =>
            service.AdvanceSalaryAsync(payslip.Id, new SalaryAdvanceRequest(10_000_000m)));

        // Valid advance
        var resp = await service.AdvanceSalaryAsync(payslip.Id, new SalaryAdvanceRequest(2_000_000m));
        Assert.NotNull(resp);
        Assert.Equal(2_000_000m, payslip.AdvanceDeduction);
        Assert.Equal(2_000_000m, emp.DebtAmount);

        // Already paid
        payslip.Status = PayslipStatus.Paid;
        await Assert.ThrowsAsync<BusinessException>(() =>
            service.AdvanceSalaryAsync(payslip.Id, new SalaryAdvanceRequest(500_000m)));
    }

    [Fact]
    public async Task PayPayslipAsync_ShouldWork()
    {
        var (service, payslipRepo, empRepo, _, _, _, _) = CreateService();
        var emp = new Employee { Id = Guid.NewGuid(), FullName = "Emp Pay", SalaryType = SalaryType.Monthly, DebtAmount = 1_000_000m };
        empRepo.Employees.Add(emp);

        var payslip = new Payslip
        {
            Id = Guid.NewGuid(),
            PayslipCode = "PL-PAY",
            EmployeeId = emp.Id,
            PeriodMonth = "2026-11",
            Status = PayslipStatus.Unpaid,
            NetSalary = 8_000_000m,
            AdvanceDeduction = 1_000_000m,
            Employee = emp
        };
        payslipRepo.Payslips.Add(payslip);

        // Valid pay
        var payReq = new PayPayslipRequest("CASH", "Thanh toan luong", null, DateTime.UtcNow);
        var resp = await service.PayPayslipAsync(payslip.Id, payReq);
        Assert.NotNull(resp);
        Assert.Equal(PayslipStatus.Paid, payslip.Status);
        Assert.Equal(0m, emp.DebtAmount); // Debt deducted

        // Already paid
        await Assert.ThrowsAsync<BusinessException>(() => service.PayPayslipAsync(payslip.Id, payReq));
    }

    [Fact]
    public async Task DeletePayslipAsync_Cases_ShouldWork()
    {
        var (service, payslipRepo, _, _, _, _, _) = CreateService();

        // Not found
        await Assert.ThrowsAsync<NotFoundException>(() => service.DeletePayslipAsync(Guid.NewGuid()));

        var paidPayslip = new Payslip { Id = Guid.NewGuid(), Status = PayslipStatus.Paid };
        payslipRepo.Payslips.Add(paidPayslip);
        await Assert.ThrowsAsync<BusinessException>(() => service.DeletePayslipAsync(paidPayslip.Id));

        var unpaidPayslip = new Payslip { Id = Guid.NewGuid(), Status = PayslipStatus.Unpaid };
        payslipRepo.Payslips.Add(unpaidPayslip);
        var deleted = await service.DeletePayslipAsync(unpaidPayslip.Id);
        Assert.True(deleted);
    }

    private (PayslipService service, FakePayslipRepository payslipRepo, FakeEmployeeRepository empRepo, Mock<ICashbookService> cashbookMock) CreateServiceWithCashbook()
    {
        var payslipRepo = new FakePayslipRepository();
        var empRepo = new FakeEmployeeRepository();
        var schedRepo = new FakeScheduleRepository();
        var policyRepo = new FakeAttendancePolicyRepository();
        var tenantContext = new FakeTenantContext();
        var uow = new FakeUnitOfWork();
        var cashbookMock = new Mock<ICashbookService>();

        var service = new PayslipService(
            payslipRepo,
            empRepo,
            schedRepo,
            policyRepo,
            tenantContext,
            uow,
            cashbookMock.Object);

        return (service, payslipRepo, empRepo, cashbookMock);
    }

    [Fact]
    public async Task PayPayslipAsync_WithCashbook_DisbursesAndRecordsCashbookEntry()
    {
        var (service, payslipRepo, empRepo, cashbookMock) = CreateServiceWithCashbook();
        var branchId = Guid.NewGuid();
        var emp = new Employee { Id = Guid.NewGuid(), BranchId = branchId, FullName = "Bank Emp", SalaryType = SalaryType.Monthly };
        empRepo.Employees.Add(emp);

        var bankAccount = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            AccountType = FinanceAccountType.Bank,
            AccountName = "Bank Test"
        };
        cashbookMock
            .Setup(c => c.ResolveDisbursementAccountAsync(branchId, "BANK", It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(bankAccount);

        cashbookMock
            .Setup(c => c.DisburseCashAsync(
                bankAccount.Id,
                FinanceAccountType.Bank,
                5_000_000m,
                "SALARY",
                It.IsAny<Guid?>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CashbookEntryResponse(
                Guid.NewGuid(),
                "PC-BANK-01",
                bankAccount.Id,
                "Bank",
                branchId,
                "Payment",
                5_000_000m,
                50_000_000m,
                "SALARY",
                null,
                "PL-BANK-01",
                "Chi lương",
                DateTime.UtcNow));

        var payslip = new Payslip
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            PayslipCode = "PL-BANK-01",
            EmployeeId = emp.Id,
            PeriodMonth = "2026-11",
            Status = PayslipStatus.Unpaid,
            NetSalary = 5_000_000m,
            Employee = emp
        };
        payslipRepo.Payslips.Add(payslip);

        // ACT: Pay with BANK
        var payReq = new PayPayslipRequest("BANK", "Chi lương chuyển khoản", bankAccount.Id, DateTime.UtcNow);
        var resp = await service.PayPayslipAsync(payslip.Id, payReq);

        // ASSERT
        Assert.NotNull(resp);
        Assert.Equal(PayslipStatus.Paid, resp.Status);
        cashbookMock.Verify(c => c.DisburseCashAsync(
            bankAccount.Id,
            FinanceAccountType.Bank,
            5_000_000m,
            "SALARY",
            payslip.Id,
            payslip.PayslipCode,
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("VIETQR", FinanceAccountType.Bank)]
    [InlineData("TRANSFER", FinanceAccountType.Bank)]
    [InlineData("QR", FinanceAccountType.Bank)]
    [InlineData("CASH", FinanceAccountType.Safe)]
    [InlineData("TIEN_MAT", FinanceAccountType.Safe)]
    public async Task PayPayslipAsync_InferPaymentSourceTypes_CorrectMapping(string paymentMethod, FinanceAccountType expectedAccountType)
    {
        var (service, payslipRepo, empRepo, cashbookMock) = CreateServiceWithCashbook();
        var branchId = Guid.NewGuid();
        var emp = new Employee { Id = Guid.NewGuid(), BranchId = branchId, FullName = $"Emp {paymentMethod}", SalaryType = SalaryType.Monthly };
        empRepo.Employees.Add(emp);

        var account = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            AccountType = expectedAccountType,
            AccountName = $"Account {paymentMethod}"
        };
        cashbookMock
            .Setup(c => c.ResolveDisbursementAccountAsync(branchId, paymentMethod, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(account);

        cashbookMock
            .Setup(c => c.DisburseCashAsync(
                account.Id,
                expectedAccountType,
                3_000_000m,
                "SALARY",
                It.IsAny<Guid?>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CashbookEntryResponse(
                Guid.NewGuid(), "PC-01", account.Id, "Acc", branchId, "Payment", 3_000_000m, 10_000_000m, "SALARY", null, "REF", "Desc", DateTime.UtcNow));

        var payslip = new Payslip
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            PayslipCode = $"PL-{paymentMethod}",
            EmployeeId = emp.Id,
            PeriodMonth = "2026-11",
            Status = PayslipStatus.Unpaid,
            NetSalary = 3_000_000m,
            Employee = emp
        };
        payslipRepo.Payslips.Add(payslip);

        var resp = await service.PayPayslipAsync(payslip.Id, new PayPayslipRequest(paymentMethod, "Thanh toan"));
        Assert.NotNull(resp);
        Assert.Equal(PayslipStatus.Paid, resp.Status);
    }

    [Fact]
    public async Task PayPayslipAsync_WhenAdvanceDebtExceedsDeduction_PreservesCarriedOverRemainingDebt()
    {
        var (service, payslipRepo, empRepo, _) = CreateServiceWithCashbook();
        var branchId = Guid.NewGuid();
        var emp = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            FullName = "Nguyen Van No",
            SalaryType = SalaryType.Monthly,
            DebtAmount = 5_000_000m
        };
        empRepo.Employees.Add(emp);

        var payslip = new Payslip
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            PayslipCode = "PL-DEBT-01",
            EmployeeId = emp.Id,
            PeriodMonth = "2026-12",
            Status = PayslipStatus.Unpaid,
            AdvanceDeduction = 3_000_000m,
            RemainingDebt = 2_000_000m,
            NetSalary = 0m,
            Employee = emp
        };
        payslipRepo.Payslips.Add(payslip);

        var resp = await service.PayPayslipAsync(payslip.Id, new PayPayslipRequest("CASH", "Chot luong tru no"));

        Assert.Equal(PayslipStatus.Paid, resp.Status);
        Assert.Equal(2_000_000m, emp.DebtAmount);
        Assert.Equal(2_000_000m, payslip.RemainingDebt);
        Assert.Equal(2_000_000m, resp.RemainingDebt);
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_InvalidPeriodMonth_ThrowsBusinessException()
    {
        var (service, _, _, _, _, _, _) = CreateService();
        await Assert.ThrowsAsync<BusinessException>(() =>
            service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("invalid-month", Guid.NewGuid())));
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_EmptyEmployees_ReturnsEmptyList()
    {
        var (service, _, _, _, _, _, _) = CreateService();
        var result = await service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", Guid.NewGuid()));
        Assert.Empty(result);
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_NoSchedulesInPeriod_ThrowsBusinessException()
    {
        var (service, _, empRepo, _, _, _, _) = CreateService();
        var branchId = Guid.NewGuid();
        empRepo.Employees.Add(new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV-NOSCHED",
            FullName = "No Schedule Employee",
            SalaryType = SalaryType.Monthly,
            BaseRate = 5000000m,
            Status = EmployeeStatus.Active
        });

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId)));
        Assert.Equal("NO_SCHEDULES_IN_PERIOD", ex.ErrorCode);
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_ExistingPayslip_UpdatesExistingPayslip()
    {
        var (service, payslipRepo, empRepo, schedRepo, _, _, _) = CreateService();
        var branchId = Guid.NewGuid();
        var emp = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV-UPDATE",
            FullName = "Update Payslip Employee",
            SalaryType = SalaryType.Monthly,
            BaseRate = 8000000m,
            Status = EmployeeStatus.Active
        };
        empRepo.Employees.Add(emp);

        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = emp.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 5),
            Status = ScheduleStatus.Completed,
            ActualWorkHours = 8.0m
        });

        // First run creates
        var first = await service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));
        Assert.Single(first);

        // Second run updates
        var second = await service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));
        Assert.Single(second);
    }

    [Fact]
    public async Task AdvanceSalaryAsync_ExceedsLimitOrNotFound_ThrowsExpected()
    {
        var (service, payslipRepo, empRepo, _, _, _, _) = CreateService();
        var branchId = Guid.NewGuid();

        // Payslip not found
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.AdvanceSalaryAsync(Guid.NewGuid(), new SalaryAdvanceRequest(1000000m, "Advance")));

        var emp = new Employee
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            EmployeeCode = "NV-ADV",
            FullName = "Advance Emp",
            SalaryType = SalaryType.Monthly,
            BaseRate = 5000000m,
            Status = EmployeeStatus.Active
        };
        empRepo.Employees.Add(emp);

        var payslip = new Payslip
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            PayslipCode = "PL-ADV",
            EmployeeId = emp.Id,
            PeriodMonth = "2026-11",
            Status = PayslipStatus.Unpaid,
            NetSalary = 0m,
            WorkedDays = 0m,
            Employee = emp
        };
        payslipRepo.Payslips.Add(payslip);

        // Advance with 0 earned salary throws BusinessException
        await Assert.ThrowsAsync<BusinessException>(() =>
            service.AdvanceSalaryAsync(payslip.Id, new SalaryAdvanceRequest(1000000m, "Advance")));
    }

    [Fact]
    public async Task PayPayslipAsync_NotFound_ThrowsNotFoundException()
    {
        var (service, _, _, _, _, _, _) = CreateService();
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.PayPayslipAsync(Guid.NewGuid(), new PayPayslipRequest("CASH", "Note")));
    }

    [Fact]
    public async Task AdvanceSalaryAsync_EmployeeNotFound_ThrowsNotFoundException()
    {
        var (service, payslipRepo, _, _, _, _, _) = CreateService();
        var payslip = new Payslip
        {
            Id = Guid.NewGuid(),
            BranchId = Guid.NewGuid(),
            PayslipCode = "PL-NO-EMP",
            EmployeeId = Guid.NewGuid(), // Not in empRepo
            PeriodMonth = "2026-11",
            Status = PayslipStatus.Unpaid,
            TotalEarnings = 10_000_000m,
            NetSalary = 10_000_000m
        };
        payslipRepo.Payslips.Add(payslip);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.AdvanceSalaryAsync(payslip.Id, new SalaryAdvanceRequest(1_000_000m, "Payment")));
    }

    [Fact]
    public async Task PayPayslipAsync_WhenDisbursementFails_ThrowsAndDoesNotMarkPaid()
    {
        var (service, payslipRepo, empRepo, cashbookMock) = CreateServiceWithCashbook();
        var branchId = Guid.NewGuid();
        var emp = new Employee { Id = Guid.NewGuid(), BranchId = branchId, FullName = "Pay Fail Emp", SalaryType = SalaryType.Monthly };
        empRepo.Employees.Add(emp);

        var payslip = new Payslip
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            PayslipCode = "PL-FAIL-01",
            EmployeeId = emp.Id,
            PeriodMonth = "2026-11",
            Status = PayslipStatus.Unpaid,
            NetSalary = 4_000_000m,
            Employee = emp
        };
        payslipRepo.Payslips.Add(payslip);

        cashbookMock
            .Setup(c => c.ResolveDisbursementAccountAsync(branchId, "VIETQR", It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Bank connection down"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.PayPayslipAsync(payslip.Id, new PayPayslipRequest("VIETQR", "Pay test")));

        Assert.Equal(PayslipStatus.Unpaid, payslip.Status);
    }

    [Fact]
    public async Task GenerateMonthlyPayrollAsync_AfterSoftDeletedPayslip_UsesNextMaxSequenceWithoutCollision()
    {
        var (service, payslipRepo, empRepo, schedRepo, _, _, _) = CreateService();
        var branchId = Guid.NewGuid();

        var empDeleted = new Employee { Id = Guid.NewGuid(), BranchId = branchId, FullName = "Deleted Emp", SalaryType = SalaryType.Monthly, BaseRate = 8_000_000m, Status = EmployeeStatus.Active };
        var empExisting = new Employee { Id = Guid.NewGuid(), BranchId = branchId, FullName = "Existing Emp", SalaryType = SalaryType.Monthly, BaseRate = 8_000_000m, Status = EmployeeStatus.Active };
        var empNew = new Employee { Id = Guid.NewGuid(), BranchId = branchId, FullName = "New Emp", SalaryType = SalaryType.Monthly, BaseRate = 8_000_000m, Status = EmployeeStatus.Active };
        empRepo.Employees.AddRange(new[] { empExisting, empNew });

        // PL-2611-0001 was soft-deleted, PL-2611-0002 is still active
        payslipRepo.Payslips.Add(new Payslip
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-01",
            BranchId = branchId,
            EmployeeId = empDeleted.Id,
            PayslipCode = "PL-2611-0001",
            PeriodMonth = "2026-11",
            Status = PayslipStatus.Unpaid,
            IsDeleted = true
        });
        payslipRepo.Payslips.Add(new Payslip
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-01",
            BranchId = branchId,
            EmployeeId = empExisting.Id,
            Employee = empExisting,
            PayslipCode = "PL-2611-0002",
            PeriodMonth = "2026-11",
            Status = PayslipStatus.Unpaid
        });

        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = empExisting.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc),
            PlannedStartTime = TimeSpan.FromHours(8),
            PlannedEndTime = TimeSpan.FromHours(16),
            ActualWorkHours = 8m,
            Status = ScheduleStatus.Completed
        });
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = empNew.Id,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 6, 0, 0, 0, DateTimeKind.Utc),
            PlannedStartTime = TimeSpan.FromHours(8),
            PlannedEndTime = TimeSpan.FromHours(16),
            ActualWorkHours = 8m,
            Status = ScheduleStatus.Completed
        });

        var result = await service.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchId));

        var newPayslip = result.Single(p => p.EmployeeId == empNew.Id);
        Assert.Matches(@"^PL-2611-[0-9A-F]{6}-0003$", newPayslip.PayslipCode);
        Assert.Equal(2, result.Select(p => p.PayslipCode).Distinct().Count());
    }

    [Fact]
    public async Task GenerateMonthlyPayrollAsync_DifferentTenantsSamePeriod_GenerateDistinctPayslipCodes()
    {
        var (serviceA, _, empRepoA, schedRepoA, _, tenantA, _) = CreateService();
        tenantA.CurrentTenantId = "0195c8e2-aaaa-7000-8000-000000007a3f";
        var branchA = Guid.NewGuid();
        var empA = new Employee { Id = Guid.NewGuid(), BranchId = branchA, FullName = "Tenant A Emp", SalaryType = SalaryType.Monthly, BaseRate = 8_000_000m, Status = EmployeeStatus.Active };
        empRepoA.Employees.Add(empA);
        schedRepoA.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = empA.Id,
            BranchId = branchA,
            WorkDate = new DateTime(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc),
            PlannedStartTime = TimeSpan.FromHours(8),
            PlannedEndTime = TimeSpan.FromHours(16),
            ActualWorkHours = 8m,
            Status = ScheduleStatus.Completed
        });

        var (serviceB, _, empRepoB, schedRepoB, _, tenantB, _) = CreateService();
        tenantB.CurrentTenantId = "0195c8e2-bbbb-7000-8000-000000009b12";
        var branchB = Guid.NewGuid();
        var empB = new Employee { Id = Guid.NewGuid(), BranchId = branchB, FullName = "Tenant B Emp", SalaryType = SalaryType.Monthly, BaseRate = 8_000_000m, Status = EmployeeStatus.Active };
        empRepoB.Employees.Add(empB);
        schedRepoB.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = empB.Id,
            BranchId = branchB,
            WorkDate = new DateTime(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc),
            PlannedStartTime = TimeSpan.FromHours(8),
            PlannedEndTime = TimeSpan.FromHours(16),
            ActualWorkHours = 8m,
            Status = ScheduleStatus.Completed
        });

        var resA = await serviceA.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchA));
        var resB = await serviceB.GenerateMonthlyPayrollAsync(new GeneratePayrollBatchRequest("2026-11", branchB));

        var codeA = Assert.Single(resA).PayslipCode;
        var codeB = Assert.Single(resB).PayslipCode;

        Assert.Matches(@"^PL-2611-[0-9A-F]{6}-0001$", codeA);
        Assert.Matches(@"^PL-2611-[0-9A-F]{6}-0001$", codeB);
        Assert.NotEqual(codeA, codeB);
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_WithAllowanceBonusPenaltyAndOtherMonthBonus_CalculatesTotalsAndFiltersByPeriodMonth()
    {
        // Arrange
        FakePayslipRepository payslipRepo = new FakePayslipRepository();
        FakeEmployeeRepository empRepo = new FakeEmployeeRepository();
        FakeScheduleRepository schedRepo = new FakeScheduleRepository();
        FakeAttendancePolicyRepository policyRepo = new FakeAttendancePolicyRepository();
        FakeTenantContext tenantContext = new FakeTenantContext();
        FakeUnitOfWork uow = new FakeUnitOfWork();
        PayslipService service = new PayslipService(payslipRepo, empRepo, schedRepo, policyRepo, tenantContext, uow);

        Guid branchId = Guid.NewGuid();
        Guid employeeId = Guid.NewGuid();
        Employee employee = new Employee
        {
            Id = employeeId,
            BranchId = branchId,
            EmployeeCode = "NV_BP01",
            FullName = "Nguyen Thuong Phat",
            SalaryType = SalaryType.Hourly,
            BaseRate = 50_000m,
            HasLaborContract = false,
            Status = EmployeeStatus.Active,
            AllowancesJson = EmployeeService.SerializeAllowancesJson(new List<EmployeeAllowanceDto>
            {
                new EmployeeAllowanceDto("Phu cap xang xe", 500_000m, Guid.NewGuid())
            })
        };
        empRepo.Employees.Add(employee);

        // 10 ca x 8h = 80h * 50,000 = 4,000,000; kèm thưởng 1,000,000 & phạt 300,000 trên ca làm việc
        for (int day = 1; day <= 10; day++)
        {
            schedRepo.Schedules.Add(new EmployeeSchedule
            {
                Id = Guid.NewGuid(),
                EmployeeId = employeeId,
                BranchId = branchId,
                WorkDate = new DateTime(2026, 11, day, 0, 0, 0, DateTimeKind.Utc),
                Status = ScheduleStatus.Completed,
                ActualWorkHours = 8.0m,
                BonusAmount = day == 1 ? 1_000_000m : 0m,
                PenaltyAmount = day == 2 ? 300_000m : 0m
            });
        }

        // Act
        IReadOnlyList<PayslipResponse> result = await service.GenerateMonthlyPayrollAsync(
            new GeneratePayrollBatchRequest("2026-11", branchId));

        // Assert
        PayslipResponse payslip = Assert.Single(result);
        Assert.Equal(4_000_000m, payslip.BaseSalaryEarned);
        Assert.Equal(500_000m, payslip.TotalAllowance);
        Assert.Equal(1_000_000m, payslip.TotalBonus);
        Assert.Equal(300_000m, payslip.TotalPenalty);
        // TotalEarnings = 4,000,000 + 0 + 500,000 + 1,000,000 = 5,500,000
        Assert.Equal(5_500_000m, payslip.TotalEarnings);
        // TotalDeductions = 0 (BHXH) + 300,000 (Penalty) + 0 (Advance) = 300,000
        Assert.Equal(300_000m, payslip.TotalDeductions);
        // NetSalary = 5,500,000 - 300,000 = 5,200,000
        Assert.Equal(5_200_000m, payslip.NetSalary);
        Assert.NotNull(payslip.AllowancesDetailJson);
        Assert.Contains("\"type\":\"Allowance\"", payslip.AllowancesDetailJson);
        Assert.Contains("\"type\":\"Bonus\"", payslip.AllowancesDetailJson);
        Assert.Contains("\"type\":\"Penalty\"", payslip.AllowancesDetailJson);
        Assert.DoesNotContain("Thuong KPI T10", payslip.AllowancesDetailJson);
    }

    [Fact]
    public async Task GenerateMonthlyPayroll_WithScheduleBonusAndPenalty_AggregatesIntoPayslipTotals()
    {
        // Arrange
        FakePayslipRepository payslipRepo = new FakePayslipRepository();
        FakeEmployeeRepository empRepo = new FakeEmployeeRepository();
        FakeScheduleRepository schedRepo = new FakeScheduleRepository();
        FakeAttendancePolicyRepository policyRepo = new FakeAttendancePolicyRepository();
        FakeTenantContext tenantContext = new FakeTenantContext();
        FakeUnitOfWork uow = new FakeUnitOfWork();
        PayslipService service = new PayslipService(payslipRepo, empRepo, schedRepo, policyRepo, tenantContext, uow);

        Guid branchId = Guid.NewGuid();
        Guid employeeId = Guid.NewGuid();
        Employee employee = new Employee
        {
            Id = employeeId,
            BranchId = branchId,
            EmployeeCode = "NV_SCH_BP",
            FullName = "Tran Thuong Phat Ca",
            SalaryType = SalaryType.Hourly,
            BaseRate = 50_000m,
            HasLaborContract = false,
            Status = EmployeeStatus.Active,
            AllowancesJson = EmployeeService.SerializeAllowancesJson(new List<EmployeeAllowanceDto>
            {
                new EmployeeAllowanceDto("Phu cap com trua", 200_000m, Guid.NewGuid())
            })
        };
        empRepo.Employees.Add(employee);

        // Ca 1 (05/11): 8h + AdjustmentsJson (Bonus 2x50,000 = 100,000; Penalty 1x30,000 = 30,000)
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employeeId,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc),
            Status = ScheduleStatus.Completed,
            ActualWorkHours = 8.0m,
            BonusAmount = 100_000m,
            PenaltyAmount = 30_000m,
            AdjustmentsJson = "[{\"type\":\"Bonus\",\"name\":\"Thuong ca dong khach\",\"count\":2,\"unitAmount\":50000,\"totalAmount\":100000},{\"type\":\"Penalty\",\"name\":\"Quen dong phuc\",\"count\":1,\"unitAmount\":30000,\"totalAmount\":30000}]"
        });

        // Ca 2 (06/11): 8h + fallback BonusAmount/PenaltyAmount khong co AdjustmentsJson
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employeeId,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 6, 0, 0, 0, DateTimeKind.Utc),
            Status = ScheduleStatus.Completed,
            ActualWorkHours = 8.0m,
            BonusAmount = 50_000m,
            PenaltyAmount = 20_000m,
            AdjustmentsJson = null
        });

        // Ca 3 (07/11): Cancelled -> phai bi bo qua
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employeeId,
            BranchId = branchId,
            WorkDate = new DateTime(2026, 11, 7, 0, 0, 0, DateTimeKind.Utc),
            Status = ScheduleStatus.Cancelled,
            ActualWorkHours = 0m,
            BonusAmount = 500_000m,
            PenaltyAmount = 100_000m
        });

        // Act
        IReadOnlyList<PayslipResponse> result = await service.GenerateMonthlyPayrollAsync(
            new GeneratePayrollBatchRequest("2026-11", branchId));

        // Assert
        PayslipResponse payslip = Assert.Single(result);
        // 16h * 50,000 = 800,000
        Assert.Equal(800_000m, payslip.BaseSalaryEarned);
        Assert.Equal(200_000m, payslip.TotalAllowance);
        Assert.Equal(150_000m, payslip.TotalBonus);
        Assert.Equal(50_000m, payslip.TotalPenalty);
        // TotalEarnings = 800,000 + 0 + 200,000 + 150,000 = 1,150,000
        Assert.Equal(1_150_000m, payslip.TotalEarnings);
        // TotalDeductions = 0 + 50,000 + 0 = 50,000
        Assert.Equal(50_000m, payslip.TotalDeductions);
        // NetSalary = 1,150,000 - 50,000 = 1,100,000
        Assert.Equal(1_100_000m, payslip.NetSalary);
        Assert.NotNull(payslip.AllowancesDetailJson);
        Assert.Contains("Thuong ca dong khach (05/11) x2", payslip.AllowancesDetailJson);
        Assert.Contains("Quen dong phuc (05/11)", payslip.AllowancesDetailJson);
        Assert.Contains("Th\\u01B0\\u1EDFng ca (06/11)", payslip.AllowancesDetailJson);
    }

    [Fact]
    public async Task GenerateMonthlyPayrollAsync_MonthlyEmployee_4hPaidLeaveShift_CountsAsHalfWorkday()
    {
        // Arrange: TC-PAY-02 — NV lương tháng 26 công chuẩn (8h/ngày), mỗi ngày 2 ca 4h:
        // 24 ngày đi làm đủ 2 ca 4h (24.0 công) + ngày 25 làm 1 ca 4h (0.5 công) và nghỉ có lương 1 ca 4h (0.5 công)
        // => WorkedDays = 24.5, PaidLeaveDays = 0.5, Tổng công tính lương = 25.0 (không bị đội lên 25.5)
        var fixture = CreateService();
        PayslipService service = fixture.service;
        FakeEmployeeRepository empRepo = fixture.empRepo;
        FakeScheduleRepository schedRepo = fixture.schedRepo;
        Guid branchId = Guid.NewGuid();
        Guid employeeId = Guid.NewGuid();

        empRepo.Employees.Add(new Employee
        {
            Id = employeeId,
            BranchId = branchId,
            EmployeeCode = "NV0202",
            FullName = "Nguyen Monthly 4H",
            SalaryType = SalaryType.Monthly,
            BaseRate = 13_500_000m, // 500,000 đ / ngày công (Tháng 12/2026 có 27 ngày công chuẩn)
            Status = EmployeeStatus.Active
        });

        for (int day = 1; day <= 24; day++)
        {
            DateTime workDate = new DateTime(2026, 12, day, 0, 0, 0, DateTimeKind.Utc);
            schedRepo.Schedules.Add(new EmployeeSchedule
            {
                Id = Guid.NewGuid(),
                EmployeeId = employeeId,
                BranchId = branchId,
                WorkDate = workDate,
                DurationHours = 4.0m,
                ActualWorkHours = 4.0m,
                Status = ScheduleStatus.Completed
            });
            schedRepo.Schedules.Add(new EmployeeSchedule
            {
                Id = Guid.NewGuid(),
                EmployeeId = employeeId,
                BranchId = branchId,
                WorkDate = workDate,
                DurationHours = 4.0m,
                ActualWorkHours = 4.0m,
                Status = ScheduleStatus.Completed
            });
        }

        // Ngày 25: 1 ca 4h đi làm + 1 ca 4h nghỉ có lương
        DateTime day25 = new DateTime(2026, 12, 25, 0, 0, 0, DateTimeKind.Utc);
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employeeId,
            BranchId = branchId,
            WorkDate = day25,
            DurationHours = 4.0m,
            ActualWorkHours = 4.0m,
            Status = ScheduleStatus.Completed
        });
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(),
            EmployeeId = employeeId,
            BranchId = branchId,
            WorkDate = day25,
            DurationHours = 4.0m,
            ActualWorkHours = 0m,
            IsLeave = true,
            IsPaidLeave = true,
            ApprovalType = "PAID_LEAVE",
            ApprovalStatus = ScheduleApprovalStatus.Approved,
            Status = ScheduleStatus.OnLeave
        });

        // Act
        IReadOnlyList<PayslipResponse> result = await service.GenerateMonthlyPayrollAsync(
            new GeneratePayrollBatchRequest("2026-12", branchId));

        // Assert
        PayslipResponse payslip = Assert.Single(result);
        Assert.Equal(27, payslip.StandardDays);
        Assert.Equal(24.5m, payslip.WorkedDays);
        Assert.Equal(0.5m, payslip.PaidLeaveDays);
        // (24.5 + 0.5) / 27 * 13,500,000 = 25 * 500,000 = 12,500,000 đ (KHÔNG phải 25.5 * 500,000 = 12,750,000 đ)
        Assert.Equal(12_500_000m, payslip.BaseSalaryEarned);
    }

    [Fact]
    public async Task GenerateMonthlyPayrollAsync_MonthlyEmployee_Two5hShiftsPerDay_MergesDailyHoursBeforePolicy()
    {
        // Arrange: Policy mặc định (>= 4h30 tính 1 công), mỗi ngày có 2 ca 5h:
        // - Ngày 1: Đi làm cả 2 ca 5h (10h) => worked = 1.0
        // - Ngày 2: Đi làm 1 ca 5h + nghỉ có lương 1 ca 5h (tổng 10h) => worked = 1.0, paidLeave = 0.0 (không đội thành 2.0)
        // - Ngày 3: Nghỉ có lương cả 2 ca 5h (10h) => worked = 0.0, paidLeave = 1.0 (không đội thành 2.0)
        // - Ngày 4: Nghỉ không lương cả 2 ca 5h (10h) => unpaidLeave = 1.0 (không đội thành 2.0)
        var fixture = CreateService();
        PayslipService service = fixture.service;
        FakeEmployeeRepository empRepo = fixture.empRepo;
        FakeScheduleRepository schedRepo = fixture.schedRepo;
        Guid branchId = Guid.NewGuid();
        Guid employeeId = Guid.NewGuid();

        empRepo.Employees.Add(new Employee
        {
            Id = employeeId,
            BranchId = branchId,
            EmployeeCode = "NV0505",
            FullName = "Nguyen Monthly 5H",
            SalaryType = SalaryType.Monthly,
            BaseRate = 13_500_000m, // 500,000 đ / ngày công (27 công chuẩn tháng 12/2026)
            Status = EmployeeStatus.Active
        });

        // Ngày 1: 2 ca 5h đi làm
        DateTime day1 = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(), EmployeeId = employeeId, BranchId = branchId, WorkDate = day1,
            DurationHours = 5.0m, ActualWorkHours = 5.0m, Status = ScheduleStatus.Completed
        });
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(), EmployeeId = employeeId, BranchId = branchId, WorkDate = day1,
            DurationHours = 5.0m, ActualWorkHours = 5.0m, Status = ScheduleStatus.Completed
        });

        // Ngày 2: 1 ca 5h đi làm + 1 ca 5h nghỉ có lương
        DateTime day2 = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(), EmployeeId = employeeId, BranchId = branchId, WorkDate = day2,
            DurationHours = 5.0m, ActualWorkHours = 5.0m, Status = ScheduleStatus.Completed
        });
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(), EmployeeId = employeeId, BranchId = branchId, WorkDate = day2,
            DurationHours = 5.0m, ActualWorkHours = 0m, IsLeave = true, IsPaidLeave = true,
            ApprovalType = "PAID_LEAVE", ApprovalStatus = ScheduleApprovalStatus.Approved, Status = ScheduleStatus.OnLeave
        });

        // Ngày 3: 2 ca 5h nghỉ có lương
        DateTime day3 = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(), EmployeeId = employeeId, BranchId = branchId, WorkDate = day3,
            DurationHours = 5.0m, ActualWorkHours = 0m, IsLeave = true, IsPaidLeave = true,
            ApprovalType = "PAID_LEAVE", ApprovalStatus = ScheduleApprovalStatus.Approved, Status = ScheduleStatus.OnLeave
        });
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(), EmployeeId = employeeId, BranchId = branchId, WorkDate = day3,
            DurationHours = 5.0m, ActualWorkHours = 0m, IsLeave = true, IsPaidLeave = true,
            ApprovalType = "PAID_LEAVE", ApprovalStatus = ScheduleApprovalStatus.Approved, Status = ScheduleStatus.OnLeave
        });

        // Ngày 4: 2 ca 5h nghỉ không lương
        DateTime day4 = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(), EmployeeId = employeeId, BranchId = branchId, WorkDate = day4,
            DurationHours = 5.0m, ActualWorkHours = 0m, IsLeave = true, IsPaidLeave = false,
            ApprovalType = "UNPAID_LEAVE", ApprovalStatus = ScheduleApprovalStatus.Approved, Status = ScheduleStatus.Cancelled
        });
        schedRepo.Schedules.Add(new EmployeeSchedule
        {
            Id = Guid.NewGuid(), EmployeeId = employeeId, BranchId = branchId, WorkDate = day4,
            DurationHours = 5.0m, ActualWorkHours = 0m, IsLeave = true, IsPaidLeave = false,
            ApprovalType = "UNPAID_LEAVE", ApprovalStatus = ScheduleApprovalStatus.Approved, Status = ScheduleStatus.Cancelled
        });

        // Act
        IReadOnlyList<PayslipResponse> result = await service.GenerateMonthlyPayrollAsync(
            new GeneratePayrollBatchRequest("2026-12", branchId));

        // Assert
        PayslipResponse payslip = Assert.Single(result);
        Assert.Equal(2.0m, payslip.WorkedDays);
        Assert.Equal(1.0m, payslip.PaidLeaveDays);
        Assert.Equal(1.0m, payslip.UnpaidLeaveDays);
        // (2.0 + 1.0) / 27 * 13,500,000 = 1,500,000 đ
        Assert.Equal(1_500_000m, payslip.BaseSalaryEarned);
    }
}
