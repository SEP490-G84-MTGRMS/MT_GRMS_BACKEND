using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Application.Branches;
using MT_GRMS.Application.Branches.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Domain.Constants;

namespace MT_GRMS.Api.Controllers;

[ApiController]
[Route("api/branches")]
[Authorize]
public class BranchesController : BaseApiController
{
    private readonly IBranchService _branchService;
    private readonly IBranchProductService _branchProductService;
    private readonly ITenantContext _tenantContext;
    private readonly IAuthorizationService _authorizationService;

    public BranchesController(
        IBranchService branchService,
        IBranchProductService branchProductService,
        ITenantContext tenantContext,
        IAuthorizationService authorizationService)
    {
        _branchService = branchService;
        _branchProductService = branchProductService;
        _tenantContext = tenantContext;
        _authorizationService = authorizationService;
    }

    /// <summary>
    /// Lấy hạn mức và số lượng chi nhánh đang hoạt động của gian hàng (REQ-BR-01)
    /// </summary>
    [HttpGet("quota")]
    public async Task<IActionResult> GetQuota(CancellationToken cancellationToken)
    {
        var result = await _branchService.GetBranchQuotaAsync(cancellationToken);
        return Ok(ApiResponse<BranchQuotaDto>.Ok(result));
    }

    /// <summary>
    /// Lấy danh sách chi nhánh có phân trang, tìm kiếm từ khóa và lọc trạng thái/mã chi nhánh (REQ-BR-01)
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetBranches([FromQuery] BranchFilterQuery query, CancellationToken cancellationToken)
    {
        var result = await _branchService.GetPagedBranchesAsync(query, cancellationToken);
        return Ok(ApiResponse<PagedResult<BranchDto>>.Ok(result));
    }

    /// <summary>
    /// Lấy bảng chỉ số tổng quan của các chi nhánh (Tổng số SKU, Tổng tồn kho SOH, Cảnh báo thiếu hàng)
    /// </summary>
    [HttpGet("summaries")]
    public async Task<IActionResult> GetBranchSummaries(CancellationToken cancellationToken)
    {
        var result = await _branchProductService.GetBranchSummariesAsync(cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<BranchSummaryDto>>.Ok(result));
    }

    /// <summary>
    /// Lấy thông tin chi tiết một chi nhánh theo ID (REQ-BR-02)
    /// </summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var result = await _branchService.GetBranchByIdAsync(id, cancellationToken);
        return Ok(ApiResponse<BranchDto>.Ok(result));
    }

    /// <summary>
    /// Lấy thông tin chi tiết đầy đủ kèm các thông số tổng quát (Sản phẩm, tồn kho, nhân sự) của chi nhánh
    /// </summary>
    [HttpGet("{id:guid}/detail")]
    public async Task<IActionResult> GetDetail(Guid id, CancellationToken cancellationToken)
    {
        var result = await _branchService.GetBranchDetailAsync(id, cancellationToken);
        return Ok(ApiResponse<BranchDetailDto>.Ok(result));
    }

    /// <summary>
    /// Tạo mới một chi nhánh trong chuỗi cửa hàng (REQ-BR-02)
    /// </summary>
    [HttpPost]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public async Task<IActionResult> Create([FromBody] CreateBranchRequest request, CancellationToken cancellationToken)
    {
        var result = await _branchService.CreateBranchAsync(request, cancellationToken);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Branch,
            ActionType: "BRANCH_CREATED",
            TargetEntity: "Branch",
            TargetId: result.Id.ToString(),
            Description: $"Thêm chi nhánh mới {result.Name} ({result.Code})",
            BranchId: result.Id,
            NewValues: new { result.Code, result.Name, result.Address, result.Phone }), cancellationToken);
        return StatusCode(201, ApiResponse<BranchDto>.Ok(result, "Tạo chi nhánh mới thành công."));
    }

    /// <summary>
    /// Cập nhật thông tin chi nhánh (REQ-BR-03)
    /// </summary>
    [HttpPut("{id:guid}")]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateBranchRequest request, CancellationToken cancellationToken)
    {
        var result = await _branchService.UpdateBranchAsync(id, request, cancellationToken);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Branch,
            ActionType: "BRANCH_UPDATED",
            TargetEntity: "Branch",
            TargetId: id.ToString(),
            Description: $"Cập nhật thông tin chi nhánh {result.Name}",
            BranchId: id,
            NewValues: new { result.Name, result.Address, result.Phone, result.IsHeadquarter }), cancellationToken);
        return Ok(ApiResponse<BranchDto>.Ok(result, "Cập nhật thông tin chi nhánh thành công."));
    }

    /// <summary>
    /// Bật / Tắt trạng thái hoạt động của chi nhánh (REQ-BR-04)
    /// </summary>
    [HttpPatch("{id:guid}/status")]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public async Task<IActionResult> ToggleStatus(Guid id, [FromBody] UpdateBranchStatusRequest request, CancellationToken cancellationToken)
    {
        var result = await _branchService.ToggleBranchStatusAsync(id, request, cancellationToken);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Branch,
            ActionType: "BRANCH_STATUS_TOGGLED",
            TargetEntity: "Branch",
            TargetId: id.ToString(),
            Description: $"{(request.IsActive ? "Kích hoạt" : "Tạm dừng")} chi nhánh {result.Name}",
            BranchId: id,
            NewValues: new { request.IsActive }), cancellationToken);
        return Ok(ApiResponse<BranchDto>.Ok(result, $"Đã {(request.IsActive ? "kích hoạt" : "tạm dừng")} hoạt động chi nhánh."));
    }

    /// <summary>
    /// Xóa chi nhánh khỏi chuỗi cửa hàng (Soft Delete)
    /// </summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await _branchService.DeleteBranchAsync(id, cancellationToken);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Branch,
            ActionType: "BRANCH_DELETED",
            TargetEntity: "Branch",
            TargetId: id.ToString(),
            Description: "Xóa chi nhánh khỏi chuỗi cửa hàng",
            BranchId: id), cancellationToken);
        return Ok(ApiResponse<bool>.Ok(true, "Xóa chi nhánh thành công."));
    }

    /// <summary>
    /// Lấy danh mục sản phẩm kinh doanh của tất cả chi nhánh hoặc lọc theo chi nhánh (REQ-BR-03)
    /// </summary>
    [HttpGet("products")]
    public async Task<IActionResult> GetAllBranchProducts(
        [FromQuery] Guid? branchId,
        [FromQuery] BranchProductQueryFilter filter,
        CancellationToken cancellationToken)
    {
        var isOwnerOrAdmin = User.IsInRole("STORE_OWNER") || User.IsInRole("StoreOwner") || User.IsInRole("ADMIN") || User.IsInRole("Admin");
        var effectiveBranchId = branchId ?? (isOwnerOrAdmin ? null : _tenantContext.CurrentBranchId);
        var scope = new TenantBranchScope(_tenantContext.CurrentTenantId, effectiveBranchId);
        var authResult = await _authorizationService.AuthorizeAsync(User, scope, "TenantOwnerOrAssignedBranchStaff");
        if (!authResult.Succeeded) return Forbid();

        var result = await _branchProductService.GetBranchProductsAsync(effectiveBranchId ?? Guid.Empty, filter, cancellationToken);
        return Ok(ApiResponse<PagedResult<BranchProductDto>>.Ok(result));
    }

    /// <summary>
    /// Lấy danh mục sản phẩm kinh doanh thuộc một chi nhánh có phân trang & bộ lọc
    /// </summary>
    [HttpGet("{id:guid}/products")]
    public async Task<IActionResult> GetBranchProducts(
        Guid id,
        [FromQuery] BranchProductQueryFilter filter,
        CancellationToken cancellationToken)
    {
        var scope = new TenantBranchScope(_tenantContext.CurrentTenantId, id);
        var authResult = await _authorizationService.AuthorizeAsync(User, scope, "TenantOwnerOrAssignedBranchStaff");
        if (!authResult.Succeeded) return Forbid();

        var result = await _branchProductService.GetBranchProductsAsync(id, filter, cancellationToken);
        return Ok(ApiResponse<PagedResult<BranchProductDto>>.Ok(result));
    }

    /// <summary>
    /// Cập nhật giá bán lẻ niêm yết, định mức tồn tối thiểu và vị trí quầy kệ tại chi nhánh
    /// </summary>
    [HttpPut("{id:guid}/products/{productId:guid}")]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public async Task<IActionResult> UpdateProduct(
        Guid id,
        Guid productId,
        [FromBody] UpdateBranchProductCommand command,
        CancellationToken cancellationToken)
    {
        var result = await _branchProductService.UpdateProductAsync(id, productId, command, cancellationToken);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Product,
            ActionType: "BRANCH_PRODUCT_UPDATED",
            TargetEntity: "BranchProduct",
            TargetId: productId.ToString(),
            Description: $"Cập nhật giá bán sản phẩm {result.Name} tại chi nhánh",
            BranchId: id,
            NewValues: new { result.Sku, result.Name, result.RetailPrice, result.Status }), cancellationToken);
        return Ok(ApiResponse<BranchProductDto>.Ok(result, "Cập nhật thông tin sản phẩm tại chi nhánh thành công."));
    }

    /// <summary>
    /// Chuyển đổi trạng thái kinh doanh (Active / Inactive) của sản phẩm tại chi nhánh
    /// </summary>
    [HttpPatch("{id:guid}/products/{productId:guid}/status")]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public async Task<IActionResult> ToggleProductStatus(
        Guid id,
        Guid productId,
        [FromBody] ToggleBranchProductStatusRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _branchProductService.ToggleStatusAsync(id, productId, request.Status, cancellationToken);
        await TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Product,
            ActionType: "BRANCH_PRODUCT_STATUS_TOGGLED",
            TargetEntity: "BranchProduct",
            TargetId: productId.ToString(),
            Description: $"Đổi trạng thái kinh doanh {result.Name} sang {request.Status}",
            BranchId: id,
            NewValues: new { result.Sku, result.Name, request.Status }), cancellationToken);
        return Ok(ApiResponse<BranchProductDto>.Ok(result, "Cập nhật trạng thái kinh doanh thành công."));
    }

    /// <summary>
    /// Xuất Excel SP đã gán chi nhánh theo bộ lọc màn hình (giá bán theo từng ĐVT).
    /// </summary>
    [HttpGet("{id:guid}/products/export")]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public async Task<IActionResult> ExportBranchProducts(
        Guid id,
        [FromQuery] BranchProductQueryFilter filter,
        [FromServices] IBranchProductExcelService excelService,
        CancellationToken cancellationToken)
    {
        var file = await excelService.ExportAsync(id, filter, cancellationToken);
        return File(file.Content, file.ContentType, file.FileName);
    }

    /// <summary>
    /// Import Excel: validate theo bộ lọc màn hình + override giá bán theo ĐVT (partial success).
    /// </summary>
    [HttpPost("{id:guid}/products/import")]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(10_000_000)]
    public async Task<IActionResult> ImportBranchProducts(
        Guid id,
        IFormFile? file,
        [FromQuery] BranchProductQueryFilter filter,
        [FromServices] IBranchProductExcelService excelService,
        CancellationToken cancellationToken)
    {
        if (file == null || file.Length == 0)
        {
            return BadRequest(ApiResponse<object>.Fail("INVALID_FILE", "Vui lòng chọn file Excel (.xlsx)."));
        }

        await using var stream = file.OpenReadStream();
        var result = await excelService.ImportAsync(id, stream, file.FileName, filter, cancellationToken);
        var msg = result.IsPreview
            ? $"Kiểm tra Excel: {result.Summary.SuccessCount} hợp lệ, {result.Summary.FailedCount} lỗi."
            : result.Summary.FailedCount == 0
            ? $"Import thành công {result.Summary.SuccessCount}/{result.Summary.TotalRows} dòng."
            : $"Import xong: {result.Summary.SuccessCount} thành công, {result.Summary.FailedCount} lỗi / {result.Summary.TotalRows} dòng.";
        return Ok(ApiResponse<BranchProductExcelImportResultDto>.Ok(result, msg));
    }
}

