using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Api.Common;
using MT_GRMS.Api.Filters;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Finance.FinanceAccounts;
using MT_GRMS.Domain.Constants;

namespace MT_GRMS.Api.Controllers;

/// <summary>
/// API mỏng quản lý Tài khoản ngân hàng (VietQR động, theo chi nhánh hoặc dùng chung toàn cửa hàng)
/// và Két sắt / Két quầy cố định 1-1 theo chi nhánh.
/// Toàn bộ luật nghiệp vụ và validate nằm trong IFinanceAccountService (tầng Application).
/// </summary>
[ApiController]
[Route("api/finance-accounts")]
[Authorize(Roles = SystemRoles.HrAllStaffAndOwner)]
public class FinanceAccountsController : BaseApiController
{
    private readonly IFinanceAccountService _service;
    private readonly ITenantContext? _tenantContext;

    /// <summary>Khởi tạo controller quản lý tài khoản ngân hàng và két quỹ.</summary>
    public FinanceAccountsController(IFinanceAccountService service, ITenantContext? tenantContext = null)
    {
        _service = service;
        _tenantContext = tenantContext;
    }

    /// <summary>Lấy danh sách tài khoản ngân hàng và két quỹ của cửa hàng (có thể lọc theo chi nhánh).</summary>
    [HttpGet]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<List<FinanceAccountDto>>>> GetAll(
        [FromQuery] Guid? branchId,
        CancellationToken ct)
    {
        var items = await _service.GetAllAsync(branchId, ct);
        return Ok(ApiResponse<List<FinanceAccountDto>>.Ok(items));
    }

    /// <summary>Lấy tài khoản ngân hàng mặc định nhận VietQR của chi nhánh (nhân viên chỉ được xem chi nhánh mình).</summary>
    [HttpGet("vietqr-default")]
    [Authorize(Roles = SystemRoles.HrAllStaffAndOwner)]
    public async Task<ActionResult<ApiResponse<VietQrAccountDto>>> GetVietQrDefault(
        [FromQuery] Guid? branchId,
        CancellationToken ct)
    {
        var (allowed, effectiveBranchId) = ResolveVietQrBranchScope(branchId);
        if (!allowed) return Forbid();

        var dto = await _service.GetVietQrDefaultAsync(effectiveBranchId, ct);
        return Ok(ApiResponse<VietQrAccountDto>.Ok(dto));
    }

    /// <summary>Lấy danh sách tài khoản ngân hàng đang hoạt động (chi nhánh hiện tại + toàn cửa hàng) cho dropdown thanh toán POS.</summary>
    [HttpGet("vietqr-options")]
    [Authorize(Roles = SystemRoles.HrAllStaffAndOwner)]
    public async Task<ActionResult<ApiResponse<List<VietQrOptionDto>>>> GetVietQrOptions(
        [FromQuery] Guid? branchId,
        CancellationToken ct)
    {
        var (allowed, effectiveBranchId) = ResolveVietQrBranchScope(branchId);
        if (!allowed) return Forbid();

        var items = await _service.GetVietQrOptionsAsync(effectiveBranchId, ct);
        return Ok(ApiResponse<List<VietQrOptionDto>>.Ok(items));
    }

    /// <summary>Xác định phạm vi chi nhánh được phép lấy danh sách tài khoản nhận VietQR (Chủ xem mọi CN; Nhân viên chỉ xem đúng CN được gán).</summary>
    private (bool Allowed, Guid? EffectiveBranchId) ResolveVietQrBranchScope(Guid? requestedBranchId)
    {
        var isOwner = User?.IsInRole(SystemRoles.StoreOwner) == true ||
                      string.Equals(_tenantContext?.CurrentRole, SystemRoles.StoreOwner, StringComparison.OrdinalIgnoreCase);
        if (isOwner) return (true, requestedBranchId);

        var isStaffOrEmployee = User?.IsInRole(SystemRoles.Staff) == true ||
                                User?.IsInRole(SystemRoles.Employee) == true ||
                                string.Equals(_tenantContext?.CurrentRole, SystemRoles.Staff, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(_tenantContext?.CurrentRole, SystemRoles.Employee, StringComparison.OrdinalIgnoreCase);
        if (!isStaffOrEmployee) return (false, null);

        var staffBranchId = ResolveCallerBranchId();
        if (!staffBranchId.HasValue || staffBranchId.Value == Guid.Empty) return (false, null);
        if (requestedBranchId.HasValue && requestedBranchId.Value != staffBranchId.Value) return (false, null);

        return (true, staffBranchId.Value);
    }

    /// <summary>Tạo mới tài khoản ngân hàng hoặc két quỹ chi nhánh.</summary>
    [HttpPost]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<FinanceAccountDto>>> Create(
        [FromBody] SaveFinanceAccountRequest request,
        CancellationToken ct)
    {
        var dto = await _service.CreateAsync(request, ct);
        return Ok(ApiResponse<FinanceAccountDto>.Ok(dto, "Đã thêm tài khoản/két quỹ."));
    }

    /// <summary>Khởi tạo sẵn Két quầy (Till) và Két sắt (Safe) mặc định cho một chi nhánh nếu chưa có.</summary>
    [HttpPost("branches/{branchId:guid}/ensure-funds")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<EnsureBranchFundsResultDto>>> EnsureBranchFunds(
        Guid branchId,
        CancellationToken ct)
    {
        var result = await _service.EnsureBranchFundsAsync(branchId, ct);
        var message = result.CreatedCount > 0
            ? $"Đã khởi tạo {result.CreatedCount} két quỹ mặc định cho chi nhánh."
            : "Chi nhánh đã có đầy đủ Két quầy và Két sắt đang hoạt động.";
        return Ok(ApiResponse<EnsureBranchFundsResultDto>.Ok(result, message));
    }

    /// <summary>Cập nhật thông tin tài khoản ngân hàng hoặc két quỹ.</summary>
    [HttpPut("{id:guid}")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<FinanceAccountDto>>> Update(
        Guid id,
        [FromBody] SaveFinanceAccountRequest request,
        CancellationToken ct)
    {
        var dto = await _service.UpdateAsync(id, request, ct);
        return Ok(ApiResponse<FinanceAccountDto>.Ok(dto, "Đã cập nhật tài khoản/két quỹ."));
    }

    /// <summary>Đổi tên hiển thị của tài khoản ngân hàng hoặc két quỹ (cho phép ngay cả khi đã có giao dịch).</summary>
    [HttpPatch("{id:guid}/rename")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<FinanceAccountDto>>> Rename(
        Guid id,
        [FromBody] RenameFinanceAccountRequest request,
        CancellationToken ct)
    {
        var dto = await _service.RenameAsync(id, request, ct);
        return Ok(ApiResponse<FinanceAccountDto>.Ok(dto, "Đã cập nhật tên hiển thị."));
    }

    /// <summary>Xóa mềm tài khoản ngân hàng hoặc két quỹ khi chưa có giao dịch.</summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<bool>>> Delete(Guid id, CancellationToken ct)
    {
        await _service.DeleteAsync(id, ct);
        return Ok(ApiResponse<bool>.Ok(true, "Đã xóa tài khoản/két quỹ."));
    }

    /// <summary>Bật hoặc tắt trạng thái hoạt động của tài khoản ngân hàng / két quỹ.</summary>
    [HttpPatch("{id:guid}/status")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<bool>>> SetStatus(
        Guid id,
        [FromBody] SetFinanceAccountStatusRequest request,
        CancellationToken ct)
    {
        var message = await _service.SetStatusAsync(id, request, ct);
        return Ok(ApiResponse<bool>.Ok(true, message));
    }

    /// <summary>Đặt tài khoản ngân hàng đang hoạt động của chi nhánh làm mặc định nhận VietQR tại POS.</summary>
    [HttpPatch("{id:guid}/default-vietqr")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<bool>>> SetDefaultVietQr(Guid id, CancellationToken ct)
    {
        var message = await _service.SetDefaultVietQrAsync(id, ct);
        return Ok(ApiResponse<bool>.Ok(true, message));
    }

    /// <summary>Xác định BranchId của người gọi API từ ngữ cảnh tenant hoặc JWT claims.</summary>
    private Guid? ResolveCallerBranchId()
    {
        if (_tenantContext?.CurrentBranchId is Guid ctxBranchId && ctxBranchId != Guid.Empty)
            return ctxBranchId;

        var claimValue = User?.FindFirst("branchId")?.Value
            ?? User?.FindFirst("BranchId")?.Value
            ?? User?.FindFirst("branch_id")?.Value;
        return Guid.TryParse(claimValue, out var parsed) && parsed != Guid.Empty ? parsed : null;
    }

}
