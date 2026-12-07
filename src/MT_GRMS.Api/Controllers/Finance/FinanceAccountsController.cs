using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Api.Common;
using MT_GRMS.Api.Filters;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Finance.FinanceAccounts;
using MT_GRMS.Domain.Constants;

namespace MT_GRMS.Api.Controllers;

/// <summary>
/// API mỏng quản lý Tài khoản ngân hàng (VietQR / SePay) và Két sắt / Két quầy theo chi nhánh.
/// Toàn bộ logic nghiệp vụ và giao dịch DB nằm trong IFinanceAccountService.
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
    public async Task<IActionResult> GetSepayTransactions(
        [FromQuery] Guid? branchId,
        [FromQuery] Guid? financeAccountId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 9,
        CancellationToken ct = default)
    {
        var result = await _service.GetSepayTransactionsAsync(branchId, financeAccountId, page, pageSize, ct);
        return Ok(ApiResponse<SepayTransactionPageDto>.Ok(result));
    }

    [HttpGet("{id:guid}/sepay/transactions")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public Task<IActionResult> GetSepayTransactionsByAccount(
        Guid id,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 9,
        CancellationToken ct = default) =>
        GetSepayTransactions(null, id, page, pageSize, ct);

    [HttpGet("vietqr-default")]
    [Authorize(Roles = SystemRoles.HrAllStaffAndOwner)]
    public async Task<ActionResult<ApiResponse<VietQrAccountDto>>> GetVietQrDefault(
        [FromQuery] Guid? branchId,
        CancellationToken ct)
    {
        var effectiveBranchId = branchId;
        var isOwner = User?.IsInRole(SystemRoles.StoreOwner) == true ||
                      string.Equals(_tenantContext?.CurrentRole, SystemRoles.StoreOwner, StringComparison.OrdinalIgnoreCase);
        var isStaffOrEmployee = User?.IsInRole(SystemRoles.Staff) == true ||
                                User?.IsInRole(SystemRoles.Employee) == true ||
                                string.Equals(_tenantContext?.CurrentRole, SystemRoles.Staff, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(_tenantContext?.CurrentRole, SystemRoles.Employee, StringComparison.OrdinalIgnoreCase);

        if (!isOwner)
        {
            if (!isStaffOrEmployee)
                return Forbid();

            var staffBranchId = ResolveCallerBranchId();
            if (!staffBranchId.HasValue || staffBranchId.Value == Guid.Empty)
                return Forbid();

            if (branchId.HasValue && branchId.Value != staffBranchId.Value)
                return Forbid();

            effectiveBranchId = staffBranchId.Value;
        }

        return ToActionResult(await _service.GetVietQrDefaultAsync(effectiveBranchId, ct));
    }

    [HttpPost]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<FinanceAccountDto>>> Create(
        [FromBody] SaveFinanceAccountRequest request,
        CancellationToken ct) =>
        ToActionResult(await _service.CreateAsync(request, ct));

    [HttpPut("{id:guid}")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<FinanceAccountDto>>> Update(
        Guid id,
        [FromBody] SaveFinanceAccountRequest request,
        CancellationToken ct) =>
        ToActionResult(await _service.UpdateAsync(id, request, ct));

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<bool>>> Delete(Guid id, CancellationToken ct) =>
        ToActionResult(await _service.DeleteAsync(id, ct));

    [HttpPatch("{id:guid}/status")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<bool>>> SetStatus(
        Guid id,
        [FromBody] SetFinanceAccountStatusRequest request,
        CancellationToken ct) =>
        ToActionResult(await _service.SetStatusAsync(id, request, ct));

    [HttpPost("{id:guid}/sepay/connect")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<SepayConnectionDto>>> ConnectSepay(
        Guid id,
        [FromBody] ConnectSepayRequest request,
        CancellationToken ct)
    {
        var fallbackWebhookUrl = $"{Request.Scheme}://{Request.Host}/api/payments/sepay-webhook";
        return ToActionResult(await _service.ConnectSepayAsync(id, request, fallbackWebhookUrl, ct));
    }

    [HttpDelete("{id:guid}/sepay")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<bool>>> DisconnectSepay(Guid id, CancellationToken ct) =>
        ToActionResult(await _service.DisconnectSepayAsync(id, ct));

    [HttpPost("{id:guid}/sepay/resume")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<bool>>> ResumeSepay(Guid id, CancellationToken ct) =>
        ToActionResult(await _service.ResumeSepayAsync(id, ct));

    [HttpPost("{id:guid}/sepay/verify")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<SepayConnectionDto>>> VerifySepay(Guid id, CancellationToken ct) =>
        ToActionResult(await _service.VerifySepayAsync(id, ct));

    private Guid? ResolveCallerBranchId()
    {
        if (_tenantContext?.CurrentBranchId is Guid ctxBranchId && ctxBranchId != Guid.Empty)
            return ctxBranchId;

        var claimValue = User?.FindFirst("branchId")?.Value
            ?? User?.FindFirst("BranchId")?.Value
            ?? User?.FindFirst("branch_id")?.Value;
        return Guid.TryParse(claimValue, out var parsed) && parsed != Guid.Empty ? parsed : null;
    }

    private ActionResult<ApiResponse<T>> ToActionResult<T>(FinanceAccountOpResult<T> result)
    {
        if (result.IsSuccess)
            return Ok(ApiResponse<T>.Ok(result.Data!, result.SuccessMessage));

        return result.StatusCode switch
        {
            404 => NotFound(ApiResponse<T>.Fail(result.ErrorCode!, result.ErrorMessage!)),
            409 => Conflict(ApiResponse<T>.Fail(result.ErrorCode!, result.ErrorMessage!, 409)),
            _ => BadRequest(ApiResponse<T>.Fail(result.ErrorCode!, result.ErrorMessage!))
        };
    }
}
