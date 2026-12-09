using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Api.Common;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Finance.Payments;
using MT_GRMS.Application.Finance.Payments.Dtos;

namespace MT_GRMS.Api.Controllers;

/// <summary>
/// API mỏng cung cấp thông tin cấu hình VietQR động công khai và tra cứu trạng thái thanh toán đơn hàng cho màn POS.
/// Toàn bộ nghiệp vụ và kiểm tra phạm vi chi nhánh nằm trong IPosPaymentService (chế độ VietQR động + xác nhận thủ công).
/// </summary>
[ApiController]
[Authorize]
[Route("api/payments")]
public class PaymentsController : BaseApiController
{
    private readonly IPosPaymentService _posPaymentService;
    private readonly ITenantContext _tenantContext;

    /// <summary>Khởi tạo controller phục vụ cấu hình VietQR động và kiểm tra trạng thái đơn POS.</summary>
    public PaymentsController(
        IPosPaymentService posPaymentService,
        ITenantContext tenantContext)
    {
        _posPaymentService = posPaymentService;
        _tenantContext = tenantContext;
    }

    /// <summary>
    /// Lấy thông tin cấu hình VietQR động công khai cho quầy POS theo chi nhánh hoặc đơn hàng
    /// (ưu tiên tài khoản riêng của chi nhánh, fallback sang tài khoản dùng chung toàn cửa hàng nếu chưa gắn riêng).
    /// </summary>
    [HttpGet("public-qr-config")]
    [AllowAnonymous]
    public async Task<ActionResult<PublicQrConfigResponse>> GetPublicQrConfig(
        [FromQuery] string? tenantId,
        [FromQuery] Guid? branchId,
        [FromQuery] string? orderCode,
        CancellationToken ct,
        [FromQuery] Guid? financeAccountId = null)
    {
        var headerTenantId = Request?.Headers != null &&
            Request.Headers.TryGetValue("X-Tenant-Id", out var headerVal)
            ? headerVal.ToString()
            : null;

        var resolvedTenantId = !string.IsNullOrWhiteSpace(tenantId)
            ? tenantId.Trim()
            : !string.IsNullOrWhiteSpace(headerTenantId)
                ? headerTenantId.Trim()
                : User?.FindFirst("tenant_id")?.Value
                  ?? User?.FindFirst("TenantId")?.Value
                  ?? _tenantContext.CurrentTenantId;

        if (string.IsNullOrWhiteSpace(resolvedTenantId))
        {
            return Unauthorized(new
            {
                success = false,
                code = "TENANT_CONTEXT_REQUIRED",
                message = "Không xác định được cửa hàng để lấy cấu hình VietQR."
            });
        }

        var result = await _posPaymentService.GetPublicQrConfigAsync(
            new PublicQrConfigQuery
            {
                TenantId = resolvedTenantId,
                BranchId = branchId,
                OrderCode = orderCode,
                FinanceAccountId = financeAccountId
            },
            headerTenantId,
            ct);

        return Ok(result);
    }

    /// <summary>
    /// Kiểm tra trạng thái thanh toán hiện tại của đơn hàng theo mã đơn (OrderCode).
    /// </summary>
    [HttpGet("check-order/{orderCode}")]
    public async Task<ActionResult<OrderPaymentStatusResponse>> CheckOrderStatus(
        [FromRoute] string orderCode,
        CancellationToken ct)
    {
        var result = await _posPaymentService.CheckOrderPaymentStatusAsync(orderCode, ct);
        return Ok(result);
    }
}
