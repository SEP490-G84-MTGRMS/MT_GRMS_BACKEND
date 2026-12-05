using MT_GRMS.Application.Branches;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.DTOs;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Application.HR.AttendancePolicies;
using MT_GRMS.Application.HR.Employees;
using MT_GRMS.Application.HR.Payslips;
using MT_GRMS.Application.HR.Schedules.Dtos;
using MT_GRMS.Application.HR.ShiftConfigs;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.HR.Schedules;

public class ScheduleService : IScheduleService
{
    private const decimal MaxDailyScheduleHours = 12m;
    private const int MaxDailyTotalMinutes = 720;
    private const decimal MaxFaceMatchDistance = 0.45m;
    private const int MaxShiftCodeLength = 30;
    private const int MaxResetReasonLength = 255;

    private static readonly DayOfWeek[] OrderedDaysOfWeek =
    {
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
        DayOfWeek.Sunday,
    };

    private readonly IScheduleRepository _scheduleRepository;
    private readonly IEmployeeRepository _employeeRepository;
    private readonly IShiftConfigRepository _shiftConfigRepository;
    private readonly IBranchRepository? _branchRepository;
    private readonly ICloudinaryService? _cloudinaryService;
    private readonly IPayslipRepository? _payslipRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext _tenantContext;
    private readonly INotificationService? _notificationService;

    public ScheduleService(
        IScheduleRepository scheduleRepository,
        IEmployeeRepository employeeRepository,
        IShiftConfigRepository shiftConfigRepository,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext,
        IBranchRepository? branchRepository = null,
        ICloudinaryService? cloudinaryService = null,
        IPayslipRepository? payslipRepository = null,
        INotificationService? notificationService = null)
    {
        _scheduleRepository = scheduleRepository;
        _employeeRepository = employeeRepository;
        _shiftConfigRepository = shiftConfigRepository;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
        _branchRepository = branchRepository;
        _cloudinaryService = cloudinaryService;
        _payslipRepository = payslipRepository;
        _notificationService = notificationService;
    }

    #region Phân ca & Tra cứu lịch làm việc

    public async Task<ScheduleResponse> CreateAsync(
        CreateScheduleItemRequest request,
        CancellationToken cancellationToken = default)
    {
        Employee? employee = await _employeeRepository.GetByIdAsync(request.EmployeeId, cancellationToken);
        if (employee == null)
        {
            throw new NotFoundException($"Nhân viên với ID {request.EmployeeId} không tồn tại.");
        }

        if (employee.Status != EmployeeStatus.Active)
        {
            throw new BusinessException(
                "EMPLOYEE_INACTIVE",
                $"Không thể phân ca cho nhân viên \"{employee.FullName}\" vì đã ngừng làm việc.");
        }

        EnsureWorkDateNotBeforeStartDate(employee, request.WorkDate);

        ShiftConfig? shiftConfig = null;
        if (request.ShiftConfigId.HasValue)
        {
            shiftConfig = await _shiftConfigRepository.GetByIdAsync(request.ShiftConfigId.Value, cancellationToken);
            if (shiftConfig == null)
            {
                throw new NotFoundException($"Cấu hình ca với ID {request.ShiftConfigId.Value} không tồn tại.");
            }
        }

        ResolveShiftInfo(
            request,
            shiftConfig,
            out string shiftCode,
            out string shiftName,
            out TimeSpan plannedStartTime,
            out TimeSpan plannedEndTime,
            out decimal durationHours,
            out bool isNextDay);
        DateTime workDate = request.WorkDate.Date;

        await EnsurePeriodNotLockedByPaidPayslipAsync(request.EmployeeId, workDate, employee.FullName, cancellationToken);

        DateTime startDateTime = GetStartDateTime(workDate, plannedStartTime);
        DateTime endDateTime = GetEndDateTime(workDate, plannedStartTime, plannedEndTime, isNextDay);

        // Kiểm tra xung đột với các ca hiện có trong DB
        IReadOnlyList<EmployeeSchedule> existingSchedules = await _scheduleRepository.GetActiveSchedulesForEmployeesAsync(
            new[] { request.EmployeeId },
            workDate.AddDays(-1),
            workDate.AddDays(1),
            cancellationToken);

        CheckConflict(
            employee,
            request.ShiftConfigId,
            shiftName,
            startDateTime,
            endDateTime,
            durationHours,
            workDate,
            existingSchedules);

        var schedule = new EmployeeSchedule
        {
            TenantId = _tenantContext.CurrentTenantId,
            EmployeeId = request.EmployeeId,
            BranchId = request.BranchId,
            ShiftConfigId = request.ShiftConfigId,
            WorkDate = workDate,
            ShiftCode = shiftCode,
            ShiftName = shiftName,
            PlannedStartTime = plannedStartTime,
            PlannedEndTime = plannedEndTime,
            DurationHours = durationHours,
            IsCheckInNextDay = isNextDay,
            Status = ScheduleStatus.Draft
        };

        await _scheduleRepository.AddAsync(schedule, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        schedule.Employee = employee;
        return MapToResponse(schedule);
    }

    public async Task<IReadOnlyList<ScheduleResponse>> BatchCreateAsync(
        BatchCreateScheduleRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Schedules == null || request.Schedules.Count == 0)
        {
            return Array.Empty<ScheduleResponse>();
        }

        DateTime minDate = request.Schedules.Min(s => s.WorkDate).Date;
        List<CreateScheduleItemRequest> schedulesToProcess = request.Schedules.ToList();

        // Xử lý kiểm tra ngày kết thúc
        if (request.HasEndDate == true && request.EndDate.HasValue)
        {
            DateTime endDate = request.EndDate.Value.Date;
            if (endDate < minDate)
            {
                throw new BusinessException("INVALID_DATE_RANGE", "Ngày kết thúc không được nhỏ hơn ngày bắt đầu.");
            }

            // Ngừng tạo lịch sau thời gian này (ngày = input)
            schedulesToProcess = schedulesToProcess
                .Where(s => s.WorkDate.Date <= endDate)
                .ToList();

            if (schedulesToProcess.Count == 0)
            {
                return Array.Empty<ScheduleResponse>();
            }
        }

        List<Guid> employeeIds = schedulesToProcess
            .Select(s => s.EmployeeId)
            .Distinct()
            .ToList();

        var employees = new Dictionary<Guid, Employee>();
        foreach (Guid empId in employeeIds)
        {
            Employee? emp = await _employeeRepository.GetByIdAsync(empId, cancellationToken);
            if (emp == null)
            {
                throw new NotFoundException($"Nhân viên với ID {empId} không tồn tại.");
            }

            if (emp.Status != EmployeeStatus.Active)
            {
                throw new BusinessException(
                    "EMPLOYEE_INACTIVE",
                    $"Không thể phân ca cho nhân viên \"{emp.FullName}\" vì đã ngừng làm việc.");
            }

            employees[empId] = emp;
        }

        List<Guid> shiftConfigIds = schedulesToProcess
            .Where(s => s.ShiftConfigId.HasValue)
            .Select(s => s.ShiftConfigId!.Value)
            .Distinct()
            .ToList();

        var shiftConfigs = new Dictionary<Guid, ShiftConfig>();
        foreach (Guid shiftConfigId in shiftConfigIds)
        {
            ShiftConfig? config = await _shiftConfigRepository.GetByIdAsync(shiftConfigId, cancellationToken);
            if (config == null)
            {
                throw new NotFoundException($"Cấu hình ca với ID {shiftConfigId} không tồn tại.");
            }

            shiftConfigs[shiftConfigId] = config;
        }

        DateTime effectiveMinDate = schedulesToProcess.Min(s => s.WorkDate).Date;
        DateTime effectiveMaxDate = schedulesToProcess.Max(s => s.WorkDate).Date;

        IReadOnlyList<EmployeeSchedule> activeDbSchedules = await _scheduleRepository.GetActiveSchedulesForEmployeesAsync(
            employeeIds,
            effectiveMinDate.AddDays(-1),
            effectiveMaxDate.AddDays(1),
            cancellationToken);
        List<EmployeeSchedule> existingSchedules = activeDbSchedules.ToList();

        var newSchedules = new List<EmployeeSchedule>();
        var paidPeriodLockCache = new Dictionary<string, bool>();

        foreach (CreateScheduleItemRequest item in schedulesToProcess)
        {
            Employee employee = employees[item.EmployeeId];
            EnsureWorkDateNotBeforeStartDate(employee, item.WorkDate);

            ShiftConfig? shiftConfig = null;
            if (item.ShiftConfigId.HasValue)
            {
                shiftConfig = shiftConfigs[item.ShiftConfigId.Value];
            }

            ResolveShiftInfo(
                item,
                shiftConfig,
                out string shiftCode,
                out string shiftName,
                out TimeSpan plannedStartTime,
                out TimeSpan plannedEndTime,
                out decimal durationHours,
                out bool isNextDay);
            DateTime workDate = item.WorkDate.Date;

            await EnsurePeriodNotLockedByPaidPayslipAsync(
                item.EmployeeId,
                workDate,
                employee.FullName,
                cancellationToken,
                paidPeriodLockCache);

            DateTime startDateTime = GetStartDateTime(workDate, plannedStartTime);
            DateTime endDateTime = GetEndDateTime(workDate, plannedStartTime, plannedEndTime, isNextDay);

            // 1. Kiểm tra xung đột với nội bộ danh sách batch gửi lên (không trùng ca, không chồng lấn giờ, tổng giờ <= 12h/ngày)
            DateTime windowFrom = workDate.AddDays(-1);
            DateTime windowTo = workDate.AddDays(1);
            decimal intraBatchSameDayHours = 0m;

            foreach (EmployeeSchedule createdSchedule in newSchedules)
            {
                if (createdSchedule.EmployeeId != item.EmployeeId)
                {
                    continue;
                }

                if (createdSchedule.WorkDate == workDate)
                {
                    bool isSameShiftConfig = item.ShiftConfigId.HasValue && createdSchedule.ShiftConfigId == item.ShiftConfigId;
                    bool isSameShiftName = string.Equals(
                        createdSchedule.ShiftName.Trim(),
                        shiftName.Trim(),
                        StringComparison.OrdinalIgnoreCase);

                    if (isSameShiftConfig || isSameShiftName)
                    {
                        throw new BusinessException(
                            "SCHEDULE_DUPLICATE_SHIFT",
                            $"Nhân viên {employee.FullName} ({employee.EmployeeCode}) đã được phân ca [{shiftName}] vào ngày {workDate:dd/MM/yyyy}, không thể thêm trùng cùng một ca.");
                    }

                    intraBatchSameDayHours += createdSchedule.DurationHours;
                }

                if (createdSchedule.WorkDate >= windowFrom && createdSchedule.WorkDate <= windowTo)
                {
                    DateTime createdStart = GetStartDateTime(createdSchedule.WorkDate, createdSchedule.PlannedStartTime);
                    DateTime createdEnd = GetEndDateTime(
                        createdSchedule.WorkDate,
                        createdSchedule.PlannedStartTime,
                        createdSchedule.PlannedEndTime,
                        createdSchedule.IsCheckInNextDay);

                    TimeSpan overlap = CalculateOverlap(startDateTime, endDateTime, createdStart, createdEnd);
                    if (overlap > TimeSpan.Zero)
                    {
                        throw new BusinessException(
                            "SCHEDULE_TIME_OVERLAP",
                            $"Nhân viên {employee.FullName} ({employee.EmployeeCode}) bị trùng khung giờ làm việc vào ngày {workDate:dd/MM/yyyy} giữa ca [{shiftName} {plannedStartTime:hh\\:mm}-{plannedEndTime:hh\\:mm}] và ca [{createdSchedule.ShiftName} {createdStart:HH:mm}-{createdEnd:HH:mm}].");
                    }
                }
            }

            // 2. Kiểm tra xung đột với dữ liệu hiện có trong CSDL
            List<EmployeeSchedule> employeeDbSchedules = existingSchedules
                .Where(s => s.EmployeeId == item.EmployeeId)
                .ToList();

            CheckConflict(
                employee,
                item.ShiftConfigId,
                shiftName,
                startDateTime,
                endDateTime,
                durationHours,
                workDate,
                employeeDbSchedules,
                intraBatchSameDayHours);

            Guid targetBranchId = item.BranchId != Guid.Empty ? item.BranchId : request.BranchId;
            var schedule = new EmployeeSchedule
            {
                TenantId = _tenantContext.CurrentTenantId,
                EmployeeId = item.EmployeeId,
                BranchId = targetBranchId,
                ShiftConfigId = item.ShiftConfigId,
                WorkDate = workDate,
                ShiftCode = shiftCode,
                ShiftName = shiftName,
                PlannedStartTime = plannedStartTime,
                PlannedEndTime = plannedEndTime,
                DurationHours = durationHours,
                IsCheckInNextDay = isNextDay,
                Status = ScheduleStatus.Draft,
                Employee = employee
            };

            newSchedules.Add(schedule);
        }

        await _scheduleRepository.AddRangeAsync(newSchedules, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToResponseList(newSchedules);
    }

    public async Task<IReadOnlyList<ScheduleResponse>> CreateRecurringAsync(
        CreateRecurringScheduleRequest request,
        CancellationToken cancellationToken = default)
    {
        DateTime startDate = request.StartDate.Date;

        if (!request.EndDate.HasValue)
        {
            throw new BusinessException("END_DATE_REQUIRED", "Ngày kết thúc là bắt buộc khi đặt lịch lặp lại.");
        }

        DateTime targetEndDate = request.EndDate.Value.Date;
        if (targetEndDate < startDate)
        {
            throw new BusinessException("INVALID_DATE_RANGE", "Ngày kết thúc không được nhỏ hơn ngày bắt đầu.");
        }

        HashSet<DayOfWeek> repeatDays = ParseDaysOfWeek(request.RepeatDays);
        if (repeatDays.Count == 0)
        {
            repeatDays.Add(startDate.DayOfWeek);
        }

        var allEmployeeIds = new List<Guid> { request.EmployeeId };
        if (request.AdditionalEmployeeIds != null && request.AdditionalEmployeeIds.Count > 0)
        {
            List<Guid> extraEmployeeIds = request.AdditionalEmployeeIds
                .Where(id => id != request.EmployeeId)
                .Distinct()
                .ToList();
            allEmployeeIds.AddRange(extraEmployeeIds);
        }

        var scheduleItems = new List<CreateScheduleItemRequest>();
        for (DateTime date = startDate; date <= targetEndDate; date = date.AddDays(1))
        {
            if (!repeatDays.Contains(date.DayOfWeek))
            {
                continue;
            }

            foreach (Guid empId in allEmployeeIds)
            {
                scheduleItems.Add(new CreateScheduleItemRequest(
                    empId,
                    request.BranchId,
                    date,
                    request.ShiftConfigId,
                    request.ShiftCode,
                    request.ShiftName,
                    request.PlannedStartTime,
                    request.PlannedEndTime,
                    request.DurationHours,
                    request.IsCheckInNextDay));
            }
        }

        if (scheduleItems.Count == 0)
        {
            return Array.Empty<ScheduleResponse>();
        }

        var batchRequest = new BatchCreateScheduleRequest(
            request.BranchId,
            scheduleItems,
            true,
            targetEndDate);

        return await BatchCreateAsync(batchRequest, cancellationToken);
    }

    public async Task<RecurringSeriesResponse> GetRecurringSeriesAsync(
        Guid employeeId,
        Guid? shiftConfigId,
        string? shiftName,
        DateTime? fromDate,
        DateTime? toDate,
        CancellationToken cancellationToken = default)
    {
        Employee? employee = await _employeeRepository.GetByIdAsync(employeeId, cancellationToken);
        if (employee == null)
        {
            throw new NotFoundException($"Nhân viên với ID {employeeId} không tồn tại.");
        }

        DateTime start = (fromDate ?? DateTime.UtcNow.AddHours(7)).Date;
        DateTime end = (toDate ?? start.AddDays(90)).Date;
        if (end < start)
        {
            DateTime temp = start;
            start = end;
            end = temp;
        }

        IReadOnlyList<EmployeeSchedule> schedules = await _scheduleRepository.GetByEmployeeAndDateRangeAsync(
            employeeId,
            start,
            end,
            cancellationToken);

        string? trimmedShiftName = shiftName?.Trim();
        var filteredSchedules = new List<EmployeeSchedule>();
        foreach (EmployeeSchedule schedule in schedules)
        {
            if (schedule.IsDeleted || schedule.Status == ScheduleStatus.Cancelled)
            {
                continue;
            }

            if (MatchesSeriesFilter(schedule, shiftConfigId, trimmedShiftName))
            {
                filteredSchedules.Add(schedule);
            }
        }

        List<EmployeeSchedule> matching = filteredSchedules
            .OrderBy(s => s.WorkDate)
            .ThenBy(s => s.PlannedStartTime)
            .ToList();

        HashSet<DayOfWeek> activeDaysSet = matching
            .Select(m => m.WorkDate.DayOfWeek)
            .ToHashSet();

        var repeatDays = new List<string>();
        foreach (DayOfWeek day in OrderedDaysOfWeek)
        {
            if (activeDaysSet.Contains(day))
            {
                repeatDays.Add(GetVietnameseDayLabel(day));
            }
        }

        EmployeeSchedule? first = matching.FirstOrDefault();
        EmployeeSchedule? last = matching.LastOrDefault();
        int distinctDateCount = matching
            .Select(m => m.WorkDate.Date)
            .Distinct()
            .Count();

        return new RecurringSeriesResponse(
            EmployeeId: employee.Id,
            BranchId: first?.BranchId ?? employee.BranchId,
            ShiftConfigId: first?.ShiftConfigId ?? shiftConfigId,
            ShiftName: first?.ShiftName ?? trimmedShiftName ?? string.Empty,
            PlannedStartTime: first?.PlannedStartTime ?? TimeSpan.Zero,
            PlannedEndTime: first?.PlannedEndTime ?? TimeSpan.Zero,
            IsRepeating: distinctDateCount > 1,
            RepeatDays: repeatDays,
            StartDate: first?.WorkDate.Date,
            EndDate: last?.WorkDate.Date,
            Schedules: MapToResponseList(matching));
    }

    public async Task<SyncRecurringScheduleResponse> SyncRecurringAsync(
        SyncRecurringScheduleRequest request,
        CancellationToken cancellationToken = default)
    {
        Employee? employee = await _employeeRepository.GetByIdAsync(request.EmployeeId, cancellationToken);
        if (employee == null)
        {
            throw new NotFoundException($"Nhân viên với ID {request.EmployeeId} không tồn tại.");
        }

        if (employee.Status != EmployeeStatus.Active)
        {
            throw new BusinessException(
                "EMPLOYEE_INACTIVE",
                $"Không thể phân ca cho nhân viên \"{employee.FullName}\" vì đã ngừng làm việc.");
        }

        DateTime startDate = request.StartDate.Date;
        DateTime targetEndDate;
        if (request.HasEndDate && request.EndDate.HasValue)
        {
            targetEndDate = request.EndDate.Value.Date;
            if (targetEndDate < startDate)
            {
                throw new BusinessException("INVALID_DATE_RANGE", "Ngày kết thúc không được nhỏ hơn ngày bắt đầu.");
            }
        }
        else
        {
            var currentMonth = new DateTime(startDate.Year, startDate.Month, 1);
            DateTime nextMonth = currentMonth.AddMonths(1);
            int daysInNextMonth = DateTime.DaysInMonth(nextMonth.Year, nextMonth.Month);
            targetEndDate = new DateTime(nextMonth.Year, nextMonth.Month, daysInNextMonth);
        }

        HashSet<DayOfWeek> repeatDays = ParseDaysOfWeek(request.RepeatDays);
        if (repeatDays.Count == 0)
        {
            repeatDays.Add(startDate.DayOfWeek);
        }

        ShiftConfig? shiftConfig = null;
        if (request.ShiftConfigId.HasValue && request.ShiftConfigId.Value != Guid.Empty)
        {
            shiftConfig = await _shiftConfigRepository.GetByIdAsync(request.ShiftConfigId.Value, cancellationToken);
            if (shiftConfig == null)
            {
                throw new NotFoundException($"Cấu hình ca với ID {request.ShiftConfigId.Value} không tồn tại.");
            }
        }

        var sampleItem = new CreateScheduleItemRequest(
            request.EmployeeId,
            request.BranchId,
            startDate,
            request.ShiftConfigId,
            request.ShiftCode,
            request.ShiftName,
            request.PlannedStartTime,
            request.PlannedEndTime,
            request.DurationHours,
            request.IsCheckInNextDay);
        ResolveShiftInfo(
            sampleItem,
            shiftConfig,
            out string shiftCode,
            out string shiftName,
            out TimeSpan plannedStartTime,
            out TimeSpan plannedEndTime,
            out decimal durationHours,
            out bool isNextDay);

        IReadOnlyList<EmployeeSchedule> loadedSchedules = await _scheduleRepository.GetActiveSchedulesForEmployeesAsync(
            new[] { request.EmployeeId },
            startDate.AddDays(-1),
            targetEndDate.AddDays(1),
            cancellationToken);
        List<EmployeeSchedule> allActiveSchedules = loadedSchedules.ToList();

        Guid? matchShiftConfigId = request.OriginalShiftConfigId ?? request.ShiftConfigId;
        string matchShiftName = (request.OriginalShiftName ?? shiftName).Trim();

        List<EmployeeSchedule> seriesSchedules = allActiveSchedules
            .Where(s => s.WorkDate.Date >= startDate
                && s.WorkDate.Date <= targetEndDate
                && IsInRecurringSeries(s, request.SourceScheduleId, matchShiftConfigId, matchShiftName))
            .OrderBy(s => s.WorkDate)
            .ToList();

        int updatedCount = 0;
        int createdCount = 0;
        int deletedCount = 0;
        int skippedCount = 0;
        DateTime vnNow = DateTime.UtcNow.AddHours(7);

        var resultSchedules = new List<EmployeeSchedule>();
        var coveredDates = new HashSet<DateTime>();

        foreach (EmployeeSchedule existing in seriesSchedules)
        {
            bool isProtected = await IsScheduleProtectedAsync(existing, cancellationToken);
            if (isProtected)
            {
                skippedCount++;
                coveredDates.Add(existing.WorkDate.Date);
                resultSchedules.Add(existing);
                continue;
            }

            EmployeeSchedule? tracked = await _scheduleRepository.GetByIdAsync(existing.Id, cancellationToken);
            if (tracked == null)
            {
                continue;
            }

            if (!repeatDays.Contains(existing.WorkDate.DayOfWeek))
            {
                tracked.IsDeleted = true;
                tracked.Status = ScheduleStatus.Cancelled;
                tracked.UpdatedAt = vnNow;
                _scheduleRepository.Update(tracked);
                allActiveSchedules.RemoveAll(a => a.Id == tracked.Id);
                deletedCount++;
                continue;
            }

            DateTime workDate = tracked.WorkDate.Date;
            DateTime startDateTime = GetStartDateTime(workDate, plannedStartTime);
            DateTime endDateTime = GetEndDateTime(workDate, plannedStartTime, plannedEndTime, isNextDay);
            List<EmployeeSchedule> otherSchedules = allActiveSchedules
                .Where(s => s.Id != tracked.Id)
                .ToList();

            CheckConflict(
                employee,
                request.ShiftConfigId,
                shiftName,
                startDateTime,
                endDateTime,
                durationHours,
                workDate,
                otherSchedules);

            if (request.BranchId != Guid.Empty)
            {
                tracked.BranchId = request.BranchId;
            }

            tracked.ShiftConfigId = request.ShiftConfigId;
            tracked.ShiftCode = shiftCode;
            tracked.ShiftName = shiftName;
            tracked.PlannedStartTime = plannedStartTime;
            tracked.PlannedEndTime = plannedEndTime;
            tracked.DurationHours = durationHours;
            tracked.IsCheckInNextDay = isNextDay;
            tracked.UpdatedAt = vnNow;
            tracked.Employee = employee;

            _scheduleRepository.Update(tracked);

            // Cập nhật lại snapshot trong bộ nhớ để check conflict cho các ngày tạo mới
            int existingIndex = allActiveSchedules.FindIndex(a => a.Id == tracked.Id);
            if (existingIndex >= 0)
            {
                allActiveSchedules[existingIndex] = tracked;
            }

            coveredDates.Add(workDate);
            resultSchedules.Add(tracked);
            updatedCount++;
        }

        var toCreate = new List<EmployeeSchedule>();
        var syncPaidLockCache = new Dictionary<string, bool>();

        for (DateTime date = startDate; date <= targetEndDate; date = date.AddDays(1))
        {
            if (!repeatDays.Contains(date.DayOfWeek) || coveredDates.Contains(date))
            {
                continue;
            }

            EnsureWorkDateNotBeforeStartDate(employee, date);

            await EnsurePeriodNotLockedByPaidPayslipAsync(
                request.EmployeeId,
                date,
                employee.FullName,
                cancellationToken,
                syncPaidLockCache);

            DateTime startDateTime = GetStartDateTime(date, plannedStartTime);
            DateTime endDateTime = GetEndDateTime(date, plannedStartTime, plannedEndTime, isNextDay);

            CheckConflict(
                employee,
                request.ShiftConfigId,
                shiftName,
                startDateTime,
                endDateTime,
                durationHours,
                date,
                allActiveSchedules);

            var newSchedule = new EmployeeSchedule
            {
                TenantId = _tenantContext.CurrentTenantId,
                EmployeeId = request.EmployeeId,
                BranchId = request.BranchId,
                ShiftConfigId = request.ShiftConfigId,
                WorkDate = date,
                ShiftCode = shiftCode,
                ShiftName = shiftName,
                PlannedStartTime = plannedStartTime,
                PlannedEndTime = plannedEndTime,
                DurationHours = durationHours,
                IsCheckInNextDay = isNextDay,
                Status = ScheduleStatus.Draft,
                Employee = employee
            };

            toCreate.Add(newSchedule);
            allActiveSchedules.Add(newSchedule);
            resultSchedules.Add(newSchedule);
            createdCount++;
        }

        if (toCreate.Count > 0)
        {
            await _scheduleRepository.AddRangeAsync(toCreate, cancellationToken);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        List<EmployeeSchedule> orderedResults = resultSchedules
            .OrderBy(s => s.WorkDate)
            .ThenBy(s => s.PlannedStartTime)
            .ToList();

        return new SyncRecurringScheduleResponse(
            UpdatedCount: updatedCount,
            CreatedCount: createdCount,
            DeletedCount: deletedCount,
            SkippedCount: skippedCount,
            Schedules: MapToResponseList(orderedResults));
    }

    public async Task<ScheduleResponse> UpdateAsync(
        Guid id,
        UpdateScheduleRequest request,
        CancellationToken cancellationToken = default)
    {
        EmployeeSchedule? schedule = await _scheduleRepository.GetByIdAsync(id, cancellationToken);
        if (schedule == null)
        {
            throw new NotFoundException($"Lịch làm việc với ID {id} không tồn tại.");
        }

        await EnsureScheduleNotLockedByPaidPayslipAsync(schedule, cancellationToken);

        if (schedule.Status == ScheduleStatus.Completed)
        {
            throw new BusinessException("Không thể chỉnh sửa ca làm việc đã hoàn thành.");
        }

        Guid employeeId = request.EmployeeId ?? schedule.EmployeeId;
        Employee? employee = await _employeeRepository.GetByIdAsync(employeeId, cancellationToken);
        if (employee == null)
        {
            throw new NotFoundException($"Nhân viên với ID {employeeId} không tồn tại.");
        }

        ShiftConfig? shiftConfig = null;
        Guid? shiftConfigId = request.ShiftConfigId ?? schedule.ShiftConfigId;
        if (shiftConfigId.HasValue)
        {
            shiftConfig = await _shiftConfigRepository.GetByIdAsync(shiftConfigId.Value, cancellationToken);
        }

        DateTime workDate = (request.WorkDate ?? schedule.WorkDate).Date;
        if (employeeId != schedule.EmployeeId || workDate != schedule.WorkDate.Date)
        {
            await EnsurePeriodNotLockedByPaidPayslipAsync(employeeId, workDate, employee.FullName, cancellationToken);
        }

        EnsureWorkDateNotBeforeStartDate(employee, workDate);

        TimeSpan startTime = ResolveUpdatedValue(request.PlannedStartTime, shiftConfig?.StartTime, schedule.PlannedStartTime);
        TimeSpan endTime = ResolveUpdatedValue(request.PlannedEndTime, shiftConfig?.EndTime, schedule.PlannedEndTime);
        bool isNextDay = ResolveUpdatedValue(request.IsCheckInNextDay, shiftConfig?.IsCheckInNextDay, schedule.IsCheckInNextDay);

        string shiftName;
        if (request.ShiftName != null)
        {
            shiftName = request.ShiftName;
        }
        else if (shiftConfig != null)
        {
            shiftName = shiftConfig.ShiftName;
        }
        else
        {
            shiftName = schedule.ShiftName;
        }

        string shiftCode;
        if (shiftConfig != null && !string.IsNullOrWhiteSpace(shiftConfig.ShiftCode))
        {
            shiftCode = shiftConfig.ShiftCode;
        }
        else if (request.ShiftCode != null)
        {
            shiftCode = request.ShiftCode;
        }
        else
        {
            shiftCode = schedule.ShiftCode;
        }

        if (!string.IsNullOrEmpty(shiftCode) && shiftCode.Length > MaxShiftCodeLength)
        {
            shiftCode = shiftCode[..MaxShiftCodeLength];
        }

        DateTime startDateTime = GetStartDateTime(workDate, startTime);
        DateTime endDateTime = GetEndDateTime(workDate, startTime, endTime, isNextDay);

        // Kiểm tra xung đột với các ca khác (ngoại trừ ca hiện tại)
        IReadOnlyList<EmployeeSchedule> loadedSchedules = await _scheduleRepository.GetActiveSchedulesForEmployeesAsync(
            new[] { employeeId },
            workDate.AddDays(-1),
            workDate.AddDays(1),
            cancellationToken);
        List<EmployeeSchedule> existingSchedules = loadedSchedules
            .Where(s => s.Id != id)
            .ToList();

        decimal newDurationHours;
        if (request.DurationHours.HasValue)
        {
            newDurationHours = request.DurationHours.Value;
        }
        else if (shiftConfig != null)
        {
            newDurationHours = shiftConfig.DurationHours;
        }
        else
        {
            newDurationHours = (decimal)(endDateTime - startDateTime).TotalHours;
        }

        CheckConflict(
            employee,
            shiftConfigId,
            shiftName,
            startDateTime,
            endDateTime,
            newDurationHours,
            workDate,
            existingSchedules);

        schedule.EmployeeId = employeeId;
        if (request.BranchId.HasValue && request.BranchId.Value != Guid.Empty)
        {
            schedule.BranchId = request.BranchId.Value;
        }

        schedule.ShiftConfigId = shiftConfigId;
        schedule.WorkDate = workDate;
        schedule.ShiftCode = shiftCode;
        schedule.ShiftName = shiftName;
        schedule.PlannedStartTime = startTime;
        schedule.PlannedEndTime = endTime;
        schedule.IsCheckInNextDay = isNextDay;

        if (request.DurationHours.HasValue)
        {
            schedule.DurationHours = request.DurationHours.Value;
        }
        else if (shiftConfig != null)
        {
            schedule.DurationHours = shiftConfig.DurationHours;
        }

        if (request.Status.HasValue)
        {
            schedule.Status = request.Status.Value;
        }

        schedule.UpdatedAt = DateTime.UtcNow.AddHours(7);
        _scheduleRepository.Update(schedule);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        schedule.Employee = employee;
        return MapToResponse(schedule);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        EmployeeSchedule? schedule = await _scheduleRepository.GetByIdAsync(id, cancellationToken);
        if (schedule == null)
        {
            throw new NotFoundException($"Lịch làm việc với ID {id} không tồn tại.");
        }

        await EnsureScheduleNotLockedByPaidPayslipAsync(schedule, cancellationToken);

        bool isLeaveSchedule = schedule.IsLeave
            || schedule.Status == ScheduleStatus.OnLeave
            || string.Equals(schedule.ApprovalType, "PAID_LEAVE", StringComparison.OrdinalIgnoreCase)
            || string.Equals(schedule.ApprovalType, "UNPAID_LEAVE", StringComparison.OrdinalIgnoreCase)
            || string.Equals(schedule.CheckInMethod, "MANUAL_PAID_LEAVE", StringComparison.OrdinalIgnoreCase)
            || string.Equals(schedule.CheckInMethod, "MANUAL_UNPAID_LEAVE", StringComparison.OrdinalIgnoreCase);

        if (isLeaveSchedule)
        {
            throw new BusinessException("Không thể xóa ca làm việc đang ở trạng thái nghỉ phép (nghỉ phép có lương hoặc không lương).");
        }

        if (schedule.Status == ScheduleStatus.Completed)
        {
            throw new BusinessException("Không thể xóa ca làm việc đã hoàn thành.");
        }

        if (schedule.CheckInTime.HasValue)
        {
            throw new BusinessException("Không thể xóa ca làm việc đã có dữ liệu chấm công.");
        }

        _scheduleRepository.Delete(schedule);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    public async Task<ScheduleResponse> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        EmployeeSchedule? schedule = await _scheduleRepository.GetByIdAsync(id, cancellationToken);
        if (schedule == null)
        {
            throw new NotFoundException($"Lịch làm việc với ID {id} không tồn tại.");
        }

        return MapToResponse(schedule);
    }

    public async Task<IReadOnlyList<ScheduleResponse>> GetListAsync(
        ScheduleQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<EmployeeSchedule> schedules = await _scheduleRepository.GetListAsync(filter, cancellationToken);
        return MapToResponseList(schedules);
    }

    public async Task<IReadOnlyList<ScheduleResponse>> GetMySchedulesAsync(
        string userId,
        DateTime? fromDate,
        DateTime? toDate,
        CancellationToken cancellationToken = default)
    {
        Employee? employee = await _employeeRepository.GetByUserIdAsync(userId, cancellationToken);
        if (employee == null)
        {
            if (Guid.TryParse(userId, out Guid empId))
            {
                employee = await _employeeRepository.GetByIdAsync(empId, cancellationToken);
            }
        }

        if (employee == null)
        {
            return Array.Empty<ScheduleResponse>();
        }

        var filter = new ScheduleQueryFilter
        {
            EmployeeId = employee.Id,
            FromDate = fromDate,
            ToDate = toDate,
            Page = 1,
            PageSize = 500
        };

        IReadOnlyList<EmployeeSchedule> schedules = await _scheduleRepository.GetListAsync(filter, cancellationToken);
        return MapToResponseList(schedules);
    }

    public async Task<PublishSchedulesResponse> PublishAsync(
        PublishSchedulesRequest request,
        CancellationToken cancellationToken = default)
    {
        DateTime fromDate = request.FromDate.Date;
        DateTime toDate = request.ToDate.Date;

        var filter = new ScheduleQueryFilter
        {
            BranchId = request.BranchId,
            FromDate = fromDate,
            ToDate = toDate,
            Status = ScheduleStatus.Draft,
            Page = 1,
            PageSize = 1000
        };

        IReadOnlyList<EmployeeSchedule> schedules = await _scheduleRepository.GetListAsync(filter, cancellationToken);

        if (request.EmployeeIds != null && request.EmployeeIds.Count > 0)
        {
            HashSet<Guid> employeeIdSet = request.EmployeeIds.ToHashSet();
            schedules = schedules
                .Where(s => employeeIdSet.Contains(s.EmployeeId))
                .ToList();
        }

        int publishedCount = 0;
        foreach (EmployeeSchedule schedule in schedules)
        {
            schedule.Status = ScheduleStatus.Published;
            _scheduleRepository.Update(schedule);
            publishedCount++;
        }

        if (publishedCount > 0)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            if (_notificationService != null)
            {
                await NotifyPublishedSchedulesAsync(schedules, fromDate, toDate, cancellationToken);
            }
        }

        return new PublishSchedulesResponse(publishedCount, $"Đã ban hành thành công {publishedCount} ca làm việc.");
    }

    #endregion

    #region Chấm công thủ công & Hủy chấm công

    public async Task<ScheduleResponse> RecordManualAttendanceAsync(
        Guid id,
        ManualAttendanceRequest request,
        CancellationToken cancellationToken = default)
    {
        EmployeeSchedule? schedule = await _scheduleRepository.GetByIdAsync(id, cancellationToken);
        if (schedule == null)
        {
            throw new NotFoundException($"Lịch làm việc với ID {id} không tồn tại.");
        }

        await EnsureScheduleNotLockedByPaidPayslipAsync(schedule, cancellationToken);

        Branch? policy = await GetBranchPolicyAsync(schedule.BranchId, cancellationToken);

        switch (request.AttendanceType)
        {
            case ManualAttendanceType.Working:
                ApplyWorkingAttendance(schedule, request, policy);
                break;

            case ManualAttendanceType.PaidLeave:
                ApplyPaidLeaveAttendance(schedule, request);
                break;

            case ManualAttendanceType.UnpaidLeave:
                ApplyUnpaidLeaveAttendance(schedule, request);
                break;

            default:
                throw new BusinessException("INVALID_ATTENDANCE_TYPE", "Loại chấm công không hợp lệ.");
        }

        schedule.ApprovedBy = GetCurrentActorLabel();
        schedule.ApprovedAt = DateTime.UtcNow.AddHours(7);

        _scheduleRepository.Update(schedule);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (schedule.Employee == null)
        {
            schedule.Employee = await _employeeRepository.GetByIdAsync(schedule.EmployeeId, cancellationToken);
        }

        return MapToResponse(schedule, policy);
    }

    public async Task<ResetAttendanceResponse> ResetManualAttendanceAsync(
        Guid id,
        ResetAttendanceRequest? request,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(_tenantContext.CurrentRole)
            && !string.Equals(_tenantContext.CurrentRole, "STORE_OWNER", StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException("FORBIDDEN", "Chỉ Chủ cửa hàng mới có quyền hủy chấm công.");
        }

        EmployeeSchedule? schedule = await _scheduleRepository.GetByIdAsync(id, cancellationToken);
        if (schedule == null)
        {
            throw new NotFoundException($"Lịch làm việc với ID {id} không tồn tại.");
        }

        // 1. Kiểm tra khóa bảng lương: chặn hủy nếu ca hoặc kỳ lương tháng của nhân viên đã thanh toán (Paid/Partial)
        if (schedule.Payslip != null && IsPayslipLocked(schedule.Payslip.Status))
        {
            throw new BusinessException(
                "PAYSLIP_LOCKED",
                "Không thể hủy chấm công vì ca làm việc này đã được chốt và thanh toán trong phiếu lương.");
        }

        string periodMonth = schedule.WorkDate.ToString("yyyy-MM");
        Payslip? periodPayslip = null;
        if (_payslipRepository != null)
        {
            periodPayslip = await _payslipRepository.GetByEmployeeAndPeriodAsync(
                schedule.EmployeeId,
                periodMonth,
                cancellationToken);
        }

        if (periodPayslip != null && IsPayslipLocked(periodPayslip.Status))
        {
            throw new BusinessException(
                "PAYSLIP_LOCKED",
                $"Không thể hủy chấm công vì phiếu lương tháng {schedule.WorkDate:MM/yyyy} của nhân viên đã được thanh toán.");
        }

        bool hasUnpaidPayslip = (periodPayslip != null && periodPayslip.Status == PayslipStatus.Unpaid)
            || (schedule.Payslip != null && schedule.Payslip.Status == PayslipStatus.Unpaid);

        // 2. Chặn hủy nếu đang có phiếu yêu cầu chờ duyệt gắn với ca làm việc này
        bool hasPendingRequest = schedule.ApprovalRequests.Any(
            r => !r.IsDeleted && r.Status == ScheduleApprovalStatus.Pending);
        if (hasPendingRequest)
        {
            throw new BusinessException(
                "PENDING_APPROVAL_REQUESTS",
                "Ca làm việc đang có phiếu yêu cầu chờ duyệt. Vui lòng xử lý phiếu yêu cầu trước khi hủy chấm công.");
        }

        // 3. Chặn hủy nếu ca làm việc chưa có dữ liệu chấm công
        bool hasProcessedStatus = schedule.Status == ScheduleStatus.InProgress
            || schedule.Status == ScheduleStatus.Completed
            || schedule.Status == ScheduleStatus.Cancelled
            || schedule.Status == ScheduleStatus.OnLeave;

        bool hasAttendanceData = schedule.CheckInTime.HasValue
            || schedule.CheckOutTime.HasValue
            || schedule.IsLeave
            || string.Equals(schedule.ApprovalType, "PAID_LEAVE", StringComparison.OrdinalIgnoreCase)
            || string.Equals(schedule.ApprovalType, "UNPAID_LEAVE", StringComparison.OrdinalIgnoreCase)
            || hasProcessedStatus;

        if (!hasAttendanceData)
        {
            throw new BusinessException(
                "NO_ATTENDANCE_DATA",
                "Ca làm việc chưa có dữ liệu chấm công để hủy.");
        }

        // 4. Kiểm tra lý do hủy chấm công (bắt buộc nếu đã điểm danh bằng FaceID)
        string? trimmedReason = request?.Reason?.Trim();
        if (!string.IsNullOrEmpty(trimmedReason) && trimmedReason.Length > MaxResetReasonLength)
        {
            throw new BusinessException(
                "INVALID_RESET_REASON",
                "Lý do hủy chấm công tối đa 255 ký tự.");
        }

        bool isFaceIdAttendance = string.Equals(schedule.CheckInMethod, "FACE_ID", StringComparison.OrdinalIgnoreCase)
            || string.Equals(schedule.CheckOutMethod, "FACE_ID", StringComparison.OrdinalIgnoreCase);

        if (isFaceIdAttendance && string.IsNullOrWhiteSpace(trimmedReason))
        {
            throw new BusinessException(
                "RESET_REASON_REQUIRED",
                "Ca làm việc đã chấm công bằng FaceID. Vui lòng nhập lý do khi hủy chấm công.");
        }

        // 5. Reset dữ liệu chấm công và giữ nguyên thông tin ca phân bổ
        DateTime vnNow = DateTime.UtcNow.AddHours(7);
        string actor = GetCurrentActorLabel();
        bool hasReason = !string.IsNullOrWhiteSpace(trimmedReason);

        schedule.Status = ScheduleStatus.Published;
        schedule.CheckInTime = null;
        schedule.CheckOutTime = null;
        schedule.CheckInMethod = null;
        schedule.CheckOutMethod = null;
        schedule.CheckInFaceImageUrl = null;
        schedule.CheckOutFaceImageUrl = null;
        schedule.FaceMatchScore = null;
        schedule.LateMinutes = 0;
        schedule.EarlyLeaveMinutes = 0;
        schedule.OvertimeMinutes = 0;
        schedule.ActualWorkHours = 0.00m;
        schedule.IsLeave = false;
        schedule.IsPaidLeave = false;
        schedule.ApprovalType = null;
        schedule.ApprovalStatus = ScheduleApprovalStatus.None;
        schedule.PayslipId = null;
        schedule.ApprovalReason = hasReason ? trimmedReason : null;
        schedule.ApprovedBy = hasReason ? actor : null;
        schedule.ApprovedAt = hasReason ? vnNow : null;
        schedule.UpdatedAt = vnNow;

        _scheduleRepository.Update(schedule);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (schedule.Employee == null)
        {
            schedule.Employee = await _employeeRepository.GetByIdAsync(schedule.EmployeeId, cancellationToken);
        }

        string message;
        if (hasUnpaidPayslip)
        {
            message = $"Đã hủy chấm công. Lưu ý: nhân viên đang có phiếu lương tháng {schedule.WorkDate:MM/yyyy} ở trạng thái chưa thanh toán, vui lòng tính lại lương để cập nhật công.";
        }
        else
        {
            message = "Đã hủy chấm công và đưa ca làm việc về trạng thái chờ vào ca.";
        }

        return new ResetAttendanceResponse(MapToResponse(schedule), hasUnpaidPayslip, message);
    }

    private static void ApplyWorkingAttendance(
        EmployeeSchedule schedule,
        ManualAttendanceRequest request,
        Branch? policy)
    {
        TimeSpan inTime = request.CheckInTime ?? schedule.PlannedStartTime;
        TimeSpan outTime = request.CheckOutTime ?? schedule.PlannedEndTime;

        DateTime workDate = schedule.WorkDate.Date;
        DateTime checkInDateTime = workDate.Add(inTime);
        DateTime checkOutDateTime = workDate.Add(outTime);

        if (schedule.IsCheckInNextDay || outTime < inTime)
        {
            checkOutDateTime = checkOutDateTime.AddDays(1);
        }

        if (checkOutDateTime < checkInDateTime)
        {
            throw new BusinessException("INVALID_TIME_RANGE", "Thời gian ra ca không thể trước thời gian vào ca.");
        }

        DateTime plannedStartDateTime = workDate.Add(schedule.PlannedStartTime);
        DateTime plannedEndDateTime = workDate.Add(schedule.PlannedEndTime);
        if (schedule.IsCheckInNextDay || schedule.PlannedEndTime < schedule.PlannedStartTime)
        {
            plannedEndDateTime = plannedEndDateTime.AddDays(1);
        }

        int lateMinutes = CalculateLateMinutes(checkInDateTime, plannedStartDateTime, policy);
        int earlyLeaveMinutes = CalculateEarlyLeaveMinutes(checkOutDateTime, plannedEndDateTime, policy);
        CalculateWorkSummary(
            schedule,
            checkInDateTime,
            checkOutDateTime,
            plannedStartDateTime,
            plannedEndDateTime,
            out decimal actualWorkHours,
            out int approvedOvertimeMinutes);

        schedule.CheckInTime = checkInDateTime;
        schedule.CheckOutTime = checkOutDateTime;
        schedule.CheckInMethod = "MANUAL";
        schedule.CheckOutMethod = "MANUAL";
        schedule.LateMinutes = lateMinutes;
        schedule.EarlyLeaveMinutes = earlyLeaveMinutes;
        schedule.OvertimeMinutes = approvedOvertimeMinutes;
        schedule.ActualWorkHours = actualWorkHours;
        schedule.Status = ScheduleStatus.Completed;
        if (schedule.ApprovalType != "OVERTIME")
        {
            schedule.ApprovalType = "WORKING";
        }

        schedule.ApprovalStatus = ScheduleApprovalStatus.Approved;
        schedule.ApprovalReason = request.Note;
    }

    private static void ApplyPaidLeaveAttendance(
        EmployeeSchedule schedule,
        ManualAttendanceRequest request)
    {
        schedule.CheckInTime = null;
        schedule.CheckOutTime = null;
        schedule.CheckInMethod = "MANUAL_PAID_LEAVE";
        schedule.CheckOutMethod = "MANUAL_PAID_LEAVE";
        schedule.LateMinutes = 0;
        schedule.EarlyLeaveMinutes = 0;
        schedule.OvertimeMinutes = 0;
        schedule.ActualWorkHours = schedule.DurationHours;
        schedule.IsLeave = true;
        schedule.IsPaidLeave = true;
        schedule.Status = ScheduleStatus.Completed;
        schedule.ApprovalType = "PAID_LEAVE";
        schedule.ApprovalStatus = ScheduleApprovalStatus.Approved;
        schedule.ApprovalReason = request.Note;
    }

    private static void ApplyUnpaidLeaveAttendance(
        EmployeeSchedule schedule,
        ManualAttendanceRequest request)
    {
        schedule.CheckInTime = null;
        schedule.CheckOutTime = null;
        schedule.CheckInMethod = "MANUAL_UNPAID_LEAVE";
        schedule.CheckOutMethod = "MANUAL_UNPAID_LEAVE";
        schedule.LateMinutes = 0;
        schedule.EarlyLeaveMinutes = 0;
        schedule.OvertimeMinutes = 0;
        schedule.ActualWorkHours = 0.00m;
        schedule.IsLeave = true;
        schedule.IsPaidLeave = false;
        schedule.Status = ScheduleStatus.Cancelled;
        schedule.ApprovalType = "UNPAID_LEAVE";
        schedule.ApprovalStatus = ScheduleApprovalStatus.Approved;
        schedule.ApprovalReason = request.Note;
    }

    #endregion

    #region Chấm công FaceID, Tự chấm công & Upload ảnh

    public async Task<IReadOnlyList<TodayStaffDescriptorDto>> GetTodayStaffDescriptorsAsync(
        Guid branchId,
        CancellationToken cancellationToken = default)
    {
        DateTime vnNow = DateTime.UtcNow.AddHours(7);
        DateTime today = vnNow.Date;
        DateTime yesterday = today.AddDays(-1);

        var filter = new ScheduleQueryFilter
        {
            BranchId = branchId,
            FromDate = yesterday,
            ToDate = today,
            PageSize = 200
        };

        IReadOnlyList<EmployeeSchedule> schedules = await _scheduleRepository.GetListAsync(filter, cancellationToken);
        IReadOnlyList<Employee> employees = await _employeeRepository.GetActiveEmployeesAsync(branchId, cancellationToken);

        var primaryScheduleByEmployee = new Dictionary<Guid, EmployeeSchedule>();
        IEnumerable<IGrouping<Guid, EmployeeSchedule>> activeScheduleGroups = schedules
            .Where(s => s.Status != ScheduleStatus.Cancelled)
            .GroupBy(s => s.EmployeeId);

        foreach (IGrouping<Guid, EmployeeSchedule> group in activeScheduleGroups)
        {
            EmployeeSchedule selectedSchedule = SelectPrimaryShiftForToday(group, today);
            primaryScheduleByEmployee[group.Key] = selectedSchedule;
        }

        var result = new List<TodayStaffDescriptorDto>();
        foreach (Employee employee in employees)
        {
            if (string.IsNullOrWhiteSpace(employee.FaceDescriptor))
            {
                continue;
            }

            primaryScheduleByEmployee.TryGetValue(employee.Id, out EmployeeSchedule? schedule);
            result.Add(new TodayStaffDescriptorDto(
                employee.Id,
                employee.EmployeeCode,
                employee.FullName,
                employee.AvatarUrl,
                employee.FaceDescriptor,
                schedule?.Id,
                schedule?.ShiftCode,
                schedule?.ShiftName,
                schedule?.PlannedStartTime,
                schedule?.PlannedEndTime,
                schedule?.CheckInTime,
                schedule?.CheckOutTime,
                schedule?.Status.ToString(),
                employee.FaceImageUrls));
        }

        return result;
    }

    public async Task<ScheduleResponse> CheckInFaceIdAsync(
        FaceIdCheckInRequest request,
        CancellationToken cancellationToken = default)
    {
        DateTime vnNow = DateTime.UtcNow.AddHours(7);
        EmployeeSchedule schedule = await ResolveFaceIdScheduleAsync(
            request.ScheduleId,
            request.EmployeeId,
            isCheckOut: false,
            vnNow,
            cancellationToken);

        await EnsureScheduleNotLockedByPaidPayslipAsync(schedule, cancellationToken);

        if (schedule.CheckInTime.HasValue)
        {
            throw new BusinessException("ALREADY_CHECKED_IN", "Ca làm việc này đã được điểm danh vào trước đó.");
        }

        if (request.FaceMatchScore > MaxFaceMatchDistance)
        {
            throw new BusinessException(
                "FACE_MATCH_FAILED",
                $"Khoảng cách nhận diện khuôn mặt ({request.FaceMatchScore:F2}) vượt quá ngưỡng khoảng cách cho phép (tối đa 0.45).");
        }

        string? snapshotUrl = null;
        if (!string.IsNullOrWhiteSpace(request.SnapshotBase64))
        {
            snapshotUrl = await UploadSnapshotAsync(
                request.SnapshotBase64,
                $"checkin_{schedule.EmployeeId}",
                cancellationToken);
        }

        DateTime plannedStartDateTime = schedule.WorkDate.Add(schedule.PlannedStartTime);
        Branch? policy = await GetBranchPolicyAsync(schedule.BranchId, cancellationToken);
        int lateMinutes = CalculateLateMinutes(vnNow, plannedStartDateTime, policy);

        schedule.CheckInTime = vnNow;
        schedule.CheckInMethod = "FACE_ID";
        schedule.CheckInFaceImageUrl = snapshotUrl;
        schedule.FaceMatchScore = request.FaceMatchScore;
        schedule.LateMinutes = lateMinutes;
        schedule.Status = ScheduleStatus.InProgress;
        schedule.UpdatedAt = vnNow;

        _scheduleRepository.Update(schedule);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToResponse(schedule, policy);
    }

    public async Task<ScheduleResponse> CheckOutFaceIdAsync(
        FaceIdCheckOutRequest request,
        CancellationToken cancellationToken = default)
    {
        DateTime vnNow = DateTime.UtcNow.AddHours(7);
        EmployeeSchedule schedule = await ResolveFaceIdScheduleAsync(
            request.ScheduleId,
            request.EmployeeId,
            isCheckOut: true,
            vnNow,
            cancellationToken);

        await EnsureScheduleNotLockedByPaidPayslipAsync(schedule, cancellationToken);

        if (!schedule.CheckInTime.HasValue)
        {
            throw new BusinessException("NOT_CHECKED_IN", "Ca làm việc chưa được điểm danh vào. Không thể điểm danh ra.");
        }

        if (request.FaceMatchScore > MaxFaceMatchDistance)
        {
            throw new BusinessException(
                "FACE_MATCH_FAILED",
                $"Khoảng cách nhận diện khuôn mặt ({request.FaceMatchScore:F2}) vượt quá ngưỡng khoảng cách cho phép (tối đa 0.45).");
        }

        string? snapshotUrl = null;
        if (!string.IsNullOrWhiteSpace(request.SnapshotBase64))
        {
            snapshotUrl = await UploadSnapshotAsync(
                request.SnapshotBase64,
                $"checkout_{schedule.EmployeeId}",
                cancellationToken);
        }

        DateTime workDate = schedule.WorkDate;
        DateTime plannedStartDateTime = workDate.Add(schedule.PlannedStartTime);
        bool isNextDay = schedule.IsCheckInNextDay || schedule.PlannedEndTime < schedule.PlannedStartTime;
        DateTime plannedEndDateTime;
        if (isNextDay)
        {
            plannedEndDateTime = workDate.AddDays(1).Add(schedule.PlannedEndTime);
        }
        else
        {
            plannedEndDateTime = workDate.Add(schedule.PlannedEndTime);
        }

        Branch? policy = await GetBranchPolicyAsync(schedule.BranchId, cancellationToken);
        int earlyLeaveMinutes = CalculateEarlyLeaveMinutes(vnNow, plannedEndDateTime, policy);

        // CheckInTime đã được lưu theo giờ UTC+7
        DateTime checkInVn = schedule.CheckInTime.Value;
        CalculateWorkSummary(
            schedule,
            checkInVn,
            vnNow,
            plannedStartDateTime,
            plannedEndDateTime,
            out decimal actualWorkHours,
            out int approvedOvertimeMinutes);

        schedule.CheckOutTime = vnNow;
        schedule.CheckOutMethod = "FACE_ID";
        schedule.CheckOutFaceImageUrl = snapshotUrl ?? schedule.CheckOutFaceImageUrl;
        schedule.FaceMatchScore = request.FaceMatchScore;
        schedule.EarlyLeaveMinutes = earlyLeaveMinutes;
        schedule.OvertimeMinutes = approvedOvertimeMinutes;
        schedule.ActualWorkHours = actualWorkHours;
        schedule.Status = ScheduleStatus.Completed;
        schedule.UpdatedAt = vnNow;

        _scheduleRepository.Update(schedule);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToResponse(schedule, policy);
    }

    public async Task<ScheduleResponse> SelfCheckInAsync(
        Guid scheduleId,
        SelfCheckInRequest? request,
        CancellationToken cancellationToken = default)
    {
        string? rawUserId = _tenantContext?.CurrentRawUserId;
        if (string.IsNullOrWhiteSpace(rawUserId))
        {
            throw new UnauthorizedAccessException("Không xác định được danh tính tài khoản đăng nhập.");
        }

        EmployeeSchedule? schedule = await _scheduleRepository.GetByIdAsync(scheduleId, cancellationToken);
        if (schedule == null)
        {
            throw new NotFoundException($"Không tìm thấy ca làm việc với ID '{scheduleId}'.");
        }

        if (!string.IsNullOrWhiteSpace(_tenantContext?.CurrentTenantId)
            && !string.IsNullOrWhiteSpace(schedule.TenantId)
            && !string.Equals(schedule.TenantId, _tenantContext.CurrentTenantId, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("Bạn không có quyền thao tác ca làm việc của gian hàng khác.");
        }

        Employee? employee = schedule.Employee;
        if (employee == null)
        {
            employee = await _employeeRepository.GetByIdAsync(schedule.EmployeeId, cancellationToken);
        }

        if (employee == null
            || employee.IsDeleted
            || employee.Status != EmployeeStatus.Active
            || !string.Equals(employee.UserId, rawUserId, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("Bạn không có quyền chấm công cho ca làm việc của nhân viên khác.");
        }

        if (schedule.CheckInTime.HasValue)
        {
            throw new BusinessException("ALREADY_CHECKED_IN", "Ca làm việc này đã được chấm công vào trước đó.");
        }

        if (!string.IsNullOrWhiteSpace(employee.FaceDescriptor))
        {
            throw new BusinessException(
                "FACE_ID_REQUIRED",
                "Tài khoản đã đăng ký khuôn mặt AI FaceID, vui lòng chấm công bằng nhận diện khuôn mặt.");
        }

        if (schedule.Status != ScheduleStatus.Scheduled && schedule.Status != ScheduleStatus.Published)
        {
            throw new BusinessException(
                "INVALID_SCHEDULE_STATUS",
                "Chỉ được chấm công vào ca đã được phân công hoặc ban hành.");
        }

        DateTime vnNow = DateTime.UtcNow.AddHours(7);
        if (schedule.WorkDate.Date != vnNow.Date)
        {
            throw new BusinessException("INVALID_WORK_DATE", "Chỉ được phép chấm công vào ca làm việc của ngày hôm nay.");
        }

        TimeSpan buffer = TimeSpan.FromMinutes(30);
        TimeSpan startWindow = schedule.PlannedStartTime > buffer
            ? schedule.PlannedStartTime.Subtract(buffer)
            : TimeSpan.Zero;

        var endOfDayThreshold = new TimeSpan(23, 59, 0);
        TimeSpan endWindow = schedule.PlannedEndTime >= endOfDayThreshold
            ? TimeSpan.FromDays(1)
            : schedule.PlannedEndTime.Add(buffer);

        TimeSpan currentTimeOfDay = vnNow.TimeOfDay;
        bool isInWindow;
        if (!schedule.IsCheckInNextDay && endWindow >= startWindow)
        {
            isInWindow = currentTimeOfDay >= startWindow && currentTimeOfDay <= endWindow;
        }
        else
        {
            isInWindow = currentTimeOfDay >= startWindow || currentTimeOfDay <= endWindow;
        }

        if (!isInWindow)
        {
            throw new BusinessException(
                "OUTSIDE_CHECKIN_WINDOW",
                "Thời gian hiện tại nằm ngoài khung giờ cho phép chấm công của ca làm việc.");
        }

        bool isAllTimeShift = schedule.PlannedStartTime == TimeSpan.Zero && schedule.PlannedEndTime >= endOfDayThreshold;
        int lateMinutes = 0;
        if (!isAllTimeShift)
        {
            DateTime plannedStartDateTime = schedule.WorkDate.Add(schedule.PlannedStartTime);
            Branch? policy = await GetBranchPolicyAsync(schedule.BranchId, cancellationToken);
            int lateThreshold = policy?.LateThresholdMinutes ?? 0;

            if (vnNow > plannedStartDateTime)
            {
                int diffMinutes = (int)(vnNow - plannedStartDateTime).TotalMinutes;
                if (diffMinutes > lateThreshold)
                {
                    lateMinutes = diffMinutes;
                }
            }
        }

        schedule.Employee ??= employee;
        schedule.CheckInTime = vnNow;
        schedule.CheckInMethod = "SELF_CHECK_IN";
        schedule.LateMinutes = lateMinutes;
        schedule.Status = ScheduleStatus.InProgress;
        schedule.UpdatedAt = vnNow;

        _scheduleRepository.Update(schedule);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToResponse(schedule);
    }

    private async Task<EmployeeSchedule> ResolveFaceIdScheduleAsync(
        Guid? scheduleId,
        Guid employeeId,
        bool isCheckOut,
        DateTime vnNow,
        CancellationToken cancellationToken)
    {
        if (scheduleId.HasValue && scheduleId.Value != Guid.Empty)
        {
            EmployeeSchedule? explicitSchedule = await _scheduleRepository.GetByIdAsync(scheduleId.Value, cancellationToken);
            if (explicitSchedule == null)
            {
                throw new NotFoundException($"Không tìm thấy ca làm việc với ID '{scheduleId.Value}'.");
            }

            if (!string.IsNullOrWhiteSpace(explicitSchedule.TenantId)
                && !string.IsNullOrWhiteSpace(_tenantContext.CurrentTenantId)
                && !string.Equals(explicitSchedule.TenantId, _tenantContext.CurrentTenantId, StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessException("INVALID_TENANT", "Ca làm việc không thuộc cửa hàng hiện tại.");
            }

            if (explicitSchedule.EmployeeId != employeeId)
            {
                throw new BusinessException("INVALID_EMPLOYEE", "Nhân viên nhận diện không trùng khớp với ca làm việc.");
            }

            if (explicitSchedule.Status == ScheduleStatus.Cancelled)
            {
                throw new BusinessException("SCHEDULE_CANCELLED", "Ca làm việc đã bị hủy, không thể chấm công.");
            }

            if (explicitSchedule.Status == ScheduleStatus.OnLeave || explicitSchedule.IsLeave)
            {
                throw new BusinessException("SCHEDULE_ON_LEAVE", "Ca làm việc đang ở trạng thái nghỉ phép, không thể chấm công.");
            }

            return explicitSchedule;
        }

        // Auto-detect khi Frontend không truyền ScheduleId
        DateTime today = vnNow.Date;
        DateTime yesterday = today.AddDays(-1);
        IReadOnlyList<EmployeeSchedule> candidateSchedules = await _scheduleRepository.GetByEmployeeAndDateRangeAsync(
            employeeId,
            yesterday,
            today,
            cancellationToken);

        var tenantSchedules = new List<EmployeeSchedule>();
        foreach (EmployeeSchedule candidate in candidateSchedules)
        {
            bool matchesTenant = string.IsNullOrWhiteSpace(candidate.TenantId)
                || string.IsNullOrWhiteSpace(_tenantContext.CurrentTenantId)
                || string.Equals(candidate.TenantId, _tenantContext.CurrentTenantId, StringComparison.OrdinalIgnoreCase);

            if (matchesTenant)
            {
                tenantSchedules.Add(candidate);
            }
        }

        if (isCheckOut)
        {
            EmployeeSchedule? activeShift = tenantSchedules
                .Where(s =>
                    (s.Status == ScheduleStatus.InProgress || (s.CheckInTime.HasValue && !s.CheckOutTime.HasValue))
                    && s.Status != ScheduleStatus.Cancelled
                    && s.Status != ScheduleStatus.OnLeave
                    && !s.IsLeave)
                .OrderByDescending(s => s.CheckInTime ?? DateTime.MinValue)
                .FirstOrDefault();

            if (activeShift == null)
            {
                throw new NotFoundException("Không tìm thấy ca làm việc đang thực hiện (chưa ra ca) để điểm danh ra.");
            }

            return activeShift;
        }

        List<EmployeeSchedule> eligibleCheckInShifts = tenantSchedules
            .Where(s =>
                s.WorkDate.Date == today
                && !s.CheckInTime.HasValue
                && s.Status != ScheduleStatus.Completed
                && s.Status != ScheduleStatus.Cancelled
                && s.Status != ScheduleStatus.OnLeave
                && !s.IsLeave)
            .ToList();

        EmployeeSchedule? checkInShift = eligibleCheckInShifts
            .OrderBy(s => GetCheckInShiftPriority(s, vnNow))
            .ThenBy(s => Math.Abs((vnNow - s.WorkDate.Date.Add(s.PlannedStartTime)).TotalMinutes))
            .FirstOrDefault();

        if (checkInShift == null)
        {
            throw new NotFoundException("Không tìm thấy ca làm việc hợp lệ trong ngày để điểm danh vào.");
        }

        return checkInShift;
    }

    private async Task<string?> UploadSnapshotAsync(
        string? base64Data,
        string prefix,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(base64Data) || _cloudinaryService == null)
        {
            return null;
        }

        try
        {
            string cleanBase64 = base64Data;
            int commaIndex = cleanBase64.IndexOf(',');
            if (commaIndex >= 0)
            {
                cleanBase64 = cleanBase64.Substring(commaIndex + 1);
            }

            byte[] bytes = Convert.FromBase64String(cleanBase64);
            using var stream = new MemoryStream(bytes);
            string fileName = $"{prefix}_{Guid.NewGuid():N}.jpg";
            ImageUploadResponseDto? uploadResult = await _cloudinaryService.UploadImageAsync(
                stream,
                fileName,
                "mtgrms/attendance",
                cancellationToken);

            return uploadResult?.Url;
        }
        catch
        {
            return null;
        }
    }

    #endregion

    #region Kiểm tra trùng ca, khóa kỳ lương & tính giờ công

    private static void ResolveShiftInfo(
        CreateScheduleItemRequest item,
        ShiftConfig? config,
        out string shiftCode,
        out string shiftName,
        out TimeSpan startTime,
        out TimeSpan endTime,
        out decimal durationHours,
        out bool isNextDay)
    {
        if (config != null)
        {
            if (!string.IsNullOrWhiteSpace(config.ShiftCode))
            {
                shiftCode = config.ShiftCode;
            }
            else if (!string.IsNullOrWhiteSpace(item.ShiftCode))
            {
                shiftCode = item.ShiftCode;
            }
            else
            {
                shiftCode = "SHIFT";
            }

            if (shiftCode.Length > MaxShiftCodeLength)
            {
                shiftCode = shiftCode[..MaxShiftCodeLength];
            }

            shiftName = !string.IsNullOrWhiteSpace(item.ShiftName) ? item.ShiftName : config.ShiftName;
            startTime = item.PlannedStartTime ?? config.StartTime;
            endTime = item.PlannedEndTime ?? config.EndTime;
            isNextDay = item.IsCheckInNextDay ?? config.IsCheckInNextDay;
            durationHours = item.DurationHours ?? config.DurationHours;
            return;
        }

        shiftCode = !string.IsNullOrWhiteSpace(item.ShiftCode) ? item.ShiftCode : "CUSTOM";
        if (shiftCode.Length > MaxShiftCodeLength)
        {
            shiftCode = shiftCode[..MaxShiftCodeLength];
        }

        shiftName = !string.IsNullOrWhiteSpace(item.ShiftName) ? item.ShiftName : "Ca tùy chỉnh";
        startTime = item.PlannedStartTime ?? TimeSpan.FromHours(8);
        endTime = item.PlannedEndTime ?? TimeSpan.FromHours(17);
        isNextDay = item.IsCheckInNextDay ?? (endTime <= startTime);

        if (item.DurationHours.HasValue)
        {
            durationHours = item.DurationHours.Value;
        }
        else if (isNextDay)
        {
            durationHours = (decimal)(endTime.Add(TimeSpan.FromDays(1)) - startTime).TotalHours;
        }
        else
        {
            durationHours = (decimal)(endTime - startTime).TotalHours;
        }
    }

    private static DateTime GetStartDateTime(DateTime workDate, TimeSpan startTime)
    {
        return workDate.Date + startTime;
    }

    private static DateTime GetEndDateTime(DateTime workDate, TimeSpan startTime, TimeSpan endTime, bool isNextDay)
    {
        if (isNextDay || endTime <= startTime)
        {
            return workDate.Date.AddDays(1) + endTime;
        }

        return workDate.Date + endTime;
    }

    private static TimeSpan CalculateOverlap(DateTime startA, DateTime endA, DateTime startB, DateTime endB)
    {
        DateTime overlapStart = startA > startB ? startA : startB;
        DateTime overlapEnd = endA < endB ? endA : endB;

        if (overlapEnd > overlapStart)
        {
            return overlapEnd - overlapStart;
        }

        return TimeSpan.Zero;
    }

    private static void CheckConflict(
        Employee employee,
        Guid? newShiftConfigId,
        string newShiftName,
        DateTime newStart,
        DateTime newEnd,
        decimal newDurationHours,
        DateTime workDate,
        IEnumerable<EmployeeSchedule> existingSchedules,
        decimal existingDayHoursOffset = 0m)
    {
        decimal totalDayHours = existingDayHoursOffset + newDurationHours;

        foreach (EmployeeSchedule existing in existingSchedules)
        {
            if (existing.Status == ScheduleStatus.Cancelled)
            {
                continue;
            }

            // 1. Kiểm tra trùng lặp cùng ca trong cùng một ngày
            if (existing.WorkDate.Date == workDate.Date)
            {
                bool isSameShiftConfig = newShiftConfigId.HasValue
                    && existing.ShiftConfigId.HasValue
                    && existing.ShiftConfigId.Value == newShiftConfigId.Value;

                bool isSameShiftName = string.Equals(
                    (existing.ShiftName ?? string.Empty).Trim(),
                    (newShiftName ?? string.Empty).Trim(),
                    StringComparison.OrdinalIgnoreCase);

                if (isSameShiftConfig || isSameShiftName)
                {
                    throw new BusinessException(
                        "SCHEDULE_DUPLICATE_SHIFT",
                        $"Nhân viên {employee.FullName} ({employee.EmployeeCode}) đã có ca [{existing.ShiftName}] vào ngày {workDate:dd/MM/yyyy}, không thể phân trùng cùng một ca.");
                }

                decimal existingHours;
                if (existing.DurationHours > 0)
                {
                    existingHours = existing.DurationHours;
                }
                else
                {
                    DateTime existingPlannedStart = GetStartDateTime(existing.WorkDate, existing.PlannedStartTime);
                    DateTime existingPlannedEnd = GetEndDateTime(
                        existing.WorkDate,
                        existing.PlannedStartTime,
                        existing.PlannedEndTime,
                        existing.IsCheckInNextDay);
                    existingHours = (decimal)(existingPlannedEnd - existingPlannedStart).TotalHours;
                }

                decimal existingOtHours = 0m;
                if (existing.OvertimeMinutes > 0 && existing.ApprovalStatus == ScheduleApprovalStatus.Approved)
                {
                    existingOtHours = Math.Round((decimal)existing.OvertimeMinutes / 60m, 2);
                }

                totalDayHours += existingHours + existingOtHours;
            }

            // 2. Kiểm tra chồng lấn khung giờ làm việc giữa các ca
            DateTime existingStart = GetStartDateTime(existing.WorkDate, existing.PlannedStartTime);
            DateTime existingEnd = GetEndDateTime(
                existing.WorkDate,
                existing.PlannedStartTime,
                existing.PlannedEndTime,
                existing.IsCheckInNextDay);

            TimeSpan overlap = CalculateOverlap(newStart, newEnd, existingStart, existingEnd);
            if (overlap > TimeSpan.Zero)
            {
                throw new BusinessException(
                    "SCHEDULE_TIME_OVERLAP",
                    $"Nhân viên {employee.FullName} ({employee.EmployeeCode}) bị trùng thời gian làm việc vào ngày {workDate:dd/MM/yyyy} giữa ca [{newShiftName} {newStart:HH:mm}-{newEnd:HH:mm}] và ca [{existing.ShiftName} {existing.PlannedStartTime:hh\\:mm}-{existing.PlannedEndTime:hh\\:mm}].");
            }
        }

        // 3. Kiểm tra tổng thời gian làm việc các ca trong ngày không vượt quá 12 giờ
        if (totalDayHours > MaxDailyScheduleHours)
        {
            throw new BusinessException(
                "SCHEDULE_DAILY_HOURS_EXCEEDED",
                $"Tổng thời gian các ca trong ngày {workDate:dd/MM/yyyy} của nhân viên {employee.FullName} ({employee.EmployeeCode}) là {totalDayHours:0.#}h, vượt quá giới hạn tối đa 12h/ngày.");
        }
    }

    private static void EnsureWorkDateNotBeforeStartDate(Employee employee, DateTime workDate)
    {
        if (employee.StartDate.HasValue && workDate.Date < employee.StartDate.Value.Date)
        {
            throw new BusinessException(
                "WORK_DATE_BEFORE_START_DATE",
                $"Không thể phân ca cho nhân viên \"{employee.FullName}\" vào ngày {workDate:dd/MM/yyyy} trước ngày bắt đầu làm việc ({employee.StartDate.Value:dd/MM/yyyy}).");
        }
    }

    private async Task<bool> IsScheduleProtectedAsync(EmployeeSchedule schedule, CancellationToken cancellationToken)
    {
        if (schedule.Status == ScheduleStatus.Completed
            || schedule.CheckInTime.HasValue
            || schedule.CheckOutTime.HasValue
            || schedule.IsLeave
            || schedule.Status == ScheduleStatus.OnLeave)
        {
            return true;
        }

        try
        {
            await EnsureScheduleNotLockedByPaidPayslipAsync(schedule, cancellationToken);
            return false;
        }
        catch (BusinessException)
        {
            return true;
        }
    }

    private async Task EnsureScheduleNotLockedByPaidPayslipAsync(
        EmployeeSchedule schedule,
        CancellationToken cancellationToken)
    {
        if (schedule.PayslipId.HasValue
            && (schedule.Payslip == null || IsPayslipLocked(schedule.Payslip.Status)))
        {
            throw new BusinessException(
                "PAYSLIP_LOCKED",
                "Bản ghi chấm công đã bị khóa do kỳ lương của nhân viên đã được thanh toán.");
        }

        if (_payslipRepository != null)
        {
            await EnsurePeriodNotLockedByPaidPayslipAsync(
                schedule.EmployeeId,
                schedule.WorkDate,
                schedule.Employee?.FullName,
                cancellationToken);
        }
    }

    private async Task EnsurePeriodNotLockedByPaidPayslipAsync(
        Guid employeeId,
        DateTime workDate,
        string? employeeName,
        CancellationToken cancellationToken,
        Dictionary<string, bool>? lockCache = null)
    {
        if (_payslipRepository == null)
        {
            return;
        }

        string periodMonth = workDate.ToString("yyyy-MM");
        string periodKey = $"{employeeId:N}:{periodMonth}";
        bool isLocked;

        if (lockCache != null && lockCache.TryGetValue(periodKey, out bool cachedValue))
        {
            isLocked = cachedValue;
        }
        else
        {
            Payslip? periodPayslip = await _payslipRepository.GetByEmployeeAndPeriodAsync(
                employeeId,
                periodMonth,
                cancellationToken);

            isLocked = periodPayslip != null && IsPayslipLocked(periodPayslip.Status);
            if (lockCache != null)
            {
                lockCache[periodKey] = isLocked;
            }
        }

        if (isLocked)
        {
            string empLabel = string.IsNullOrWhiteSpace(employeeName)
                ? string.Empty
                : $" cho nhân viên \"{employeeName}\"";
            throw new BusinessException(
                "PAYSLIP_LOCKED",
                $"Kỳ lương tháng {workDate:MM/yyyy}{empLabel} đã được thanh toán, hệ thống đã khóa thao tác tạo/chỉnh sửa lịch làm việc và chấm công trong tháng này.");
        }
    }

    private static bool IsPayslipLocked(PayslipStatus status)
    {
        return status == PayslipStatus.Paid || status == PayslipStatus.Partial;
    }

    private async Task<Branch?> GetBranchPolicyAsync(Guid branchId, CancellationToken cancellationToken)
    {
        if (_branchRepository == null)
        {
            return null;
        }

        return await _branchRepository.GetByIdAsync(branchId, cancellationToken);
    }

    private string GetCurrentActorLabel()
    {
        if (_tenantContext.CurrentUserId != Guid.Empty)
        {
            return _tenantContext.CurrentUserId.ToString();
        }

        return "Manager";
    }

    private static int CalculateLateMinutes(DateTime actualCheckIn, DateTime plannedStart, Branch? policy)
    {
        if (actualCheckIn <= plannedStart)
        {
            return 0;
        }

        int rawLateMinutes = (int)(actualCheckIn - plannedStart).TotalMinutes;
        if (policy == null)
        {
            return rawLateMinutes;
        }

        if (policy.EnableLateThreshold && rawLateMinutes > policy.LateThresholdMinutes)
        {
            return rawLateMinutes;
        }

        return 0;
    }

    private static int CalculateEarlyLeaveMinutes(DateTime actualCheckOut, DateTime plannedEnd, Branch? policy)
    {
        if (actualCheckOut >= plannedEnd)
        {
            return 0;
        }

        int rawEarlyMinutes = (int)(plannedEnd - actualCheckOut).TotalMinutes;
        if (policy == null)
        {
            return rawEarlyMinutes;
        }

        if (policy.EnableEarlyLeaveThreshold && rawEarlyMinutes > policy.EarlyLeaveThresholdMinutes)
        {
            return rawEarlyMinutes;
        }

        return 0;
    }

    private static void CalculateWorkSummary(
        EmployeeSchedule schedule,
        DateTime actualCheckIn,
        DateTime actualCheckOut,
        DateTime plannedStart,
        DateTime plannedEnd,
        out decimal actualWorkHours,
        out int approvedOvertimeMinutes)
    {
        // Thời gian làm việc thực tế trong ca chỉ tính trong khung ca kế hoạch
        // (không cộng dồn giờ OT vào ActualWorkHours để tránh tính trùng lương chính + lương OT)
        DateTime effectiveStart = actualCheckIn < plannedStart ? plannedStart : actualCheckIn;
        DateTime effectiveEnd = actualCheckOut > plannedEnd ? plannedEnd : actualCheckOut;
        int inShiftMinutes = Math.Max(0, (int)(effectiveEnd - effectiveStart).TotalMinutes);
        decimal inShiftHours = Math.Round((decimal)inShiftMinutes / 60m, 2);

        // Không tự tiện tính OT khi check-in sớm hoặc về muộn khi chưa có đơn xin OT được duyệt (ScheduleRequestType.Overtime).
        // Chỉ khi có đơn OT được Chủ cửa hàng phê duyệt thì thời gian đi sớm / về muộn dôi ra ngoài khung ca mới được tính OT,
        // và tổng Giờ làm + OT không vượt quá 12h (720 phút)/ngày.
        int earlyExtraMinutes = actualCheckIn < plannedStart
            ? (int)(plannedStart - actualCheckIn).TotalMinutes
            : 0;
        int lateExtraMinutes = actualCheckOut > plannedEnd
            ? (int)(actualCheckOut - plannedEnd).TotalMinutes
            : 0;
        int extraOutsideMinutes = Math.Max(0, earlyExtraMinutes + lateExtraMinutes);

        int approvedOtMinutes = 0;
        bool hasApprovedOvertime = schedule.ApprovalType == "OVERTIME"
            || (schedule.ApprovalStatus == ScheduleApprovalStatus.Approved && schedule.OvertimeMinutes > 0);

        if (hasApprovedOvertime)
        {
            if (schedule.OvertimeMinutes > 0)
            {
                if (extraOutsideMinutes > 0)
                {
                    approvedOtMinutes = Math.Min(schedule.OvertimeMinutes, extraOutsideMinutes);
                }
                else
                {
                    approvedOtMinutes = schedule.OvertimeMinutes;
                }
            }
            else
            {
                approvedOtMinutes = extraOutsideMinutes;
            }

            int maxAllowedOtMinutes = Math.Max(0, MaxDailyTotalMinutes - inShiftMinutes);
            approvedOtMinutes = Math.Min(approvedOtMinutes, maxAllowedOtMinutes);
        }

        actualWorkHours = inShiftHours;
        approvedOvertimeMinutes = approvedOtMinutes;
    }

    private static EmployeeSchedule SelectPrimaryShiftForToday(
        IGrouping<Guid, EmployeeSchedule> employeeSchedules,
        DateTime today)
    {
        EmployeeSchedule? inProgressShift = employeeSchedules.FirstOrDefault(
            s => s.Status == ScheduleStatus.InProgress
                || (s.CheckInTime.HasValue && !s.CheckOutTime.HasValue));
        if (inProgressShift != null)
        {
            return inProgressShift;
        }

        EmployeeSchedule? upcomingTodayShift = employeeSchedules
            .Where(s => s.WorkDate.Date == today
                && s.Status != ScheduleStatus.Completed
                && s.Status != ScheduleStatus.OnLeave
                && !s.IsLeave)
            .OrderBy(s => s.PlannedStartTime)
            .FirstOrDefault();
        if (upcomingTodayShift != null)
        {
            return upcomingTodayShift;
        }

        return employeeSchedules
            .OrderByDescending(s => s.WorkDate)
            .ThenBy(s => s.PlannedStartTime)
            .First();
    }

    private static int GetCheckInShiftPriority(EmployeeSchedule schedule, DateTime vnNow)
    {
        DateTime start = schedule.WorkDate.Date.Add(schedule.PlannedStartTime);
        bool isOvernight = schedule.IsCheckInNextDay || schedule.PlannedEndTime < schedule.PlannedStartTime;
        DateTime end = isOvernight
            ? schedule.WorkDate.Date.AddDays(1).Add(schedule.PlannedEndTime)
            : schedule.WorkDate.Date.Add(schedule.PlannedEndTime);

        if (vnNow >= start && vnNow <= end)
        {
            return 0; // Đang diễn ra
        }

        if (start > vnNow)
        {
            return 1; // Sắp bắt đầu
        }

        return 2; // Đã qua giờ bắt đầu
    }

    private static bool MatchesSeriesFilter(
        EmployeeSchedule schedule,
        Guid? shiftConfigId,
        string? trimmedShiftName)
    {
        if (shiftConfigId.HasValue && shiftConfigId.Value != Guid.Empty && schedule.ShiftConfigId == shiftConfigId.Value)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(trimmedShiftName))
        {
            return string.Equals(schedule.ShiftName.Trim(), trimmedShiftName, StringComparison.OrdinalIgnoreCase);
        }

        return !shiftConfigId.HasValue || shiftConfigId.Value == Guid.Empty;
    }

    private static bool IsInRecurringSeries(
        EmployeeSchedule schedule,
        Guid? sourceScheduleId,
        Guid? matchShiftConfigId,
        string matchShiftName)
    {
        if (sourceScheduleId.HasValue && schedule.Id == sourceScheduleId.Value)
        {
            return true;
        }

        if (matchShiftConfigId.HasValue && matchShiftConfigId.Value != Guid.Empty && schedule.ShiftConfigId == matchShiftConfigId.Value)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(matchShiftName)
            && string.Equals(schedule.ShiftName.Trim(), matchShiftName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static T ResolveUpdatedValue<T>(T? requestedValue, T? configValue, T currentValue) where T : struct
    {
        if (requestedValue.HasValue)
        {
            return requestedValue.Value;
        }

        if (configValue.HasValue)
        {
            return configValue.Value;
        }

        return currentValue;
    }

    private async Task NotifyPublishedSchedulesAsync(
        IReadOnlyList<EmployeeSchedule> schedules,
        DateTime fromDate,
        DateTime toDate,
        CancellationToken cancellationToken)
    {
        try
        {
            string tenantId = _tenantContext.CurrentTenantId;
            IEnumerable<IGrouping<Guid, EmployeeSchedule>> groupsByEmployee = schedules.GroupBy(s => s.EmployeeId);

            foreach (IGrouping<Guid, EmployeeSchedule> group in groupsByEmployee)
            {
                string? userId = group.FirstOrDefault()?.Employee?.UserId;
                if (string.IsNullOrWhiteSpace(userId))
                {
                    Employee? employee = await _employeeRepository.GetByIdAsync(group.Key, cancellationToken);
                    userId = employee?.UserId;
                }

                if (string.IsNullOrWhiteSpace(userId))
                {
                    continue;
                }

                await _notificationService!.CreateAndPushAsync(
                    tenantId,
                    new[] { userId },
                    "SCHEDULE_PUBLISHED",
                    "Lịch làm việc mới",
                    $"Lịch làm việc mới ({group.Count()} ca) từ {fromDate:dd/MM/yyyy} đến {toDate:dd/MM/yyyy} đã được ban hành.",
                    "/employee/attendance",
                    cancellationToken);
            }
        }
        catch
        {
            // Không làm gián đoạn luồng ban hành lịch nếu lỗi thông báo
        }
    }

    private static string GetVietnameseDayLabel(DayOfWeek day)
    {
        switch (day)
        {
            case DayOfWeek.Monday:
                return "T2";
            case DayOfWeek.Tuesday:
                return "T3";
            case DayOfWeek.Wednesday:
                return "T4";
            case DayOfWeek.Thursday:
                return "T5";
            case DayOfWeek.Friday:
                return "T6";
            case DayOfWeek.Saturday:
                return "T7";
            case DayOfWeek.Sunday:
                return "CN";
            default:
                return string.Empty;
        }
    }

    private static HashSet<DayOfWeek> ParseDaysOfWeek(IEnumerable<string>? days)
    {
        var result = new HashSet<DayOfWeek>();
        if (days == null)
        {
            return result;
        }

        foreach (string raw in days)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string normalized = raw.Trim().ToUpperInvariant();
            switch (normalized)
            {
                case "T2":
                case "THỨ 2":
                case "THU 2":
                case "MONDAY":
                case "MON":
                case "2":
                    result.Add(DayOfWeek.Monday);
                    break;
                case "T3":
                case "THỨ 3":
                case "THU 3":
                case "TUESDAY":
                case "TUE":
                case "3":
                    result.Add(DayOfWeek.Tuesday);
                    break;
                case "T4":
                case "THỨ 4":
                case "THU 4":
                case "WEDNESDAY":
                case "WED":
                case "4":
                    result.Add(DayOfWeek.Wednesday);
                    break;
                case "T5":
                case "THỨ 5":
                case "THU 5":
                case "THURSDAY":
                case "THU":
                case "5":
                    result.Add(DayOfWeek.Thursday);
                    break;
                case "T6":
                case "THỨ 6":
                case "THU 6":
                case "FRIDAY":
                case "FRI":
                case "6":
                    result.Add(DayOfWeek.Friday);
                    break;
                case "T7":
                case "THỨ 7":
                case "THU 7":
                case "SATURDAY":
                case "SAT":
                case "7":
                    result.Add(DayOfWeek.Saturday);
                    break;
                case "CN":
                case "CHỦ NHẬT":
                case "CHU NHAT":
                case "SUNDAY":
                case "SUN":
                case "8":
                case "0":
                case "CNHAT":
                    result.Add(DayOfWeek.Sunday);
                    break;
                default:
                    if (Enum.TryParse<DayOfWeek>(raw, true, out DayOfWeek parsedDay))
                    {
                        result.Add(parsedDay);
                    }
                    break;
            }
        }

        return result;
    }

    private static List<ScheduleResponse> MapToResponseList(IEnumerable<EmployeeSchedule> schedules)
    {
        var responses = new List<ScheduleResponse>();
        foreach (EmployeeSchedule schedule in schedules)
        {
            responses.Add(MapToResponse(schedule));
        }

        return responses;
    }

    private static ScheduleResponse MapToResponse(EmployeeSchedule schedule)
    {
        return MapToResponse(schedule, null);
    }

    private static ScheduleResponse MapToResponse(EmployeeSchedule schedule, Branch? policy)
    {
        Branch? branchPolicy = policy ?? schedule.Branch;
        decimal? workUnits = null;
        if (schedule.Status == ScheduleStatus.Completed)
        {
            if (schedule.IsLeave && schedule.IsPaidLeave)
            {
                workUnits = 1.00m;
            }
            else if (!schedule.IsLeave)
            {
                workUnits = WorkdayConversionHelper.CalculateWorkUnits(schedule.ActualWorkHours, branchPolicy);
            }
        }

        return new ScheduleResponse(
            schedule.Id,
            schedule.EmployeeId,
            schedule.Employee?.EmployeeCode ?? string.Empty,
            schedule.Employee?.FullName ?? string.Empty,
            schedule.Employee?.AvatarUrl,
            schedule.BranchId,
            schedule.Branch?.Name,
            schedule.ShiftConfigId,
            schedule.WorkDate,
            schedule.ShiftCode,
            schedule.ShiftName,
            schedule.PlannedStartTime,
            schedule.PlannedEndTime,
            schedule.DurationHours,
            schedule.IsCheckInNextDay,
            schedule.CheckInTime,
            schedule.CheckOutTime,
            schedule.CheckInMethod,
            schedule.CheckInFaceImageUrl,
            schedule.FaceMatchScore,
            schedule.CheckOutMethod,
            schedule.CheckOutFaceImageUrl,
            schedule.LateMinutes,
            schedule.EarlyLeaveMinutes,
            schedule.OvertimeMinutes,
            schedule.ActualWorkHours,
            schedule.Status,
            schedule.ApprovalType,
            schedule.ApprovalStatus,
            schedule.ApprovalReason,
            schedule.ApprovedBy,
            schedule.ApprovedAt,
            schedule.CreatedAt,
            schedule.Employee?.UserId,
            workUnits);
    }

    #endregion
}
