using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Api.Filters;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.HR.WorkShifts;
using MT_GRMS.Application.HR.WorkShifts.Dtos;
using MT_GRMS.Application.PosShifts.Dtos;
using MT_GRMS.Domain.Constants;

namespace MT_GRMS.Api.Controllers.HR;

[ApiController]
[Authorize(Roles = SystemRoles.HrAllStaffAndOwner)]
[Route("api/hr/work-shifts")]
public class EmployeeWorkShiftsController : BaseApiController
{
    private readonly IEmployeeWorkShiftService _workShiftService;
    private readonly ITenantContext _tenantContext;

    public EmployeeWorkShiftsController(
        IEmployeeWorkShiftService workShiftService,
        ITenantContext tenantContext)
    {
        _workShiftService = workShiftService;
        _tenantContext = tenantContext;
    }

    /// <summary>
    /// Kiểm tra điều kiện mở ca / bán hàng / đóng ca của nhân viên theo lịch chấm công HR & OT đã duyệt.
    /// </summary>
    [HttpGet("eligibility")]
    public async Task<ActionResult<ApiResponse<CashierShiftEligibilityDto>>> CheckEligibility(
        [FromQuery] Guid? branchId,
        CancellationToken cancellationToken)
    {
        if (_tenantContext.CurrentUserId == Guid.Empty) return Unauthorized();

        var targetBranchId = branchId.HasValue && branchId.Value != Guid.Empty
            ? branchId.Value
            : (_tenantContext.CurrentBranchId ?? Guid.Empty);
        if (targetBranchId == Guid.Empty)
        {
            return BadRequest(ApiResponse<CashierShiftEligibilityDto>.Fail("REQUIRED_BRANCH_ID", "Vui lòng cung cấp branchId chi nhánh hợp lệ."));
        }

        var result = await _workShiftService.CheckEligibilityAsync(
            targetBranchId,
            _tenantContext.CurrentUserId,
            _tenantContext.CurrentRole,
            cancellationToken);

        return Ok(ApiResponse<CashierShiftEligibilityDto>.Ok(result));
    }

    /// <summary>
    /// Lấy danh sách két quầy (Till) của chi nhánh kèm trạng thái đang trống/đang dùng để nhân viên chọn khi mở ca.
    /// </summary>
    [HttpGet("tills")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<WorkShiftTillOptionDto>>>> GetBranchTills(
        [FromQuery] Guid? branchId,
        CancellationToken cancellationToken)
    {
        if (_tenantContext.CurrentUserId == Guid.Empty) return Unauthorized();

        var targetBranchId = branchId.HasValue && branchId.Value != Guid.Empty
            ? branchId.Value
            : (_tenantContext.CurrentBranchId ?? Guid.Empty);
        if (targetBranchId == Guid.Empty)
        {
            return BadRequest(ApiResponse<IReadOnlyList<WorkShiftTillOptionDto>>.Fail("REQUIRED_BRANCH_ID", "Vui lòng cung cấp branchId chi nhánh hợp lệ."));
        }

        var tills = await _workShiftService.GetBranchTillsForOpenAsync(targetBranchId, cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<WorkShiftTillOptionDto>>.Ok(tills));
    }

    /// <summary>
    /// Lấy phiếu tổng hợp ca làm việc đang mở của tài khoản hiện tại tại chi nhánh.
    /// </summary>
    [HttpGet("active")]
    public async Task<ActionResult<ApiResponse<WorkShiftHandoverSummaryDto?>>> GetActiveWorkShift(
        [FromQuery] Guid? branchId,
        CancellationToken cancellationToken)
    {
        if (_tenantContext.CurrentUserId == Guid.Empty) return Unauthorized();

        var targetBranchId = branchId.HasValue && branchId.Value != Guid.Empty
            ? branchId.Value
            : (_tenantContext.CurrentBranchId ?? Guid.Empty);
        if (targetBranchId == Guid.Empty)
        {
            return BadRequest(ApiResponse<WorkShiftHandoverSummaryDto?>.Fail("REQUIRED_BRANCH_ID", "Vui lòng cung cấp branchId chi nhánh hợp lệ."));
        }

        var summary = await _workShiftService.GetActiveWorkShiftAsync(targetBranchId, _tenantContext.CurrentUserId, cancellationToken);
        return Ok(ApiResponse<WorkShiftHandoverSummaryDto?>.Ok(summary));
    }

    /// <summary>
    /// Lấy phiếu bàn giao ca 4 khối (Bán hàng, Phiếu thu, Phiếu chi, Trả hàng) theo ID ca.
    /// </summary>
    [HttpGet("{id:guid}/handover-summary")]
    public async Task<ActionResult<ApiResponse<WorkShiftHandoverSummaryDto>>> GetHandoverSummary(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        var summary = await _workShiftService.GetHandoverSummaryAsync(id, _tenantContext.CurrentUserId, _tenantContext.CurrentRole, cancellationToken);
        return Ok(ApiResponse<WorkShiftHandoverSummaryDto>.Ok(summary));
    }

    /// <summary>
    /// Mở ca làm việc mới cho nhân viên (tự gán két quầy FinanceAccounts & liên kết lịch HR).
    /// </summary>
    [HttpPost("open")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<WorkShiftHandoverSummaryDto>>> OpenWorkShift(
        [FromBody] OpenEmployeeWorkShiftRequest request,
        CancellationToken cancellationToken)
    {
        if (_tenantContext.CurrentUserId == Guid.Empty) return Unauthorized();

        var summary = await _workShiftService.OpenWorkShiftAsync(
            _tenantContext.CurrentUserId,
            _tenantContext.CurrentRole,
            request,
            cancellationToken);

        return Ok(ApiResponse<WorkShiftHandoverSummaryDto>.Ok(summary, "Mở ca làm việc thành công."));
    }

    /// <summary>
    /// Chốt ca làm việc, khóa số liệu 4 khối và phân bổ tiền để lại két / nộp két sắt.
    /// </summary>
    [HttpPost("{id:guid}/close")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<WorkShiftHandoverSummaryDto>>> CloseWorkShift(
        [FromRoute] Guid id,
        [FromBody] CloseEmployeeWorkShiftRequest request,
        CancellationToken cancellationToken)
    {
        if (_tenantContext.CurrentUserId == Guid.Empty) return Unauthorized();

        var summary = await _workShiftService.CloseWorkShiftAsync(
            id,
            _tenantContext.CurrentUserId,
            _tenantContext.CurrentRole,
            request,
            cancellationToken);

        return Ok(ApiResponse<WorkShiftHandoverSummaryDto>.Ok(summary, "Chốt ca làm việc thành công."));
    }
}
