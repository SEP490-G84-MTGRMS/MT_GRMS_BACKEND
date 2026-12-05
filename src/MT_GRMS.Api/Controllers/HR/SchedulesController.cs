using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Api.Middlewares;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.HR.Schedules;
using MT_GRMS.Application.HR.Schedules.Dtos;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Api.Controllers;

[Authorize(Roles = SystemRoles.HrAllStaffAndOwner)]
[ApiController]
[Route("api/schedules")]
[Route("api/employee-schedules")]
[RequiresStaffManagement]
public class SchedulesController : BaseApiController
{
    private readonly IScheduleService _scheduleService;
    private readonly ITenantContext _tenantContext;

    public SchedulesController(IScheduleService scheduleService, ITenantContext tenantContext)
    {
        _scheduleService = scheduleService;
        _tenantContext = tenantContext;
    }

    /// <summary>
    /// Tra cứu danh sách lịch làm việc theo chi nhánh, nhân viên, dải ngày và trạng thái
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpGet]
    public async Task<IActionResult> GetSchedules(
        [FromQuery] ScheduleQueryFilter filter,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<ScheduleResponse> result = await _scheduleService.GetListAsync(filter, cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<ScheduleResponse>>.Ok(result));
    }

    /// <summary>
    /// Tra cứu lịch làm việc cá nhân của tài khoản nhân viên đang đăng nhập
    /// </summary>
    [Authorize(Roles = SystemRoles.HrAllStaffAndOwner)]
    [HttpGet("my-schedule")]
    public async Task<IActionResult> GetMySchedule(
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        CancellationToken cancellationToken)
    {
        string? userId = ResolveCurrentUserId();
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Unauthorized(ApiResponse<object>.Fail("UNAUTHORIZED", "Không xác định được danh tính người dùng hiện tại."));
        }

        IReadOnlyList<ScheduleResponse> result = await _scheduleService.GetMySchedulesAsync(userId, fromDate, toDate, cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<ScheduleResponse>>.Ok(result));
    }

    /// <summary>
    /// Lấy chi tiết lịch làm việc theo ID
    /// </summary>
    [Authorize(Roles = SystemRoles.HrAllStaffAndOwner)]
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(
        Guid id,
        CancellationToken cancellationToken)
    {
        try
        {
            ScheduleResponse result = await _scheduleService.GetByIdAsync(id, cancellationToken);

            bool isOwnerOrAdmin = IsCurrentUserStoreOwner();
            if (!isOwnerOrAdmin)
            {
                string? currentUserId = ResolveCurrentUserId();
                if (string.IsNullOrWhiteSpace(currentUserId) || result.UserId != currentUserId)
                {
                    return StatusCode(
                        StatusCodes.Status403Forbidden,
                        ApiResponse<object>.Fail(ErrorCodes.Forbidden, "Bạn không có quyền truy cập ca làm việc của nhân sự khác."));
                }
            }

            return Ok(ApiResponse<ScheduleResponse>.Ok(result));
        }
        catch (NotFoundException ex)
        {
            return NotFound(ApiResponse<object>.Fail("NOT_FOUND", ex.Message));
        }
    }

    /// <summary>
    /// Phân ca làm việc đơn lẻ cho nhân viên
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpPost]
    public Task<IActionResult> Create(
        [FromBody] CreateScheduleItemRequest request,
        CancellationToken cancellationToken)
    {
        return ExecuteAsync(async () =>
        {
            ScheduleResponse result = await _scheduleService.CreateAsync(request, cancellationToken);
            return CreatedAtAction(
                nameof(GetById),
                new { id = result.Id },
                ApiResponse<ScheduleResponse>.Ok(result, "Tạo ca làm việc thành công."));
        }, defaultBusinessErrorCode: "SCHEDULE_CONFLICT");
    }

    /// <summary>
    /// Phân ca làm việc hàng loạt (Batch) theo tuần/tháng có kiểm tra chống xung đột thời gian
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpPost("batch")]
    public Task<IActionResult> BatchCreate(
        [FromBody] BatchCreateScheduleRequest request,
        CancellationToken cancellationToken)
    {
        return ExecuteAsync(async () =>
        {
            IReadOnlyList<ScheduleResponse> result = await _scheduleService.BatchCreateAsync(request, cancellationToken);
            return StatusCode(
                StatusCodes.Status201Created,
                ApiResponse<IReadOnlyList<ScheduleResponse>>.Ok(result, $"Phân ca hàng loạt thành công {result.Count} ca làm việc."));
        }, defaultBusinessErrorCode: "SCHEDULE_CONFLICT");
    }

    /// <summary>
    /// Đặt lịch lặp lại cho nhân viên đến ngày kết thúc chỉ định
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpPost("recurring")]
    public Task<IActionResult> CreateRecurring(
        [FromBody] CreateRecurringScheduleRequest request,
        CancellationToken cancellationToken)
    {
        return ExecuteAsync(async () =>
        {
            IReadOnlyList<ScheduleResponse> result = await _scheduleService.CreateRecurringAsync(request, cancellationToken);
            return StatusCode(
                StatusCodes.Status201Created,
                ApiResponse<IReadOnlyList<ScheduleResponse>>.Ok(result, $"Đăng ký lịch lặp lại thành công {result.Count} ca làm việc."));
        }, defaultBusinessErrorCode: "SCHEDULE_CONFLICT");
    }

    /// <summary>
    /// Lấy thông tin chuỗi ca lặp lại hàng tuần của nhân viên
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner + "," + SystemRoles.Employee)]
    [HttpGet("recurring-series")]
    public Task<IActionResult> GetRecurringSeries(
        [FromQuery] Guid employeeId,
        [FromQuery] Guid? shiftConfigId = null,
        [FromQuery] string? shiftName = null,
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(async () =>
        {
            RecurringSeriesResponse result = await _scheduleService.GetRecurringSeriesAsync(
                employeeId,
                shiftConfigId,
                shiftName,
                fromDate,
                toDate,
                cancellationToken);
            return Ok(ApiResponse<RecurringSeriesResponse>.Ok(result, "Lấy thông tin chuỗi ca lặp lại thành công."));
        }, defaultBusinessErrorCode: "BAD_REQUEST");
    }

    /// <summary>
    /// Đồng bộ cập nhật chuỗi ca lặp lại hàng tuần (cập nhật/thêm/bỏ các ca tương lai chưa chấm công)
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpPut("recurring-sync")]
    public Task<IActionResult> SyncRecurring(
        [FromBody] SyncRecurringScheduleRequest request,
        CancellationToken cancellationToken)
    {
        return ExecuteAsync(async () =>
        {
            SyncRecurringScheduleResponse result = await _scheduleService.SyncRecurringAsync(request, cancellationToken);
            return Ok(ApiResponse<SyncRecurringScheduleResponse>.Ok(result, "Đồng bộ chuỗi ca lặp lại thành công."));
        }, defaultBusinessErrorCode: "SCHEDULE_CONFLICT");
    }

    /// <summary>
    /// Cập nhật thông tin ca làm việc
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpPut("{id:guid}")]
    public Task<IActionResult> Update(
        Guid id,
        [FromBody] UpdateScheduleRequest request,
        CancellationToken cancellationToken)
    {
        return ExecuteAsync(async () =>
        {
            ScheduleResponse result = await _scheduleService.UpdateAsync(id, request, cancellationToken);
            return Ok(ApiResponse<ScheduleResponse>.Ok(result, "Cập nhật ca làm việc thành công."));
        }, defaultBusinessErrorCode: "BAD_REQUEST");
    }

    /// <summary>
    /// Xóa ca làm việc (chỉ xóa được ca chưa hoàn thành và chưa chấm công)
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpDelete("{id:guid}")]
    public Task<IActionResult> Delete(
        Guid id,
        CancellationToken cancellationToken)
    {
        return ExecuteAsync(async () =>
        {
            await _scheduleService.DeleteAsync(id, cancellationToken);
            return NoContent();
        }, defaultBusinessErrorCode: "BAD_REQUEST");
    }

    /// <summary>
    /// Ban hành ca làm việc (Publish) theo tuần cho chi nhánh
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpPost("publish")]
    public Task<IActionResult> Publish(
        [FromBody] PublishSchedulesRequest request,
        CancellationToken cancellationToken)
    {
        return ExecuteAsync(async () =>
        {
            PublishSchedulesResponse result = await _scheduleService.PublishAsync(request, cancellationToken);
            return Ok(ApiResponse<PublishSchedulesResponse>.Ok(result));
        }, defaultBusinessErrorCode: "BAD_REQUEST");
    }

    /// <summary>
    /// Chấm công thủ công (Đi làm, Nghỉ phép có lương, Nghỉ phép không lương)
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpPost("{id:guid}/attendance")]
    [HttpPut("{id:guid}/attendance")]
    public Task<IActionResult> RecordAttendance(
        Guid id,
        [FromBody] ManualAttendanceRequest request,
        CancellationToken cancellationToken)
    {
        return ExecuteAsync(async () =>
        {
            ScheduleResponse result = await _scheduleService.RecordManualAttendanceAsync(id, request, cancellationToken);
            return Ok(ApiResponse<ScheduleResponse>.Ok(result));
        }, defaultBusinessErrorCode: "BAD_REQUEST", catchUnhandledException: true);
    }

    /// <summary>
    /// Hủy chấm công và đưa ca làm việc về trạng thái chờ vào ca (Published)
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpPost("{id:guid}/attendance/reset")]
    [HttpDelete("{id:guid}/attendance")]
    public Task<IActionResult> ResetAttendance(
        Guid id,
        [FromBody] ResetAttendanceRequest? request,
        CancellationToken cancellationToken)
    {
        return ExecuteAsync(async () =>
        {
            ResetAttendanceResponse result = await _scheduleService.ResetManualAttendanceAsync(id, request, cancellationToken);
            return Ok(ApiResponse<ResetAttendanceResponse>.Ok(result, result.Message));
        }, defaultBusinessErrorCode: "BAD_REQUEST", catchUnhandledException: true);
    }

    /// <summary>
    /// Gửi phiếu yêu cầu (Xin nghỉ, Đổi ca, Chấm công sự cố, Xin OT) cho ca làm việc
    /// </summary>
    [HttpPost("{scheduleId:guid}/requests")]
    public async Task<IActionResult> CreateScheduleRequest(
        [FromRoute] Guid scheduleId,
        [FromBody] CreateScheduleApprovalRequestDto dto,
        [FromServices] IScheduleApprovalService approvalService,
        CancellationToken cancellationToken)
    {
        string currentUserId = GetRequiredClaimUserId();
        ScheduleApprovalRequestDto result = await approvalService.CreateRequestAsync(scheduleId, currentUserId, dto, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, ApiResponse<ScheduleApprovalRequestDto>.Ok(result, "Gửi yêu cầu thành công."));
    }

    /// <summary>
    /// Lấy danh sách toàn bộ các phiếu yêu cầu đã gửi của một ca làm việc
    /// </summary>
    [HttpGet("{scheduleId:guid}/requests")]
    public async Task<IActionResult> GetScheduleRequests(
        [FromRoute] Guid scheduleId,
        [FromServices] IScheduleApprovalService approvalService,
        CancellationToken cancellationToken)
    {
        string currentUserId = GetRequiredClaimUserId();
        bool isOwnerOrAdmin = User.IsInRole(SystemRoles.StoreOwner);
        IReadOnlyList<ScheduleApprovalRequestDto> result = await approvalService.GetRequestsByScheduleIdAsync(
            scheduleId,
            currentUserId,
            isOwnerOrAdmin,
            cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<ScheduleApprovalRequestDto>>.Ok(result));
    }

    /// <summary>
    /// Lấy danh sách vector khuôn mặt nhân viên trực ca trong ngày theo chi nhánh (phục vụ FaceMatcher tại POS)
    /// </summary>
    [HttpGet("face-id/today-descriptors")]
    public async Task<IActionResult> GetTodayStaffDescriptors(
        [FromQuery] Guid branchId,
        CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<TodayStaffDescriptorDto> result = await _scheduleService.GetTodayStaffDescriptorsAsync(branchId, cancellationToken);
            return Ok(ApiResponse<IReadOnlyList<TodayStaffDescriptorDto>>.Ok(result));
        }
        catch (Exception ex)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, ApiResponse<object>.Fail("INTERNAL_SERVER_ERROR", ex.Message));
        }
    }

    /// <summary>
    /// Nhân viên tự chấm công vào ca trực của chính mình (khi chưa đăng ký FaceID)
    /// </summary>
    [Authorize(Roles = SystemRoles.HrAllStaffAndOwner)]
    [HttpPost("{id:guid}/self-check-in")]
    public async Task<IActionResult> SelfCheckIn(
        Guid id,
        [FromBody] SelfCheckInRequest? request,
        CancellationToken cancellationToken)
    {
        try
        {
            ScheduleResponse result = await _scheduleService.SelfCheckInAsync(id, request, cancellationToken);
            return Ok(ApiResponse<ScheduleResponse>.Ok(result, "Chấm công vào ca thành công."));
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, ApiResponse<object>.Fail("FORBIDDEN", ex.Message));
        }
        catch (NotFoundException ex)
        {
            return NotFound(ApiResponse<object>.Fail("NOT_FOUND", ex.Message));
        }
        catch (BusinessException ex)
        {
            if (string.Equals(ex.ErrorCode, "ALREADY_CHECKED_IN", StringComparison.OrdinalIgnoreCase))
            {
                return Conflict(ApiResponse<object>.Fail(ex.ErrorCode, ex.Message));
            }

            string errorCode = ex.ErrorCode ?? "BAD_REQUEST";
            return BadRequest(ApiResponse<object>.Fail(errorCode, ex.Message));
        }
    }

    /// <summary>
    /// Điểm danh vào ca bằng FaceID từ Web POS
    /// </summary>
    [HttpPost("face-id/check-in")]
    public Task<IActionResult> CheckInFaceId(
        [FromBody] FaceIdCheckInRequest request,
        CancellationToken cancellationToken)
    {
        return ExecuteAsync(async () =>
        {
            ScheduleResponse result = await _scheduleService.CheckInFaceIdAsync(request, cancellationToken);
            return Ok(ApiResponse<ScheduleResponse>.Ok(result, "Điểm danh vào ca FaceID thành công."));
        }, defaultBusinessErrorCode: "BAD_REQUEST", catchUnhandledException: true);
    }

    /// <summary>
    /// Điểm danh ra ca bằng FaceID từ Web POS
    /// </summary>
    [HttpPost("face-id/check-out")]
    public Task<IActionResult> CheckOutFaceId(
        [FromBody] FaceIdCheckOutRequest request,
        CancellationToken cancellationToken)
    {
        return ExecuteAsync(async () =>
        {
            ScheduleResponse result = await _scheduleService.CheckOutFaceIdAsync(request, cancellationToken);
            return Ok(ApiResponse<ScheduleResponse>.Ok(result, "Điểm danh ra ca FaceID thành công."));
        }, defaultBusinessErrorCode: "BAD_REQUEST", catchUnhandledException: true);
    }

    private async Task<IActionResult> ExecuteAsync(
        Func<Task<IActionResult>> action,
        string defaultBusinessErrorCode = "BAD_REQUEST",
        bool catchUnhandledException = false)
    {
        try
        {
            return await action();
        }
        catch (NotFoundException ex)
        {
            return NotFound(ApiResponse<object>.Fail("NOT_FOUND", ex.Message));
        }
        catch (BusinessException ex)
        {
            string errorCode = ex.ErrorCode ?? defaultBusinessErrorCode;
            return BadRequest(ApiResponse<object>.Fail(errorCode, ex.Message));
        }
        catch (Exception ex) when (catchUnhandledException)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, ApiResponse<object>.Fail("INTERNAL_SERVER_ERROR", ex.Message));
        }
    }

    private string? ResolveCurrentUserId()
    {
        string? nameIdentifier = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!string.IsNullOrWhiteSpace(nameIdentifier))
        {
            return nameIdentifier;
        }

        string? subClaim = User.FindFirst("sub")?.Value;
        if (!string.IsNullOrWhiteSpace(subClaim))
        {
            return subClaim;
        }

        if (_tenantContext.CurrentUserId != Guid.Empty)
        {
            return _tenantContext.CurrentUserId.ToString();
        }

        return null;
    }

    private string GetRequiredClaimUserId()
    {
        string? currentUserId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (currentUserId == null)
        {
            throw new UnauthorizedAccessException("Không tìm thấy thông tin người dùng.");
        }

        return currentUserId;
    }

    private bool IsCurrentUserStoreOwner()
    {
        if (User.IsInRole(SystemRoles.StoreOwner))
        {
            return true;
        }

        string? currentRole = User.FindFirst(ClaimTypes.Role)?.Value;
        if (string.IsNullOrWhiteSpace(currentRole))
        {
            currentRole = User.FindFirst("role")?.Value;
        }

        if (string.IsNullOrWhiteSpace(currentRole))
        {
            currentRole = _tenantContext.CurrentRole;
        }

        return string.Equals(currentRole, SystemRoles.StoreOwner, StringComparison.OrdinalIgnoreCase);
    }
}
