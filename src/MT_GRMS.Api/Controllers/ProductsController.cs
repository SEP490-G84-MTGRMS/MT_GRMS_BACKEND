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
using MT_GRMS.Application.Suppliers;
using MT_GRMS.Application.Suppliers.Dtos;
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
    private readonly ISupplierService _supplierService;
    private readonly IProductExcelService? _productExcelService;

    public ProductsController(
        ICatalogService catalogService,
        ISupplierService supplierService,
        IProductExcelService? productExcelService = null)
    {
        _catalogService = catalogService;
        _supplierService = supplierService;
        _productExcelService = productExcelService;
    }

    /// <summary>
    /// Lấy danh sách sản phẩm có phân trang, tìm kiếm đa tiêu chí và lọc theo danh mục
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetProducts([FromQuery] ProductQueryFilter filter, CancellationToken cancellationToken)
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
    public async Task<IActionResult> GetByBarcode([FromRoute] string barcode, CancellationToken cancellationToken)
    {
        var result = await _catalogService.GetByBarcodeAsync(barcode, cancellationToken);
        if (result == null)
        {
            return NotFound(ApiResponse<object>.Fail("NOT_FOUND", $"Không tìm thấy sản phẩm với mã vạch hoặc mã hàng '{barcode}'."));
        }
        return Ok(ApiResponse<ProductResponse>.Ok(result));
    }

    /// <summary>
    /// Tra cứu sản phẩm mẫu từ Thư viện Toàn cầu (Global Master Catalog) theo mã vạch phục vụ Auto-fill khi Onboard
    /// </summary>
    [HttpGet("lookup-master")]
    public async Task<IActionResult> LookupMaster(
        [FromQuery] string barcode,
        [FromServices] IMasterCatalogService masterCatalogService,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(barcode))
        {
            return Ok(ApiResponse<MasterProductSuggestionDto?>.Ok(null));
        }

        var suggestion = await masterCatalogService.LookupByBarcodeAsync(barcode, cancellationToken);
        return Ok(ApiResponse<MasterProductSuggestionDto?>.Ok(suggestion));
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
    /// Tra cứu ngược danh sách nhà cung cấp cung ứng một sản phẩm (REQ-SP05)
    /// </summary>
    [HttpGet("{id:guid}/suppliers")]
    public async Task<IActionResult> GetSuppliersForProduct(
        Guid id,
        [FromQuery] bool onlyActive = false,
        CancellationToken cancellationToken = default)
    {
        var result = await _supplierService.GetSuppliersForProductAsync(id, onlyActive, cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<ProductSupplierMappingDto>>.Ok(result));
    }

    /// <summary>
    /// Tra cứu lịch sử biến động giá bán (FE-03.2 Price Change History Tracking)
    /// </summary>
    [HttpGet("{id:guid}/price-history")]
    public async Task<IActionResult> GetPriceHistory(
        Guid id,
        [FromQuery] ProductPriceHistoryQuery query,
        CancellationToken cancellationToken = default)
    {
        var result = await _catalogService.GetPriceHistoryAsync(id, query, cancellationToken);
        return Ok(ApiResponse<PagedResult<ProductPriceHistoryDto>>.Ok(result));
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
    /// Tải file mẫu Excel (.xlsx) nhập hàng hóa (kèm dòng ví dụ & danh sách nhóm hàng thật của cửa hàng)
    /// </summary>
    [HttpGet("import-template")]
    public async Task<IActionResult> DownloadImportTemplate(CancellationToken cancellationToken = default)
    {
        if (_productExcelService == null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ApiResponse<object>.Fail("EXCEL_UNAVAILABLE", "Dịch vụ Excel chưa sẵn sàng."));
        }

        var file = await _productExcelService.GenerateTemplateAsync(cancellationToken);
        return File(file.Content, XlsxContentType, file.FileName);
    }

    /// <summary>
    /// Nhập / Cập nhật danh mục hàng hóa từ file Excel (.xlsx). Hỗ trợ previewOnly=true để kiểm tra trước khi ghi sổ.
    /// </summary>
    [HttpPost("import-excel")]
    [Authorize(Roles = SystemRoles.StoreOwner)]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> ImportExcel(
        IFormFile? file,
        [FromQuery] bool previewOnly = false,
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

        try
        {
            await using var stream = file.OpenReadStream();
            var result = await _productExcelService.ImportAsync(stream, file.FileName, previewOnly, cancellationToken);
            var msg = previewOnly
                ? $"Đã kiểm tra {result.Summary.TotalRows} dòng: {result.Summary.CreateCount} tạo mới, {result.Summary.UpdateCount} cập nhật, {result.Summary.ErrorCount} lỗi."
                : $"Đã import hoàn tất: {result.Summary.CreateCount} tạo mới, {result.Summary.UpdateCount} cập nhật, {result.Summary.UnchangedCount} không đổi, {result.Summary.ErrorCount} lỗi.";
            return Ok(ApiResponse<ProductExcelImportResultDto>.Ok(result, msg));
        }
        catch (BusinessException ex)
        {
            return BadRequest(ApiResponse<object>.Fail(ex.ErrorCode, ex.Message));
        }
    }
}

