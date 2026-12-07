using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Api.Middlewares;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Application.HR.Employees;
using MT_GRMS.Application.HR.Employees.Dtos;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Api.Controllers;

[Authorize(Roles = SystemRoles.HrAllStaffAndOwner)]
[ApiController]
[Route("api/employees")]
public class EmployeesController : BaseApiController
{
    private readonly IEmployeeService _employeeService;
    private readonly ITenantContext? _tenantContext;

    public EmployeesController(IEmployeeService employeeService, ITenantContext? tenantContext = null)
    {
        _employeeService = employeeService;
        _tenantContext = tenantContext;
    }

    /// <summary>
    /// Lấy danh sách nhân viên có phân trang, tìm kiếm họ tên/mã/SĐT và lọc theo chi nhánh, trạng thái
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpGet]
    [RequiresStaffManagement]
    public async Task<IActionResult> GetEmployees(
        [FromQuery] EmployeeQueryFilter filter,
        CancellationToken cancellationToken)
    {
        PagedResult<EmployeeSummaryDto> result = await _employeeService.GetEmployeesPagedAsync(filter, cancellationToken);
        return Ok(ApiResponse<PagedResult<EmployeeSummaryDto>>.Ok(result));
    }

    /// <summary>
    /// Lấy thông tin hồ sơ nhân viên của tài khoản người dùng đang đăng nhập
    /// </summary>
    [Authorize(Roles = SystemRoles.HrAllStaffAndOwner)]
    [HttpGet("me")]
    public async Task<IActionResult> GetMyProfile(CancellationToken cancellationToken)
    {
        string? currentUserId = GetCurrentUserId();
        if (string.IsNullOrWhiteSpace(currentUserId))
        {
            return Unauthorized(ApiResponse<object>.Fail("UNAUTHORIZED", "Không xác định được danh tính người dùng hiện tại."));
        }

        EmployeeResponse? profile = await _employeeService.GetEmployeeByUserIdAsync(currentUserId, cancellationToken);
        if (profile == null)
        {
            return NotFound(ApiResponse<object>.Fail("NOT_FOUND", "Không tìm thấy hồ sơ nhân viên liên kết với tài khoản này."));
        }

        return Ok(ApiResponse<EmployeeResponse>.Ok(profile));
    }

    /// <summary>
    /// Lấy thông tin chi tiết một nhân viên theo ID
    /// </summary>
    [Authorize(Roles = SystemRoles.HrAllStaffAndOwner)]
    [HttpGet("{id:guid}")]
    [RequiresStaffManagement]
    public async Task<IActionResult> GetById(
        Guid id,
        CancellationToken cancellationToken)
    {
        try
        {
            EmployeeResponse result = await _employeeService.GetEmployeeByIdAsync(id, cancellationToken);

            string? currentUserId = GetCurrentUserId();
            string? currentRole = User.FindFirst(ClaimTypes.Role)?.Value;
            if (currentRole == null)
            {
                currentRole = User.FindFirst("role")?.Value;
            }
            if (currentRole == null)
            {
                currentRole = _tenantContext?.CurrentRole;
            }

            bool isOwnerOrAdmin = User.IsInRole(SystemRoles.StoreOwner)
                || string.Equals(currentRole, SystemRoles.StoreOwner, StringComparison.OrdinalIgnoreCase);

            bool isAccessingOtherProfile = string.IsNullOrWhiteSpace(currentUserId) || result.UserId != currentUserId;
            if (!isOwnerOrAdmin && isAccessingOtherProfile)
            {
                return StatusCode(StatusCodes.Status403Forbidden, ApiResponse<object>.Fail(ErrorCodes.Forbidden, "Bạn không có quyền truy cập hồ sơ nhân sự của người khác."));
            }

            return Ok(ApiResponse<EmployeeResponse>.Ok(result));
        }
        catch (NotFoundException ex)
        {
            return NotFound(ApiResponse<object>.Fail("NOT_FOUND", ex.Message));
        }
    }

    /// <summary>
    /// Tạo mới hồ sơ nhân viên (tự sinh mã NVxxxx và kiểm tra CCCD/SĐT trùng lặp)
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpPost]
    [RequiresStaffManagement]
    public async Task<IActionResult> Create(
        [FromBody] CreateEmployeeRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            EmployeeResponse result = await _employeeService.CreateEmployeeAsync(request, cancellationToken);
            await TryAuditAsync(new AuditLogEntry(
                Module: AuditModules.Employee,
                ActionType: "EMPLOYEE_CREATED",
                TargetEntity: "Employee",
                TargetId: result.EmployeeCode,
                Description: $"Thêm mới nhân viên {result.FullName} ({result.EmployeeCode}) tại {result.BranchName}",
                BranchId: result.BranchId,
                NewValues: new { result.EmployeeCode, result.FullName, result.Phone, result.BranchName }), cancellationToken);
            return CreatedAtAction(nameof(GetById), new { id = result.Id }, ApiResponse<EmployeeResponse>.Ok(result, "Tạo hồ sơ nhân viên thành công."));
        }
        catch (DbUpdateException dbEx) when (dbEx.InnerException is Npgsql.PostgresException pgEx && pgEx.SqlState == "23505")
        {
            return MapUniqueConstraintConflict(pgEx);
        }
        catch (BusinessException ex)
        {
            return MapBusinessException(ex);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", ex.Message));
        }
    }

    /// <summary>
    /// Cập nhật thông tin hồ sơ nhân viên và mức lương
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpPut("{id:guid}")]
    [RequiresStaffManagement]
    public async Task<IActionResult> Update(
        Guid id,
        [FromBody] UpdateEmployeeRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            EmployeeResponse result = await _employeeService.UpdateEmployeeAsync(id, request, cancellationToken);
            await TryAuditAsync(new AuditLogEntry(
                Module: AuditModules.Employee,
                ActionType: "EMPLOYEE_UPDATED",
                TargetEntity: "Employee",
                TargetId: result.EmployeeCode,
                Description: $"Cập nhật hồ sơ nhân viên {result.FullName} ({result.EmployeeCode})",
                BranchId: result.BranchId,
                NewValues: new { result.EmployeeCode, result.FullName, result.Phone, result.BranchName }), cancellationToken);
            return Ok(ApiResponse<EmployeeResponse>.Ok(result));
        }
        catch (NotFoundException ex)
        {
            return NotFound(ApiResponse<object>.Fail("NOT_FOUND", ex.Message));
        }
        catch (DbUpdateException dbEx) when (dbEx.InnerException is Npgsql.PostgresException pgEx && pgEx.SqlState == "23505")
        {
            return MapUniqueConstraintConflict(pgEx);
        }
        catch (BusinessException ex)
        {
            return MapBusinessException(ex);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", ex.Message));
        }
    }

    /// <summary>
    /// Cập nhật trạng thái hoạt động của nhân viên (active / inactive)
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpPatch("{id:guid}/status")]
    [RequiresStaffManagement]
    public async Task<IActionResult> UpdateStatus(
        Guid id,
        [FromBody] UpdateEmployeeStatusRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            await _employeeService.UpdateStatusAsync(id, request.Status, cancellationToken);
            await TryAuditAsync(new AuditLogEntry(
                Module: AuditModules.Employee,
                ActionType: "EMPLOYEE_STATUS_UPDATED",
                TargetEntity: "Employee",
                TargetId: id.ToString(),
                Description: $"Cập nhật trạng thái nhân viên sang {request.Status}",
                NewValues: new { request.Status }), cancellationToken);
            return Ok(ApiResponse<object>.Ok(new { message = "Cập nhật trạng thái nhân viên thành công." }));
        }
        catch (NotFoundException ex)
        {
            return NotFound(ApiResponse<object>.Fail("NOT_FOUND", ex.Message));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", ex.Message));
        }
    }

    /// <summary>
    /// Cấp tài khoản đăng nhập Identity cho nhân viên
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpPost("{id:guid}/identity-account")]
    [RequiresStaffManagement]
    public async Task<IActionResult> CreateIdentityAccount(
        Guid id,
        [FromBody] CreateIdentityAccountRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            CreateIdentityAccountRequest normalizedRequest = request with { Role = NormalizeIdentityRole(request.Role) };
            string userId = await _employeeService.CreateIdentityAccountAsync(id, normalizedRequest, cancellationToken);
            await TryAuditAsync(new AuditLogEntry(
                Module: AuditModules.Employee,
                ActionType: "EMPLOYEE_ACCOUNT_CREATED",
                TargetEntity: "Employee",
                TargetId: normalizedRequest.Username,
                Description: $"Cấp tài khoản đăng nhập {normalizedRequest.Username} cho nhân viên",
                NewValues: new { userId, normalizedRequest.Username, role = SystemRoles.Staff }), cancellationToken);
            return Ok(ApiResponse<object>.Ok(new
            {
                userId,
                username = normalizedRequest.Username,
                role = SystemRoles.Staff,
                message = "Cấp tài khoản đăng nhập cho nhân viên thành công."
            }));
        }
        catch (NotFoundException ex)
        {
            return NotFound(ApiResponse<object>.Fail("NOT_FOUND", ex.Message));
        }
        catch (DbUpdateException dbEx) when (dbEx.InnerException is Npgsql.PostgresException pgEx && pgEx.SqlState == "23505")
        {
            return MapUniqueConstraintConflict(pgEx, isIdentityAccount: true);
        }
        catch (BusinessException ex)
        {
            return MapBusinessException(ex);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", ex.Message));
        }
    }

    /// <summary>
    /// Cập nhật tài khoản đăng nhập Identity cho nhân viên
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpPut("{id:guid}/identity-account")]
    [RequiresStaffManagement]
    public async Task<IActionResult> UpdateIdentityAccount(
        Guid id,
        [FromBody] CreateIdentityAccountRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            CreateIdentityAccountRequest normalizedRequest = request with { Role = NormalizeIdentityRole(request.Role) };
            string userId = await _employeeService.UpdateIdentityAccountAsync(id, normalizedRequest, cancellationToken);
            return Ok(ApiResponse<object>.Ok(new
            {
                userId,
                username = normalizedRequest.Username,
                role = SystemRoles.Staff,
                message = "Cập nhật tài khoản đăng nhập cho nhân viên thành công."
            }));
        }
        catch (NotFoundException ex)
        {
            return NotFound(ApiResponse<object>.Fail("NOT_FOUND", ex.Message));
        }
        catch (DbUpdateException dbEx) when (dbEx.InnerException is Npgsql.PostgresException pgEx && pgEx.SqlState == "23505")
        {
            return MapUniqueConstraintConflict(pgEx, isIdentityAccount: true);
        }
        catch (BusinessException ex)
        {
            return MapBusinessException(ex);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", ex.Message));
        }
    }

    /// <summary>
    /// Xóa hoặc ngưng hoạt động nhân viên (Soft-delete)
    /// </summary>
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [HttpDelete("{id:guid}")]
    [RequiresStaffManagement]
    public async Task<IActionResult> Delete(
        Guid id,
        CancellationToken cancellationToken)
    {
        try
        {
            await _employeeService.DeleteEmployeeAsync(id, cancellationToken);
            return Ok(ApiResponse<object>.Ok(new { message = "Đã xóa nhân viên thành công." }));
        }
        catch (NotFoundException ex)
        {
            return NotFound(ApiResponse<object>.Fail("NOT_FOUND", ex.Message));
        }
        catch (DbUpdateException dbEx) when (dbEx.InnerException is Npgsql.PostgresException pgEx && pgEx.SqlState == "23505")
        {
            return MapUniqueConstraintConflict(pgEx, isIdentityAccount: true);
        }
        catch (BusinessException ex) when (ex.ErrorCode == "EMPLOYEE_HAS_WORK_HISTORY")
        {
            return Ok(ApiResponse<object>.Ok(
                new { action = "deactivated", status = "inactive", message = ex.Message },
                ex.Message));
        }
        catch (BusinessException ex)
        {
            return BadRequest(ApiResponse<object>.Fail(ex.ErrorCode, ex.Message));
        }
    }

    // ─── Helper dùng chung trong Controller ───

    /// <summary>Lấy ID người dùng hiện tại từ JWT claims hoặc TenantContext.</summary>
    private string? GetCurrentUserId()
    {
        string? nameIdentifier = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (nameIdentifier != null)
        {
            return nameIdentifier;
        }

        string? subClaim = User.FindFirst("sub")?.Value;
        if (subClaim != null)
        {
            return subClaim;
        }

        if (_tenantContext != null && _tenantContext.CurrentUserId != Guid.Empty)
        {
            return _tenantContext.CurrentUserId.ToString();
        }

        return null;
    }

    /// <summary>Chuẩn hóa role mặc định của tài khoản nhân viên (EMPLOYEE / rỗng -> STAFF).</summary>
    private static string NormalizeIdentityRole(string? role)
    {
        if (string.IsNullOrWhiteSpace(role) || string.Equals(role, "EMPLOYEE", StringComparison.OrdinalIgnoreCase))
        {
            return SystemRoles.Staff;
        }

        return role.Trim().ToUpper();
    }

    /// <summary>Ánh xạ lỗi vi phạm Unique Index PostgreSQL (23505) sang HTTP 409 Conflict kèm mã lỗi tương ứng.</summary>
    private IActionResult MapUniqueConstraintConflict(Npgsql.PostgresException pgEx, bool isIdentityAccount = false)
    {
        string constraint = pgEx.ConstraintName ?? string.Empty;

        if (!isIdentityAccount && constraint.Contains("CitizenId", StringComparison.OrdinalIgnoreCase))
            return Conflict(ApiResponse<object>.Fail("DUPLICATE_CITIZEN_ID", "Số CCCD đã tồn tại trong hệ thống. Vui lòng kiểm tra lại."));

        if (!isIdentityAccount && constraint.Contains("EmployeeCode", StringComparison.OrdinalIgnoreCase))
            return Conflict(ApiResponse<object>.Fail("DUPLICATE_CODE", "Mã nhân viên đã tồn tại trong hệ thống."));

        if (constraint.Contains("UserName", StringComparison.OrdinalIgnoreCase))
            return Conflict(ApiResponse<object>.Fail("DUPLICATE_USERNAME", "Tên đăng nhập đã tồn tại trong hệ thống."));

        if (constraint.Contains("Email", StringComparison.OrdinalIgnoreCase))
            return Conflict(ApiResponse<object>.Fail("DUPLICATE_EMAIL", "Địa chỉ email tài khoản đã tồn tại trong hệ thống."));

        if (constraint.Contains("Phone", StringComparison.OrdinalIgnoreCase))
        {
            string phoneMessage;
            if (isIdentityAccount)
            {
                phoneMessage = "Số điện thoại tài khoản đã tồn tại trong hệ thống.";
            }
            else
            {
                phoneMessage = "Số điện thoại đã tồn tại trong hệ thống.";
            }

            return Conflict(ApiResponse<object>.Fail("DUPLICATE_PHONE", phoneMessage));
        }

        string fallbackMessage;
        if (isIdentityAccount)
        {
            fallbackMessage = "Thông tin tài khoản đăng nhập bị trùng lặp trong hệ thống.";
        }
        else
        {
            fallbackMessage = "Dữ liệu nhân viên bị trùng lặp trong hệ thống.";
        }

        return Conflict(ApiResponse<object>.Fail("DUPLICATE_KEY", fallbackMessage));
    }

    /// <summary>Ánh xạ BusinessException sang 409 Conflict (nếu trùng lặp/xung đột) hoặc 422 UnprocessableEntity.</summary>
    private IActionResult MapBusinessException(BusinessException ex)
    {
        int statusCode = StatusCodes.Status422UnprocessableEntity;
        if (ex.ErrorCode.StartsWith("DUPLICATE") || ex.ErrorCode == "CONFLICT")
        {
            statusCode = StatusCodes.Status409Conflict;
        }

        return StatusCode(statusCode, ApiResponse<object>.Fail(ex.ErrorCode, ex.Message));
    }
}
