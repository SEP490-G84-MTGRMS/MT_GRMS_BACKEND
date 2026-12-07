using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Api.Middlewares;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.DTOs;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Application.HR.Schedules;
using MT_GRMS.Application.HR.Schedules.Dtos;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Api.Controllers;

[Authorize(Roles = SystemRoles.HrAllStaffAndOwner)]
[ApiController]
[Route("api/schedule-approval-requests")]
[RequiresStaffManagement]
public class ScheduleApprovalRequestsController : BaseApiController
{
    private const int MaxEvidenceFileCount = 10;
    private const long MaxEvidenceFileSizeBytes = 5 * 1024 * 1024;
    private static readonly HashSet<string> AllowedEvidenceExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp" };

    private readonly IScheduleApprovalService _approvalService;

    public ScheduleApprovalRequestsController(IScheduleApprovalService approvalService)
    {
        _approvalService = approvalService;
    }

    /// <summary>
    /// Tạo mới phiếu yêu cầu (Xin nghỉ, Đổi ca, Sự cố chấm công, Làm thêm OT)
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> CreateRequest(
        [FromBody] CreateScheduleApprovalRequestDto dto,
        [FromQuery] Guid? scheduleId,
        CancellationToken cancellationToken)
    {
        Guid? resolvedScheduleId = dto.ScheduleId ?? scheduleId;
        if (!resolvedScheduleId.HasValue)
        {
            throw new ArgumentException("Vui lòng cung cấp mã ca làm việc (ScheduleId).");
        }

        ScheduleApprovalRequestDto result = await _approvalService.CreateRequestAsync(
            resolvedScheduleId.Value,
            GetRequiredUserId(),
            dto,
            cancellationToken);
        return StatusCode(StatusCodes.Status201Created, ApiResponse<ScheduleApprovalRequestDto>.Ok(result, "Gửi phiếu yêu cầu thành công."));
    }

    /// <summary>
    /// Tải nhiều tệp hình ảnh bằng chứng / minh chứng lên Cloudinary
    /// </summary>
    [HttpPost("upload-evidences")]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> UploadEvidenceImages(
        List<IFormFile> files,
        [FromServices] ICloudinaryService cloudinaryService,
        CancellationToken cancellationToken)
    {
        if (files == null || files.Count == 0)
        {
            return BadRequest(ApiResponse<object>.Fail("NO_FILES", "Vui lòng chọn ít nhất một tệp ảnh."));
        }

        if (files.Count > MaxEvidenceFileCount)
        {
            return BadRequest(ApiResponse<object>.Fail("TOO_MANY_FILES", "Chỉ được phép tải lên tối đa 10 ảnh trong một lần gửi."));
        }

        var urls = new List<string>();
        foreach (IFormFile file in files)
        {
            if (file.Length == 0)
            {
                continue;
            }

            if (file.Length > MaxEvidenceFileSizeBytes)
            {
                return BadRequest(ApiResponse<object>.Fail("FILE_TOO_LARGE", $"Tệp {file.FileName} vượt quá dung lượng tối đa 5MB."));
            }

            string extension = Path.GetExtension(file.FileName);
            if (string.IsNullOrWhiteSpace(extension) || !AllowedEvidenceExtensions.Contains(extension))
            {
                return BadRequest(ApiResponse<object>.Fail("INVALID_FORMAT", $"Tệp {file.FileName} có định dạng không được hỗ trợ (.jpg, .jpeg, .png, .webp)."));
            }

            await using Stream stream = file.OpenReadStream();
            ImageUploadResponseDto uploadResult = await cloudinaryService.UploadImageAsync(
                stream,
                file.FileName,
                "mtgrms/schedule-requests",
                cancellationToken);
            urls.Add(uploadResult.Url);
        }

        return Ok(ApiResponse<IReadOnlyList<string>>.Ok(urls, $"Đã tải lên {urls.Count} ảnh thành công."));
    }

    /// <summary>
    /// Lấy danh sách các yêu cầu có bộ lọc (Chi nhánh, Loại đơn, Trạng thái) cho Quản lý / Chủ cửa hàng
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpGet]
    public async Task<IActionResult> GetAllRequests(
        [FromQuery] Guid? branchId,
        [FromQuery] ScheduleRequestType? requestType,
        [FromQuery] ScheduleApprovalStatus? status,
        CancellationToken cancellationToken)
    {
        PendingApprovalRequestsResponse result = await _approvalService.GetAllRequestsAsync(branchId, requestType, status, cancellationToken);
        return Ok(ApiResponse<PendingApprovalRequestsResponse>.Ok(result));
    }

    /// <summary>
    /// Lấy danh sách các yêu cầu đang chờ phê duyệt (Pending) cho Quản lý / Chủ cửa hàng
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpGet("pending")]
    public async Task<IActionResult> GetPendingRequests(
        [FromQuery] Guid? branchId,
        [FromQuery] ScheduleRequestType? requestType,
        CancellationToken cancellationToken)
    {
        PendingApprovalRequestsResponse result = await _approvalService.GetPendingRequestsAsync(branchId, requestType, cancellationToken);
        return Ok(ApiResponse<PendingApprovalRequestsResponse>.Ok(result));
    }

    /// <summary>
    /// Đồng nghiệp xác nhận đồng ý hoặc từ chối đổi ca làm việc (Peer Confirmation)
    /// </summary>
    [HttpPost("{requestId:guid}/peer-confirm")]
    public async Task<IActionResult> PeerConfirmShiftSwap(
        [FromRoute] Guid requestId,
        [FromBody] PeerConfirmShiftSwapDto dto,
        CancellationToken cancellationToken)
    {
        bool success = await _approvalService.PeerConfirmShiftSwapAsync(requestId, GetRequiredUserId(), dto, cancellationToken);
        string message = dto.IsAgreed ? "Đã đồng ý đổi ca làm việc." : "Đã từ chối đổi ca.";
        return Ok(ApiResponse<bool>.Ok(success, message));
    }

    /// <summary>
    /// Quản lý / Chủ cửa hàng phê duyệt hoặc từ chối phiếu yêu cầu
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpPost("{requestId:guid}/review")]
    public async Task<IActionResult> ReviewRequest(
        [FromRoute] Guid requestId,
        [FromBody] ReviewScheduleApprovalRequestDto dto,
        CancellationToken cancellationToken)
    {
        string reviewerUserId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? User.FindFirst(ClaimTypes.Name)?.Value
            ?? "Manager";

        bool success = await _approvalService.ReviewRequestAsync(requestId, reviewerUserId, dto, cancellationToken);
        string message = dto.IsApproved ? "Phê duyệt yêu cầu thành công." : "Đã từ chối yêu cầu.";
        return Ok(ApiResponse<bool>.Ok(success, message));
    }

    /// <summary>
    /// Cập nhật phiếu yêu cầu ca làm việc (chỉ áp dụng khi trạng thái đang chờ duyệt - Pending)
    /// </summary>
    [HttpPut("{requestId:guid}")]
    public async Task<IActionResult> UpdateRequest(
        [FromRoute] Guid requestId,
        [FromBody] CreateScheduleApprovalRequestDto dto,
        CancellationToken cancellationToken)
    {
        bool isOwnerOrAdmin = User.IsInRole(SystemRoles.StoreOwner);
        ScheduleApprovalRequestDto result = await _approvalService.UpdateRequestAsync(requestId, GetRequiredUserId(), isOwnerOrAdmin, dto, cancellationToken);
        return Ok(ApiResponse<ScheduleApprovalRequestDto>.Ok(result, "Cập nhật phiếu yêu cầu thành công."));
    }

    /// <summary>
    /// Xóa phiếu yêu cầu ca làm việc (chỉ áp dụng khi trạng thái đang chờ duyệt - Pending)
    /// </summary>
    [HttpDelete("{requestId:guid}")]
    public async Task<IActionResult> DeleteRequest(
        [FromRoute] Guid requestId,
        CancellationToken cancellationToken)
    {
        bool isOwnerOrAdmin = User.IsInRole(SystemRoles.StoreOwner);
        bool success = await _approvalService.DeleteRequestAsync(requestId, GetRequiredUserId(), isOwnerOrAdmin, cancellationToken);
        return Ok(ApiResponse<bool>.Ok(success, "Xóa phiếu yêu cầu thành công."));
    }

    private string GetRequiredUserId()
    {
        string? userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (userId == null)
        {
            throw new UnauthorizedAccessException("Không tìm thấy thông tin định danh người dùng.");
        }

        return userId;
    }
}
