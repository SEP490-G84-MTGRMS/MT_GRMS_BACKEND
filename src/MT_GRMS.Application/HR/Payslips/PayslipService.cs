using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MT_GRMS.Application.Branches;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Common;
using MT_GRMS.Application.Expenses;
using MT_GRMS.Application.HR.AttendancePolicies;
using MT_GRMS.Application.HR.Employees;
using MT_GRMS.Application.HR.Employees.Dtos;
using MT_GRMS.Application.HR.Payslips.Dtos;
using MT_GRMS.Application.HR.Schedules;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.HR.Payslips;

public class PayslipService : IPayslipService
{
    private const string DefaultConversionRulesJson =
        "[{\"id\":\"rule-1\",\"type\":\"range\",\"fromHours\":1,\"fromMinutes\":0,\"toHours\":4,\"toMinutes\":30,\"workUnits\":0.5,\"workUnitsLabel\":\"nửa công\"},{\"id\":\"rule-2\",\"type\":\"gte\",\"fromHours\":4,\"fromMinutes\":30,\"workUnits\":1,\"workUnitsLabel\":\"1 công\"}]";

    private static DateTime VnNow => VietnamTime.Now;

    private readonly IPayslipRepository _payslipRepository;
    private readonly IEmployeeRepository _employeeRepository;
    private readonly IScheduleRepository _scheduleRepository;
    private readonly IBranchRepository _branchRepository;
    private readonly ITenantContext _tenantContext;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICashbookService? _cashbookService;
    private readonly IExpenseRepository? _expenseRepository;
    private readonly INotificationService? _notificationService;

    public PayslipService(
        IPayslipRepository payslipRepository,
        IEmployeeRepository employeeRepository,
        IScheduleRepository scheduleRepository,
        IBranchRepository branchRepository,
        ITenantContext tenantContext,
        IUnitOfWork unitOfWork,
        ICashbookService? cashbookService = null,
        IExpenseRepository? expenseRepository = null,
        INotificationService? notificationService = null)
    {
        _payslipRepository = payslipRepository;
        _employeeRepository = employeeRepository;
        _scheduleRepository = scheduleRepository;
        _branchRepository = branchRepository;
        _tenantContext = tenantContext;
        _unitOfWork = unitOfWork;
        _cashbookService = cashbookService;
        _expenseRepository = expenseRepository;
        _notificationService = notificationService;
    }

    // ==================== Payroll Generation ====================

    public async Task<IReadOnlyList<PayslipResponse>> GenerateMonthlyPayrollAsync(
        GeneratePayrollBatchRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!TryParsePeriodMonth(
            request.PeriodMonth,
            out int periodYear,
            out int periodMonth,
            out DateTime startDateUtc,
            out DateTime endDateUtc))
        {
            throw new BusinessException("Định dạng kỳ tháng PeriodMonth không hợp lệ. Vui lòng nhập yyyy-MM (VD: 2026-11).");
        }

        IReadOnlyList<Employee> employees = await _employeeRepository.GetActiveEmployeesAsync(request.BranchId, cancellationToken);
        if (request.SalaryTypeFilter.HasValue)
        {
            employees = employees
                .Where(e => e.SalaryType == request.SalaryTypeFilter.Value)
                .ToList();
        }

        if (employees.Count == 0)
        {
            return Array.Empty<PayslipResponse>();
        }

        List<Guid> employeeIds = employees.Select(e => e.Id).ToList();

        IReadOnlyList<EmployeeSchedule> activeSchedulesInMonth = await _scheduleRepository.GetActiveSchedulesForEmployeesAsync(
            employeeIds, startDateUtc, endDateUtc, cancellationToken);
        HashSet<Guid> employeeIdsWithSchedules = activeSchedulesInMonth
            .Select(s => s.EmployeeId)
            .ToHashSet();

        IReadOnlyList<EmployeeSchedule> completedSchedules = await _scheduleRepository.GetCompletedSchedulesInPeriodAsync(
            employeeIds, startDateUtc, endDateUtc, cancellationToken);
        foreach (EmployeeSchedule schedule in completedSchedules)
        {
            employeeIdsWithSchedules.Add(schedule.EmployeeId);
        }

        IReadOnlyList<Payslip> existingPayslips = await _payslipRepository.GetByPeriodAndBranchAsync(
            request.PeriodMonth, request.BranchId, cancellationToken);
        Dictionary<Guid, Payslip> existingPayslipMap = existingPayslips.ToDictionary(p => p.EmployeeId);

        bool hasAnyPaidPayslip = existingPayslips.Any(p => p.Status == PayslipStatus.Paid);
        if (employeeIdsWithSchedules.Count == 0 && !hasAnyPaidPayslip)
        {
            throw new BusinessException(
                "NO_SCHEDULES_IN_PERIOD",
                $"Không có nhân viên nào có ca làm việc trong kỳ tháng {periodMonth:D2}/{periodYear} để khởi tạo hoặc tính lại bảng lương.");
        }

        int maxExistingSeq = existingPayslips
            .Select(p => ParsePayslipCodeSequence(p.PayslipCode))
            .DefaultIfEmpty(0)
            .Max();
        int maxStoredSeq = await _payslipRepository.GetMaxSequenceByPeriodMonthAsync(request.PeriodMonth, cancellationToken);
        int payslipCountInMonth = Math.Max(maxStoredSeq, maxExistingSeq);

        int defaultCalendarStandardDays = CalculateCalendarStandardDays(periodYear, periodMonth);
        var resultList = new List<Payslip>();
        string periodMonthShort = request.PeriodMonth.Replace("-", "").Substring(2);
        string tenantTag = BuildTenantTag(_tenantContext.CurrentTenantId);

        foreach (Employee employee in employees)
        {
            bool hasScheduleInPeriod = employeeIdsWithSchedules.Contains(employee.Id);
            bool hasExistingPayslip = existingPayslipMap.TryGetValue(employee.Id, out Payslip? existingPayslip);

            if (hasExistingPayslip && existingPayslip != null)
            {
                if (existingPayslip.Status == PayslipStatus.Paid)
                {
                    resultList.Add(existingPayslip);
                    continue;
                }

                // Nếu nhân viên không có bất kỳ ca làm việc nào trong kỳ tháng này thì xóa bỏ phiếu lương chưa thanh toán bị dư (nếu có) và bỏ qua
                if (!hasScheduleInPeriod)
                {
                    _payslipRepository.Delete(existingPayslip);
                    continue;
                }
            }
            else if (!hasScheduleInPeriod)
            {
                // Chỉ khởi tạo / tính lại bảng lương cho những nhân viên có ca làm việc trong kỳ tháng
                continue;
            }

            Branch? policy = await _branchRepository.GetByIdAsync(employee.BranchId, cancellationToken);

            decimal cashbookAdvance = 0m;
            if (existingPayslip != null)
            {
                cashbookAdvance = await GetPayslipAdvanceFromCashbookAsync(
                    employee.BranchId,
                    existingPayslip.Id,
                    existingPayslip.PayslipCode,
                    cancellationToken);
            }

            decimal employeeDebt = employee.DebtAmount > 0m ? employee.DebtAmount : 0m;
            decimal existingAdvanceDeduction = existingPayslip?.AdvanceDeduction ?? 0m;
            decimal currentDebt = Math.Max(Math.Max(employeeDebt, cashbookAdvance), existingAdvanceDeduction);
            if (currentDebt > employee.DebtAmount)
            {
                employee.DebtAmount = currentDebt;
                _employeeRepository.Update(employee);
            }

            Payslip payslip;
            if (existingPayslip != null)
            {
                payslip = existingPayslip;
                CalculateAndPopulatePayslip(
                    payslip,
                    employee,
                    activeSchedulesInMonth,
                    completedSchedules,
                    policy,
                    defaultCalendarStandardDays,
                    currentDebt);
                payslip.Note = request.Note ?? payslip.Note;
                payslip.UpdatedAt = VnNow;

                _payslipRepository.Update(payslip);
            }
            else
            {
                payslipCountInMonth++;
                string payslipCode = $"PL-{periodMonthShort}-{tenantTag}-{payslipCountInMonth:D4}";

                payslip = new Payslip
                {
                    Id = Guid.NewGuid(),
                    TenantId = _tenantContext.CurrentTenantId,
                    BranchId = employee.BranchId,
                    EmployeeId = employee.Id,
                    PayslipCode = payslipCode,
                    PeriodMonth = request.PeriodMonth,
                    Status = PayslipStatus.Unpaid,
                    Note = request.Note,
                    CreatedAt = VnNow
                };
                CalculateAndPopulatePayslip(
                    payslip,
                    employee,
                    activeSchedulesInMonth,
                    completedSchedules,
                    policy,
                    defaultCalendarStandardDays,
                    currentDebt);

                await _payslipRepository.AddAsync(payslip, cancellationToken);
            }

            resultList.Add(payslip);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (_notificationService != null)
        {
            foreach (Payslip payslip in resultList)
            {
                if (payslip.Status != PayslipStatus.Unpaid)
                {
                    continue;
                }

                await NotifyPayslipSafeAsync(
                    payslip.TenantId,
                    payslip.EmployeeId,
                    payslip.Employee?.UserId,
                    "PAYSLIP_GENERATED",
                    "Phiếu lương mới",
                    $"Phiếu lương kỳ {payslip.PeriodMonth} ({payslip.PayslipCode}) đã được tạo.",
                    cancellationToken);
            }
        }

        return resultList.Select(MapToResponse).ToList();
    }

    // ==================== Queries ====================

    public async Task<PagedResult<PayslipSummaryDto>> GetPayslipsPagedAsync(
        PayslipQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        var pagedResult = await _payslipRepository.GetPagedListAsync(filter, cancellationToken);
        IReadOnlyList<Payslip> items = pagedResult.Items;
        int totalCount = pagedResult.TotalCount;

        List<PayslipSummaryDto> dtos = items.Select(p => new PayslipSummaryDto(
            Id: p.Id,
            PayslipCode: p.PayslipCode,
            PeriodMonth: p.PeriodMonth,
            BranchId: p.BranchId,
            BranchName: p.Branch?.Name ?? string.Empty,
            EmployeeId: p.EmployeeId,
            EmployeeCode: p.Employee?.EmployeeCode ?? string.Empty,
            EmployeeName: p.Employee?.FullName ?? string.Empty,
            SalaryType: p.SalaryType,
            WorkedDays: p.WorkedDays,
            TotalWorkHours: p.TotalWorkHours,
            TotalEarnings: p.TotalEarnings,
            TotalDeductions: p.TotalDeductions,
            NetSalary: p.NetSalary,
            Status: p.Status,
            PaidAt: p.PaidAt,
            PaymentMethod: p.PaymentMethod.ToCodeString(),
            CashbookVoucherCode: p.CashbookVoucherCode
        )).ToList();

        int page = filter.Page > 0 ? filter.Page : 1;
        int pageSize = filter.PageSize > 0 ? filter.PageSize : 20;

        return new PagedResult<PayslipSummaryDto>
        {
            Items = dtos,
            Page = page,
            PageSize = pageSize,
            TotalItems = totalCount
        };
    }

    public async Task<PayslipResponse> GetPayslipByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        Payslip? payslip = await _payslipRepository.GetByIdAsync(id, cancellationToken);
        if (payslip == null)
        {
            throw new NotFoundException("Payslip", id);
        }

        return MapToResponse(payslip);
    }

    // ==================== Salary Advance & Payment ====================

    public async Task<PayslipResponse> AdvanceSalaryAsync(
        Guid id,
        SalaryAdvanceRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Amount <= 0 || request.Amount > 1_000_000_000m)
        {
            throw new BusinessException("Số tiền tạm ứng phải lớn hơn 0 và không vượt quá 1,000,000,000 VNĐ.");
        }

        Payslip? payslip = await _payslipRepository.GetByIdAsync(id, cancellationToken);
        if (payslip == null)
        {
            throw new NotFoundException("Payslip", id);
        }

        if (payslip.Status == PayslipStatus.Paid)
        {
            throw new BusinessException($"Phiếu lương {payslip.PayslipCode} đã thanh toán, không thể tạm ứng thêm.");
        }

        decimal maxAdvanceable = Math.Max(0m, payslip.TotalEarnings - payslip.SocialInsurance - payslip.TotalPenalty - payslip.AdvanceDeduction);
        if (maxAdvanceable <= 0m)
        {
            throw new BusinessException(
                $"Nhân viên chưa có lương đã làm được khả dụng để tạm ứng cho phiếu {payslip.PayslipCode}.");
        }

        if (request.Amount > maxAdvanceable)
        {
            throw new BusinessException(
                $"Số tiền tạm ứng ({request.Amount:N0} VNĐ) không được vượt quá tiền lương đã làm được còn lại ({maxAdvanceable:N0} VNĐ).");
        }

        Employee? employee = payslip.Employee ?? await _employeeRepository.GetByIdAsync(payslip.EmployeeId, cancellationToken);
        if (employee == null)
        {
            throw new NotFoundException("Employee", payslip.EmployeeId);
        }

        ResolvePaymentTimes(request.PaidAt, out _, out DateTime paidAtUtc);

        string method;
        if (string.IsNullOrWhiteSpace(request.PaymentMethod))
        {
            method = "CASH";
        }
        else
        {
            method = request.PaymentMethod.Trim().ToUpperInvariant();
        }

        string description;
        if (string.IsNullOrWhiteSpace(request.Note))
        {
            description = $"Tạm ứng lương kỳ {payslip.PeriodMonth} cho nhân viên {employee.FullName}";
        }
        else
        {
            description = request.Note.Trim();
        }

        if (_cashbookService == null)
        {
            throw new InvalidOperationException("Cashbook service is required to disburse a salary advance.");
        }

        FinanceAccount disbursedAccount = await _cashbookService.ResolveDisbursementAccountAsync(
            payslip.BranchId, method, request.CashbookAccountId, cancellationToken);
        await _cashbookService.DisburseCashAsync(
            disbursedAccount.Id,
            disbursedAccount.AccountType,
            request.Amount,
            "SALARY_ADVANCE",
            payslip.Id,
            payslip.PayslipCode,
            description,
            cancellationToken);

        await RecordSalaryExpenseVoucherAsync(
            payslip,
            employee.FullName,
            request.Amount,
            method,
            disbursedAccount,
            paidAtUtc,
            description,
            cancellationToken);

        employee.DebtAmount += request.Amount;
        _employeeRepository.Update(employee);

        decimal earningsAfterInsuranceAndPenalty = Math.Max(0m, payslip.TotalEarnings - payslip.SocialInsurance - payslip.TotalPenalty);
        payslip.AdvanceDeduction = Math.Min(employee.DebtAmount, earningsAfterInsuranceAndPenalty);
        payslip.RemainingDebt = Math.Max(0m, employee.DebtAmount - payslip.AdvanceDeduction);
        payslip.TotalDeductions = payslip.SocialInsurance + payslip.TotalPenalty + payslip.AdvanceDeduction;
        payslip.NetSalary = Math.Max(0m, payslip.TotalEarnings - payslip.TotalDeductions);
        _payslipRepository.Update(payslip);

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToResponse(payslip);
    }

    public async Task<PayslipResponse> PayPayslipAsync(
        Guid id,
        PayPayslipRequest request,
        CancellationToken cancellationToken = default)
    {
        Payslip? payslip = await _payslipRepository.GetByIdAsync(id, cancellationToken);
        if (payslip == null)
        {
            throw new NotFoundException("Payslip", id);
        }

        if (payslip.Status == PayslipStatus.Paid)
        {
            throw new BusinessException($"Phiếu lương {payslip.PayslipCode} đã được thanh toán trước đó.");
        }

        string method = request.PaymentMethod.Trim().ToUpper();
        ResolvePaymentTimes(request.PaidAt, out DateTime paidAtVn, out DateTime paidAtUtc);
        string employeeName = payslip.Employee?.FullName ?? payslip.EmployeeId.ToString();

        string description;
        if (string.IsNullOrWhiteSpace(request.Note))
        {
            description = $"Chi trả lương kỳ {payslip.PeriodMonth} cho nhân viên {employeeName}";
        }
        else
        {
            description = request.Note.Trim();
        }

        FinanceAccount? disbursedAccount = await DisbursePayslipCashbookAsync(
            payslip, method, request.CashbookAccountId, paidAtVn, description, cancellationToken);

        await RecordSalaryExpenseVoucherAsync(
            payslip,
            employeeName,
            payslip.NetSalary,
            method,
            disbursedAccount,
            paidAtUtc,
            description,
            cancellationToken);

        await MarkPayslipAsPaidAsync(payslip, method, paidAtVn, request.Note, cancellationToken);

        _payslipRepository.Update(payslip);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        await NotifyPayslipSafeAsync(
            payslip.TenantId,
            payslip.EmployeeId,
            payslip.Employee?.UserId,
            "PAYSLIP_PAID",
            "Đã thanh toán lương",
            $"Phiếu lương kỳ {payslip.PeriodMonth} số tiền {payslip.NetSalary:N0}đ đã được thanh toán ({payslip.CashbookVoucherCode}).",
            cancellationToken);

        return MapToResponse(payslip);
    }

    public async Task<BatchPayResultDto> BatchPayPayslipsAsync(
        BatchPayPayslipsRequest request,
        CancellationToken cancellationToken = default)
    {
        string method = request.PaymentMethod.Trim().ToUpper();
        var successList = new List<string>();
        var errors = new List<string>();
        var paidPayslips = new List<Payslip>();

        foreach (Guid id in request.PayslipIds)
        {
            Payslip? payslip = await _payslipRepository.GetByIdAsync(id, cancellationToken);
            if (payslip == null)
            {
                errors.Add($"Phiếu lương {id} không tồn tại.");
                continue;
            }

            if (payslip.Status == PayslipStatus.Paid)
            {
                errors.Add($"Phiếu lương {payslip.PayslipCode} đã được thanh toán trước đó.");
                continue;
            }

            ResolvePaymentTimes(request.PaidAt, out DateTime paidAtVn, out DateTime paidAtUtc);
            string employeeName = payslip.Employee?.FullName ?? payslip.EmployeeId.ToString();

            string description;
            if (string.IsNullOrWhiteSpace(request.Note))
            {
                description = $"Chi trả lương kỳ {payslip.PeriodMonth} cho nhân viên {employeeName}";
            }
            else
            {
                description = request.Note.Trim();
            }

            FinanceAccount? disbursedAccount;
            try
            {
                disbursedAccount = await DisbursePayslipCashbookAsync(
                    payslip, method, request.CashbookAccountId, paidAtVn, description, cancellationToken);
            }
            catch (Exception ex)
            {
                errors.Add($"Phiếu lương {payslip.PayslipCode}: {ex.Message}");
                continue;
            }

            await RecordSalaryExpenseVoucherAsync(
                payslip,
                employeeName,
                payslip.NetSalary,
                method,
                disbursedAccount,
                paidAtUtc,
                description,
                cancellationToken);

            await MarkPayslipAsPaidAsync(payslip, method, paidAtVn, request.Note, cancellationToken);

            _payslipRepository.Update(payslip);
            successList.Add(payslip.PayslipCode);
            paidPayslips.Add(payslip);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        foreach (Payslip paid in paidPayslips)
        {
            await NotifyPayslipSafeAsync(
                paid.TenantId,
                paid.EmployeeId,
                paid.Employee?.UserId,
                "PAYSLIP_PAID",
                "Đã thanh toán lương",
                $"Phiếu lương kỳ {paid.PeriodMonth} số tiền {paid.NetSalary:N0}đ đã được thanh toán ({paid.CashbookVoucherCode}).",
                cancellationToken);
        }

        return new BatchPayResultDto(
            TotalRequested: request.PayslipIds.Count,
            SuccessCount: successList.Count,
            FailedCount: errors.Count,
            PaidPayslipCodes: successList,
            Errors: errors
        );
    }

    public async Task<bool> DeletePayslipAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        Payslip? payslip = await _payslipRepository.GetByIdAsync(id, cancellationToken);
        if (payslip == null)
        {
            throw new NotFoundException("Payslip", id);
        }

        if (payslip.Status == PayslipStatus.Paid)
        {
            throw new BusinessException("Không được phép xóa phiếu lương đã ở trạng thái Đã thanh toán (Paid).");
        }

        _payslipRepository.Delete(payslip);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return true;
    }

    // ==================== 8-Step Payroll Calculation ====================

    private static void CalculateAndPopulatePayslip(
        Payslip target,
        Employee employee,
        IReadOnlyList<EmployeeSchedule> activeSchedulesInMonth,
        IReadOnlyList<EmployeeSchedule> completedSchedules,
        Branch? policy,
        int defaultCalendarStandardDays,
        decimal currentDebt)
    {
        // Bước 1: Tổng hợp lịch làm việc, ngày công chuẩn và số phút đi muộn / về sớm
        List<EmployeeSchedule> employeeSchedules = completedSchedules
            .Where(s => s.EmployeeId == employee.Id)
            .ToList();

        decimal standardDayHours = policy?.StandardDayHours ?? 8.00m;
        if (standardDayHours <= 0m)
        {
            standardDayHours = 8.00m;
        }

        var assignedScheduleIds = new HashSet<Guid>();
        foreach (EmployeeSchedule activeSchedule in activeSchedulesInMonth)
        {
            if (activeSchedule.EmployeeId == employee.Id)
            {
                assignedScheduleIds.Add(activeSchedule.Id);
            }
        }
        foreach (EmployeeSchedule completedSchedule in employeeSchedules)
        {
            assignedScheduleIds.Add(completedSchedule.Id);
        }

        int assignedShiftCount = assignedScheduleIds.Count;
        decimal standardDays = Math.Max((decimal)defaultCalendarStandardDays, (decimal)assignedShiftCount);

        var workingSchedules = new List<EmployeeSchedule>();
        var paidLeaveSchedules = new List<EmployeeSchedule>();
        var unpaidLeaveSchedules = new List<EmployeeSchedule>();

        foreach (EmployeeSchedule schedule in employeeSchedules)
        {
            bool isPaidLeave = IsPaidLeaveSchedule(schedule);
            bool isUnpaidLeave = IsUnpaidLeaveSchedule(schedule);

            if (schedule.Status == ScheduleStatus.Completed && !isPaidLeave && !isUnpaidLeave)
            {
                workingSchedules.Add(schedule);
            }

            if (isPaidLeave && schedule.ApprovalStatus == ScheduleApprovalStatus.Approved)
            {
                paidLeaveSchedules.Add(schedule);
            }

            if (isUnpaidLeave && schedule.ApprovalStatus == ScheduleApprovalStatus.Approved)
            {
                unpaidLeaveSchedules.Add(schedule);
            }
        }

        decimal totalWorkHours = workingSchedules.Sum(GetInShiftWorkHours);
        int totalShifts = workingSchedules.Count;
        decimal workedDays = CalculateWorkedDays(workingSchedules, totalWorkHours, standardDayHours, policy);
        decimal paidLeaveDays = (decimal)paidLeaveSchedules.Count;
        decimal unpaidLeaveDays = (decimal)unpaidLeaveSchedules.Count;
        int totalLateMinutes = workingSchedules.Sum(s => CalculateEffectiveLateMinutes(s, policy));
        int totalEarlyLeaveMinutes = workingSchedules.Sum(s => CalculateEffectiveEarlyLeaveMinutes(s, policy));

        // Bước 2: Tính đơn giá giờ và lương tăng ca (OT, trần tổng giờ làm + OT tối đa 12h/ca)
        decimal hourlyRate = CalculateHourlyRate(employee, standardDays, standardDayHours);
        decimal weekdayMultiplier = ParseOtMultiplier(employee.OtWeekday, 1.5m);
        decimal sundayMultiplier = ParseOtMultiplier(employee.OtSunday, 2.0m);

        decimal otHours = 0m;
        decimal overtimePay = 0m;
        foreach (EmployeeSchedule schedule in workingSchedules)
        {
            if (schedule.OvertimeMinutes <= 0 || schedule.ApprovalStatus != ScheduleApprovalStatus.Approved)
            {
                continue;
            }

            decimal inShiftHours = GetInShiftWorkHours(schedule);
            decimal maxAllowedOtHours = Math.Max(0m, 12.00m - inShiftHours);
            decimal rawOtHours = Math.Round((decimal)schedule.OvertimeMinutes / 60.00m, 2);
            decimal shiftOtHours = Math.Min(maxAllowedOtHours, rawOtHours);
            otHours += shiftOtHours;

            decimal multiplier = weekdayMultiplier;
            if (schedule.WorkDate.DayOfWeek == DayOfWeek.Sunday)
            {
                multiplier = sundayMultiplier;
            }

            overtimePay += Math.Round(shiftOtHours * hourlyRate * multiplier, 0, MidpointRounding.AwayFromZero);
        }

        // Bước 3: Làm tròn block 30 phút cho nhân viên lương giờ (Hourly) và tính lương cơ bản
        decimal roundedWorkHours = totalWorkHours;
        if (employee.SalaryType == SalaryType.Hourly)
        {
            roundedWorkHours = RoundTo30MinuteBlock(totalWorkHours);
        }

        decimal baseSalaryEarned;
        if (employee.SalaryType == SalaryType.Monthly)
        {
            if (standardDays > 0m)
            {
                baseSalaryEarned = Math.Round(
                    ((workedDays + paidLeaveDays) / standardDays) * employee.BaseRate,
                    0,
                    MidpointRounding.AwayFromZero);
            }
            else
            {
                baseSalaryEarned = 0m;
            }
        }
        else if (employee.SalaryType == SalaryType.Shift)
        {
            baseSalaryEarned = Math.Round(
                (totalShifts + paidLeaveDays) * employee.BaseRate,
                0,
                MidpointRounding.AwayFromZero);
        }
        else if (employee.SalaryType == SalaryType.Hourly)
        {
            baseSalaryEarned = Math.Round(
                (roundedWorkHours + (paidLeaveDays * standardDayHours)) * employee.BaseRate,
                0,
                MidpointRounding.AwayFromZero);
        }
        else
        {
            baseSalaryEarned = employee.BaseRate;
        }

        if (employee.SalaryType == SalaryType.Hourly)
        {
            totalWorkHours = roundedWorkHours;
        }

        // Bước 4: Tổng hợp phụ cấp cố định (từ Employee.AllowancesJson) và thưởng/phạt (từ EmployeeSchedules)
        List<EmployeeAllowanceDto> activeAllowances = EmployeeService.ParseAllowancesJson(employee.AllowancesJson);

        decimal totalAllowance = 0m;
        decimal totalBonus = 0m;
        decimal totalPenalty = 0m;
        List<Dictionary<string, object?>> allowanceItems = new List<Dictionary<string, object?>>();

        foreach (EmployeeAllowanceDto allowance in activeAllowances)
        {
            if (allowance.Amount <= 0m)
            {
                continue;
            }

            totalAllowance += allowance.Amount;
            allowanceItems.Add(new Dictionary<string, object?>
            {
                ["name"] = allowance.Name,
                ["amount"] = allowance.Amount,
                ["type"] = "Allowance"
            });
        }

        List<EmployeeSchedule> schedulesForAdjustments = CollectValidEmployeeSchedules(
            employee.Id,
            employeeSchedules,
            activeSchedulesInMonth);

        foreach (EmployeeSchedule schedule in schedulesForAdjustments)
        {
            bool hasScheduleAdjustments = schedule.BonusAmount > 0m
                || schedule.PenaltyAmount > 0m
                || !string.IsNullOrWhiteSpace(schedule.AdjustmentsJson);

            if (!hasScheduleAdjustments)
            {
                continue;
            }

            AppendScheduleAdjustments(
                schedule,
                ref totalBonus,
                ref totalPenalty,
                allowanceItems);
        }

        string? allowanceJson = null;
        if (allowanceItems.Count > 0)
        {
            allowanceJson = JsonSerializer.Serialize(allowanceItems);
        }

        // Bước 5: Tổng thu nhập trước khấu trừ
        decimal totalEarnings = baseSalaryEarned + overtimePay + totalAllowance + totalBonus;

        // Bước 6: Khấu trừ bảo hiểm bắt buộc (BHXH 8% + BHYT 1.5% + BHTN 1%) cho nhân viên lương tháng có HĐLĐ
        decimal socialInsurance = 0m;
        decimal insuranceBase = 0m;
        if (employee.SalaryType == SalaryType.Monthly && employee.HasLaborContract)
        {
            insuranceBase = employee.InsuranceBaseSalary ?? employee.BaseRate;
            if (insuranceBase > 0m)
            {
                decimal bhxh = Math.Round(insuranceBase * 0.08m, 0, MidpointRounding.AwayFromZero);
                decimal bhyt = Math.Round(insuranceBase * 0.015m, 0, MidpointRounding.AwayFromZero);
                decimal bhtn = Math.Round(insuranceBase * 0.01m, 0, MidpointRounding.AwayFromZero);
                socialInsurance = bhxh + bhyt + bhtn;
            }
            else
            {
                insuranceBase = 0m;
            }
        }

        // Bước 7: Khấu trừ tạm ứng và tính dư nợ còn lại
        decimal earningsAfterInsuranceAndPenalty = Math.Max(0m, totalEarnings - socialInsurance - totalPenalty);
        decimal advanceDeduction = 0m;
        decimal remainingDebt = 0m;

        if (currentDebt > 0m)
        {
            advanceDeduction = Math.Min(currentDebt, earningsAfterInsuranceAndPenalty);
            remainingDebt = Math.Max(0m, currentDebt - advanceDeduction);
        }

        // Bước 8: Tổng khấu trừ và lương thực lĩnh
        decimal totalDeductions = socialInsurance + totalPenalty + advanceDeduction;
        decimal netSalary = Math.Max(0m, totalEarnings - totalDeductions);

        target.Employee = employee;
        target.SalaryType = employee.SalaryType;
        target.BaseRate = employee.BaseRate;
        target.InsuranceBaseSalary = insuranceBase;
        target.StandardDays = standardDays;
        target.StandardDayHours = standardDayHours;
        target.WorkedDays = workedDays;
        target.TotalWorkHours = totalWorkHours;
        target.TotalShifts = totalShifts;
        target.OtHours = otHours;
        target.PaidLeaveDays = paidLeaveDays;
        target.UnpaidLeaveDays = unpaidLeaveDays;
        target.TotalLateMinutes = totalLateMinutes;
        target.TotalEarlyLeaveMinutes = totalEarlyLeaveMinutes;
        target.BaseSalaryEarned = baseSalaryEarned;
        target.OvertimePay = overtimePay;
        target.TotalAllowance = totalAllowance;
        target.TotalBonus = totalBonus;
        target.TotalPenalty = totalPenalty;
        target.AllowancesDetailJson = allowanceJson;
        target.TotalEarnings = totalEarnings;
        target.AdvanceDeduction = advanceDeduction;
        target.RemainingDebt = remainingDebt;
        target.SocialInsurance = socialInsurance;
        target.TotalDeductions = totalDeductions;
        target.NetSalary = netSalary;
        target.BankAccountNumber = employee.BankAccountNumber;
        target.BankName = employee.BankName;
        target.BankAccountHolder = employee.BankAccountHolder;
    }

    private static List<EmployeeSchedule> CollectValidEmployeeSchedules(
        Guid employeeId,
        List<EmployeeSchedule> completedEmployeeSchedules,
        IReadOnlyList<EmployeeSchedule> activeSchedulesInMonth)
    {
        List<EmployeeSchedule> result = new List<EmployeeSchedule>();
        HashSet<Guid> seenScheduleIds = new HashSet<Guid>();

        foreach (EmployeeSchedule schedule in completedEmployeeSchedules)
        {
            if (schedule.IsDeleted || schedule.Status == ScheduleStatus.Cancelled)
            {
                continue;
            }

            if (seenScheduleIds.Add(schedule.Id))
            {
                result.Add(schedule);
            }
        }

        foreach (EmployeeSchedule schedule in activeSchedulesInMonth)
        {
            if (schedule.EmployeeId != employeeId || schedule.IsDeleted || schedule.Status == ScheduleStatus.Cancelled)
            {
                continue;
            }

            if (seenScheduleIds.Add(schedule.Id))
            {
                result.Add(schedule);
            }
        }

        result.Sort((a, b) => a.WorkDate.CompareTo(b.WorkDate));
        return result;
    }

    private static void AppendScheduleAdjustments(
        EmployeeSchedule schedule,
        ref decimal totalBonus,
        ref decimal totalPenalty,
        List<Dictionary<string, object?>> allowanceItems)
    {
        bool parsedFromJson = false;

        if (!string.IsNullOrWhiteSpace(schedule.AdjustmentsJson))
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(schedule.AdjustmentsJson);
                if (document.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement element in document.RootElement.EnumerateArray())
                    {
                        if (element.ValueKind != JsonValueKind.Object)
                        {
                            continue;
                        }

                        ScheduleAdjustmentType? itemType = ReadAdjustmentType(element);
                        if (!itemType.HasValue)
                        {
                            continue;
                        }

                        int count = ReadIntProperty(element, "count", 1);
                        if (count <= 0)
                        {
                            count = 1;
                        }

                        decimal unitAmount = ReadDecimalProperty(element, "unitAmount", 0m);
                        decimal totalAmount = ReadDecimalProperty(element, "totalAmount", -1m);
                        if (totalAmount < 0m)
                        {
                            totalAmount = Math.Round(count * unitAmount, 0, MidpointRounding.AwayFromZero);
                        }

                        if (totalAmount <= 0m)
                        {
                            continue;
                        }

                        string defaultName;
                        if (itemType.Value == ScheduleAdjustmentType.Bonus)
                        {
                            totalBonus += totalAmount;
                            defaultName = "Thưởng ca";
                        }
                        else
                        {
                            totalPenalty += totalAmount;
                            defaultName = "Phạt ca";
                        }

                        string rawName = ReadStringProperty(element, "name");
                        string itemName = string.IsNullOrWhiteSpace(rawName) ? defaultName : rawName.Trim();
                        string countSuffix = count > 1 ? $" x{count}" : string.Empty;
                        string displayName = $"{itemName} ({schedule.WorkDate:dd/MM}){countSuffix}";

                        allowanceItems.Add(new Dictionary<string, object?>
                        {
                            ["name"] = displayName,
                            ["amount"] = totalAmount,
                            ["type"] = itemType.Value.ToString(),
                            ["count"] = count,
                            ["unitAmount"] = unitAmount
                        });
                        parsedFromJson = true;
                    }
                }
            }
            catch (JsonException)
            {
                parsedFromJson = false;
            }
        }

        if (parsedFromJson)
        {
            return;
        }

        if (schedule.BonusAmount > 0m)
        {
            totalBonus += schedule.BonusAmount;
            allowanceItems.Add(new Dictionary<string, object?>
            {
                ["name"] = $"Thưởng ca ({schedule.WorkDate:dd/MM})",
                ["amount"] = schedule.BonusAmount,
                ["type"] = ScheduleAdjustmentType.Bonus.ToString(),
                ["count"] = 1,
                ["unitAmount"] = schedule.BonusAmount
            });
        }

        if (schedule.PenaltyAmount > 0m)
        {
            totalPenalty += schedule.PenaltyAmount;
            allowanceItems.Add(new Dictionary<string, object?>
            {
                ["name"] = $"Phạt ca ({schedule.WorkDate:dd/MM})",
                ["amount"] = schedule.PenaltyAmount,
                ["type"] = ScheduleAdjustmentType.Penalty.ToString(),
                ["count"] = 1,
                ["unitAmount"] = schedule.PenaltyAmount
            });
        }
    }

    private static ScheduleAdjustmentType? ReadAdjustmentType(JsonElement element)
    {
        if (!TryGetPropertyCaseInsensitive(element, "type", out JsonElement typeElement))
        {
            return null;
        }

        if (typeElement.ValueKind == JsonValueKind.String)
        {
            string? rawType = typeElement.GetString();
            if (string.Equals(rawType, "Bonus", StringComparison.OrdinalIgnoreCase))
            {
                return ScheduleAdjustmentType.Bonus;
            }

            if (string.Equals(rawType, "Penalty", StringComparison.OrdinalIgnoreCase))
            {
                return ScheduleAdjustmentType.Penalty;
            }

            return null;
        }

        if (typeElement.ValueKind == JsonValueKind.Number && typeElement.TryGetInt32(out int numericType))
        {
            if (numericType == (int)ScheduleAdjustmentType.Bonus)
            {
                return ScheduleAdjustmentType.Bonus;
            }

            if (numericType == (int)ScheduleAdjustmentType.Penalty)
            {
                return ScheduleAdjustmentType.Penalty;
            }
        }

        return null;
    }

    private static string ReadStringProperty(JsonElement element, string propertyName)
    {
        if (TryGetPropertyCaseInsensitive(element, propertyName, out JsonElement prop)
            && prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString() ?? string.Empty;
        }

        return string.Empty;
    }

    private static int ReadIntProperty(JsonElement element, string propertyName, int defaultValue)
    {
        if (TryGetPropertyCaseInsensitive(element, propertyName, out JsonElement prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetInt32(out int value))
        {
            return value;
        }

        return defaultValue;
    }

    private static decimal ReadDecimalProperty(JsonElement element, string propertyName, decimal defaultValue)
    {
        if (TryGetPropertyCaseInsensitive(element, propertyName, out JsonElement prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetDecimal(out decimal value))
        {
            return value;
        }

        return defaultValue;
    }

    private static bool TryGetPropertyCaseInsensitive(
        JsonElement element,
        string propertyName,
        out JsonElement value)
    {
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static decimal CalculateHourlyRate(Employee employee, decimal standardDays, decimal standardDayHours)
    {
        if (employee.SalaryType == SalaryType.Monthly)
        {
            decimal totalStandardHours = standardDays * standardDayHours;
            if (totalStandardHours > 0m)
            {
                return Math.Round(employee.BaseRate / totalStandardHours, 2);
            }

            return 0m;
        }

        if (employee.SalaryType == SalaryType.Shift)
        {
            if (standardDayHours > 0m)
            {
                return Math.Round(employee.BaseRate / standardDayHours, 2);
            }

            return 0m;
        }

        if (employee.SalaryType == SalaryType.Hourly)
        {
            return employee.BaseRate;
        }

        return 0m;
    }

    // ==================== Public Calculation Utilities ====================

    /// <summary>
    /// Làm tròn giờ làm việc theo block 30 phút đối với nhân viên hưởng lương theo giờ (Hourly):
    /// - 0 đến 14 phút -> 0 phút (0.0h)
    /// - 15 đến 44 phút -> 30 phút (0.5h)
    /// - 45 đến 59 phút -> 60 phút (+1.0h)
    /// </summary>
    public static decimal RoundTo30MinuteBlock(decimal rawHours)
    {
        if (rawHours <= 0m)
        {
            return 0m;
        }

        long totalMinutes = (long)Math.Round(rawHours * 60m, MidpointRounding.AwayFromZero);
        long fullHours = totalMinutes / 60;
        long remainderMinutes = totalMinutes % 60;

        decimal fractionHours;
        if (remainderMinutes >= 45)
        {
            fractionHours = 1.0m;
        }
        else if (remainderMinutes >= 15)
        {
            fractionHours = 0.5m;
        }
        else
        {
            fractionHours = 0.0m;
        }

        return (decimal)fullHours + fractionHours;
    }

    public static int CalculateCalendarStandardDays(int year, int month)
    {
        int daysInMonth = DateTime.DaysInMonth(year, month);
        int sundays = 0;
        for (int day = 1; day <= daysInMonth; day++)
        {
            var date = new DateTime(year, month, day);
            if (date.DayOfWeek == DayOfWeek.Sunday)
            {
                sundays++;
            }
        }

        return daysInMonth - sundays;
    }

    // ==================== Cashbook, Expense & Schedule Locking Helpers ====================

    private async Task MarkPayslipAsPaidAsync(
        Payslip payslip,
        string method,
        DateTime paidAtVn,
        string? note,
        CancellationToken cancellationToken)
    {
        payslip.Status = PayslipStatus.Paid;
        payslip.PaidAt = paidAtVn;
        payslip.PaymentMethod = PayslipPaymentMethodExtensions.ParseOrDefault(method);
        payslip.PaidBy = _tenantContext.CurrentUserId.ToString();
        payslip.Note = note ?? payslip.Note;

        if (payslip.Employee != null)
        {
            if (payslip.AdvanceDeduction > 0)
            {
                payslip.Employee.DebtAmount = Math.Max(0, payslip.Employee.DebtAmount - payslip.AdvanceDeduction);
                _employeeRepository.Update(payslip.Employee);
            }

            payslip.RemainingDebt = Math.Max(0m, payslip.Employee.DebtAmount);
        }

        await LockEmployeeSchedulesForPaidPayslipAsync(payslip, cancellationToken);
    }

    private async Task NotifyPayslipSafeAsync(
        string tenantId,
        Guid employeeId,
        string? userId,
        string type,
        string title,
        string message,
        CancellationToken cancellationToken)
    {
        if (_notificationService == null)
        {
            return;
        }

        try
        {
            string? targetUserId = userId;
            if (string.IsNullOrWhiteSpace(targetUserId))
            {
                Employee? employee = await _employeeRepository.GetByIdAsync(employeeId, cancellationToken);
                targetUserId = employee?.UserId;
            }

            if (string.IsNullOrWhiteSpace(targetUserId))
            {
                return;
            }

            await _notificationService.CreateAndPushAsync(
                tenantId,
                new[] { targetUserId },
                type,
                title,
                message,
                "/employee/payroll",
                cancellationToken);
        }
        catch
        {
            // Không làm gián đoạn luồng tính/trả lương
        }
    }

    private async Task<decimal> GetPayslipAdvanceFromCashbookAsync(
        Guid branchId,
        Guid payslipId,
        string payslipCode,
        CancellationToken cancellationToken)
    {
        if (_cashbookService == null)
        {
            return 0m;
        }

        try
        {
            List<CashbookEntryResponse> entries = await _cashbookService.GetEntriesAsync(
                accountId: null,
                branchId: null,
                fromDate: null,
                toDate: null,
                page: 1,
                pageSize: 500,
                entryType: CashbookEntryType.Payment,
                sourceType: "SALARY_ADVANCE",
                keyword: null,
                ct: cancellationToken);

            decimal totalAdvance = 0m;
            foreach (CashbookEntryResponse entry in entries)
            {
                bool matchesSourceId = entry.SourceId == payslipId;
                bool matchesReferenceCode = string.Equals(entry.ReferenceCode, payslipCode, StringComparison.OrdinalIgnoreCase);
                bool matchesDescription = !string.IsNullOrWhiteSpace(entry.Description)
                    && entry.Description.Contains(payslipCode, StringComparison.OrdinalIgnoreCase);

                if (matchesSourceId || matchesReferenceCode || matchesDescription)
                {
                    totalAdvance += entry.Amount;
                }
            }

            return totalAdvance;
        }
        catch
        {
            return 0m;
        }
    }

    private async Task RecordSalaryExpenseVoucherAsync(
        Payslip payslip,
        string beneficiaryName,
        decimal amount,
        string method,
        FinanceAccount? account,
        DateTime paymentTimeUtc,
        string description,
        CancellationToken cancellationToken)
    {
        if (_expenseRepository == null || amount <= 0)
        {
            return;
        }

        FinanceAccountType effectiveSourceType = account?.AccountType ?? InferPaymentSourceType(method);
        bool isDeductible = amount < 5_000_000m || effectiveSourceType == FinanceAccountType.Bank;

        var voucher = new ExpenseVoucher
        {
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = payslip.BranchId,
            VoucherCode = $"EXP-{DateTime.UtcNow:yyyyMMddHHmmssfff}",
            BeneficiaryName = beneficiaryName,
            Category = "Salary",
            Amount = amount,
            Status = ExpenseVoucherStatus.Paid,
            Nature = FinancialNature.OperatingExpense,
            PaymentSourceType = effectiveSourceType,
            PaymentSourceAccountId = account?.Id,
            IsTaxDeductible = isDeductible,
            ExpenseDate = paymentTimeUtc,
            PaidAtUtc = paymentTimeUtc,
            ApprovedByUserId = _tenantContext.CurrentUserId,
            ApprovedAtUtc = DateTime.UtcNow,
            ReferenceCode = payslip.PayslipCode,
            Note = description,
            IsFlaggedAsSuspiciousSplit = false
        };

        await _expenseRepository.AddAsync(voucher, cancellationToken);
    }

    private async Task<FinanceAccount?> DisbursePayslipCashbookAsync(
        Payslip payslip,
        string method,
        Guid? cashbookAccountId,
        DateTime paidAtVn,
        string description,
        CancellationToken cancellationToken)
    {
        string fallbackVoucherCode = $"PC-{paidAtVn:yyyyMM}-{Random.Shared.Next(1000, 9999)}";
        if (payslip.NetSalary <= 0)
        {
            payslip.CashbookEntryId = null;
            payslip.CashbookVoucherCode = fallbackVoucherCode;
            return null;
        }

        if (_cashbookService == null)
        {
            throw new InvalidOperationException("Cashbook service is required to disburse a payslip.");
        }

        FinanceAccount account = await _cashbookService.ResolveDisbursementAccountAsync(
            payslip.BranchId, method, cashbookAccountId, cancellationToken);
        CashbookEntryResponse entry = await _cashbookService.DisburseCashAsync(
            account.Id,
            account.AccountType,
            payslip.NetSalary,
            "SALARY",
            payslip.Id,
            payslip.PayslipCode,
            description,
            cancellationToken);

        payslip.CashbookEntryId = entry.Id;
        payslip.CashbookVoucherCode = entry.EntryCode;
        return account;
    }

    private async Task LockEmployeeSchedulesForPaidPayslipAsync(
        Payslip payslip,
        CancellationToken cancellationToken)
    {
        if (!TryParsePeriodMonth(
            payslip.PeriodMonth,
            out _,
            out _,
            out DateTime startDateUtc,
            out DateTime endDateUtc))
        {
            return;
        }

        IReadOnlyList<EmployeeSchedule> employeeSchedules = await _scheduleRepository.GetByEmployeeAndDateRangeAsync(
            payslip.EmployeeId, startDateUtc, endDateUtc, cancellationToken);

        foreach (EmployeeSchedule schedule in employeeSchedules)
        {
            schedule.PayslipId = payslip.Id;
            // Tránh DbSet.Update(schedule) attach lại navigation từ AsNoTracking() gây xung đột tracking Branch/Employee.
            schedule.Employee = null;
            schedule.Branch = null;
            schedule.ShiftConfig = null;
            schedule.Payslip = null;
            _scheduleRepository.Update(schedule);
        }
    }

    // ==================== Parsing, Attendance & Mapping Helpers ====================

    private static bool TryParsePeriodMonth(
        string? periodMonth,
        out int year,
        out int month,
        out DateTime startDateUtc,
        out DateTime endDateUtc)
    {
        year = 0;
        month = 0;
        startDateUtc = default;
        endDateUtc = default;

        if (string.IsNullOrWhiteSpace(periodMonth))
        {
            return false;
        }

        string[] parts = periodMonth.Split('-');
        if (parts.Length != 2)
        {
            return false;
        }

        bool validYear = int.TryParse(parts[0], out year);
        bool validMonth = int.TryParse(parts[1], out month);
        if (!validYear || !validMonth)
        {
            return false;
        }

        startDateUtc = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        endDateUtc = startDateUtc.AddMonths(1).AddTicks(-1);
        return true;
    }

    private static void ResolvePaymentTimes(
        DateTime? requestedPaidAt,
        out DateTime paidAtVn,
        out DateTime paidAtUtc)
    {
        if (!requestedPaidAt.HasValue)
        {
            paidAtUtc = DateTime.UtcNow;
            paidAtVn = VietnamTime.Normalize(paidAtUtc);
            return;
        }

        DateTime requested = requestedPaidAt.Value;
        if (requested.Kind == DateTimeKind.Utc)
        {
            paidAtUtc = requested;
        }
        else if (requested.Kind == DateTimeKind.Local)
        {
            paidAtUtc = requested.ToUniversalTime();
        }
        else
        {
            paidAtUtc = DateTime.SpecifyKind(requested, DateTimeKind.Utc);
        }

        paidAtVn = VietnamTime.Normalize(paidAtUtc);
    }

    private static FinanceAccountType InferPaymentSourceType(string method)
    {
        string normalized = (method ?? string.Empty).Trim().ToUpperInvariant();
        bool isBankTransfer = normalized.Contains("BANK")
            || normalized.Contains("TRANSFER")
            || normalized.Contains("VIETQR")
            || normalized == "QR";

        if (isBankTransfer)
        {
            return FinanceAccountType.Bank;
        }

        return FinanceAccountType.Safe;
    }

    private static decimal ParseOtMultiplier(string? otRateStr, decimal fallbackMultiplier)
    {
        if (string.IsNullOrWhiteSpace(otRateStr))
        {
            return fallbackMultiplier;
        }

        string cleaned = otRateStr
            .Trim()
            .Replace("%", "")
            .Replace("x", "", StringComparison.OrdinalIgnoreCase)
            .Trim();

        if (decimal.TryParse(cleaned, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal parsedValue))
        {
            if (parsedValue >= 10m)
            {
                return Math.Round(parsedValue / 100m, 2);
            }

            if (parsedValue > 0m)
            {
                return Math.Round(parsedValue, 2);
            }
        }

        return fallbackMultiplier;
    }

    private static bool IsPaidLeaveSchedule(EmployeeSchedule schedule)
    {
        return string.Equals(schedule.ApprovalType, "PAID_LEAVE", StringComparison.OrdinalIgnoreCase)
               || string.Equals(schedule.CheckInMethod, "MANUAL_PAID_LEAVE", StringComparison.OrdinalIgnoreCase)
               || (schedule.IsLeave && schedule.IsPaidLeave);
    }

    private static bool IsUnpaidLeaveSchedule(EmployeeSchedule schedule)
    {
        return string.Equals(schedule.ApprovalType, "UNPAID_LEAVE", StringComparison.OrdinalIgnoreCase)
               || string.Equals(schedule.CheckInMethod, "MANUAL_UNPAID_LEAVE", StringComparison.OrdinalIgnoreCase)
               || (schedule.IsLeave && !schedule.IsPaidLeave);
    }

    private static decimal GetInShiftWorkHours(EmployeeSchedule schedule)
    {
        if (schedule.OvertimeMinutes > 0
            && schedule.DurationHours > 0
            && schedule.ApprovalStatus == ScheduleApprovalStatus.Approved)
        {
            decimal otHours = Math.Round((decimal)schedule.OvertimeMinutes / 60.00m, 2);
            bool actualIncludesOt = schedule.ActualWorkHours > schedule.DurationHours
                && Math.Abs(schedule.ActualWorkHours - (schedule.DurationHours + otHours)) < 0.05m;
            if (actualIncludesOt)
            {
                return schedule.DurationHours;
            }
        }

        return schedule.ActualWorkHours;
    }

    private static int CalculateEffectiveLateMinutes(EmployeeSchedule schedule, Branch? policy)
    {
        if (policy == null)
        {
            return schedule.LateMinutes;
        }

        if (!policy.EnableLateThreshold)
        {
            return 0;
        }

        if (schedule.CheckInTime.HasValue)
        {
            DateTime plannedStart = schedule.WorkDate.Date.Add(schedule.PlannedStartTime);
            int rawLateMinutes = 0;
            if (schedule.CheckInTime.Value > plannedStart)
            {
                rawLateMinutes = (int)(schedule.CheckInTime.Value - plannedStart).TotalMinutes;
            }

            return rawLateMinutes > policy.LateThresholdMinutes ? rawLateMinutes : 0;
        }

        return schedule.LateMinutes > policy.LateThresholdMinutes ? schedule.LateMinutes : 0;
    }

    private static int CalculateEffectiveEarlyLeaveMinutes(EmployeeSchedule schedule, Branch? policy)
    {
        if (policy == null)
        {
            return schedule.EarlyLeaveMinutes;
        }

        if (!policy.EnableEarlyLeaveThreshold)
        {
            return 0;
        }

        if (schedule.CheckOutTime.HasValue)
        {
            DateTime plannedEnd = schedule.WorkDate.Date.Add(schedule.PlannedEndTime);
            if (schedule.PlannedEndTime <= schedule.PlannedStartTime)
            {
                plannedEnd = plannedEnd.AddDays(1);
            }

            int rawEarlyMinutes = 0;
            if (schedule.CheckOutTime.Value < plannedEnd)
            {
                rawEarlyMinutes = (int)(plannedEnd - schedule.CheckOutTime.Value).TotalMinutes;
            }

            return rawEarlyMinutes > policy.EarlyLeaveThresholdMinutes ? rawEarlyMinutes : 0;
        }

        return schedule.EarlyLeaveMinutes > policy.EarlyLeaveThresholdMinutes ? schedule.EarlyLeaveMinutes : 0;
    }

    private static decimal CalculateWorkedDays(
        IReadOnlyList<EmployeeSchedule> workingSchedules,
        decimal totalWorkHours,
        decimal standardDayHours,
        Branch? policy)
    {
        bool shouldConvertHoursToDays = policy == null || policy.IsConvertHoursToDays;
        if (shouldConvertHoursToDays)
        {
            decimal convertedDays = 0m;
            IEnumerable<IGrouping<DateTime, EmployeeSchedule>> schedulesByDate = workingSchedules
                .GroupBy(s => s.WorkDate.Date);

            foreach (IGrouping<DateTime, EmployeeSchedule> dayGroup in schedulesByDate)
            {
                decimal dayHours = dayGroup.Sum(GetInShiftWorkHours);
                convertedDays += WorkdayConversionHelper.CalculateWorkUnits(dayHours, policy);
            }

            return Math.Round(convertedDays, 2);
        }

        if (standardDayHours > 0m)
        {
            return Math.Round(totalWorkHours / standardDayHours, 2);
        }

        return 0m;
    }

    private static PayslipResponse MapToResponse(Payslip payslip)
    {
        decimal bhxhAmount = 0m;
        decimal bhytAmount = 0m;
        decimal bhtnAmount = 0m;

        if (payslip.SocialInsurance > 0 && payslip.SalaryType == SalaryType.Monthly)
        {
            decimal insuranceBase = payslip.InsuranceBaseSalary > 0
                ? payslip.InsuranceBaseSalary
                : payslip.BaseRate;
            bhxhAmount = Math.Round(insuranceBase * 0.08m, 0, MidpointRounding.AwayFromZero);
            bhytAmount = Math.Round(insuranceBase * 0.015m, 0, MidpointRounding.AwayFromZero);
            bhtnAmount = Math.Round(insuranceBase * 0.01m, 0, MidpointRounding.AwayFromZero);
        }

        return new PayslipResponse(
            Id: payslip.Id,
            PayslipCode: payslip.PayslipCode,
            PeriodMonth: payslip.PeriodMonth,
            BranchId: payslip.BranchId,
            BranchName: payslip.Branch?.Name ?? string.Empty,
            EmployeeId: payslip.EmployeeId,
            EmployeeCode: payslip.Employee?.EmployeeCode ?? string.Empty,
            EmployeeName: payslip.Employee?.FullName ?? string.Empty,
            SalaryType: payslip.SalaryType,
            BaseRate: payslip.BaseRate,
            StandardDays: payslip.StandardDays,
            StandardDayHours: payslip.StandardDayHours,
            WorkedDays: payslip.WorkedDays,
            TotalWorkHours: payslip.TotalWorkHours,
            TotalShifts: payslip.TotalShifts,
            OtHours: payslip.OtHours,
            PaidLeaveDays: payslip.PaidLeaveDays,
            UnpaidLeaveDays: payslip.UnpaidLeaveDays,
            TotalLateMinutes: payslip.TotalLateMinutes,
            TotalEarlyLeaveMinutes: payslip.TotalEarlyLeaveMinutes,
            BaseSalaryEarned: payslip.BaseSalaryEarned,
            OvertimePay: payslip.OvertimePay,
            TotalAllowance: payslip.TotalAllowance,
            AllowancesDetailJson: payslip.AllowancesDetailJson,
            TotalEarnings: payslip.TotalEarnings,
            AdvanceDeduction: payslip.AdvanceDeduction,
            RemainingDebt: payslip.RemainingDebt,
            SocialInsurance: payslip.SocialInsurance,
            BhxhAmount: bhxhAmount,
            BhytAmount: bhytAmount,
            BhtnAmount: bhtnAmount,
            TotalDeductions: payslip.TotalDeductions,
            NetSalary: payslip.NetSalary,
            Status: payslip.Status,
            PaidAt: payslip.PaidAt,
            PaymentMethod: payslip.PaymentMethod.ToCodeString(),
            PaidBy: payslip.PaidBy,
            BankAccountNumber: payslip.BankAccountNumber,
            BankName: payslip.BankName,
            BankAccountHolder: payslip.BankAccountHolder,
            CashbookEntryId: payslip.CashbookEntryId,
            CashbookVoucherCode: payslip.CashbookVoucherCode,
            Note: payslip.Note,
            CreatedAt: payslip.CreatedAt,
            UserId: payslip.Employee?.UserId,
            OtWeekday: payslip.Employee?.OtWeekday ?? "150%",
            OtSunday: payslip.Employee?.OtSunday ?? "200%",
            InsuranceBaseSalary: payslip.InsuranceBaseSalary,
            TotalBonus: payslip.TotalBonus,
            TotalPenalty: payslip.TotalPenalty
        );
    }

    private static int ParsePayslipCodeSequence(string? payslipCode)
    {
        if (string.IsNullOrWhiteSpace(payslipCode))
        {
            return 0;
        }

        int dashIdx = payslipCode.LastIndexOf('-');
        if (dashIdx < 0 || dashIdx + 1 >= payslipCode.Length)
        {
            return 0;
        }

        if (int.TryParse(payslipCode.AsSpan(dashIdx + 1), out int sequence))
        {
            return sequence;
        }

        return 0;
    }

    private static string BuildTenantTag(string? tenantId)
    {
        string normalized = (tenantId ?? string.Empty).Trim().ToUpperInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash.AsSpan(0, 3));
    }
}
