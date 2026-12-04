using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Api.Filters;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Expenses;
using MT_GRMS.Application.Expenses.Dtos;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Enums;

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
    private readonly IExpenseService _expenseService;

    public CashbookController(ICashbookService cashbookService, IExpenseService expenseService)
    {
        _cashbookService = cashbookService;
        _expenseService = expenseService;
    }

    #region 1. Truy vấn Sổ quỹ & KPI

    /// <summary>Tra cứu danh sách bút toán Sổ quỹ có lọc theo quỹ, chi nhánh, phân loại thuế, trạng thái và từ khóa.</summary>
    [HttpGet("entries")]
    public async Task<ActionResult<ApiResponse<List<CashbookEntryResponse>>>> GetEntries(
        [FromQuery] Guid? accountId,
        [FromQuery] Guid? branchId,
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        [FromQuery] CashbookEntryType? entryType,
        [FromQuery] string? sourceType,
        [FromQuery] string? keyword,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken ct = default,
        [FromQuery] string? status = null,
        [FromQuery] string? counterparty = null,
        [FromQuery] string? fundType = null,
        [FromQuery] string? accountingMode = null)
    {
        var result = await _cashbookService.GetEntriesPageAsync(
            accountId, branchId, fromDate, toDate,
            Math.Max(1, page), Math.Clamp(pageSize, 1, 500),
            entryType, sourceType, keyword, status, counterparty, fundType, accountingMode, ct);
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

    /// <summary>Tính 4 KPI Sổ quỹ (Đầu kỳ, Tổng thu, Tổng chi, Tồn cuối kỳ) và đối trừ chuyển quỹ nội bộ.</summary>
    [HttpGet("summary")]
    public async Task<ActionResult<ApiResponse<CashbookSummaryResponse>>> GetSummary(
        [FromQuery] Guid? branchId,
        CancellationToken ct = default,
        [FromQuery] string? fundType = null,
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null)
    {
        var result = await _cashbookService.GetSummaryAsync(branchId, fundType, fromDate, toDate, ct);
        return Ok(ApiResponse<CashbookSummaryResponse>.Ok(result));
    }

    #endregion

    #region 2. Lập phiếu thu/chi, Nộp thuế & Đảo phiếu

    /// <summary>Chủ cửa hàng lập Phiếu thu thủ công vào Két sắt (Safe) hoặc Ngân hàng (Bank).</summary>
    [HttpPost("receipts")]
    [RequireIdempotency(transactional: true)]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<CashbookEntryResponse>>> CreateReceipt(
        [FromBody] CreateReceiptRequest request,
        CancellationToken ct)
    {
        var result = await _cashbookService.CreateReceiptAsync(request, ct);
        return Ok(ApiResponse<CashbookEntryResponse>.Ok(result, "Ghi nhận phiếu thu thành công."));
    }

    /// <summary>Chủ nạp nhanh tiền vốn vào Két sắt chi nhánh.</summary>
    [HttpPost("owner-safe-deposits")]
    [RequireIdempotency]
    public async Task<ActionResult<ApiResponse<CashbookEntryResponse>>> DepositOwnerCash(
        [FromBody] OwnerSafeDepositRequest request, CancellationToken ct)
    {
        if (request.BranchId == Guid.Empty || request.Amount <= 0)
            return BadRequest(ApiResponse<CashbookEntryResponse>.Fail("INVALID_SAFE_DEPOSIT", "Cần chọn chi nhánh và nhập số tiền lớn hơn 0."));

        var result = await _cashbookService.DepositOwnerCashAsync(request, ct);
        return Ok(ApiResponse<CashbookEntryResponse>.Ok(result, "Đã nộp tiền vào két sắt chi nhánh."));
    }

    /// <summary>Chủ cửa hàng lập Phiếu chi (bao gồm chi phí dịch vụ kiểu KiotViet) từ Két sắt (Safe) hoặc Ngân hàng (Bank).</summary>
    [HttpPost("payments")]
    [RequireIdempotency(transactional: true)]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<CashbookEntryResponse>>> CreatePayment(
        [FromBody] CreatePaymentRequest request,
        CancellationToken ct)
    {
        var result = await _cashbookService.CreatePaymentAsync(request, ct);
        return Ok(ApiResponse<CashbookEntryResponse>.Ok(result, "Ghi nhận phiếu chi thành công."));
    }

    /// <summary>Ghi nhận chứng từ Nộp thuế từ Ngân hàng hoặc Két sắt.</summary>
    [HttpPost("tax-payments")]
    [RequireIdempotency(transactional: true)]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<TaxPaymentResponse>>> RecordTaxPayment(
        [FromBody] RecordTaxPaymentRequest request,
        CancellationToken ct)
    {
        var result = await _cashbookService.RecordTaxPaymentAsync(request, ct);
        return Ok(ApiResponse<TaxPaymentResponse>.Ok(result, "Đã ghi nhận chứng từ nộp thuế trong sổ quỹ. Chứng từ này không xác nhận nghĩa vụ thuế ngoài hệ thống đã được quyết toán."));
    }

    /// <summary>Hủy phiếu thu/chi thủ công bằng bút toán đảo COMPENSATING trỏ ReversedEntryId về phiếu gốc.</summary>
    [HttpPost("entries/{id:guid}/void")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<CashbookEntryResponse>>> VoidTransaction(
        [FromRoute] Guid id,
        [FromBody] VoidEntryRequest request,
        CancellationToken ct)
    {
        var result = await _cashbookService.VoidTransactionAsync(id, request, ct);
        return Ok(ApiResponse<CashbookEntryResponse>.Ok(result, "Đã tạo bút toán bù trừ gạch bỏ phiếu thành công."));
    }

    #endregion

    #region 3. Chuyển quỹ & Chuyển hai két

    /// <summary>Chuyển quỹ nội bộ giữa Két sắt &lt;-&gt; Ngân hàng hoặc giữa hai Tài khoản ngân hàng.</summary>
    [HttpPost("transfers")]
    [RequireIdempotency(transactional: true)]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<TransferFundResponse>>> TransferFunds(
        [FromBody] TransferFundRequest request,
        CancellationToken ct)
    {
        var result = await _cashbookService.TransferFundsAsync(request, ct);
        return Ok(ApiResponse<TransferFundResponse>.Ok(result, "Điều chuyển tiền nội bộ thành công."));
    }

    /// <summary>Lấy trạng thái kiểm tra điều kiện chuyển 2 két (SETUP / TILL_TOP_UP / BLOCKED) cho chi nhánh.</summary>
    [HttpGet("drawer-transfers/context")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<DrawerTransferContextResponse>>> GetDrawerTransferContext(
        [FromQuery] Guid branchId,
        CancellationToken ct)
    {
        var result = await _cashbookService.GetDrawerTransferContextAsync(branchId, ct);
        return Ok(ApiResponse<DrawerTransferContextResponse>.Ok(result));
    }

    /// <summary>Chuyển tiền nguyên tử giữa Két sắt (Safe) và Két quầy (Till) cùng một chi nhánh.</summary>
    [HttpPost("drawer-transfers")]
    [RequireIdempotency(transactional: true)]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<DrawerTransferResponse>>> TransferBetweenDrawers(
        [FromBody] DrawerTransferRequest request,
        CancellationToken ct)
    {
        var result = await _cashbookService.TransferBetweenDrawersAsync(request, ct);
        return Ok(ApiResponse<DrawerTransferResponse>.Ok(result, "Chuyển tiền giữa hai két thành công."));
    }

    #endregion

    #region 4. Hộp phân loại Triage

    /// <summary>Lấy danh sách khoản tiền chưa phân loại (Triage Inbox từ SePay).</summary>
    [HttpGet("triage/pending")]
    public async Task<ActionResult<ApiResponse<List<ExpenseVoucherResponse>>>> GetPendingTriage(
        [FromQuery] Guid? branchId,
        CancellationToken ct = default)
    {
        var result = await _expenseService.GetPendingTriageAsync(branchId, ct);
        return Ok(ApiResponse<List<ExpenseVoucherResponse>>.Ok(result));
    }

    /// <summary>Phân loại một khoản tiền trong Triage Inbox.</summary>
    [HttpPost("triage/{id:guid}/resolve")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<ExpenseVoucherResponse>>> ResolveTriage(
        [FromRoute] Guid id,
        [FromBody] ResolveTriageRequest request,
        CancellationToken ct = default)
    {
        var result = await _expenseService.ResolveTriageAsync(id, request, ct);
        return Ok(ApiResponse<ExpenseVoucherResponse>.Ok(result, "Xử lý mục tài chính trong Triage Inbox thành công."));
    }

    #endregion

    #region 5. Tương thích Ca thu ngân cũ (Legacy / Tests)

    /// <summary>Khởi tạo hoặc lấy ID két quầy của chi nhánh.</summary>
    [HttpPost("tills/init")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<Guid>>> GetOrCreateTill([FromQuery] Guid branchId, [FromQuery] string tillName = "Két Thu Ngân #1", CancellationToken ct = default)
    {
        var till = await _cashbookService.GetOrCreateTillAsync(branchId, tillName, ct);
        return Ok(ApiResponse<Guid>.Ok(till.Id, "Khởi tạo/lấy két quầy thành công."));
    }

    /// <summary>Mở ca thu ngân trên két quầy (legacy/test).</summary>
    [HttpPost("shifts/open")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<ShiftResponse>>> OpenShift([FromBody] OpenShiftRequest request, CancellationToken ct)
    {
        var result = await _cashbookService.OpenShiftAsync(request, ct);
        return Ok(ApiResponse<ShiftResponse>.Ok(result, "Mở ca thu ngân thành công."));
    }

    /// <summary>Chốt ca Z-Report và bàn giao tiền về két sắt (legacy/test).</summary>
    [HttpPost("shifts/close")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<ShiftResponse>>> CloseShift([FromBody] CloseShiftRequest request, CancellationToken ct)
    {
        var result = await _cashbookService.CloseShiftZReportAsync(request, ct);
        return Ok(ApiResponse<ShiftResponse>.Ok(result, "Chốt ca Z-Report thành công."));
    }

    /// <summary>Rút tiền giữa ca từ két quầy sang két sắt (Cash drop).</summary>
    [HttpPost("cash-drop")]
    [RequireIdempotency]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<ActionResult<ApiResponse<bool>>> CashDrop([FromBody] CashDropRequest request, CancellationToken ct)
    {
        var result = await _cashbookService.ProcessCashDropAsync(request, ct);
        return Ok(ApiResponse<bool>.Ok(result, "Thực hiện cash drop bàn giao tiền sang két sắt thành công."));
    }

    #endregion
}

public sealed class CashbookEntriesResponse : ApiResponse<List<CashbookEntryResponse>>
{
    public int TotalItems { get; init; }
}
