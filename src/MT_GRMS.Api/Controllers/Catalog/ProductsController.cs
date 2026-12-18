using Microsoft.AspNetCore.Authorization;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Admin.Dtos;
using MT_GRMS.Application.Admin.Services;
using MT_GRMS.Application.Catalog;
using MT_GRMS.Application.Catalog.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Api.Controllers;

[ApiController]
[Route("api/products")]
[Authorize]
public class ProductsController : BaseApiController
{
    private const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private readonly ICatalogService _catalogService;
    private readonly IProductExcelService? _productExcelService;

    public ProductsController(
        ICatalogService catalogService,
        IProductExcelService? productExcelService = null)
    {
        _catalogService = catalogService;
        _productExcelService = productExcelService;
    }

    /// <summary>
    /// Lấy danh sách sản phẩm dành cho Nhân viên / tra cứu chung (KHÔNG trả Giá vốn & Ghi chú nội bộ)
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetProducts([FromQuery] ProductQueryFilter filter, CancellationToken cancellationToken)
    {
        var result = await _catalogService.GetStaffProductsPagedAsync(filter, cancellationToken);
        return Ok(ApiResponse<PagedResult<StaffProductResponse>>.Ok(result));
    }

    /// <summary>
    /// Lấy danh sách sản phẩm đầy đủ (kèm Giá vốn, Ghi chú nội bộ) dành riêng cho Chủ cửa hàng / Quản lý
    /// </summary>
    [HttpGet("manage")]
    [Authorize(Roles = SystemRoles.StoreOwnerOrAdmin)]
    public async Task<IActionResult> GetManageProducts([FromQuery] ProductQueryFilter filter, CancellationToken cancellationToken)
    {
        var result = await _catalogService.GetProductsPagedAsync(filter, cancellationToken);
        return Ok(ApiResponse<PagedResult<ProductResponse>>.Ok(result));
    }

    /// <summary>
    /// Lấy thông tin chi tiết một sản phẩm theo ID
    /// </summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var result = await _catalogService.GetByIdAsync(id, cancellationToken);
        if (result == null)
        {
            return NotFound(ApiResponse<object>.Fail("NOT_FOUND", "Không tìm thấy sản phẩm."));
        }
        return Ok(ApiResponse<ProductResponse>.Ok(result));
    }

    /// <summary>
    /// Tra cứu sản phẩm theo mã vạch Barcode hoặc SKU phục vụ bán hàng POS & máy quét mã vạch USB HID
    /// </summary>
    [HttpGet("barcode/{barcode}")]
    public async Task<IActionResult> GetByBarcode(
        [FromRoute] string barcode,
        CancellationToken cancellationToken,
        [FromQuery] Guid? branchId = null)
    {
        var result = branchId.HasValue
            ? await _catalogService.GetByBarcodeAsync(barcode, branchId, cancellationToken)
            : await _catalogService.GetByBarcodeAsync(barcode, cancellationToken);
        if (result == null)
        {
            return NotFound(ApiResponse<object>.Fail("NOT_FOUND", $"Không tìm thấy sản phẩm với mã vạch hoặc mã hàng '{barcode}'."));
        }
        return Ok(ApiResponse<ProductResponse>.Ok(result));
    }

    /// <summary>
    /// Tạo mới một sản phẩm
    /// </summary>
    [HttpPost]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<IActionResult> Create([FromBody] ProductCreateRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _catalogService.CreateProductAsync(request, cancellationToken);
            await TryAuditAsync(new AuditLogEntry(
                Module: AuditModules.Product,
                ActionType: "PRODUCT_CREATED",
                TargetEntity: "Product",
                TargetId: result.ProductCode,
                Description: $"Thêm mới hàng hóa {result.Name} ({result.ProductCode}) — Giá bán {result.SellingPrice:N0} đ",
                NewValues: new { result.ProductCode, result.Name, result.BaseUnit, result.SellingPrice, result.CostPrice }), cancellationToken);
            return CreatedAtAction(nameof(GetById), new { id = result.Id }, ApiResponse<ProductResponse>.Ok(result, "Tạo sản phẩm thành công."));
        }
        catch (DbUpdateException dbEx) when (dbEx.InnerException is Npgsql.PostgresException pgEx && pgEx.SqlState == "23505")
        {
            var constraint = pgEx.ConstraintName ?? string.Empty;
            if (constraint.Contains("ProductCode", StringComparison.OrdinalIgnoreCase))
            {
                return Conflict(ApiResponse<object>.Fail("DUPLICATE_CODE", "Mã sản phẩm đã tồn tại trong hệ thống. Vui lòng nhập mã khác."));
            }
            if (constraint.Contains("Barcode", StringComparison.OrdinalIgnoreCase))
            {
                return Conflict(ApiResponse<object>.Fail("DUPLICATE_BARCODE", "Mã vạch (Barcode) đã tồn tại trong hệ thống. Vui lòng kiểm tra lại."));
            }
            return Conflict(ApiResponse<object>.Fail("DUPLICATE_KEY", "Dữ liệu sản phẩm bị trùng lặp trong hệ thống."));
        }
        catch (BusinessException ex)
        {
            var status = ex.ErrorCode.Contains("DUPLICATE") || ex.ErrorCode.Contains("CONFLICT")
                ? StatusCodes.Status409Conflict
                : StatusCodes.Status422UnprocessableEntity;
            return StatusCode(status, ApiResponse<object>.Fail(ex.ErrorCode, ex.Message));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return StatusCode(StatusCodes.Status422UnprocessableEntity, ApiResponse<object>.Fail("UPLOAD_ERROR", ex.Message));
        }
    }

    /// <summary>
    /// Cập nhật thông tin sản phẩm
    /// </summary>
    [HttpPut("{id:guid}")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<IActionResult> Update(Guid id, [FromBody] ProductUpdateRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _catalogService.UpdateProductAsync(id, request, cancellationToken);
            await TryAuditAsync(new AuditLogEntry(
                Module: AuditModules.Product,
                ActionType: "PRODUCT_UPDATED",
                TargetEntity: "Product",
                TargetId: result.ProductCode,
                Description: $"Cập nhật hàng hóa {result.Name} ({result.ProductCode}) — Giá bán {result.SellingPrice:N0} đ",
                NewValues: new { result.ProductCode, result.Name, result.BaseUnit, result.SellingPrice, result.CostPrice, result.Status }), cancellationToken);
            return Ok(ApiResponse<ProductResponse>.Ok(result, "Cập nhật sản phẩm thành công."));
        }
        catch (DbUpdateException dbEx) when (dbEx.InnerException is Npgsql.PostgresException pgEx && pgEx.SqlState == "23505")
        {
            var constraint = pgEx.ConstraintName ?? string.Empty;
            if (constraint.Contains("ProductCode", StringComparison.OrdinalIgnoreCase))
            {
                return Conflict(ApiResponse<object>.Fail("DUPLICATE_CODE", "Mã sản phẩm đã tồn tại trong hệ thống. Vui lòng nhập mã khác."));
            }
            if (constraint.Contains("Barcode", StringComparison.OrdinalIgnoreCase))
            {
                return Conflict(ApiResponse<object>.Fail("DUPLICATE_BARCODE", "Mã vạch (Barcode) đã tồn tại trong hệ thống. Vui lòng kiểm tra lại."));
            }
            return Conflict(ApiResponse<object>.Fail("DUPLICATE_KEY", "Dữ liệu sản phẩm bị trùng lặp trong hệ thống."));
        }
        catch (NotFoundException ex)
        {
            return NotFound(ApiResponse<object>.Fail("NOT_FOUND", ex.Message));
        }
        catch (BusinessException ex)
        {
            var status = ex.ErrorCode.Contains("DUPLICATE") || ex.ErrorCode.Contains("CONFLICT")
                ? StatusCodes.Status409Conflict
                : StatusCodes.Status422UnprocessableEntity;
            return StatusCode(status, ApiResponse<object>.Fail(ex.ErrorCode, ex.Message));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return StatusCode(StatusCodes.Status422UnprocessableEntity, ApiResponse<object>.Fail("UPLOAD_ERROR", ex.Message));
        }
    }

    /// <summary>
    /// Xóa mềm một sản phẩm
    /// </summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            await _catalogService.DeleteProductAsync(id, cancellationToken);
            await TryAuditAsync(new AuditLogEntry(
                Module: AuditModules.Product,
                ActionType: "PRODUCT_DELETED",
                TargetEntity: "Product",
                TargetId: id.ToString(),
                Description: $"Xóa sản phẩm {id}"), cancellationToken);
            return Ok(ApiResponse<object>.Ok(null!, "Xóa sản phẩm thành công."));
        }
        catch (NotFoundException ex)
        {
            return NotFound(ApiResponse<object>.Fail("NOT_FOUND", ex.Message));
        }
        catch (BusinessException ex)
        {
            return BadRequest(ApiResponse<object>.Fail(ex.ErrorCode, ex.Message));
        }
    }

    /// <summary>
    /// Đổi trạng thái 1 hoặc nhiều sản phẩm trong 1 request
    /// </summary>
    [HttpPatch("status")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<IActionResult> BulkUpdateStatus([FromBody] BulkUpdateProductStatusRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var updatedCount = await _catalogService.BulkUpdateStatusAsync(request.ProductIds, request.Status, cancellationToken);
            await TryAuditAsync(new AuditLogEntry(
                Module: AuditModules.Product,
                ActionType: "PRODUCT_STATUS_UPDATED",
                TargetEntity: "Product",
                TargetId: $"{updatedCount} sản phẩm",
                Description: $"Đổi trạng thái {updatedCount} sản phẩm sang {(request.Status == "Active" ? "Đang bán" : "Ngừng kinh doanh")}",
                NewValues: new { request.Status, updatedCount, productIds = request.ProductIds }), cancellationToken);
            return Ok(ApiResponse<object>.Ok(new { updatedCount }, $"Đã cập nhật trạng thái cho {updatedCount} sản phẩm."));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return StatusCode(StatusCodes.Status422UnprocessableEntity, ApiResponse<object>.Fail("UPLOAD_ERROR", ex.Message));
        }
    }

    /// <summary>
    /// Xóa mềm nhiều sản phẩm trong 1 request (tự bỏ qua sản phẩm đã có đơn hàng)
    /// </summary>
    [HttpPost("bulk-delete")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<IActionResult> BulkDelete([FromBody] BulkDeleteProductsRequest request, CancellationToken cancellationToken)
    {
        var deletedCount = await _catalogService.BulkDeleteProductsAsync(request.ProductIds, cancellationToken);
        return Ok(ApiResponse<object>.Ok(new { deletedCount }, $"Đã xóa {deletedCount} sản phẩm."));
    }

    /// <summary>
    /// Xuất danh mục hàng hóa ra file Excel (.xlsx) theo bộ lọc hiện tại (kèm ĐVT quy đổi & sheet NhomHang tham chiếu)
    /// </summary>
    [HttpGet("export-excel")]
    public async Task<IActionResult> ExportExcel(
        [FromQuery] ProductQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        if (_productExcelService == null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ApiResponse<object>.Fail("EXCEL_UNAVAILABLE", "Dịch vụ xuất Excel chưa sẵn sàng."));
        }

        var file = await _productExcelService.ExportAsync(filter, cancellationToken);
        return File(file.Content, XlsxContentType, file.FileName);
    }

    /// <summary>
    /// Tải file mẫu Excel (.xlsx) nhập danh mục hàng hóa & tồn kho ban đầu (14 cột, không filter)
    /// </summary>
    [HttpGet("initial-import-template")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    public async Task<IActionResult> DownloadInitialImportTemplate(CancellationToken cancellationToken = default)
    {
        if (_productExcelService == null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ApiResponse<object>.Fail("EXCEL_UNAVAILABLE", "Dịch vụ Excel chưa sẵn sàng."));
        }

        var file = await _productExcelService.GenerateInitialImportTemplateAsync(cancellationToken);
        return File(file.Content, XlsxContentType, file.FileName);
    }

    /// <summary>
    /// Nhập mới hoặc ghi đè danh mục hàng hóa & tồn kho ban đầu từ Excel (.xlsx) theo chi nhánh.
    /// </summary>
    [HttpPost("initial-import")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> ImportInitialInventory(
        IFormFile? file,
        [FromQuery] Guid branchId,
        [FromQuery] bool previewOnly = false,
        [FromQuery] bool replaceDuplicateName = false,
        [FromQuery] bool replaceDuplicateBarcode = false,
        [FromQuery] bool updateDescription = false,
        [FromQuery] bool updateSellingPrice = true,
        CancellationToken cancellationToken = default)
    {
        if (_productExcelService == null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ApiResponse<object>.Fail("EXCEL_UNAVAILABLE", "Dịch vụ nhập Excel chưa sẵn sàng."));
        }

        if (file == null || file.Length == 0)
        {
            return BadRequest(ApiResponse<object>.Fail("FILE_REQUIRED", "Vui lòng chọn file Excel (.xlsx) để nhập."));
        }

        if (branchId == Guid.Empty)
        {
            return BadRequest(ApiResponse<object>.Fail("BRANCH_REQUIRED", "Vui lòng chọn chi nhánh trên thanh Top bar trước khi nhập Excel."));
        }

        try
        {
            var options = new InitialImportOptions(
                ReplaceDuplicateName: replaceDuplicateName,
                ReplaceDuplicateBarcode: replaceDuplicateBarcode,
                UpdateDescription: updateDescription,
                UpdateSellingPrice: updateSellingPrice);

            await using var stream = file.OpenReadStream();
            var result = await _productExcelService.ImportInitialInventoryAsync(
                stream, file.FileName, branchId, previewOnly, options, cancellationToken);
            if (!previewOnly && (result.CreateCount > 0 || result.UpdateCount > 0))
            {
                await TryAuditAsync(new AuditLogEntry(
                    Module: AuditModules.Product,
                    ActionType: "PRODUCT_INITIAL_IMPORT",
                    TargetEntity: "Product",
                    TargetId: branchId.ToString(),
                    Description: $"Nhập Excel tồn kho ban đầu ({result.FileName}): {result.CreateCount} tạo mới, {result.UpdateCount} ghi đè, {result.ErrorCount} lỗi",
                    BranchId: branchId,
                    NewValues: new
                    {
                        result.FileName,
                        result.CreateCount,
                        result.UpdateCount,
                        result.ErrorCount,
                        result.TotalInitialStockQty,
                        result.TotalInitialStockValue
                    }), cancellationToken);
            }
            var msg = previewOnly
                ? $"Đã kiểm tra {result.Rows.Count} dòng: {result.CreateCount} tạo mới, {result.UpdateCount} ghi đè, {result.ErrorCount} lỗi."
                : $"Đã nhập hoàn tất: {result.CreateCount} tạo mới, {result.UpdateCount} ghi đè, {result.ErrorCount} lỗi.";
            return Ok(ApiResponse<InitialImportResultDto>.Ok(result, msg));
        }
        catch (BusinessException ex)
        {
            return BadRequest(ApiResponse<object>.Fail(ex.ErrorCode, ex.Message));
        }
    }
}

