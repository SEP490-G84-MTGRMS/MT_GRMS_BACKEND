using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Api.Filters;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Application.PosShifts;
using MT_GRMS.Application.PosShifts.Dtos;
using MT_GRMS.Domain.Constants;

namespace MT_GRMS.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/pos/shifts")]
[Route("api/shifts")]
public class ShiftsController : BaseApiController
{
    private readonly IShiftService _shiftService;
    private readonly ITenantContext _tenantContext;

    public ShiftsController(IShiftService shiftService, ITenantContext tenantContext)
    {
        _shiftService = shiftService;
        _tenantContext = tenantContext;
    }

    /// <summary>
    /// Mở ca làm việc POS mới. Tự động liên kết chuỗi tiền ca trước (OpeningFloatExpected).
    /// </summary>
    [HttpPost("open")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<ShiftDetailResponse>>> OpenShift(
        [FromBody] OpenShiftRequest request,
        CancellationToken cancellationToken)
    {
        if (_tenantContext.CurrentUserId == Guid.Empty)
        {
            return Unauthorized();
        }

        var cashierId = _tenantContext.CurrentUserId;

        var shift = await _shiftService.OpenShiftAsync(request, cashierId, cancellationToken);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Shift,
            ActionType: "SHIFT_OPENED",
            TargetEntity: "Shift",
            TargetId: shift.ShiftCode,
            Description: $"Mở ca bán hàng {shift.ShiftCode} (tiền đầu ca {shift.OpeningFloat:N0} đ)",
            BranchId: shift.BranchId,
            NewValues: new { shift.ShiftCode, shift.OpeningFloat, shift.OpeningFloatExpected }), cancellationToken);
        return Ok(ApiResponse<ShiftDetailResponse>.Ok(shift, "Mở ca làm việc thành công."));
    }

    /// <summary>
    /// Lấy thông tin ca làm việc đang mở của chi nhánh / quầy thu ngân.
    /// </summary>
    [HttpGet("current")]
    public async Task<ActionResult<ApiResponse<ShiftDetailResponse?>>> GetCurrentShift(
        [FromQuery] string? branchId,
        [FromQuery] Guid? tillId,
        CancellationToken cancellationToken)
    {
        var resolved = await _shiftService.ResolveBranchIdAsync(branchId, cancellationToken);
        var targetBranchId = resolved ?? (_tenantContext.CurrentBranchId ?? Guid.Empty);
        if (targetBranchId == Guid.Empty)
        {
            return BadRequest(ApiResponse<ShiftDetailResponse?>.Fail("REQUIRED_BRANCH_ID", "Vui lòng cung cấp branchId chi nhánh hợp lệ."));
        }

        var shift = await _shiftService.GetCurrentShiftAsync(targetBranchId, tillId, cancellationToken);
        if (shift == null)
        {
            return Ok(ApiResponse<ShiftDetailResponse?>.Ok(null, "Hiện tại không có ca làm việc nào đang mở trên quầy này."));
        }

        return Ok(ApiResponse<ShiftDetailResponse?>.Ok(shift));
    }

    /// <summary>
    /// Lấy thông tin chi tiết ca làm việc theo ID.
    /// </summary>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ApiResponse<ShiftDetailResponse>>> GetShiftById(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        var shift = await _shiftService.GetShiftByIdAsync(id, cancellationToken);
        if (shift == null)
        {
            return NotFound(ApiResponse<ShiftDetailResponse>.Fail("SHIFT_NOT_FOUND", $"Không tìm thấy ca làm việc với ID '{id}'."));
        }

        return Ok(ApiResponse<ShiftDetailResponse>.Ok(shift));
    }

    /// <summary>
    /// Tạo phiếu thu/chi lẻ trong ca (nạp tiền lẻ, chi vặt, rút nộp két...).
    /// </summary>
    [HttpPost("{id:guid}/cash-movements")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<ShiftCashMovementDto>>> AddCashMovement(
        [FromRoute] Guid id,
        [FromBody] CashMovementRequest request,
        CancellationToken cancellationToken)
    {
        if (_tenantContext.CurrentUserId == Guid.Empty)
        {
            return Unauthorized();
        }

        var result = await _shiftService.AddCashMovementAsync(id, request, _tenantContext.CurrentUserId, cancellationToken);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Shift,
            ActionType: "SHIFT_CASH_MOVEMENT_CREATED",
            TargetEntity: "ShiftCashMovement",
            TargetId: result.Id.ToString(),
            Description: $"Tạo phiếu {result.MovementType} két quầy {result.Amount:N0} đ ({result.Reason})",
            NewValues: new { result.MovementType, result.Category, result.Amount, result.Reason, result.Status }), cancellationToken);
        return Ok(ApiResponse<ShiftCashMovementDto>.Ok(result, "Tạo phiếu thu/chi két thành công."));
    }

    /// <summary>
    /// Chốt ca bán hàng POS và kết toán kiểm đếm tiền mặt.
    /// </summary>
    [HttpPost("{id:guid}/close")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<ShiftDetailResponse>>> CloseShift(
        [FromRoute] Guid id,
        [FromBody] CloseShiftRequest request,
        CancellationToken cancellationToken)
    {
        if (_tenantContext.CurrentUserId == Guid.Empty)
        {
            return Unauthorized();
        }

        var result = await _shiftService.CloseShiftAsync(id, request, _tenantContext.CurrentUserId, cancellationToken);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Shift,
            ActionType: "SHIFT_CLOSED",
            TargetEntity: "Shift",
            TargetId: result.ShiftCode,
            Description: $"Chốt ca bán hàng {result.ShiftCode}",
            BranchId: result.BranchId,
            NewValues: new { result.ShiftCode, result.OpeningFloat, result.ClosedAtUtc }), cancellationToken);
        return Ok(ApiResponse<ShiftDetailResponse>.Ok(result, "Chốt ca làm việc thành công."));
    }

    /// <summary>
    /// Chủ cửa hàng / quản trị xác nhận bàn giao ca (CONFIRMED hoặc DISPUTED).
    /// </summary>
    [HttpPost("{id:guid}/confirm-handover")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public async Task<ActionResult<ApiResponse<ShiftDetailResponse>>> ConfirmHandover(
        [FromRoute] Guid id,
        [FromBody] ConfirmHandoverRequest request,
        CancellationToken cancellationToken)
    {
        if (!User.IsInRole("STORE_OWNER") && !User.IsInRole("StoreOwner") && !User.IsInRole("ADMIN") && !User.IsInRole("Admin"))
        {
            return Forbid();
        }

        if (_tenantContext.CurrentUserId == Guid.Empty)
        {
            return Unauthorized();
        }

        var receiverId = _tenantContext.CurrentUserId.ToString();

        var result = await _shiftService.ConfirmHandoverAsync(id, request, receiverId, cancellationToken);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Shift,
            ActionType: "SHIFT_HANDOVER_CONFIRMED",
            TargetEntity: "Shift",
            TargetId: result.ShiftCode,
            Description: $"Xác nhận bàn giao ca {result.ShiftCode}",
            BranchId: result.BranchId), cancellationToken);
        return Ok(ApiResponse<ShiftDetailResponse>.Ok(result, "Xác nhận bàn giao ca thành công."));
    }

    /// <summary>
    /// Lấy báo cáo Z-Report phục vụ in kết ca và đối soát tiền két.
    /// </summary>
    [HttpGet("{id:guid}/z-report")]
    public async Task<ActionResult<ApiResponse<ZReportResponse>>> GetZReport(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        var report = await _shiftService.GetZReportAsync(id, cancellationToken);
        return Ok(ApiResponse<ZReportResponse>.Ok(report));
    }

    /// <summary>
    /// Tra cứu lịch sử các ca làm việc của chi nhánh.
    /// </summary>
    [HttpGet("history")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ShiftDetailResponse>>>> GetShiftHistory(
        [FromQuery] string? branchId,
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        CancellationToken cancellationToken)
    {
        var resolved = await _shiftService.ResolveBranchIdAsync(branchId, cancellationToken);
        var targetBranchId = resolved ?? (_tenantContext.CurrentBranchId ?? Guid.Empty);
        if (targetBranchId == Guid.Empty)
        {
            return BadRequest(ApiResponse<IReadOnlyList<ShiftDetailResponse>>.Fail("REQUIRED_BRANCH_ID", "Vui lòng cung cấp branchId chi nhánh hợp lệ."));
        }

        var list = await _shiftService.GetShiftHistoryAsync(targetBranchId, fromDate, toDate, cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<ShiftDetailResponse>>.Ok(list));
    }

    /// <summary>
    /// Chủ cửa hàng duyệt phiếu chi vượt hạn mức.
    /// </summary>
    [HttpPost("/api/pos/cash-movements/{id:guid}/approve")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public async Task<ActionResult<ApiResponse<ShiftCashMovementDto>>> ApproveCashMovement(
        [FromRoute] Guid id,
        [FromBody] ApproveCashMovementRequest? request,
        CancellationToken cancellationToken)
    {
        var approverName = !string.IsNullOrWhiteSpace(User.Identity?.Name)
            ? User.Identity.Name
            : "Chủ cửa hàng";

        var result = await _shiftService.ApproveCashMovementAsync(id, approverName, cancellationToken);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Shift,
            ActionType: "SHIFT_CASH_MOVEMENT_APPROVED",
            TargetEntity: "ShiftCashMovement",
            TargetId: id.ToString(),
            Description: $"Phê duyệt phiếu chi két {result.Amount:N0} đ ({result.Reason})",
            NewValues: new { result.Amount, result.Reason, result.Status }), cancellationToken);
        return Ok(ApiResponse<ShiftCashMovementDto>.Ok(result, "Phê duyệt phiếu chi thành công."));
    }

    /// <summary>
    /// Chủ cửa hàng từ chối phiếu chi.
    /// </summary>
    [HttpPost("/api/pos/cash-movements/{id:guid}/reject")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public async Task<ActionResult<ApiResponse<ShiftCashMovementDto>>> RejectCashMovement(
        [FromRoute] Guid id,
        [FromBody] RejectCashMovementRequest request,
        CancellationToken cancellationToken)
    {
        var approverName = !string.IsNullOrWhiteSpace(User.Identity?.Name)
            ? User.Identity.Name
            : "Chủ cửa hàng";

        var result = await _shiftService.RejectCashMovementAsync(id, approverName, request.Reason, cancellationToken);
        return Ok(ApiResponse<ShiftCashMovementDto>.Ok(result, "Đã từ chối phiếu chi."));
    }

    /// <summary>
    /// Thu ngân tự hủy phiếu chi đang chờ duyệt.
    /// </summary>
    [HttpPost("/api/pos/cash-movements/{id:guid}/cancel")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<ShiftCashMovementDto>>> CancelCashMovement(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        var result = await _shiftService.CancelCashMovementAsync(id, _tenantContext.CurrentUserId, cancellationToken);
        return Ok(ApiResponse<ShiftCashMovementDto>.Ok(result, "Đã hủy phiếu chi."));
    }

    /// <summary>
    /// Chủ cửa hàng xác nhận đã nhận tiền mặt từ phiếu rút két (CashDrop).
    /// </summary>
    [HttpPost("/api/pos/cash-movements/{id:guid}/confirm-drop")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public async Task<ActionResult<ApiResponse<ShiftCashMovementDto>>> ConfirmCashDrop(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        var approverName = !string.IsNullOrWhiteSpace(User.Identity?.Name)
            ? User.Identity.Name
            : "Chủ cửa hàng";

        var result = await _shiftService.ConfirmCashDropAsync(id, approverName, cancellationToken);
        return Ok(ApiResponse<ShiftCashMovementDto>.Ok(result, "Đã xác nhận nhận tiền rút két."));
    }

    /// <summary>
    /// Lấy danh sách các phiếu chờ chủ xử lý (duyệt chi hoặc xác nhận nhận tiền rút két).
    /// Hỗ trợ lọc theo branchId hoặc xem toàn bộ chi nhánh thuộc Tenant (nếu branchId để trống/null).
    /// </summary>
    [HttpGet("/api/pos/cash-movements/pending")]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public async Task<ActionResult<ApiResponse<PendingMovementsSummaryResponse>>> GetPendingMovements(
        [FromQuery] Guid? branchId,
        CancellationToken cancellationToken)
    {
        Guid? targetBranchId = (branchId.HasValue && branchId.Value != Guid.Empty)
            ? branchId.Value
            : null;

        var result = await _shiftService.GetPendingMovementsSummaryAsync(targetBranchId, cancellationToken);
        return Ok(ApiResponse<PendingMovementsSummaryResponse>.Ok(result));
    }

    /// <summary>
    /// Lấy cấu hình hạn mức duyệt chi két POS.
    /// </summary>
    [HttpGet("/api/pos/settings/cash-movement")]
    public async Task<ActionResult<ApiResponse<CashMovementSettingsDto>>> GetCashMovementSettings(
        CancellationToken cancellationToken)
    {
        var result = await _shiftService.GetCashMovementSettingsAsync(cancellationToken);
        return Ok(ApiResponse<CashMovementSettingsDto>.Ok(result));
    }

    /// <summary>
    /// Cập nhật cấu hình hạn mức duyệt chi két POS.
    /// </summary>
    [HttpPut("/api/pos/settings/cash-movement")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public async Task<ActionResult<ApiResponse<CashMovementSettingsDto>>> UpdateCashMovementSettings(
        [FromBody] UpdateCashMovementSettingsRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _shiftService.UpdateCashMovementSettingsAsync(request, cancellationToken);
        return Ok(ApiResponse<CashMovementSettingsDto>.Ok(result, "Cập nhật hạn mức duyệt chi két thành công."));
    }

    /// <summary>
    /// Bắt đầu kiểm đếm chốt ca: Chuyển ca sang Closing, tạm thời khóa tạo đơn hàng và phiếu chi két trên toàn chi nhánh.
    /// </summary>
    [HttpPost("{id:guid}/start-closing")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<ShiftDetailResponse>>> StartClosingShift(
        [FromRoute] Guid id,
        [FromBody] StartClosingShiftRequest request,
        CancellationToken cancellationToken)
    {
        if (_tenantContext.CurrentUserId == Guid.Empty)
        {
            return Unauthorized();
        }

        var userId = _tenantContext.CurrentUserId;

        var result = await _shiftService.StartClosingShiftAsync(id, userId, request, cancellationToken);
        return Ok(ApiResponse<ShiftDetailResponse>.Ok(result, "Đã bắt đầu kiểm đếm chốt ca. Quầy đã tạm thời khóa bán hàng."));
    }

    /// <summary>
    /// Hủy kiểm đếm chốt ca: Trả ca về trạng thái Open để tiếp tục bán hàng.
    /// </summary>
    [HttpPost("{id:guid}/cancel-closing")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<ShiftDetailResponse>>> CancelClosingShift(
        [FromRoute] Guid id,
        [FromBody] CancelClosingShiftRequest request,
        CancellationToken cancellationToken)
    {
        if (_tenantContext.CurrentUserId == Guid.Empty)
        {
            return Unauthorized();
        }

        var userId = _tenantContext.CurrentUserId;

        var result = await _shiftService.CancelClosingShiftAsync(id, userId, request, cancellationToken);
        return Ok(ApiResponse<ShiftDetailResponse>.Ok(result, "Đã hủy kiểm đếm chốt ca. Quầy đã mở lại để tiếp tục bán hàng."));
    }

    /// <summary>
    /// Cập nhật số tiền thực đếm trong két khi ca đang Closing.
    /// </summary>
    [HttpPut("{id:guid}/counted-cash")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<ShiftDetailResponse>>> UpdateCountedCash(
        [FromRoute] Guid id,
        [FromBody] UpdateCountedCashRequest request,
        CancellationToken cancellationToken)
    {
        if (_tenantContext.CurrentUserId == Guid.Empty)
        {
            return Unauthorized();
        }

        var userId = _tenantContext.CurrentUserId;

        var result = await _shiftService.UpdateCountedCashAsync(id, userId, request, cancellationToken);
        return Ok(ApiResponse<ShiftDetailResponse>.Ok(result, "Cập nhật số tiền thực đếm thành công."));
    }

    /// <summary>
    /// Nhân viên xác nhận số đếm và đóng ca chung của chi nhánh.
    /// </summary>
    [HttpPost("{id:guid}/confirm-close")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<ShiftDetailResponse>>> ConfirmCloseShift(
        [FromRoute] Guid id,
        [FromBody] ConfirmCloseShiftRequest request,
        CancellationToken cancellationToken)
    {
        if (_tenantContext.CurrentUserId == Guid.Empty)
        {
            return Unauthorized();
        }

        var userId = _tenantContext.CurrentUserId;

        var userName = !string.IsNullOrWhiteSpace(User.Identity?.Name)
            ? User.Identity.Name
            : "Thu ngân";

        var result = await _shiftService.ConfirmCloseShiftAsync(id, userId, userName, request, cancellationToken);
        return Ok(ApiResponse<ShiftDetailResponse>.Ok(result, "Chốt ca bán hàng thành công."));
    }

    /// <summary>
    /// Chủ cửa hàng đóng ca cưỡng bức từ xa khi nhân viên đã ra về mà chưa chốt ca.
    /// </summary>
    [HttpPost("{id:guid}/force-close")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<ShiftDetailResponse>>> ForceCloseShift(
        [FromRoute] Guid id,
        [FromBody] ForceCloseShiftRequest request,
        CancellationToken cancellationToken)
    {
        if (!User.IsInRole("STORE_OWNER") && !User.IsInRole("ADMIN"))
        {
            return Forbid();
        }

        if (_tenantContext.CurrentUserId == Guid.Empty)
        {
            return Unauthorized();
        }

        var ownerId = _tenantContext.CurrentUserId;

        var result = await _shiftService.ForceCloseShiftAsync(id, ownerId, request, cancellationToken);
        return Ok(ApiResponse<ShiftDetailResponse>.Ok(result, "Đóng ca cưỡng bức thành công."));
    }

    /// <summary>
    /// Kiểm tra xem thu ngân hiện tại có đủ điều kiện trực ca (có lịch làm việc hợp lệ) để bán hàng POS hay không (REQ-STRICT-SCHEDULE-VALIDATION)
    /// </summary>
    [HttpGet("cashier-eligibility")]
    public async Task<ActionResult<ApiResponse<CashierShiftEligibilityDto>>> CheckCashierEligibility(
        [FromQuery] string? branchId,
        CancellationToken cancellationToken)
    {
        var resolvedBranchId = await _shiftService.ResolveBranchIdAsync(branchId, cancellationToken)
            ?? _tenantContext.CurrentBranchId
            ?? Guid.Empty;

        var userId = _tenantContext.CurrentUserId != Guid.Empty
            ? _tenantContext.CurrentUserId
            : (Guid.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var parsedId) ? parsedId : Guid.Empty);

        var userRole = _tenantContext.CurrentRole;

        var result = await _shiftService.CheckCashierShiftEligibilityAsync(
            resolvedBranchId,
            userId,
            userRole,
            cancellationToken);

        return Ok(ApiResponse<CashierShiftEligibilityDto>.Ok(result));
    }
}

