using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Api.Filters;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Domain.Constants;

namespace MT_GRMS.Api.Controllers;

/// <summary>
/// API điều phối phân hệ Sổ quỹ hai két (TILL / SAFE / BANK) dành cho Chủ cửa hàng.
/// Lớp Controller giữ mỏng, chỉ xác thực đầu vào và gọi xuống ICashbookService.
/// </summary>
[Route("api/[controller]")]
[Authorize(Roles = SystemRoles.StoreOwner)]
public class CashbookController : BaseApiController
{
    private readonly ICashbookService _cashbookService;
    private readonly ITenantContext? _tenantContext;

    public CashbookController(ICashbookService cashbookService, ITenantContext? tenantContext = null)
    {
        _cashbookService = cashbookService;
        _tenantContext = tenantContext;
    }

    #region 1. Truy vấn Sổ quỹ

    /// <summary>Tra cứu danh sách bút toán Sổ quỹ có lọc theo quỹ, chi nhánh, phân loại thuế, trạng thái và từ khóa.</summary>
    [HttpGet("entries")]
    public async Task<ActionResult<ApiResponse<List<CashbookEntryResponse>>>> GetEntries(
        [FromQuery] CashbookEntryQuery query,
        CancellationToken ct = default)
    {
        var normalized = query with
        {
            Page = Math.Max(1, query.Page),
            PageSize = Math.Clamp(query.PageSize, 1, 500)
        };
        var result = await _cashbookService.GetEntriesPageAsync(normalized, ct);
        return Ok(new CashbookEntriesResponse { Success = true, Data = result.Items.ToList(), TotalItems = result.TotalItems });
    }

    /// <summary>Lấy danh sách tài khoản quỹ đang hoạt động (Till, Safe, Bank).</summary>
    [HttpGet("accounts")]
    public async Task<ActionResult<ApiResponse<List<CashAccountResponse>>>> GetAccounts(
        [FromQuery] Guid? branchId,
        CancellationToken ct = default)
    {
        var result = await _cashbookService.GetAccountsAsync(branchId, ct);
        return Ok(ApiResponse<List<CashAccountResponse>>.Ok(result));
    }

    #endregion

    #region 2. Lập phiếu thu/chi & Đảo phiếu

    /// <summary>Chủ cửa hàng lập Phiếu thu thủ công vào Két sắt (Safe) hoặc Ngân hàng (Bank).</summary>
    [HttpPost("receipts")]
    [RequireIdempotency(transactional: true)]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<CashbookEntryResponse>>> CreateReceipt(
        [FromBody] CreateReceiptRequest request,
        CancellationToken ct)
    {
        ApplyRequestedBranchContextIfMissing();
        var result = await _cashbookService.CreateReceiptAsync(request, ct);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Cashbook,
            ActionType: "CASHBOOK_RECEIPT_CREATED",
            TargetEntity: "CashbookEntry",
            TargetId: result.EntryCode,
            Description: $"Lập phiếu thu {result.EntryCode} số tiền {result.Amount:N0} đ ({result.Description})",
            BranchId: result.BranchId,
            NewValues: new { result.EntryCode, result.AccountType, result.Amount, result.Description }), ct);
        return Ok(ApiResponse<CashbookEntryResponse>.Ok(result, "Ghi nhận phiếu thu thành công."));
    }

    /// <summary>Chủ cửa hàng lập Phiếu chi (bao gồm chi phí dịch vụ kiểu KiotViet và nộp thuế) từ Két sắt (Safe) hoặc Ngân hàng (Bank).</summary>
    [HttpPost("payments")]
    [RequireIdempotency(transactional: true)]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<CashbookEntryResponse>>> CreatePayment(
        [FromBody] CreatePaymentRequest request,
        CancellationToken ct)
    {
        ApplyRequestedBranchContextIfMissing();
        var result = await _cashbookService.CreatePaymentAsync(request, ct);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Cashbook,
            ActionType: "CASHBOOK_PAYMENT_CREATED",
            TargetEntity: "CashbookEntry",
            TargetId: result.EntryCode,
            Description: $"Lập phiếu chi {result.EntryCode} số tiền {result.Amount:N0} đ ({result.Description})",
            BranchId: result.BranchId,
            NewValues: new { result.EntryCode, result.AccountType, result.Amount, result.Description }), ct);
        return Ok(ApiResponse<CashbookEntryResponse>.Ok(result, "Ghi nhận phiếu chi thành công."));
    }

    /// <summary>Hủy phiếu thu/chi thủ công bằng bút toán đảo COMPENSATING trỏ ReversedEntryId về phiếu gốc.</summary>
    [HttpPost("entries/{id:guid}/void")]
    [RequireIdempotency(transactional: true)]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<CashbookEntryResponse>>> VoidTransaction(
        [FromRoute] Guid id,
        [FromBody] VoidEntryRequest request,
        CancellationToken ct)
    {
        var result = await _cashbookService.VoidTransactionAsync(id, request, ct);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Cashbook,
            ActionType: "CASHBOOK_ENTRY_VOIDED",
            TargetEntity: "CashbookEntry",
            TargetId: result.EntryCode,
            Description: $"Hủy / đảo bút toán sổ quỹ {result.EntryCode} ({result.Amount:N0} đ)",
            BranchId: result.BranchId,
            NewValues: new { result.EntryCode, result.Amount, request.Reason }), ct);
        return Ok(ApiResponse<CashbookEntryResponse>.Ok(result, "Đã đảo bút toán và hoàn lại số dư thành công."));
    }

    #endregion

    #region 3. Chuyển quỹ nội bộ

    /// <summary>Chuyển quỹ nội bộ giữa hai tài khoản quỹ bất kỳ (Két sắt, Két quầy, Ngân hàng).</summary>
    [HttpPost("transfers")]
    [RequireIdempotency(transactional: true)]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<TransferFundResponse>>> TransferFunds(
        [FromBody] TransferFundRequest request,
        CancellationToken ct)
    {
        ApplyRequestedBranchContextIfMissing();
        var result = await _cashbookService.TransferFundsAsync(request, ct);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Cashbook,
            ActionType: "CASHBOOK_FUND_TRANSFERRED",
            TargetEntity: "CashbookTransfer",
            TargetId: request.FromAccountId.ToString(),
            Description: $"Chuyển quỹ nội bộ số tiền {request.Amount:N0} đ ({request.Note})",
            NewValues: new { request.FromAccountId, request.ToAccountId, request.Amount, request.Note }), ct);
        return Ok(ApiResponse<TransferFundResponse>.Ok(result, "Chuyển quỹ nội bộ thành công."));
    }

    private void ApplyRequestedBranchContextIfMissing()
    {
        if (_tenantContext == null)
        {
            return;
        }

        var rawBranchId = HttpContext?.Request?.Query["branchId"].FirstOrDefault()
            ?? HttpContext?.Request?.Headers["X-Branch-Id"].FirstOrDefault();

        // Với Chủ cửa hàng đổi chi nhánh qua Topbar, ưu tiên X-Branch-Id gửi lên (được CashbookService xác thực thuộc Tenant)
        var isOwner = string.Equals(_tenantContext.CurrentRole?.Trim(), SystemRoles.StoreOwner, StringComparison.OrdinalIgnoreCase);
        if (!isOwner && _tenantContext.CurrentBranchId.HasValue && _tenantContext.CurrentBranchId.Value != Guid.Empty)
        {
            return;
        }

        if (Guid.TryParse(rawBranchId, out var parsedBranchId) && parsedBranchId != Guid.Empty)
        {
            _tenantContext.SetContext(_tenantContext.CurrentTenantId, _tenantContext.CurrentUserId, parsedBranchId);
        }
    }

    #endregion
}

public sealed class CashbookEntriesResponse : ApiResponse<List<CashbookEntryResponse>>
{
    public int TotalItems { get; init; }
}
