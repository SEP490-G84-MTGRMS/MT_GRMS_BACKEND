using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Api.Common;
using MT_GRMS.Api.Filters;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Finance.FinanceAccounts;
using MT_GRMS.Domain.Constants;

namespace MT_GRMS.Api.Controllers;

/// <summary>
/// API mỏng quản lý Tài khoản ngân hàng (VietQR / SePay, theo chi nhánh hoặc dùng chung toàn cửa hàng)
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

    public FinanceAccountsController(IFinanceAccountService service, ITenantContext? tenantContext = null)
    {
        _service = service;
        _tenantContext = tenantContext;
    }

    [HttpGet]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<List<FinanceAccountDto>>>> GetAll(
        [FromQuery] Guid? branchId,
        CancellationToken ct)
    {
        var items = await _service.GetAllAsync(branchId, ct);
        return Ok(ApiResponse<List<FinanceAccountDto>>.Ok(items));
    }

    [HttpGet("sepay/transactions")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<SepayTransactionPageDto>>> GetSepayTransactions(
        [FromQuery] SepayTransactionQuery query,
        CancellationToken ct = default)
    {
        var result = await _service.GetSepayTransactionsAsync(query, ct);
        return Ok(ApiResponse<SepayTransactionPageDto>.Ok(result));
    }

    [HttpGet("{id:guid}/sepay/transactions")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public Task<ActionResult<ApiResponse<SepayTransactionPageDto>>> GetSepayTransactionsByAccount(
        Guid id,
        [FromQuery] SepayTransactionQuery query,
        CancellationToken ct = default)
    {
        var scopedQuery = query with { BranchId = null, FinanceAccountId = id };
        return GetSepayTransactions(scopedQuery, ct);
    }

    [HttpGet("vietqr-default")]
    [Authorize(Roles = SystemRoles.HrAllStaffAndOwner)]
    public async Task<ActionResult<ApiResponse<VietQrAccountDto>>> GetVietQrDefault(
        [FromQuery] Guid? branchId,
        CancellationToken ct)
    {
        var effectiveBranchId = branchId;
        var isOwner = User?.IsInRole(SystemRoles.StoreOwner) == true ||
                      string.Equals(_tenantContext?.CurrentRole, SystemRoles.StoreOwner, StringComparison.OrdinalIgnoreCase);

        if (!isOwner)
        {
            var isStaffOrEmployee = User?.IsInRole(SystemRoles.Staff) == true ||
                                    User?.IsInRole(SystemRoles.Employee) == true ||
                                    string.Equals(_tenantContext?.CurrentRole, SystemRoles.Staff, StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(_tenantContext?.CurrentRole, SystemRoles.Employee, StringComparison.OrdinalIgnoreCase);
            if (!isStaffOrEmployee) return Forbid();

            var staffBranchId = ResolveCallerBranchId();
            if (!staffBranchId.HasValue || staffBranchId.Value == Guid.Empty) return Forbid();
            if (branchId.HasValue && branchId.Value != staffBranchId.Value) return Forbid();

            effectiveBranchId = staffBranchId.Value;
        }

        var dto = await _service.GetVietQrDefaultAsync(effectiveBranchId, ct);
        return Ok(ApiResponse<VietQrAccountDto>.Ok(dto));
    }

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

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<bool>>> Delete(Guid id, CancellationToken ct)
    {
        await _service.DeleteAsync(id, ct);
        return Ok(ApiResponse<bool>.Ok(true, "Đã xóa tài khoản/két quỹ."));
    }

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

    [HttpPost("{id:guid}/sepay/connect")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<SepayConnectionDto>>> ConnectSepay(
        Guid id,
        [FromBody] ConnectSepayRequest request,
        CancellationToken ct)
    {
        var fallbackWebhookUrl = $"{Request.Scheme}://{Request.Host}/api/payments/sepay-webhook";
        var dto = await _service.ConnectSepayAsync(id, request, fallbackWebhookUrl, ct);
        return Ok(ApiResponse<SepayConnectionDto>.Ok(dto, "Kết nối SePay thành công."));
    }

    [HttpDelete("{id:guid}/sepay")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<bool>>> DisconnectSepay(Guid id, CancellationToken ct)
    {
        await _service.DisconnectSepayAsync(id, ct);
        return Ok(ApiResponse<bool>.Ok(
            true,
            "Đã chuyển sang VietQR thủ công. Cấu hình SePay vẫn được lưu để bật lại bất cứ lúc nào."));
    }

    [HttpPost("{id:guid}/sepay/resume")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<bool>>> ResumeSepay(Guid id, CancellationToken ct)
    {
        await _service.ResumeSepayAsync(id, ct);
        return Ok(ApiResponse<bool>.Ok(true, "Đã xác minh và bật lại chế độ SePay tự động bằng cấu hình đã lưu."));
    }

    [HttpPost("{id:guid}/sepay/verify")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<SepayConnectionDto>>> VerifySepay(Guid id, CancellationToken ct)
    {
        var dto = await _service.VerifySepayAsync(id, ct);
        return Ok(ApiResponse<SepayConnectionDto>.Ok(dto, "Kết nối SePay đang hoạt động bình thường."));
    }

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
