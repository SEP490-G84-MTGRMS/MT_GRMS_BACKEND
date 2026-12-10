using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Catalog;
using MT_GRMS.Application.Catalog.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Inventory;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Services;

public class ProductExcelService : IProductExcelService
{
    public const string ProductSheetName = "DanhMucHangHoa";
    public const string CategorySheetName = "NhomHang";

    private const int MaxImportRows = 5000;
    private const int HeaderRowNumber = 1;
    private const int FirstDataRowNumber = 2;

    // Định dạng Excel & Ngày tháng dùng chung
    private const string FormatText = "@";
    private const string DateFormatIso = "yyyy-MM-dd";
    private const string DateFormatDisplay = "dd/MM/yyyy";
    private const string FileTimestampFormat = "yyyyMMdd_HHmm";
    private const string FileDateFormat = "yyyyMMdd";

    // Chỉ số cột cố định (1-based) dùng chung cho Export, Template và Import
    private const int ColProductCode = 1;
    private const int ColProductName = 2;
    private const int ColCategory = 3;
    private const int ColBarcode = 4;
    private const int ColUnitName = 5;
    private const int ColBaseUnitCode = 6;
    private const int ColConversionRate = 7;
    private const int ColSellingPrice = 8;
    private const int ColCostPrice = 9;
    private const int ColStockQuantity = 10;
    private const int ColHasBatches = 11;
    private const int ColExpiryDate = 12;
    private const int ColIsActive = 13;
    private const int ColDescription = 14;

    // Chỉ số cột cho sheet NhomHang
    private const int CategoryColCode = 1;
    private const int CategoryColName = 2;

    private static readonly string[] ProductColumnHeaders =
    [
        "Mã hàng",                          // ColProductCode = 1
        "Tên hàng (*)",                     // ColProductName = 2
        "Nhóm hàng (*)",                    // ColCategory = 3
        "Mã vạch",                          // ColBarcode = 4
        "ĐVT (*)",                          // ColUnitName = 5
        "Mã ĐVT Cơ bản",                    // ColBaseUnitCode = 6
        "Quy đổi",                          // ColConversionRate = 7
        "Giá bán (*)",                      // ColSellingPrice = 8
        "Giá vốn",                          // ColCostPrice = 9
        "Tồn kho",                          // ColStockQuantity = 10
        "Quản lý lô-hạn sử dụng (1/0)",     // ColHasBatches = 11
        "Hạn sử dụng (yyyy-MM-dd)",         // ColExpiryDate = 12
        "Đang kinh doanh (1/0)",            // ColIsActive = 13
        "Mô tả",                            // ColDescription = 14
    ];

    private static readonly double[] ProductColumnWidths =
    [
        18, // ColProductCode
        34, // ColProductName
        20, // ColCategory
        18, // ColBarcode
        12, // ColUnitName
        18, // ColBaseUnitCode
        12, // ColConversionRate
        14, // ColSellingPrice
        14, // ColCostPrice
        14, // ColStockQuantity
        24, // ColHasBatches
        22, // ColExpiryDate
        20, // ColIsActive
        28, // ColDescription
    ];

    private static readonly int[] TextFormattedColumns =
    [
        ColProductCode,
        ColCategory,
        ColBarcode,
        ColBaseUnitCode,
        ColExpiryDate,
    ];

    private static readonly CultureInfo ViCulture = new("vi-VN");
    private static readonly Regex ScientificNotationRegex = new(@"^\d+[.,]?\d*[eE][+\-]?\d+$", RegexOptions.Compiled);
    private static readonly Regex ProductCodeRegex = new(@"^[A-Z0-9_-]{1,50}$", RegexOptions.Compiled);
    private static readonly HashSet<string> ForbiddenConversionUnitNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "khay",
        "tray",
        "hộp khay",
        "hop khay",
    };
    private const int MaxBaseUnitLength = 30;
    private const int MaxConversionUnitLength = 30;
    private const int MaxDescriptionLength = 1000;
    private const int MaxCategoryNameLength = 100;
    private const decimal MaxAllowedPrice = 1_000_000_000m;
    private const decimal MaxConversionRate = 100_000m;

    private readonly AppDbContext _db;
    private readonly ICatalogService _catalogService;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext _tenantContext;

    public ProductExcelService(
        AppDbContext db,
        ICatalogService catalogService,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext)
    {
        _db = db;
        _catalogService = catalogService;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
    }

    // =========================================================================
    // EXPORT EXCEL — Xuất danh mục hàng hóa cùng chuẩn 14 cột với Import
    // =========================================================================

    public async Task<ProductExcelFileDto> ExportAsync(
        ProductQueryFilter? filter = null,
        CancellationToken cancellationToken = default)
    {
        string tenantId = RequireTenantId();
        string currentRole = _tenantContext.CurrentRole ?? string.Empty;
        bool canViewCost = currentRole.Equals("STORE_OWNER", StringComparison.OrdinalIgnoreCase)
            || currentRole.Equals("ADMIN", StringComparison.OrdinalIgnoreCase);

        List<ProductResponse> products = await FetchAllFilteredProductsAsync(filter, cancellationToken);
        List<Category> categories = await LoadActiveCategoriesAsync(tenantId, cancellationToken);
        Dictionary<Guid, Category> categoryById = categories.ToDictionary(c => c.Id);

        List<Guid> productIds = products.Select(p => p.Id).ToList();
        Dictionary<Guid, List<ProductUnit>> unitsByProductId = await LoadProductUnitsByProductIdAsync(tenantId, productIds, cancellationToken);
        Dictionary<Guid, List<BranchStock>> stocksByProductId = await LoadBranchStocksByProductIdAsync(tenantId, filter?.BranchId, productIds, cancellationToken);

        using XLWorkbook workbook = CreateWorkbook("Danh mục hàng hóa", "MT-GRMS Product Catalog Export");
        IXLWorksheet productSheet = WriteProductTableHeaders(workbook);

        int currentRow = FirstDataRowNumber;
        List<ProductResponse> orderedProducts = products
            .OrderBy(p => p.ProductCode, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (ProductResponse product in orderedProducts)
        {
            string categoryName = categoryById.TryGetValue(product.CategoryId, out Category? category)
                ? category.Name
                : product.CategoryName;
            List<ProductUnit> productUnits = unitsByProductId.GetValueOrDefault(product.Id) ?? new List<ProductUnit>();
            List<BranchStock> productStocks = stocksByProductId.GetValueOrDefault(product.Id) ?? new List<BranchStock>();

            List<BranchStock> positiveLots = product.HasBatches
                ? productStocks
                    .Where(s => s.QuantityOnHand > 0m)
                    .OrderBy(s => s.ExpiryDate ?? DateTime.MaxValue)
                    .ThenBy(s => s.BatchCode, StringComparer.OrdinalIgnoreCase)
                    .ToList()
                : new List<BranchStock>();

            if (positiveLots.Count >= 2)
            {
                foreach (BranchStock lot in positiveLots)
                {
                    WriteExportBaseProductRow(productSheet, currentRow, product, categoryName, new List<BranchStock> { lot }, canViewCost);
                    currentRow++;
                }
            }
            else
            {
                WriteExportBaseProductRow(productSheet, currentRow, product, categoryName, productStocks, canViewCost);
                currentRow++;
            }

            List<ProductUnit> conversionUnits = productUnits.Where(u => !u.IsBaseUnit).ToList();
            foreach (ProductUnit unit in conversionUnits)
            {
                WriteExportConversionUnitRow(productSheet, currentRow, product, categoryName, unit);
                currentRow++;
            }
        }

        ApplyProductSheetFormatting(productSheet);
        BuildCategoryReferenceSheet(workbook, categories);

        using MemoryStream memoryStream = new MemoryStream();
        workbook.SaveAs(memoryStream);
        string fileName = $"DanhMucHangHoa_{DateTime.UtcNow.AddHours(7).ToString(FileTimestampFormat, CultureInfo.InvariantCulture)}.xlsx";
        return new ProductExcelFileDto(memoryStream.ToArray(), fileName);
    }

    private async Task<List<ProductResponse>> FetchAllFilteredProductsAsync(
        ProductQueryFilter? filter,
        CancellationToken cancellationToken)
    {
        List<ProductResponse> allProducts = new List<ProductResponse>();
        int pageIndex = 1;
        const int pageSize = 200;

        while (true)
        {
            ProductQueryFilter pageFilter = new ProductQueryFilter
            {
                BranchId = filter?.BranchId,
                SearchTerm = filter?.SearchTerm,
                Skus = filter?.Skus,
                Names = filter?.Names,
                Barcodes = filter?.Barcodes,
                CategoryId = filter?.CategoryId,
                CategoryIds = filter?.CategoryIds,
                Status = filter?.Status,
                PageIndex = pageIndex,
                PageSize = pageSize,
            };

            PagedResult<ProductResponse> page = await _catalogService.GetProductsPagedAsync(pageFilter, cancellationToken);
            if (page.Items.Count == 0)
            {
                break;
            }

            allProducts.AddRange(page.Items);
            if (allProducts.Count >= page.TotalItems || page.Items.Count < pageSize)
            {
                break;
            }

            pageIndex++;
        }

        return allProducts;
    }

    private static void WriteExportBaseProductRow(
        IXLWorksheet sheet,
        int rowNumber,
        ProductResponse product,
        string categoryName,
        List<BranchStock> productStocks,
        bool canViewCost)
    {
        bool isActive = string.Equals(product.Status, "Active", StringComparison.OrdinalIgnoreCase);
        decimal totalOnHand = productStocks.Sum(s => s.QuantityOnHand);
        string nearestExpiry = ResolveNearestExpiryString(product.HasBatches, productStocks);
        string baseUnit = string.IsNullOrWhiteSpace(product.BaseUnit) ? "Cái" : product.BaseUnit;

        sheet.Cell(rowNumber, ColProductCode).Value = SanitizeExcelText(product.ProductCode);
        sheet.Cell(rowNumber, ColProductName).Value = SanitizeExcelText(product.Name);
        sheet.Cell(rowNumber, ColCategory).Value = SanitizeExcelText(categoryName);
        sheet.Cell(rowNumber, ColBarcode).Value = SanitizeExcelText(product.Barcode ?? string.Empty);
        sheet.Cell(rowNumber, ColUnitName).Value = SanitizeExcelText(baseUnit);
        sheet.Cell(rowNumber, ColBaseUnitCode).Value = string.Empty;
        sheet.Cell(rowNumber, ColConversionRate).Value = 1;
        sheet.Cell(rowNumber, ColSellingPrice).Value = product.SellingPrice;
        if (canViewCost && product.CostPrice.HasValue)
        {
            sheet.Cell(rowNumber, ColCostPrice).Value = product.CostPrice.Value;
        }
        sheet.Cell(rowNumber, ColStockQuantity).Value = totalOnHand;
        sheet.Cell(rowNumber, ColHasBatches).Value = product.HasBatches ? 1 : 0;
        sheet.Cell(rowNumber, ColExpiryDate).Value = nearestExpiry;
        sheet.Cell(rowNumber, ColIsActive).Value = isActive ? 1 : 0;
        sheet.Cell(rowNumber, ColDescription).Value = SanitizeExcelText(product.Description ?? string.Empty);
    }

    private static void WriteExportConversionUnitRow(
        IXLWorksheet sheet,
        int rowNumber,
        ProductResponse parentProduct,
        string categoryName,
        ProductUnit conversionUnit)
    {
        bool isActive = string.Equals(parentProduct.Status, "Active", StringComparison.OrdinalIgnoreCase);

        sheet.Cell(rowNumber, ColProductCode).Value = string.Empty;
        sheet.Cell(rowNumber, ColProductName).Value = SanitizeExcelText($"{parentProduct.Name} ({conversionUnit.UnitName})");
        sheet.Cell(rowNumber, ColCategory).Value = SanitizeExcelText(categoryName);
        sheet.Cell(rowNumber, ColBarcode).Value = SanitizeExcelText(conversionUnit.Barcode ?? string.Empty);
        sheet.Cell(rowNumber, ColUnitName).Value = SanitizeExcelText(conversionUnit.UnitName);
        sheet.Cell(rowNumber, ColBaseUnitCode).Value = SanitizeExcelText(parentProduct.ProductCode);
        sheet.Cell(rowNumber, ColConversionRate).Value = conversionUnit.ConversionRate;
        sheet.Cell(rowNumber, ColSellingPrice).Value = conversionUnit.Price;
        sheet.Cell(rowNumber, ColHasBatches).Value = parentProduct.HasBatches ? 1 : 0;
        sheet.Cell(rowNumber, ColIsActive).Value = isActive ? 1 : 0;
    }

    private static string ResolveNearestExpiryString(bool hasBatches, List<BranchStock> stocks)
    {
        if (!hasBatches)
        {
            return string.Empty;
        }

        DateTime? earliestExpiry = stocks
            .Where(s => s.QuantityOnHand > 0m && s.ExpiryDate.HasValue)
            .OrderBy(s => s.ExpiryDate)
            .Select(s => s.ExpiryDate)
            .FirstOrDefault();

        if (!earliestExpiry.HasValue)
        {
            return string.Empty;
        }

        return earliestExpiry.Value.ToString(DateFormatIso, CultureInfo.InvariantCulture);
    }

    // =========================================================================
    // IMPORT TỒN KHO BAN ĐẦU — File mẫu 14 cột + Preview / Ghi sổ (CREATE & UPDATE)
    // =========================================================================

    public async Task<ProductExcelFileDto> GenerateInitialImportTemplateAsync(
        CancellationToken cancellationToken = default)
    {
        string tenantId = RequireTenantId();
        List<Category> categories = await LoadActiveCategoriesAsync(tenantId, cancellationToken);
        string sampleCategoryName = categories.FirstOrDefault()?.Name ?? "Nước giải khát";
        string sampleExpiry = DateTime.UtcNow.AddHours(7).Date.AddMonths(6).ToString(DateFormatIso, CultureInfo.InvariantCulture);

        using XLWorkbook workbook = CreateWorkbook("Mẫu nhập danh mục & tồn kho ban đầu", "MT-GRMS Initial Inventory Import Template");
        IXLWorksheet sheet = WriteProductTableHeaders(workbook);

        WriteTemplateSampleRows(sheet, sampleCategoryName, sampleExpiry);
        ApplyProductSheetFormatting(sheet);
        BuildCategoryReferenceSheet(workbook, categories);

        using MemoryStream memoryStream = new MemoryStream();
        workbook.SaveAs(memoryStream);
        string fileName = $"Mau_NhapTonKhoBanDau_{DateTime.UtcNow.AddHours(7).ToString(FileDateFormat, CultureInfo.InvariantCulture)}.xlsx";
        return new ProductExcelFileDto(memoryStream.ToArray(), fileName);
    }

    private static void WriteTemplateSampleRows(
        IXLWorksheet sheet,
        string sampleCategoryName,
        string sampleExpiry)
    {
        // Dòng 2: Sản phẩm gốc có nhiều ĐVT (Lon) + quản lý lô & HSD
        int row = FirstDataRowNumber;
        sheet.Cell(row, ColProductCode).Value = "COCA320";
        sheet.Cell(row, ColProductName).Value = "Coca-Cola 320ml";
        sheet.Cell(row, ColCategory).Value = sampleCategoryName;
        sheet.Cell(row, ColBarcode).Value = "8935049500544";
        sheet.Cell(row, ColUnitName).Value = "Lon";
        sheet.Cell(row, ColBaseUnitCode).Value = string.Empty;
        sheet.Cell(row, ColConversionRate).Value = 1;
        sheet.Cell(row, ColSellingPrice).Value = 10000m;
        sheet.Cell(row, ColCostPrice).Value = 8200m;
        sheet.Cell(row, ColStockQuantity).Value = 100m;
        sheet.Cell(row, ColHasBatches).Value = 1;
        sheet.Cell(row, ColExpiryDate).Value = sampleExpiry;
        sheet.Cell(row, ColIsActive).Value = 1;
        sheet.Cell(row, ColDescription).Value = "Nước giải khát có gas";

        // Dòng 3: ĐVT quy đổi Lốc (6 Lon) gắn vào COCA320
        row++;
        sheet.Cell(row, ColProductCode).Value = "COCA320-LOC";
        sheet.Cell(row, ColProductName).Value = "Coca-Cola 320ml (Lốc)";
        sheet.Cell(row, ColCategory).Value = sampleCategoryName;
        sheet.Cell(row, ColBarcode).Value = "8935049500551";
        sheet.Cell(row, ColUnitName).Value = "Lốc";
        sheet.Cell(row, ColBaseUnitCode).Value = "COCA320";
        sheet.Cell(row, ColConversionRate).Value = 6;
        sheet.Cell(row, ColSellingPrice).Value = 58000m;
        sheet.Cell(row, ColHasBatches).Value = 1;
        sheet.Cell(row, ColIsActive).Value = 1;

        // Dòng 4: ĐVT quy đổi Thùng (24 Lon) gắn vào COCA320
        row++;
        sheet.Cell(row, ColProductCode).Value = "COCA320-THUNG";
        sheet.Cell(row, ColProductName).Value = "Coca-Cola 320ml (Thùng)";
        sheet.Cell(row, ColCategory).Value = sampleCategoryName;
        sheet.Cell(row, ColBarcode).Value = "8935049500568";
        sheet.Cell(row, ColUnitName).Value = "Thùng";
        sheet.Cell(row, ColBaseUnitCode).Value = "COCA320";
        sheet.Cell(row, ColConversionRate).Value = 24;
        sheet.Cell(row, ColSellingPrice).Value = 225000m;
        sheet.Cell(row, ColHasBatches).Value = 1;
        sheet.Cell(row, ColIsActive).Value = 1;

        // Dòng 5: Sản phẩm không quản lý lô & để trống Mã hàng (hệ thống tự sinh SP...)
        row++;
        sheet.Cell(row, ColProductCode).Value = string.Empty;
        sheet.Cell(row, ColProductName).Value = "Khăn giấy rút hộp (Ví dụ không theo lô)";
        sheet.Cell(row, ColCategory).Value = sampleCategoryName;
        sheet.Cell(row, ColBarcode).Value = string.Empty;
        sheet.Cell(row, ColUnitName).Value = "Hộp";
        sheet.Cell(row, ColBaseUnitCode).Value = string.Empty;
        sheet.Cell(row, ColConversionRate).Value = 1;
        sheet.Cell(row, ColSellingPrice).Value = 22000m;
        sheet.Cell(row, ColCostPrice).Value = 16500m;
        sheet.Cell(row, ColStockQuantity).Value = 50m;
        sheet.Cell(row, ColHasBatches).Value = 0;
        sheet.Cell(row, ColExpiryDate).Value = string.Empty;
        sheet.Cell(row, ColIsActive).Value = 1;
        sheet.Cell(row, ColDescription).Value = string.Empty;
    }

    public async Task<InitialImportResultDto> ImportInitialInventoryAsync(
        Stream fileStream,
        string fileName,
        Guid branchId,
        bool previewOnly = false,
        InitialImportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        InitialImportOptions effectiveOptions = options ?? new InitialImportOptions();
        string tenantId = RequireTenantId();
        string safeFileName = string.IsNullOrWhiteSpace(fileName) ? "import.xlsx" : fileName;

        await ValidateBranchExistsAsync(tenantId, branchId, cancellationToken);

        if (fileStream == null || !fileStream.CanRead)
        {
            throw new BusinessException("INVALID_FILE", "File Excel không hợp lệ hoặc rỗng.");
        }
        string extension = Path.GetExtension(safeFileName).ToLowerInvariant();
        if (extension is not (".xlsx" or ".xlsm"))
        {
            throw new BusinessException("INVALID_FORMAT", "Chỉ hỗ trợ file Excel định dạng .xlsx.");
        }

        XLWorkbook workbook;
        try
        {
            workbook = new XLWorkbook(fileStream);
        }
        catch
        {
            throw new BusinessException("INVALID_FILE", "Không đọc được file Excel. Vui lòng dùng file mẫu .xlsx từ hệ thống.");
        }

        using (workbook)
        {
            IXLWorksheet? dataSheet = workbook.Worksheets.FirstOrDefault(w =>
                    string.Equals(w.Name, ProductSheetName, StringComparison.OrdinalIgnoreCase))
                ?? workbook.Worksheets.FirstOrDefault(w =>
                    !string.Equals(w.Name, CategorySheetName, StringComparison.OrdinalIgnoreCase));

            if (dataSheet == null)
            {
                throw new BusinessException("INVALID_SHEET", "File Excel không có sheet dữ liệu hợp lệ.");
            }

            // Bước 1 & 2: Đọc từng dòng Excel và Validate toàn bộ dữ liệu
            ParsedInitialImportBatch parsedBatch = await ReadAndValidateImportBatchAsync(
                dataSheet, tenantId, branchId, effectiveOptions, cancellationToken);

            // Bước 3: Lưu DB trong 1 Transaction khi previewOnly == false
            if (!previewOnly && (parsedBatch.ProductOperations.Count > 0 || parsedBatch.ConversionUnitOperations.Count > 0))
            {
                await SaveImportedBatchAsync(tenantId, branchId, effectiveOptions, parsedBatch, cancellationToken);
            }

            return new InitialImportResultDto(
                FileName: safeFileName,
                IsPreview: previewOnly,
                CreateCount: parsedBatch.CreateCount,
                UpdateCount: parsedBatch.UpdateCount,
                ErrorCount: parsedBatch.ErrorCount,
                TotalInitialStockQty: parsedBatch.TotalInitialStockQty,
                TotalInitialStockValue: Math.Round(parsedBatch.TotalInitialStockValue, 2),
                Rows: parsedBatch.RowResults);
        }
    }

    private async Task ValidateBranchExistsAsync(string tenantId, Guid branchId, CancellationToken ct)
    {
        if (branchId == Guid.Empty)
        {
            throw new BusinessException("BRANCH_REQUIRED", "Vui lòng chọn chi nhánh trước khi nhập Excel.");
        }

        var branch = await _db.Branches
            .AsNoTracking()
            .Where(b => b.Id == branchId && b.TenantId == tenantId && !b.IsDeleted)
            .Select(b => new { b.IsActive })
            .FirstOrDefaultAsync(ct);

        if (branch == null)
        {
            throw new BusinessException("BRANCH_NOT_FOUND", "Chi nhánh không tồn tại hoặc đã bị xóa.");
        }
        if (!branch.IsActive)
        {
            throw new BusinessException("BRANCH_INACTIVE", "Chi nhánh đang tạm ngưng hoạt động, không thể nhập Excel.");
        }
    }

    private async Task<ParsedInitialImportBatch> ReadAndValidateImportBatchAsync(
        IXLWorksheet sheet,
        string tenantId,
        Guid branchId,
        InitialImportOptions options,
        CancellationToken ct)
    {
        Dictionary<string, int> headerMap = BuildImportHeaderMap(sheet);
        if (!headerMap.ContainsKey("Name"))
        {
            throw new BusinessException("MISSING_REQUIRED_COLUMNS", "Thiếu cột bắt buộc \"Tên hàng (*)\".");
        }
        if (!headerMap.ContainsKey("CategoryCode"))
        {
            throw new BusinessException("MISSING_REQUIRED_COLUMNS", "Thiếu cột bắt buộc \"Nhóm hàng (*)\".");
        }

        int lastRowNumber = sheet.LastRowUsed()?.RowNumber() ?? HeaderRowNumber;
        if (lastRowNumber - HeaderRowNumber > MaxImportRows)
        {
            throw new BusinessException("TOO_MANY_ROWS", $"File Excel vượt quá giới hạn tối đa {MaxImportRows:N0} dòng.");
        }

        ImportLookupContext lookup = await LoadImportLookupContextAsync(tenantId, branchId, ct);
        ParsedInitialImportBatch batch = new ParsedInitialImportBatch(lookup.ExistingByCode);

        for (int rowNumber = FirstDataRowNumber; rowNumber <= lastRowNumber; rowNumber++)
        {
            RawExcelProductRow rawRow = ParseRawExcelRow(sheet, rowNumber, headerMap);
            if (rawRow.IsCompletelyEmpty)
            {
                continue;
            }

            bool isConversionUnitRow = !string.IsNullOrWhiteSpace(rawRow.BaseUnitCode)
                && TryParseDecimal(rawRow.ConversionRate, out decimal parsedRate)
                && parsedRate > 1m;

            if (isConversionUnitRow)
            {
                ValidateAndAddConversionUnitRow(rawRow, lookup, batch);
            }
            else
            {
                ValidateAndAddProductRow(rawRow, headerMap, tenantId, options, lookup, batch);
            }
        }

        if (batch.RowResults.Count == 0)
        {
            throw new BusinessException("EMPTY_FILE", "File Excel không có dòng dữ liệu nào để nhập.");
        }

        batch.NewCategories.AddRange(lookup.PendingCategories.Values);
        return batch;
    }

    private async Task<ImportLookupContext> LoadImportLookupContextAsync(
        string tenantId,
        Guid branchId,
        CancellationToken ct)
    {
        List<Category> categories = await LoadActiveCategoriesAsync(tenantId, ct);
        Dictionary<string, Category> categoryByKey = new Dictionary<string, Category>(StringComparer.OrdinalIgnoreCase);
        foreach (Category category in categories)
        {
            if (!string.IsNullOrWhiteSpace(category.CategoryCode))
            {
                categoryByKey.TryAdd(category.CategoryCode.Trim(), category);
            }
            string normalizedName = RemoveVietnameseTones(category.Name);
            if (!string.IsNullOrWhiteSpace(normalizedName))
            {
                categoryByKey.TryAdd(normalizedName, category);
            }
        }

        List<Product> existingProducts = await _db.Products
            .Include(p => p.Units)
            .Where(p => p.TenantId == tenantId && p.BranchId == branchId && !p.IsDeleted)
            .ToListAsync(ct);

        Dictionary<string, Product> existingByCode = existingProducts
            .Where(p => !string.IsNullOrWhiteSpace(p.ProductCode))
            .GroupBy(p => p.ProductCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        Dictionary<Guid, Product> existingById = existingProducts.ToDictionary(p => p.Id);

        Dictionary<string, Guid> barcodeOwnerByValue = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (Product product in existingProducts)
        {
            if (!string.IsNullOrWhiteSpace(product.Barcode))
            {
                barcodeOwnerByValue.TryAdd(product.Barcode.Trim(), product.Id);
            }
            foreach (ProductUnit unit in product.Units.Where(u => !u.IsDeleted && !string.IsNullOrWhiteSpace(u.Barcode)))
            {
                barcodeOwnerByValue.TryAdd(unit.Barcode!.Trim(), product.Id);
            }
        }

        List<string> allCategoryCodes = await _db.Categories
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.TenantId == tenantId && c.CategoryCode.StartsWith("DM"))
            .Select(c => c.CategoryCode)
            .ToListAsync(ct);

        int nextCategoryNumber = ResolveNextCategoryNumber(allCategoryCodes);
        return new ImportLookupContext(
            categoryByKey,
            existingByCode,
            existingById,
            barcodeOwnerByValue,
            nextCategoryNumber);
    }

    private static RawExcelProductRow ParseRawExcelRow(
        IXLWorksheet sheet,
        int rowNumber,
        Dictionary<string, int> headerMap)
    {
        return new RawExcelProductRow(
            RowNumber: rowNumber,
            ProductCode: GetCellString(sheet, rowNumber, headerMap, "ProductCode"),
            ProductName: GetCellString(sheet, rowNumber, headerMap, "Name"),
            CategoryInput: GetCellString(sheet, rowNumber, headerMap, "CategoryCode"),
            Barcode: GetCellString(sheet, rowNumber, headerMap, "Barcode"),
            UnitName: GetCellString(sheet, rowNumber, headerMap, "BaseUnit"),
            BaseUnitCode: GetCellString(sheet, rowNumber, headerMap, "BaseUnitCode"),
            ConversionRate: GetCellNumeric(sheet, rowNumber, headerMap, "ConversionRate"),
            SellingPrice: GetCellNumeric(sheet, rowNumber, headerMap, "SellingPrice"),
            CostPrice: GetCellNumeric(sheet, rowNumber, headerMap, "CostPrice"),
            HasBatches: GetCellString(sheet, rowNumber, headerMap, "HasBatches"),
            InitialStock: GetCellNumeric(sheet, rowNumber, headerMap, "InitialStock"),
            ExpiryDate: GetCellDateOrString(sheet, rowNumber, headerMap, "ExpiryDate"),
            IsActive: GetCellString(sheet, rowNumber, headerMap, "IsActive"),
            Description: GetCellString(sheet, rowNumber, headerMap, "Description"));
    }

    private static void ValidateAndAddConversionUnitRow(
        RawExcelProductRow rawRow,
        ImportLookupContext lookup,
        ParsedInitialImportBatch batch)
    {
        List<string> errors = new List<string>();
        string parentCode = rawRow.BaseUnitCode.Trim();
        string unitName = string.IsNullOrWhiteSpace(rawRow.UnitName) ? "Thùng" : rawRow.UnitName.Trim();
        if (unitName.Length > MaxConversionUnitLength)
        {
            errors.Add($"Tên ĐVT quy đổi tối đa {MaxConversionUnitLength} ký tự.");
        }
        else if (ForbiddenConversionUnitNames.Contains(unitName))
        {
            errors.Add("Không sử dụng đơn vị quy đổi \"Khay/Tray\".");
        }

        TryParseDecimal(rawRow.ConversionRate, out decimal conversionRate);
        if (conversionRate > MaxConversionRate)
        {
            errors.Add($"Tỷ lệ quy đổi của '{unitName}' không được vượt quá 100.000.");
        }

        decimal unitPrice = 0m;
        if (!TryParseDecimal(rawRow.SellingPrice, out unitPrice) || unitPrice < 0m || unitPrice > MaxAllowedPrice)
        {
            errors.Add($"Giá bán ĐVT '{rawRow.SellingPrice.Raw}' phải từ 0 đến 1.000.000.000 đ.");
        }

        string? unitBarcode = string.IsNullOrWhiteSpace(rawRow.Barcode) ? null : rawRow.Barcode.Trim();
        if (!string.IsNullOrWhiteSpace(unitBarcode))
        {
            if (ScientificNotationRegex.IsMatch(unitBarcode))
            {
                errors.Add($"Mã vạch '{unitBarcode}' đang ở dạng khoa học (E+).");
            }
            else if (unitBarcode.Length > 50)
            {
                errors.Add("Mã vạch ĐVT quy đổi tối đa 50 ký tự.");
            }
            else if (unitBarcode.Any(char.IsWhiteSpace))
            {
                errors.Add("Mã vạch ĐVT quy đổi không được chứa khoảng trắng.");
            }
            else if (lookup.SeenBarcodesInFile.Contains(unitBarcode))
            {
                errors.Add($"Mã vạch '{unitBarcode}' bị trùng trong file Excel.");
            }
            else if (lookup.BarcodeOwnerByValue.TryGetValue(unitBarcode, out Guid ownerId))
            {
                lookup.ExistingByCode.TryGetValue(parentCode, out Product? parentProduct);
                if (parentProduct == null || ownerId != parentProduct.Id)
                {
                    lookup.ExistingById.TryGetValue(ownerId, out Product? ownerProduct);
                    string ownerCode = ownerProduct?.ProductCode ?? "SP khác";
                    errors.Add($"Mã vạch '{unitBarcode}' đã được dùng cho '{ownerCode}'.");
                }
            }
        }

        lookup.ExistingByCode.TryGetValue(parentCode, out Product? existingParent);
        lookup.StagedNewProductsByCode.TryGetValue(parentCode, out StagedNewProductInfo? stagedParent);
        bool parentExists = existingParent != null || stagedParent != null || lookup.SeenCodesInFile.Contains(parentCode);
        if (!parentExists)
        {
            errors.Add($"Không tìm thấy sản phẩm gốc '{parentCode}' cho ĐVT quy đổi '{unitName}'.");
        }
        else
        {
            string? parentBaseUnit = existingParent?.BaseUnit ?? stagedParent?.BaseUnit;
            if (!string.IsNullOrWhiteSpace(parentBaseUnit)
                && string.Equals(unitName, parentBaseUnit, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"ĐVT quy đổi '{unitName}' không được trùng với ĐVT cơ bản của '{parentCode}'.");
            }

            string conversionUnitKey = $"{parentCode}|{unitName}";
            if (lookup.SeenConversionUnitsInFile.Contains(conversionUnitKey))
            {
                errors.Add($"ĐVT quy đổi '{unitName}' của '{parentCode}' bị trùng trong file Excel.");
            }

            if (stagedParent != null && stagedParent.TotalStockQty > 0m && unitPrice <= 0m)
            {
                errors.Add($"Giá bán ĐVT '{unitName}' phải lớn hơn 0 khi sản phẩm có tồn kho ban đầu.");
            }
        }

        string displayName = string.IsNullOrWhiteSpace(rawRow.ProductName)
            ? $"{parentCode} ({unitName})"
            : rawRow.ProductName.Trim();

        if (errors.Count > 0)
        {
            string displayCode = string.IsNullOrWhiteSpace(rawRow.ProductCode) ? parentCode : rawRow.ProductCode.Trim();
            batch.ErrorCount++;
            batch.RowResults.Add(new InitialImportRowDto(
                rawRow.RowNumber, "ERROR", displayCode, displayName, unitName,
                null, unitPrice, 0m, null, 0m, string.Join(" ", errors)));
            return;
        }

        lookup.SeenConversionUnitsInFile.Add($"{parentCode}|{unitName}");
        if (!string.IsNullOrWhiteSpace(unitBarcode))
        {
            lookup.SeenBarcodesInFile.Add(unitBarcode);
        }

        batch.UpdateCount++;
        batch.ConversionUnitOperations.Add(new ParsedConversionUnitRowOp(
            rawRow.RowNumber, parentCode, unitName, Math.Round(conversionRate, 2), unitPrice, unitBarcode));
        batch.RowResults.Add(new InitialImportRowDto(
            rawRow.RowNumber, "UPDATE", parentCode, displayName, unitName,
            null, unitPrice, 0m, null, 0m,
            $"ĐVT quy đổi: {unitName} × {conversionRate:0.###} ({parentCode})"));
    }

    private static void ValidateAndAddProductRow(
        RawExcelProductRow rawRow,
        Dictionary<string, int> headerMap,
        string tenantId,
        InitialImportOptions options,
        ImportLookupContext lookup,
        ParsedInitialImportBatch batch)
    {
        List<string> errors = new List<string>();
        List<string> warnings = new List<string>();

        string code = rawRow.ProductCode.Trim();
        string name = rawRow.ProductName.Trim();

        // 0. Nếu Mã hàng đã được tạo mới ở dòng trước trong cùng file và là hàng quản lý lô-HSD -> xử lý dòng bổ sung / gộp lô HSD
        if (!string.IsNullOrWhiteSpace(code)
            && lookup.StagedNewProductsByCode.TryGetValue(code, out StagedNewProductInfo? stagedParent)
            && stagedParent.HasBatches)
        {
            ValidateAndAddAdditionalBatchRow(rawRow, stagedParent, headerMap, batch);
            return;
        }

        // 1. Mã hàng & đối chiếu sản phẩm đã có
        Product? existingProduct = ResolveExistingProductByCode(code, lookup, errors);

        // 2. Tên hàng hóa
        if (string.IsNullOrWhiteSpace(name))
        {
            errors.Add("Thiếu Tên hàng (*).");
        }
        else if (name.Length > 200)
        {
            errors.Add("Tên hàng tối đa 200 ký tự.");
        }

        // 3. Nhóm hàng (chỉ đưa vào PendingCategories sau khi toàn bộ dòng hợp lệ để tránh tạo nhóm mồ côi)
        CategoryResolutionResult categoryResolution = ResolveOrStagePendingCategory(rawRow.CategoryInput, tenantId, lookup, errors);
        Category? category = categoryResolution.Category;

        // 4. Mã vạch & tùy chọn xử lý trùng mã vạch khác mã hàng
        BarcodeResolutionResult barcodeResolution = ResolveBarcodeAndOwner(
            rawRow.Barcode, code, existingProduct, options, lookup, errors);
        existingProduct = barcodeResolution.MatchedExistingProduct;

        // 5. Tùy chọn xử lý trùng mã hàng/mã vạch nhưng khác tên hàng
        if (existingProduct != null
            && !string.IsNullOrWhiteSpace(name)
            && !string.Equals(existingProduct.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)
            && !options.ReplaceDuplicateName)
        {
            errors.Add($"Trùng mã '{existingProduct.ProductCode}' nhưng khác tên.");
        }

        // 6. ĐVT cơ bản, Giá bán, Giá vốn
        string baseUnit = ResolveBaseUnit(rawRow.UnitName, existingProduct, errors);
        decimal sellingPrice = ParseSellingPrice(rawRow.SellingPrice, existingProduct, errors);
        decimal? costPrice = ParseCostPrice(rawRow.CostPrice, existingProduct, errors);

        // 7. Các trường bool (1 / 0) & Mô tả
        bool defaultHasBatches = existingProduct?.HasBatches ?? false;
        if (!TryParseBool(rawRow.HasBatches, defaultHasBatches, out bool hasBatches))
        {
            errors.Add($"Quản lý lô-HSD '{rawRow.HasBatches}' không hợp lệ (nhập 1 hoặc 0).");
        }

        bool defaultIsActive = (existingProduct?.Status ?? ProductStatus.Active) == ProductStatus.Active;
        if (!TryParseBool(rawRow.IsActive, defaultIsActive, out bool isActive))
        {
            errors.Add($"Đang kinh doanh '{rawRow.IsActive}' không hợp lệ (nhập 1 hoặc 0).");
        }

        string? description = string.IsNullOrWhiteSpace(rawRow.Description)
            ? existingProduct?.Description
            : rawRow.Description.Trim();
        if (!string.IsNullOrWhiteSpace(description) && description.Length > MaxDescriptionLength)
        {
            errors.Add($"Mô tả tối đa {MaxDescriptionLength} ký tự.");
        }

        // 8. Tồn kho ban đầu & Hạn sử dụng (chỉ khởi tạo tồn cho sản phẩm mới; sản phẩm đã có luôn giữ nguyên tồn kho)
        StockValidationResult stockValidation = ValidateStockAndExpiry(
            rawRow.InitialStock, rawRow.ExpiryDate, hasBatches, existingProduct != null,
            headerMap.ContainsKey("ExpiryDate"), errors, warnings);

        // 9. Validate Giá vốn & Giá bán khi có tồn kho ban đầu:
        //    - SP mới có tồn ban đầu > 0: bắt buộc Giá vốn > 0 và Giá bán > 0 (ERROR)
        //    - SP mới không có tồn ban đầu nhưng nhập Giá vốn = 0: cảnh báo (WARNING)
        //    - SP đã tồn tại (UPDATE): không cho ghi đè Giá vốn, luôn giữ nguyên existingProduct.CostPrice
        if (existingProduct == null)
        {
            if (stockValidation.WillWriteStock && stockValidation.EffectiveStockQty > 0m)
            {
                if (!costPrice.HasValue || costPrice.Value <= 0m)
                {
                    errors.Add("Sản phẩm có tồn kho (> 0) bắt buộc phải nhập Giá vốn > 0.");
                }
                if (sellingPrice <= 0m)
                {
                    errors.Add("Sản phẩm có tồn kho (> 0) bắt buộc phải nhập Giá bán > 0.");
                }
            }
            else if (!rawRow.CostPrice.IsEmpty && costPrice.HasValue && costPrice.Value == 0m)
            {
                warnings.Add("Giá vốn đang là 0đ.");
            }
        }
        else
        {
            decimal? excelCostPrice = costPrice;
            costPrice = existingProduct.CostPrice;
            if (!rawRow.CostPrice.IsEmpty
                && excelCostPrice.HasValue
                && excelCostPrice.Value != (existingProduct.CostPrice ?? 0m))
            {
                warnings.Add("Không ghi đè Giá vốn (giữ nguyên giá vốn hiện tại).");
            }
        }
        if (existingProduct == null && costPrice.HasValue && costPrice.Value > 0m && sellingPrice > 0m && costPrice.Value > sellingPrice)
        {
            warnings.Add("Giá vốn cao hơn Giá bán.");
        }
        if (existingProduct != null
            && !options.UpdateDescription
            && !string.IsNullOrWhiteSpace(rawRow.Description)
            && !string.Equals(existingProduct.Description ?? string.Empty, rawRow.Description.Trim(), StringComparison.Ordinal))
        {
            warnings.Add("Không cập nhật Mô tả (đang chọn Không).");
        }
        if (existingProduct != null && !options.UpdateSellingPrice)
        {
            decimal existingSellingPrice = existingProduct.GetBaseSellingPrice();
            if (!rawRow.SellingPrice.IsEmpty && sellingPrice != existingSellingPrice)
            {
                warnings.Add("Không cập nhật Giá bán (đang chọn Không).");
            }
            sellingPrice = existingSellingPrice;
        }

        decimal stockValue = Math.Round(stockValidation.EffectiveStockQty * (costPrice ?? 0m), 2);
        string? expiryDisplay = stockValidation.ExpiryDate?.ToString(DateFormatDisplay, CultureInfo.InvariantCulture);

        if (errors.Count > 0)
        {
            string? errorWarningMessage = warnings.Count > 0 ? string.Join(" ", warnings) : null;
            string errorCodeLabel = string.IsNullOrWhiteSpace(code) ? "(Tự sinh)" : code;
            string errorNameLabel = string.IsNullOrWhiteSpace(name) ? "—" : name;
            batch.ErrorCount++;
            batch.RowResults.Add(new InitialImportRowDto(
                rawRow.RowNumber, "ERROR", errorCodeLabel, errorNameLabel, baseUnit,
                costPrice, sellingPrice, stockValidation.EffectiveStockQty, expiryDisplay, stockValue,
                string.Join(" ", errors), errorWarningMessage));
            return;
        }

        // Chỉ ghi nhận mã hàng, mã vạch và nhóm hàng mới vào lookup khi dòng đã vượt qua toàn bộ bước kiểm tra
        if (!string.IsNullOrWhiteSpace(code))
        {
            lookup.SeenCodesInFile.Add(code);
            if (existingProduct == null)
            {
                StagedNewProductInfo stagedInfo = new StagedNewProductInfo(
                    code: code.ToUpperInvariant(),
                    name: name,
                    baseUnit: baseUnit,
                    barcode: barcodeResolution.ResolvedBarcode,
                    hasBatches: hasBatches,
                    sellingPrice: sellingPrice,
                    costPrice: costPrice);
                if (stockValidation.WillWriteStock && stockValidation.EffectiveStockQty > 0m)
                {
                    stagedInfo.TotalStockQty = stockValidation.EffectiveStockQty;
                    stagedInfo.TotalStockValue = stockValue;
                    if (hasBatches && stockValidation.ExpiryDate.HasValue)
                    {
                        stagedInfo.BatchQuantitiesByExpiry[stockValidation.ExpiryDate.Value.Date] = stockValidation.EffectiveStockQty;
                    }
                }
                lookup.StagedNewProductsByCode[code] = stagedInfo;
            }
        }
        if (!string.IsNullOrWhiteSpace(barcodeResolution.InputBarcode))
        {
            lookup.SeenBarcodesInFile.Add(barcodeResolution.InputBarcode);
        }
        if (categoryResolution.IsNewlyStaged && category != null && !string.IsNullOrWhiteSpace(categoryResolution.NormalizedKey))
        {
            category.CategoryCode = $"DM{lookup.NextCategoryNumber:D3}";
            lookup.NextCategoryNumber++;
            lookup.PendingCategories[categoryResolution.NormalizedKey] = category;
            lookup.CategoryByKey.TryAdd(categoryResolution.NormalizedKey, category);
            lookup.CategoryByKey.TryAdd(category.CategoryCode, category);
            warnings.Insert(0, $"Tạo nhóm mới: {category.Name} ({category.CategoryCode}).");
        }
        string? warningMessage = warnings.Count > 0 ? string.Join(" ", warnings) : null;

        bool isUpdate = existingProduct != null;
        if (isUpdate)
        {
            batch.UpdateCount++;
        }
        else
        {
            batch.CreateCount++;
        }

        if (stockValidation.WillWriteStock && stockValidation.EffectiveStockQty > 0m)
        {
            batch.TotalInitialStockQty += stockValidation.EffectiveStockQty;
            batch.TotalInitialStockValue += stockValue;
        }

        ParsedInitialImportOp productOp = new ParsedInitialImportOp(
            RowNumber: rawRow.RowNumber,
            ExistingProduct: existingProduct,
            RequestedCode: string.IsNullOrWhiteSpace(code) ? null : code,
            ReplaceProductCode: barcodeResolution.ShouldReplaceProductCode,
            Name: name,
            CategoryId: category!.Id,
            Barcode: barcodeResolution.ResolvedBarcode,
            BaseUnit: baseUnit,
            SellingPrice: sellingPrice,
            CostPrice: costPrice,
            HasBatches: hasBatches,
            Status: isActive ? ProductStatus.Active : ProductStatus.Inactive,
            Description: description,
            HasInitialStockInput: stockValidation.WillWriteStock,
            InitialStock: stockValidation.EffectiveStockQty,
            ExpiryDate: stockValidation.ExpiryDate);
        batch.ProductOperations.Add(productOp);

        string actionLabel = isUpdate ? "UPDATE" : "CREATE";
        string displayCode;
        if (existingProduct != null)
        {
            displayCode = existingProduct.ProductCode;
        }
        else if (string.IsNullOrWhiteSpace(code))
        {
            displayCode = "(Tự sinh SP...)";
        }
        else
        {
            displayCode = code.ToUpperInvariant();
        }
        string rowMessage = BuildPreviewRowMessage(productOp, options);

        batch.RowResults.Add(new InitialImportRowDto(
            rawRow.RowNumber, actionLabel, displayCode, name, baseUnit,
            costPrice, sellingPrice, stockValidation.EffectiveStockQty, expiryDisplay, stockValue,
            rowMessage, warningMessage));
    }

    private static void ValidateAndAddAdditionalBatchRow(
        RawExcelProductRow rawRow,
        StagedNewProductInfo stagedParent,
        Dictionary<string, int> headerMap,
        ParsedInitialImportBatch batch)
    {
        List<string> errors = new List<string>();
        List<string> warnings = new List<string>();

        if (!TryParseBool(rawRow.HasBatches, true, out bool rowHasBatches))
        {
            errors.Add($"Quản lý lô-HSD '{rawRow.HasBatches}' không hợp lệ (nhập 1 hoặc 0).");
        }
        else if (!rowHasBatches)
        {
            errors.Add($"Sản phẩm '{stagedParent.Code}' đang quản lý theo lô-HSD, dòng bổ sung lô phải bật Quản lý lô-HSD (1).");
        }

        if (!string.IsNullOrWhiteSpace(rawRow.Barcode))
        {
            string rowBarcode = rawRow.Barcode.Trim();
            if (!string.Equals(rowBarcode, stagedParent.Barcode ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"Dòng bổ sung lô cho '{stagedParent.Code}' không được thay đổi Mã vạch so với sản phẩm gốc.");
            }
        }

        decimal stockQty = 0m;
        if (rawRow.InitialStock.IsEmpty || !TryParseDecimal(rawRow.InitialStock, out stockQty) || stockQty <= 0m)
        {
            errors.Add($"Dòng bổ sung lô HSD cho '{stagedParent.Code}' phải có Tồn kho > 0.");
            stockQty = 0m;
        }
        else
        {
            stockQty = Math.Round(stockQty, 3, MidpointRounding.AwayFromZero);
        }

        DateTime? parsedExpiryDate = null;
        if (string.IsNullOrWhiteSpace(rawRow.ExpiryDate))
        {
            if (headerMap.ContainsKey("ExpiryDate"))
            {
                errors.Add($"Dòng bổ sung lô cho '{stagedParent.Code}' bắt buộc phải nhập Hạn sử dụng.");
            }
            else
            {
                errors.Add("File Excel thiếu cột Hạn sử dụng để bổ sung lô.");
            }
        }
        else if (!TryParseExpiryDate(rawRow.ExpiryDate, out DateTime parsedExpiry))
        {
            errors.Add($"Hạn sử dụng '{rawRow.ExpiryDate}' không hợp lệ (dùng yyyy-MM-dd hoặc dd/MM/yyyy).");
        }
        else if (parsedExpiry.Date < BranchStockAvailability.StoreToday)
        {
            errors.Add($"Hạn sử dụng '{rawRow.ExpiryDate}' không được nhỏ hơn ngày hiện tại ({BranchStockAvailability.StoreToday.ToString(DateFormatDisplay, CultureInfo.InvariantCulture)}).");
        }
        else
        {
            parsedExpiryDate = parsedExpiry.Date;
        }

        decimal? effectiveCostPrice = stagedParent.CostPrice;
        if (!rawRow.CostPrice.IsEmpty)
        {
            if (!TryParseDecimal(rawRow.CostPrice, out decimal parsedCost) || parsedCost < 0m || parsedCost > MaxAllowedPrice)
            {
                errors.Add($"Giá vốn '{rawRow.CostPrice.Raw}' phải từ 0 đến 1.000.000.000 đ.");
            }
            else
            {
                effectiveCostPrice = parsedCost;
            }
        }

        if (stockQty > 0m && (!effectiveCostPrice.HasValue || effectiveCostPrice.Value <= 0m))
        {
            errors.Add("Sản phẩm có tồn kho (> 0) bắt buộc phải nhập Giá vốn > 0.");
        }

        string? expiryDisplay = parsedExpiryDate?.ToString(DateFormatDisplay, CultureInfo.InvariantCulture);
        decimal stockValue = Math.Round(stockQty * (effectiveCostPrice ?? 0m), 2);

        if (errors.Count > 0)
        {
            batch.ErrorCount++;
            batch.RowResults.Add(new InitialImportRowDto(
                rawRow.RowNumber, "ERROR", stagedParent.Code, stagedParent.Name, stagedParent.BaseUnit,
                effectiveCostPrice, stagedParent.SellingPrice, stockQty, expiryDisplay, stockValue,
                string.Join(" ", errors)));
            return;
        }

        DateTime lotExpiry = parsedExpiryDate!.Value;
        bool isMergedLot = stagedParent.BatchQuantitiesByExpiry.TryGetValue(lotExpiry, out decimal previousLotQty);
        decimal newLotQty = previousLotQty + stockQty;
        stagedParent.BatchQuantitiesByExpiry[lotExpiry] = newLotQty;
        stagedParent.TotalStockQty += stockQty;
        stagedParent.TotalStockValue += stockValue;

        if (stagedParent.CostPrice.HasValue && effectiveCostPrice.HasValue && effectiveCostPrice.Value != stagedParent.CostPrice.Value)
        {
            warnings.Add("Giá vốn khác dòng đầu: sẽ tính bình quân gia quyền khi lưu.");
        }

        batch.UpdateCount++;
        batch.TotalInitialStockQty += stockQty;
        batch.TotalInitialStockValue += stockValue;

        ParsedInitialImportOp batchOp = new ParsedInitialImportOp(
            RowNumber: rawRow.RowNumber,
            ExistingProduct: null,
            RequestedCode: stagedParent.Code,
            ReplaceProductCode: false,
            Name: stagedParent.Name,
            CategoryId: Guid.Empty,
            Barcode: stagedParent.Barcode,
            BaseUnit: stagedParent.BaseUnit,
            SellingPrice: stagedParent.SellingPrice,
            CostPrice: effectiveCostPrice,
            HasBatches: true,
            Status: ProductStatus.Active,
            Description: null,
            HasInitialStockInput: true,
            InitialStock: stockQty,
            ExpiryDate: lotExpiry,
            IsAdditionalBatchRow: true,
            IsMergedBatchRow: isMergedLot,
            MergedLotTotalQty: newLotQty);
        batch.ProductOperations.Add(batchOp);

        string previewMessage = isMergedLot
            ? $"Gộp vào lô HSD {expiryDisplay}: +{stockQty:0.###} → Tổng lô {newLotQty:0.###} {stagedParent.BaseUnit}"
            : $"Bổ sung lô HSD {expiryDisplay} · Tồn: {stockQty:0.###} {stagedParent.BaseUnit}";
        string? warningMessage = warnings.Count > 0 ? string.Join(" ", warnings) : null;

        batch.RowResults.Add(new InitialImportRowDto(
            rawRow.RowNumber, "UPDATE", stagedParent.Code, stagedParent.Name, stagedParent.BaseUnit,
            effectiveCostPrice, stagedParent.SellingPrice, stockQty, expiryDisplay, stockValue,
            previewMessage, warningMessage));
    }

    private static Product? ResolveExistingProductByCode(
        string code,
        ImportLookupContext lookup,
        List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        if (code.Length > 50)
        {
            errors.Add("Mã hàng tối đa 50 ký tự.");
        }
        else if (!ProductCodeRegex.IsMatch(code.ToUpperInvariant()))
        {
            errors.Add($"Mã hàng '{code}' chỉ được chứa chữ cái không dấu, chữ số, dấu '-' hoặc '_'.");
        }
        else if (lookup.SeenCodesInFile.Contains(code))
        {
            errors.Add($"Mã hàng '{code}' bị trùng lặp trong file Excel.");
        }

        lookup.ExistingByCode.TryGetValue(code, out Product? existingProduct);
        return existingProduct;
    }

    private static CategoryResolutionResult ResolveOrStagePendingCategory(
        string rawCategoryInput,
        string tenantId,
        ImportLookupContext lookup,
        List<string> errors)
    {
        string cleanCategoryName = NormalizeCategoryInput(rawCategoryInput);
        if (string.IsNullOrWhiteSpace(cleanCategoryName))
        {
            errors.Add("Thiếu Nhóm hàng (*).");
            return new CategoryResolutionResult(null, false, null);
        }

        string normalizedKey = RemoveVietnameseTones(cleanCategoryName);
        if (lookup.CategoryByKey.TryGetValue(cleanCategoryName, out Category? existingCategory))
        {
            return new CategoryResolutionResult(existingCategory, false, normalizedKey);
        }
        if (lookup.CategoryByKey.TryGetValue(normalizedKey, out Category? existingByName))
        {
            return new CategoryResolutionResult(existingByName, false, normalizedKey);
        }

        if (cleanCategoryName.Length > MaxCategoryNameLength)
        {
            errors.Add($"Tên nhóm hàng tối đa {MaxCategoryNameLength} ký tự.");
            return new CategoryResolutionResult(null, false, null);
        }

        Category pendingCategory = new Category
        {
            Id = Uuid7.NewGuid(),
            TenantId = tenantId,
            Name = cleanCategoryName,
            CreatedAt = DateTime.UtcNow,
        };

        return new CategoryResolutionResult(pendingCategory, true, normalizedKey);
    }

    private static BarcodeResolutionResult ResolveBarcodeAndOwner(
        string rawBarcode,
        string requestedCode,
        Product? existingProduct,
        InitialImportOptions options,
        ImportLookupContext lookup,
        List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(rawBarcode))
        {
            return new BarcodeResolutionResult(existingProduct?.Barcode, null, existingProduct, false);
        }

        string trimmedBarcode = rawBarcode.Trim();
        if (ScientificNotationRegex.IsMatch(trimmedBarcode))
        {
            errors.Add($"Mã vạch '{rawBarcode}' đang ở dạng khoa học (E+). Vui lòng định dạng kiểu Text.");
            return new BarcodeResolutionResult(trimmedBarcode, null, existingProduct, false);
        }
        if (trimmedBarcode.Length > 50)
        {
            errors.Add("Mã vạch tối đa 50 ký tự.");
            return new BarcodeResolutionResult(trimmedBarcode, null, existingProduct, false);
        }
        if (trimmedBarcode.Any(char.IsWhiteSpace))
        {
            errors.Add("Mã vạch không được chứa khoảng trắng.");
            return new BarcodeResolutionResult(trimmedBarcode, null, existingProduct, false);
        }
        if (lookup.SeenBarcodesInFile.Contains(trimmedBarcode))
        {
            errors.Add($"Mã vạch '{trimmedBarcode}' bị trùng trong file Excel.");
            return new BarcodeResolutionResult(trimmedBarcode, null, existingProduct, false);
        }

        if (lookup.BarcodeOwnerByValue.TryGetValue(trimmedBarcode, out Guid ownerId) && ownerId != existingProduct?.Id)
        {
            lookup.ExistingById.TryGetValue(ownerId, out Product? barcodeOwner);
            if (options.ReplaceDuplicateBarcode
                && existingProduct == null
                && barcodeOwner != null)
            {
                bool shouldReplaceCode = !string.IsNullOrWhiteSpace(requestedCode);
                return new BarcodeResolutionResult(trimmedBarcode, trimmedBarcode, barcodeOwner, shouldReplaceCode);
            }

            string ownerCode = barcodeOwner?.ProductCode ?? "SP khác";
            errors.Add($"Mã vạch '{trimmedBarcode}' đã được dùng cho '{ownerCode}'.");
        }

        return new BarcodeResolutionResult(trimmedBarcode, trimmedBarcode, existingProduct, false);
    }

    private static string ResolveBaseUnit(string rawBaseUnit, Product? existingProduct, List<string> errors)
    {
        string baseUnit;
        if (!string.IsNullOrWhiteSpace(rawBaseUnit))
        {
            baseUnit = rawBaseUnit.Trim();
        }
        else if (existingProduct != null)
        {
            baseUnit = existingProduct.BaseUnit;
        }
        else
        {
            baseUnit = "Cái";
        }

        if (baseUnit.Length > MaxBaseUnitLength)
        {
            errors.Add($"ĐVT cơ bản tối đa {MaxBaseUnitLength} ký tự.");
        }
        return baseUnit;
    }

    private static decimal ParseSellingPrice(ExcelNumericInput rawSellingPrice, Product? existingProduct, List<string> errors)
    {
        if (!rawSellingPrice.IsEmpty)
        {
            if (!TryParseDecimal(rawSellingPrice, out decimal parsedPrice) || parsedPrice < 0m || parsedPrice > MaxAllowedPrice)
            {
                errors.Add($"Giá bán '{rawSellingPrice.Raw}' phải từ 0 đến 1.000.000.000 đ.");
                return 0m;
            }
            return parsedPrice;
        }

        if (existingProduct == null)
        {
            errors.Add("Thiếu Giá bán (*) cho sản phẩm mới.");
            return 0m;
        }

        return existingProduct.GetBaseSellingPrice();
    }

    private static decimal? ParseCostPrice(ExcelNumericInput rawCostPrice, Product? existingProduct, List<string> errors)
    {
        if (rawCostPrice.IsEmpty)
        {
            return existingProduct?.CostPrice;
        }

        if (!TryParseDecimal(rawCostPrice, out decimal parsedCost) || parsedCost < 0m || parsedCost > MaxAllowedPrice)
        {
            errors.Add($"Giá vốn '{rawCostPrice.Raw}' phải từ 0 đến 1.000.000.000 đ.");
            return existingProduct?.CostPrice;
        }

        return parsedCost;
    }

    private static StockValidationResult ValidateStockAndExpiry(
        ExcelNumericInput rawInitialStock,
        string rawExpiry,
        bool hasBatches,
        bool isExistingProduct,
        bool fileHasExpiryColumn,
        List<string> errors,
        List<string> warnings)
    {
        bool hasStockInput = !rawInitialStock.IsEmpty;
        decimal stockQty = 0m;

        if (hasStockInput)
        {
            if (!TryParseDecimal(rawInitialStock, out stockQty) || stockQty < 0m)
            {
                errors.Add($"Tồn kho '{rawInitialStock.Raw}' phải là số ≥ 0.");
                stockQty = 0m;
            }
            else
            {
                stockQty = Math.Round(stockQty, 3, MidpointRounding.AwayFromZero);
            }
        }

        bool willWriteStock = !isExistingProduct && hasStockInput;
        DateTime? expiryDate = null;

        if (!string.IsNullOrWhiteSpace(rawExpiry))
        {
            if (!hasBatches)
            {
                errors.Add("Sản phẩm không quản lý theo lô & HSD nên không nhập cột Hạn sử dụng.");
            }
            else if (!TryParseExpiryDate(rawExpiry, out DateTime parsedExpiry))
            {
                errors.Add($"Hạn sử dụng '{rawExpiry}' không hợp lệ (dùng yyyy-MM-dd hoặc dd/MM/yyyy).");
            }
            else if (!isExistingProduct && parsedExpiry.Date < BranchStockAvailability.StoreToday)
            {
                errors.Add($"Hạn sử dụng '{rawExpiry}' không được nhỏ hơn ngày hiện tại ({BranchStockAvailability.StoreToday.ToString(DateFormatDisplay, CultureInfo.InvariantCulture)}).");
            }
            else
            {
                expiryDate = parsedExpiry;
            }
        }
        else if (hasBatches && willWriteStock && stockQty > 0m)
        {
            if (fileHasExpiryColumn)
            {
                errors.Add("Sản phẩm quản lý theo lô & HSD phải nhập Hạn sử dụng khi thiết lập tồn kho ban đầu.");
            }
            else
            {
                willWriteStock = false;
                warnings.Add("File không có cột Hạn sử dụng: sẽ tạo SP quản lý lô nhưng chưa ghi tồn kho ban đầu.");
            }
        }

        decimal effectiveStockQty = willWriteStock ? stockQty : 0m;
        return new StockValidationResult(willWriteStock, effectiveStockQty, expiryDate);
    }

    private static List<string> CollectOverwrittenFields(ParsedInitialImportOp op, InitialImportOptions options)
    {
        List<string> fields = new List<string>();
        Product? existing = op.ExistingProduct;
        if (existing == null)
        {
            return fields;
        }

        if (op.ReplaceProductCode && !string.IsNullOrWhiteSpace(op.RequestedCode))
        {
            string newCode = op.RequestedCode.Trim().ToUpperInvariant();
            if (!string.Equals(existing.ProductCode, newCode, StringComparison.OrdinalIgnoreCase))
            {
                fields.Add($"Mã hàng ({existing.ProductCode} → {newCode})");
            }
        }
        if (options.ReplaceDuplicateName && !string.Equals(existing.Name.Trim(), op.Name, StringComparison.OrdinalIgnoreCase))
        {
            fields.Add("Tên hàng");
        }
        if (existing.CategoryId != op.CategoryId)
        {
            fields.Add("Nhóm hàng");
        }
        if (!string.Equals(existing.Barcode ?? string.Empty, op.Barcode ?? string.Empty, StringComparison.OrdinalIgnoreCase))
        {
            fields.Add("Mã vạch");
        }
        if (!string.Equals(existing.BaseUnit, op.BaseUnit, StringComparison.OrdinalIgnoreCase))
        {
            fields.Add("ĐVT");
        }
        if (options.UpdateSellingPrice && existing.GetBaseSellingPrice() != op.SellingPrice)
        {
            fields.Add("Giá bán");
        }
        if (existing.HasBatches != op.HasBatches)
        {
            fields.Add("Quản lý lô-HSD");
        }
        if (existing.Status != op.Status)
        {
            fields.Add("Trạng thái");
        }
        if (options.UpdateDescription && !string.Equals(existing.Description ?? string.Empty, op.Description ?? string.Empty, StringComparison.Ordinal))
        {
            fields.Add("Mô tả");
        }

        return fields;
    }

    private static string BuildPreviewRowMessage(ParsedInitialImportOp op, InitialImportOptions options)
    {
        if (op.ExistingProduct != null)
        {
            List<string> overwrittenFields = CollectOverwrittenFields(op, options);
            if (overwrittenFields.Count > 0)
            {
                return $"Ghi đè: {string.Join(", ", overwrittenFields)}";
            }
            return "Không có thay đổi";
        }

        if (op.InitialStock > 0m)
        {
            return $"Tạo mới · Tồn đầu: {op.InitialStock:0.###} {op.BaseUnit}";
        }
        return "Tạo mới";
    }

    private async Task SaveImportedBatchAsync(
        string tenantId,
        Guid branchId,
        InitialImportOptions options,
        ParsedInitialImportBatch batch,
        CancellationToken ct)
    {
        await _unitOfWork.ExecuteInTransactionAsync(async innerCt =>
        {
            DateTime nowUtc = DateTime.UtcNow;
            Guid? actorId = _tenantContext.CurrentUserId == Guid.Empty ? null : _tenantContext.CurrentUserId;

            foreach (Category newCategory in batch.NewCategories)
            {
                newCategory.CreatedBy = actorId;
                newCategory.CreatedAt = nowUtc;
                await _db.Categories.AddAsync(newCategory, innerCt);
            }

            await SaveImportedProductsAsync(tenantId, branchId, options, batch, actorId, nowUtc, innerCt);
            await SaveImportedConversionUnitsAsync(tenantId, options, batch, nowUtc, innerCt);

            await _unitOfWork.SaveChangesAsync(innerCt);
            return true;
        }, ct);
    }

    private async Task SaveImportedProductsAsync(
        string tenantId,
        Guid branchId,
        InitialImportOptions options,
        ParsedInitialImportBatch batch,
        Guid? actorId,
        DateTime nowUtc,
        CancellationToken ct)
    {
        int nextCodeNumber = await ResolveNextProductCodeNumberAsync(tenantId, branchId, ct);
        Dictionary<Guid, List<BranchStock>> existingStocksByProduct = (await _db.BranchStocks
                .Where(s => s.TenantId == tenantId && s.BranchId == branchId && !s.IsDeleted)
                .ToListAsync(ct))
            .GroupBy(s => s.ProductId)
            .ToDictionary(g => g.Key, g => g.ToList());

        Dictionary<Guid, decimal> initialQtyByNewProduct = new Dictionary<Guid, decimal>();
        Dictionary<Guid, decimal> initialCostValueByNewProduct = new Dictionary<Guid, decimal>();
        HashSet<string> reservedCodes = new HashSet<string>(batch.ExistingByCode.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (ParsedInitialImportOp pendingOp in batch.ProductOperations)
        {
            if (!string.IsNullOrWhiteSpace(pendingOp.RequestedCode))
            {
                reservedCodes.Add(pendingOp.RequestedCode.Trim().ToUpperInvariant());
            }
        }

        foreach (ParsedInitialImportOp op in batch.ProductOperations)
        {
            if (op.IsAdditionalBatchRow)
            {
                if (string.IsNullOrWhiteSpace(op.RequestedCode)
                    || !batch.ExistingByCode.TryGetValue(op.RequestedCode, out Product? targetProduct))
                {
                    continue;
                }

                await UpsertInitialBranchStockAsync(
                    tenantId, branchId, targetProduct.Id, true, op.ExpiryDate,
                    op.InitialStock, existingStocksByProduct, actorId, nowUtc, ct);

                if (op.CostPrice.HasValue && op.InitialStock > 0m)
                {
                    decimal prevQty = initialQtyByNewProduct.GetValueOrDefault(targetProduct.Id);
                    decimal prevVal = initialCostValueByNewProduct.GetValueOrDefault(targetProduct.Id);
                    decimal totalQty = prevQty + op.InitialStock;
                    decimal totalVal = prevVal + Math.Round(op.InitialStock * op.CostPrice.Value, 2);
                    initialQtyByNewProduct[targetProduct.Id] = totalQty;
                    initialCostValueByNewProduct[targetProduct.Id] = totalVal;
                    if (totalQty > 0m)
                    {
                        targetProduct.CostPrice = Math.Round(totalVal / totalQty, 2, MidpointRounding.AwayFromZero);
                    }
                }

                int additionalRowIdx = batch.RowResults.FindIndex(r => r.RowNumber == op.RowNumber);
                if (additionalRowIdx >= 0)
                {
                    string expiryDisplay = op.ExpiryDate?.ToString(DateFormatDisplay, CultureInfo.InvariantCulture) ?? "—";
                    string committedBatchMsg = op.IsMergedBatchRow
                        ? $"Đã gộp vào lô HSD {expiryDisplay}: +{op.InitialStock:0.###} → Tổng lô {op.MergedLotTotalQty:0.###} {op.BaseUnit}"
                        : $"Đã bổ sung lô HSD {expiryDisplay} · Tồn: {op.InitialStock:0.###} {op.BaseUnit}";
                    batch.RowResults[additionalRowIdx] = batch.RowResults[additionalRowIdx] with
                    {
                        ProductCode = targetProduct.ProductCode,
                        Message = committedBatchMsg
                    };
                }
                continue;
            }

            List<string> overwrittenFields = CollectOverwrittenFields(op, options);
            SavedProductResult savedProduct;
            if (op.ExistingProduct == null)
            {
                string finalCode = string.IsNullOrWhiteSpace(op.RequestedCode)
                    ? GenerateUniqueCode(ref nextCodeNumber, reservedCodes)
                    : op.RequestedCode.Trim().ToUpperInvariant();
                reservedCodes.Add(finalCode);
                savedProduct = await CreateProductWithBaseUnitAsync(
                    tenantId, branchId, finalCode, op, batch.ExistingByCode, actorId, nowUtc, ct);
                if (op.HasInitialStockInput && op.InitialStock > 0m && op.CostPrice.HasValue)
                {
                    initialQtyByNewProduct[savedProduct.ProductId] = op.InitialStock;
                    initialCostValueByNewProduct[savedProduct.ProductId] = Math.Round(op.InitialStock * op.CostPrice.Value, 2);
                }
            }
            else
            {
                savedProduct = await UpdateExistingProductAsync(
                    tenantId, op, options, batch.ExistingByCode, nowUtc, ct);
            }

            if (op.HasInitialStockInput)
            {
                await UpsertInitialBranchStockAsync(
                    tenantId, branchId, savedProduct.ProductId, op.HasBatches, op.ExpiryDate,
                    op.InitialStock, existingStocksByProduct, actorId, nowUtc, ct);
            }

            int rowIndex = batch.RowResults.FindIndex(r => r.RowNumber == op.RowNumber);
            if (rowIndex >= 0)
            {
                string finalMessage;
                if (op.ExistingProduct == null)
                {
                    finalMessage = op.InitialStock > 0m
                        ? $"Đã tạo ({savedProduct.ProductCode}) · Tồn: {op.InitialStock:0.###} {op.BaseUnit}"
                        : $"Đã tạo ({savedProduct.ProductCode})";
                }
                else if (overwrittenFields.Count > 0)
                {
                    finalMessage = $"Đã ghi đè: {string.Join(", ", overwrittenFields)}";
                }
                else
                {
                    finalMessage = "Không có thay đổi";
                }

                batch.RowResults[rowIndex] = batch.RowResults[rowIndex] with
                {
                    ProductCode = savedProduct.ProductCode,
                    Message = finalMessage
                };
            }
        }
    }

    private async Task<SavedProductResult> CreateProductWithBaseUnitAsync(
        string tenantId,
        Guid branchId,
        string finalCode,
        ParsedInitialImportOp op,
        Dictionary<string, Product> existingByCode,
        Guid? actorId,
        DateTime nowUtc,
        CancellationToken ct)
    {
        Product newProduct = new Product
        {
            Id = Uuid7.NewGuid(),
            TenantId = tenantId,
            BranchId = branchId,
            ProductCode = finalCode,
            Barcode = op.Barcode,
            Name = op.Name,
            CategoryId = op.CategoryId,
            BaseUnit = op.BaseUnit,
            CostPrice = op.CostPrice,
            Status = op.Status,
            Description = op.Description,
            HasBatches = op.HasBatches,
            CreatedBy = actorId,
            CreatedAt = nowUtc,
            UpdatedAt = nowUtc,
        };

        await _db.Products.AddAsync(newProduct, ct);
        existingByCode[finalCode] = newProduct;

        ProductUnit baseUnit = CreateBaseProductUnit(tenantId, newProduct.Id, op, nowUtc);
        await _db.ProductUnits.AddAsync(baseUnit, ct);

        return new SavedProductResult(newProduct.Id, finalCode);
    }

    private async Task<SavedProductResult> UpdateExistingProductAsync(
        string tenantId,
        ParsedInitialImportOp op,
        InitialImportOptions options,
        Dictionary<string, Product> existingByCode,
        DateTime nowUtc,
        CancellationToken ct)
    {
        Product product = op.ExistingProduct!;
        if (op.ReplaceProductCode && !string.IsNullOrWhiteSpace(op.RequestedCode))
        {
            string newCode = op.RequestedCode.Trim().ToUpperInvariant();
            existingByCode.Remove(product.ProductCode);
            product.ProductCode = newCode;
            existingByCode[newCode] = product;
        }

        if (options.ReplaceDuplicateName)
        {
            product.Name = op.Name;
        }
        product.CategoryId = op.CategoryId;
        product.Barcode = op.Barcode;
        product.BaseUnit = op.BaseUnit;
        product.Status = op.Status;
        if (options.UpdateDescription)
        {
            product.Description = op.Description;
        }
        product.HasBatches = op.HasBatches;
        product.UpdatedAt = nowUtc;

        ProductUnit? existingBaseUnit = product.Units.FirstOrDefault(u => !u.IsDeleted && u.IsBaseUnit);
        if (existingBaseUnit == null)
        {
            ProductUnit newBaseUnit = CreateBaseProductUnit(tenantId, product.Id, op, nowUtc);
            await _db.ProductUnits.AddAsync(newBaseUnit, ct);
        }
        else
        {
            existingBaseUnit.UnitName = op.BaseUnit;
            if (options.UpdateSellingPrice)
            {
                existingBaseUnit.Price = op.SellingPrice;
            }
            existingBaseUnit.Barcode = op.Barcode;
            existingBaseUnit.UpdatedAt = nowUtc;
        }

        return new SavedProductResult(product.Id, product.ProductCode);
    }

    private static ProductUnit CreateBaseProductUnit(
        string tenantId,
        Guid productId,
        ParsedInitialImportOp op,
        DateTime nowUtc)
    {
        return new ProductUnit
        {
            Id = Uuid7.NewGuid(),
            TenantId = tenantId,
            ProductId = productId,
            UnitName = op.BaseUnit,
            ConversionRate = 1m,
            Price = op.SellingPrice,
            Barcode = op.Barcode,
            IsBaseUnit = true,
            IsPurchaseUnit = true,
            CreatedAt = nowUtc,
            UpdatedAt = nowUtc,
        };
    }

    private async Task SaveImportedConversionUnitsAsync(
        string tenantId,
        InitialImportOptions options,
        ParsedInitialImportBatch batch,
        DateTime nowUtc,
        CancellationToken ct)
    {
        foreach (ParsedConversionUnitRowOp unitOp in batch.ConversionUnitOperations)
        {
            if (!batch.ExistingByCode.TryGetValue(unitOp.ParentCode, out Product? parentProduct))
            {
                continue;
            }

            ProductUnit? existingUnit = parentProduct.Units.FirstOrDefault(u =>
                !u.IsDeleted
                && !u.IsBaseUnit
                && string.Equals(u.UnitName, unitOp.UnitName, StringComparison.OrdinalIgnoreCase));

            if (existingUnit != null)
            {
                existingUnit.ConversionRate = unitOp.ConversionRate;
                if (options.UpdateSellingPrice)
                {
                    existingUnit.Price = unitOp.Price;
                }
                if (!string.IsNullOrWhiteSpace(unitOp.Barcode))
                {
                    existingUnit.Barcode = unitOp.Barcode;
                }
                existingUnit.UpdatedAt = nowUtc;
            }
            else
            {
                ProductUnit newUnit = new ProductUnit
                {
                    Id = Uuid7.NewGuid(),
                    TenantId = tenantId,
                    ProductId = parentProduct.Id,
                    UnitName = unitOp.UnitName,
                    ConversionRate = unitOp.ConversionRate,
                    Price = unitOp.Price,
                    Barcode = unitOp.Barcode,
                    IsBaseUnit = false,
                    IsPurchaseUnit = false,
                    CreatedAt = nowUtc,
                    UpdatedAt = nowUtc,
                };
                await _db.ProductUnits.AddAsync(newUnit, ct);
            }
        }
    }

    private async Task UpsertInitialBranchStockAsync(
        string tenantId,
        Guid branchId,
        Guid productId,
        bool hasBatches,
        DateTime? expiryDate,
        decimal quantity,
        Dictionary<Guid, List<BranchStock>> existingStocksByProduct,
        Guid? actorId,
        DateTime nowUtc,
        CancellationToken ct)
    {
        Guid stockId = Uuid7.NewGuid();
        ValueTuple<DateTime?, string> lotIdentity = BranchStockAvailability.ResolveLotIdentity(hasBatches, expiryDate, stockId);
        DateTime? resolvedExpiryDate = lotIdentity.Item1;
        string resolvedBatchCode = lotIdentity.Item2;

        existingStocksByProduct.TryGetValue(productId, out List<BranchStock>? productStocks);
        BranchStock? matchedStock = hasBatches
            ? productStocks?.FirstOrDefault(s => string.Equals(s.BatchCode, resolvedBatchCode, StringComparison.OrdinalIgnoreCase))
            : productStocks?.FirstOrDefault();

        if (matchedStock != null)
        {
            matchedStock.QuantityOnHand += quantity;
            matchedStock.UpdatedAt = nowUtc;
            return;
        }

        if (quantity <= 0m)
        {
            return;
        }

        BranchStock createdStock = new BranchStock
        {
            Id = stockId,
            TenantId = tenantId,
            BranchId = branchId,
            ProductId = productId,
            BatchCode = resolvedBatchCode,
            ExpiryDate = resolvedExpiryDate,
            QuantityOnHand = quantity,
            CreatedBy = actorId,
            CreatedAt = nowUtc,
        };
        await _db.BranchStocks.AddAsync(createdStock, ct);

        if (productStocks == null)
        {
            existingStocksByProduct[productId] = new List<BranchStock> { createdStock };
        }
        else
        {
            productStocks.Add(createdStock);
        }
    }

    // =========================================================================
    // SHARED HELPERS — Tiện ích đọc/ghi Excel & truy vấn dùng chung
    // =========================================================================

    private async Task<List<Category>> LoadActiveCategoriesAsync(string tenantId, CancellationToken ct)
    {
        return await _db.Categories
            .AsNoTracking()
            .Where(c => c.TenantId == tenantId && !c.IsDeleted)
            .OrderBy(c => c.CategoryCode)
            .ThenBy(c => c.Name)
            .ToListAsync(ct);
    }

    private async Task<Dictionary<Guid, List<ProductUnit>>> LoadProductUnitsByProductIdAsync(
        string tenantId,
        List<Guid> productIds,
        CancellationToken ct)
    {
        List<ProductUnit> units = await _db.ProductUnits
            .AsNoTracking()
            .Where(u => u.TenantId == tenantId && !u.IsDeleted && productIds.Contains(u.ProductId))
            .OrderByDescending(u => u.IsBaseUnit)
            .ThenBy(u => u.ConversionRate)
            .ThenBy(u => u.UnitName)
            .ToListAsync(ct);

        return units.GroupBy(u => u.ProductId).ToDictionary(g => g.Key, g => g.ToList());
    }

    private async Task<Dictionary<Guid, List<BranchStock>>> LoadBranchStocksByProductIdAsync(
        string tenantId,
        Guid? branchId,
        List<Guid> productIds,
        CancellationToken ct)
    {
        IQueryable<BranchStock> query = _db.BranchStocks
            .AsNoTracking()
            .Where(s => s.TenantId == tenantId && !s.IsDeleted && productIds.Contains(s.ProductId));

        if (branchId.HasValue && branchId.Value != Guid.Empty)
        {
            query = query.Where(s => s.BranchId == branchId.Value);
        }

        List<BranchStock> stocks = await query.ToListAsync(ct);

        return stocks.GroupBy(s => s.ProductId).ToDictionary(g => g.Key, g => g.ToList());
    }

    private async Task<int> ResolveNextProductCodeNumberAsync(string tenantId, Guid branchId, CancellationToken ct)
    {
        List<string> codes = await _db.Products
            .AsNoTracking()
            .Where(p => p.TenantId == tenantId && p.BranchId == branchId && p.ProductCode.StartsWith("SP"))
            .Select(p => p.ProductCode)
            .ToListAsync(ct);

        int maxNum = 0;
        foreach (string code in codes)
        {
            if (code.Length > 2 && int.TryParse(code.AsSpan(2), out int parsedNumber) && parsedNumber > maxNum)
            {
                maxNum = parsedNumber;
            }
        }
        return maxNum + 1;
    }

    private static string GenerateUniqueCode(ref int nextNumber, HashSet<string> reservedCodes)
    {
        string code = $"SP{nextNumber:D6}";
        while (reservedCodes.Contains(code))
        {
            nextNumber++;
            code = $"SP{nextNumber:D6}";
        }
        nextNumber++;
        reservedCodes.Add(code);
        return code;
    }

    private static XLWorkbook CreateWorkbook(string title, string subject)
    {
        XLWorkbook workbook = new XLWorkbook();
        workbook.Properties.Title = title;
        workbook.Properties.Subject = subject;
        workbook.Properties.Author = "MT-GRMS";
        return workbook;
    }

    private static IXLWorksheet WriteProductTableHeaders(XLWorkbook workbook)
    {
        IXLWorksheet sheet = workbook.Worksheets.Add(ProductSheetName);
        for (int index = 0; index < ProductColumnHeaders.Length; index++)
        {
            IXLCell headerCell = sheet.Cell(HeaderRowNumber, index + 1);
            headerCell.Value = ProductColumnHeaders[index];
            headerCell.Style.Font.Bold = true;
        }
        return sheet;
    }

    private static void ApplyProductSheetFormatting(IXLWorksheet sheet)
    {
        for (int index = 0; index < ProductColumnWidths.Length; index++)
        {
            sheet.Column(index + 1).Width = ProductColumnWidths[index];
        }

        foreach (int textColIndex in TextFormattedColumns)
        {
            sheet.Column(textColIndex).Style.NumberFormat.Format = FormatText;
        }
    }

    private static void BuildCategoryReferenceSheet(XLWorkbook workbook, List<Category> categories)
    {
        IXLWorksheet sheet = workbook.Worksheets.Add(CategorySheetName);
        sheet.Cell(HeaderRowNumber, CategoryColCode).Value = "Mã nhóm hàng";
        sheet.Cell(HeaderRowNumber, CategoryColName).Value = "Tên nhóm hàng";
        sheet.Range(HeaderRowNumber, CategoryColCode, HeaderRowNumber, CategoryColName).Style.Font.Bold = true;

        int rowNumber = FirstDataRowNumber;
        foreach (Category category in categories)
        {
            sheet.Cell(rowNumber, CategoryColCode).Value = category.CategoryCode;
            sheet.Cell(rowNumber, CategoryColCode).Style.NumberFormat.Format = FormatText;
            sheet.Cell(rowNumber, CategoryColName).Value = category.Name;
            rowNumber++;
        }

        sheet.Column(CategoryColCode).Width = 20;
        sheet.Column(CategoryColName).Width = 32;
    }

    private static Dictionary<string, int> BuildImportHeaderMap(IXLWorksheet sheet)
    {
        Dictionary<string, int> map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int lastColumn = sheet.Row(HeaderRowNumber).LastCellUsed()?.Address.ColumnNumber ?? 0;

        for (int col = 1; col <= lastColumn; col++)
        {
            string rawHeader = sheet.Cell(HeaderRowNumber, col).GetString()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(rawHeader))
            {
                continue;
            }

            string normalized = NormalizeHeader(rawHeader);
            if (normalized is "ma hang" or "mahang" or "productcode" or "sku") map.TryAdd("ProductCode", col);
            else if (normalized is "ten hang" or "tenhang" or "ten san pham" or "name" or "productname") map.TryAdd("Name", col);
            else if (normalized is "ma nhom hang" or "manhomhang" or "nhom hang" or "categorycode" or "category") map.TryAdd("CategoryCode", col);
            else if (normalized is "ma vach" or "mavach" or "barcode") map.TryAdd("Barcode", col);
            else if (normalized is "ma dvt co ban" or "madvtcoban" or "baseunitcode") map.TryAdd("BaseUnitCode", col);
            else if (normalized is "quy doi" or "quydoi" or "he so quy doi" or "conversionrate") map.TryAdd("ConversionRate", col);
            else if (normalized is "dvt co ban" or "dvt" or "don vi co ban" or "baseunit") map.TryAdd("BaseUnit", col);
            else if (normalized is "gia ban" or "giaban" or "sellingprice") map.TryAdd("SellingPrice", col);
            else if (normalized is "gia von" or "giavon" or "costprice") map.TryAdd("CostPrice", col);
            else if (normalized.StartsWith("quan ly lo") || normalized is "hasbatches" or "lo hsd") map.TryAdd("HasBatches", col);
            else if (normalized.StartsWith("ton kho ban dau") || normalized.StartsWith("ton ban dau") || normalized.StartsWith("ton dau ky") || normalized is "ton kho" or "initialstock") map.TryAdd("InitialStock", col);
            else if (normalized.StartsWith("han su dung") || normalized.StartsWith("hsd") || normalized is "expirydate") map.TryAdd("ExpiryDate", col);
            else if (normalized.StartsWith("dang kinh doanh") || normalized is "isactive" or "trang thai") map.TryAdd("IsActive", col);
            else if (normalized.StartsWith("mo ta") || normalized is "description" or "ghi chu") map.TryAdd("Description", col);
        }

        return map;
    }

    private static int ResolveNextCategoryNumber(IEnumerable<string> categoryCodes)
    {
        int maxNum = 0;
        foreach (string categoryCode in categoryCodes)
        {
            if (categoryCode.StartsWith("DM", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(categoryCode.AsSpan(2), out int parsed)
                && parsed > maxNum)
            {
                maxNum = parsed;
            }
        }
        return maxNum + 1;
    }

    private static string NormalizeCategoryInput(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string trimmed = raw.Trim();
        if (trimmed.Contains(">>"))
        {
            string? leafName = trimmed
                .Split(">>", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .LastOrDefault();
            return string.IsNullOrWhiteSpace(leafName) ? trimmed : leafName;
        }
        return trimmed;
    }

    private static string GetCellString(IXLWorksheet sheet, int row, Dictionary<string, int> headerMap, string key)
    {
        if (!headerMap.TryGetValue(key, out int col))
        {
            return string.Empty;
        }

        IXLCell cell = sheet.Cell(row, col);
        if (cell.IsEmpty())
        {
            return string.Empty;
        }
        if (cell.DataType == XLDataType.Number)
        {
            return cell.GetDouble().ToString("0.####", CultureInfo.InvariantCulture);
        }
        return cell.GetString()?.Trim() ?? string.Empty;
    }

    private static string GetCellDateOrString(IXLWorksheet sheet, int row, Dictionary<string, int> headerMap, string key)
    {
        if (!headerMap.TryGetValue(key, out int col))
        {
            return string.Empty;
        }

        IXLCell cell = sheet.Cell(row, col);
        if (cell.IsEmpty())
        {
            return string.Empty;
        }
        if (cell.DataType == XLDataType.DateTime)
        {
            return cell.GetDateTime().ToString(DateFormatIso, CultureInfo.InvariantCulture);
        }
        if (cell.DataType == XLDataType.Number)
        {
            double numericValue = cell.GetDouble();
            if (numericValue >= 30000 && numericValue <= 80000)
            {
                try
                {
                    return DateTime.FromOADate(numericValue).ToString(DateFormatIso, CultureInfo.InvariantCulture);
                }
                catch
                {
                    // Fallback to numeric string
                }
            }
            return numericValue.ToString("0.####", CultureInfo.InvariantCulture);
        }
        return cell.GetString()?.Trim() ?? string.Empty;
    }

    private static ExcelNumericInput GetCellNumeric(IXLWorksheet sheet, int row, Dictionary<string, int> headerMap, string key)
    {
        if (!headerMap.TryGetValue(key, out int col))
        {
            return default;
        }

        IXLCell cell = sheet.Cell(row, col);
        if (cell.IsEmpty())
        {
            return default;
        }

        if (cell.DataType == XLDataType.Number)
        {
            double numericValue = cell.GetDouble();
            string raw = numericValue.ToString("G15", CultureInfo.InvariantCulture);
            if (!double.IsNaN(numericValue)
                && !double.IsInfinity(numericValue)
                && decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal exactValue))
            {
                return new ExcelNumericInput(exactValue.ToString("0.####", CultureInfo.InvariantCulture), exactValue);
            }
            return new ExcelNumericInput(raw, null);
        }

        return new ExcelNumericInput(cell.GetString()?.Trim() ?? string.Empty, null);
    }

    private static bool TryParseDecimal(ExcelNumericInput input, out decimal value)
    {
        if (input.ExactValue.HasValue)
        {
            value = input.ExactValue.Value;
            return true;
        }
        return TryParseDecimal(input.Raw, out value);
    }

    private static bool TryParseDecimal(string raw, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string cleaned = Regex.Replace(raw.Trim(), @"[^0-9,.\-]", string.Empty);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return false;
        }

        int lastComma = cleaned.LastIndexOf(',');
        int lastDot = cleaned.LastIndexOf('.');
        string normalized = cleaned;

        if (lastComma >= 0 && lastDot >= 0)
        {
            char decimalSep = lastComma > lastDot ? ',' : '.';
            char thousandSep = decimalSep == ',' ? '.' : ',';
            normalized = cleaned.Replace(thousandSep.ToString(), string.Empty).Replace(decimalSep, '.');
        }
        else if (lastComma >= 0 || lastDot >= 0)
        {
            char separator = lastComma >= 0 ? ',' : '.';
            int afterDigits = cleaned.Length - cleaned.LastIndexOf(separator) - 1;
            bool looksLikeThousands = afterDigits == 3 && Regex.IsMatch(cleaned, @"^-?\d{1,3}([.,]\d{3})+$");
            normalized = looksLikeThousands
                ? cleaned.Replace(separator.ToString(), string.Empty)
                : cleaned.Replace(separator, '.');
        }

        return decimal.TryParse(normalized, NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value)
               || decimal.TryParse(raw.Trim(), NumberStyles.Number, ViCulture, out value);
    }

    private static bool TryParseExpiryDate(string raw, out DateTime date)
    {
        date = default;
        string[] supportedFormats = [DateFormatIso, DateFormatDisplay, "d/M/yyyy", "dd-MM-yyyy", "yyyy/MM/dd"];
        if (DateTime.TryParseExact(raw.Trim(), supportedFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
        {
            date = parsed.Date;
            return true;
        }
        return false;
    }

    private static bool TryParseBool(string raw, bool fallback, out bool value)
    {
        value = fallback;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        string normalized = RemoveVietnameseTones(raw);
        if (normalized is "1" or "co" or "yes" or "true" or "x")
        {
            value = true;
            return true;
        }
        if (normalized is "0" or "khong" or "no" or "false")
        {
            value = false;
            return true;
        }
        return false;
    }

    private static string NormalizeHeader(string raw)
    {
        string noAccents = RemoveVietnameseTones(raw).Replace("(*)", string.Empty).Replace("*", string.Empty);
        noAccents = Regex.Replace(noAccents, @"[&/\-_()]", " ");
        return Regex.Replace(noAccents, @"\s+", " ").Trim();
    }

    private static string RemoveVietnameseTones(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        string normalized = input.Normalize(NormalizationForm.FormD);
        StringBuilder builder = new StringBuilder(normalized.Length);
        foreach (char ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(ch);
            }
        }
        return builder.ToString().Normalize(NormalizationForm.FormC).Replace('đ', 'd').Replace('Đ', 'd').ToLowerInvariant().Trim();
    }

    private static string SanitizeExcelText(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }
        bool startsWithFormulaChar = value[0] is '=' or '+' or '-' or '@';
        return startsWithFormulaChar ? "'" + value : value;
    }

    private string RequireTenantId()
    {
        string tenantId = _tenantContext.CurrentTenantId;
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw new BusinessException("TENANT_REQUIRED", "Không xác định được cửa hàng hiện tại.");
        }
        return tenantId;
    }

    // =========================================================================
    // INTERNAL MODELS — Tránh dùng Tuple, đặt tên property tường minh
    // =========================================================================

    private readonly record struct ExcelNumericInput(string Raw, decimal? ExactValue)
    {
        public bool IsEmpty => string.IsNullOrWhiteSpace(Raw);
    }

    private sealed record CategoryResolutionResult(
        Category? Category,
        bool IsNewlyStaged,
        string? NormalizedKey);

    private sealed record BarcodeResolutionResult(
        string? ResolvedBarcode,
        string? InputBarcode,
        Product? MatchedExistingProduct,
        bool ShouldReplaceProductCode);

    private sealed record StockValidationResult(
        bool WillWriteStock,
        decimal EffectiveStockQty,
        DateTime? ExpiryDate);

    private sealed record SavedProductResult(Guid ProductId, string ProductCode);

    private sealed record RawExcelProductRow(
        int RowNumber,
        string ProductCode,
        string ProductName,
        string CategoryInput,
        string Barcode,
        string UnitName,
        string BaseUnitCode,
        ExcelNumericInput ConversionRate,
        ExcelNumericInput SellingPrice,
        ExcelNumericInput CostPrice,
        string HasBatches,
        ExcelNumericInput InitialStock,
        string ExpiryDate,
        string IsActive,
        string Description)
    {
        public bool IsCompletelyEmpty =>
            string.IsNullOrWhiteSpace(ProductCode)
            && string.IsNullOrWhiteSpace(ProductName)
            && string.IsNullOrWhiteSpace(CategoryInput)
            && SellingPrice.IsEmpty
            && InitialStock.IsEmpty;
    }

    private sealed class ImportLookupContext
    {
        public Dictionary<string, Category> CategoryByKey { get; }
        public Dictionary<string, Product> ExistingByCode { get; }
        public Dictionary<Guid, Product> ExistingById { get; }
        public Dictionary<string, Guid> BarcodeOwnerByValue { get; }
        public HashSet<string> SeenCodesInFile { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, StagedNewProductInfo> StagedNewProductsByCode { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> SeenBarcodesInFile { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> SeenConversionUnitsInFile { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Category> PendingCategories { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int NextCategoryNumber { get; set; }

        public ImportLookupContext(
            Dictionary<string, Category> categoryByKey,
            Dictionary<string, Product> existingByCode,
            Dictionary<Guid, Product> existingById,
            Dictionary<string, Guid> barcodeOwnerByValue,
            int nextCategoryNumber)
        {
            CategoryByKey = categoryByKey;
            ExistingByCode = existingByCode;
            ExistingById = existingById;
            BarcodeOwnerByValue = barcodeOwnerByValue;
            NextCategoryNumber = nextCategoryNumber;
        }
    }

    private sealed class StagedNewProductInfo
    {
        public string Code { get; }
        public string Name { get; }
        public string BaseUnit { get; }
        public string? Barcode { get; }
        public bool HasBatches { get; }
        public decimal SellingPrice { get; }
        public decimal? CostPrice { get; }
        public Dictionary<DateTime, decimal> BatchQuantitiesByExpiry { get; } = new();
        public decimal TotalStockQty { get; set; }
        public decimal TotalStockValue { get; set; }

        public StagedNewProductInfo(
            string code,
            string name,
            string baseUnit,
            string? barcode,
            bool hasBatches,
            decimal sellingPrice,
            decimal? costPrice)
        {
            Code = code;
            Name = name;
            BaseUnit = baseUnit;
            Barcode = barcode;
            HasBatches = hasBatches;
            SellingPrice = sellingPrice;
            CostPrice = costPrice;
        }
    }

    private sealed record ParsedInitialImportOp(
        int RowNumber,
        Product? ExistingProduct,
        string? RequestedCode,
        bool ReplaceProductCode,
        string Name,
        Guid CategoryId,
        string? Barcode,
        string BaseUnit,
        decimal SellingPrice,
        decimal? CostPrice,
        bool HasBatches,
        ProductStatus Status,
        string? Description,
        bool HasInitialStockInput,
        decimal InitialStock,
        DateTime? ExpiryDate,
        bool IsAdditionalBatchRow = false,
        bool IsMergedBatchRow = false,
        decimal MergedLotTotalQty = 0m);

    private sealed record ParsedConversionUnitRowOp(
        int RowNumber,
        string ParentCode,
        string UnitName,
        decimal ConversionRate,
        decimal Price,
        string? Barcode);

    private sealed class ParsedInitialImportBatch
    {
        public Dictionary<string, Product> ExistingByCode { get; }
        public List<Category> NewCategories { get; } = new();
        public List<InitialImportRowDto> RowResults { get; } = new();
        public List<ParsedInitialImportOp> ProductOperations { get; } = new();
        public List<ParsedConversionUnitRowOp> ConversionUnitOperations { get; } = new();
        public int CreateCount { get; set; }
        public int UpdateCount { get; set; }
        public int ErrorCount { get; set; }
        public decimal TotalInitialStockQty { get; set; }
        public decimal TotalInitialStockValue { get; set; }

        public ParsedInitialImportBatch(Dictionary<string, Product> existingByCode)
        {
            ExistingByCode = existingByCode;
        }
    }
}
