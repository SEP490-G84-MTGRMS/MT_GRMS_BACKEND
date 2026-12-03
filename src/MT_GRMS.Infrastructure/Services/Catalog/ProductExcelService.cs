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
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Services;

public class ProductExcelService : IProductExcelService
{
    public const string ProductSheetName = "DanhMucHangHoa";
    public const string CategorySheetName = "NhomHang";
    public const string GuideSheetName = "HuongDan";

    private static readonly string[] Headers =
    [
        "Mã hàng",                                    // 1 A
        "Tên hàng (*)",                               // 2 B
        "Mã nhóm hàng (*)",                           // 3 C
        "Tên nhóm hàng",                              // 4 D
        "Mã vạch",                                    // 5 E
        "ĐVT cơ bản (*)",                             // 6 F
        "Đơn vị quy đổi (Tên:HệSố:GiáBán:MãVạch)",    // 7 G
        "Đơn vị nhập",                                // 8 H
        "Giá bán (*)",                                // 9 I
        "Giá vốn",                                    // 10 J
        "Quản lý lô & HSD",                           // 11 K
        "Cận hạn (ngày)",                             // 12 L
        "Cho chia khay",                              // 13 M
        "Giá đóng khay (đ/kg)",                       // 14 N
        "Trạng thái",                                 // 15 O
        "Mô tả / Ghi chú",                            // 16 P
    ];

    private static readonly XLColor HeaderBg = XLColor.FromHtml("#0F766E");
    private static readonly XLColor EvenRowBg = XLColor.FromHtml("#F0FDFA");
    private static readonly XLColor OddRowBg = XLColor.FromHtml("#FFFFFF");
    private static readonly XLColor BorderColor = XLColor.FromHtml("#CBD5E1");
    private static readonly XLColor TextColor = XLColor.FromHtml("#0F172A");
    private static readonly XLColor GuideBg = XLColor.FromHtml("#F8FAFC");
    private static readonly CultureInfo ViCulture = new("vi-VN");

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

    public async Task<ProductExcelFileDto> ExportAsync(
        ProductQueryFilter? filter = null,
        CancellationToken cancellationToken = default)
    {
        var tenantId = RequireTenantId();
        var canViewCost = CanViewCostPrice();

        var products = await FetchAllFilteredProductsAsync(filter, cancellationToken);
        var categories = await _db.Categories
            .AsNoTracking()
            .Where(c => c.TenantId == tenantId && !c.IsDeleted)
            .OrderBy(c => c.CategoryCode)
            .ThenBy(c => c.Name)
            .ToListAsync(cancellationToken);

        var categoryById = categories.ToDictionary(c => c.Id);

        var productIds = products.Select(p => p.Id).ToList();
        var unitsByProductId = (await _db.ProductUnits
                .AsNoTracking()
                .Where(u => u.TenantId == tenantId && !u.IsDeleted && productIds.Contains(u.ProductId))
                .OrderByDescending(u => u.IsBaseUnit)
                .ThenBy(u => u.ConversionRate)
                .ThenBy(u => u.UnitName)
                .ToListAsync(cancellationToken))
            .GroupBy(u => u.ProductId)
            .ToDictionary(g => g.Key, g => g.ToList());

        using var workbook = CreateStyledWorkbook("Danh mục hàng hóa", "MT-GRMS Product Catalog Export");
        var ws = BuildProductSheetHeader(workbook);
        var catSheet = BuildCategoryReferenceSheet(workbook, categories);

        var rowIdx = 2;
        foreach (var p in products.OrderBy(x => x.ProductCode, StringComparer.OrdinalIgnoreCase))
        {
            categoryById.TryGetValue(p.CategoryId, out var cat);
            var units = unitsByProductId.GetValueOrDefault(p.Id) ?? new List<ProductUnit>();
            var conversionUnits = units.Where(u => !u.IsBaseUnit).ToList();
            var purchaseUnitRow = units.FirstOrDefault(u => u.IsPurchaseUnit);
            var purchaseUnitName = purchaseUnitRow?.UnitName
                ?? (!string.IsNullOrWhiteSpace(p.PurchaseUnit) ? p.PurchaseUnit : p.BaseUnit);

            var conversionSpec = FormatConversionSpec(conversionUnits);
            var isActive = string.Equals(p.Status, "Active", StringComparison.OrdinalIgnoreCase);

            WriteProductRow(
                ws,
                rowIdx,
                productCode: p.ProductCode,
                name: p.Name,
                categoryCode: cat?.CategoryCode ?? p.CategoryId.ToString(),
                categoryName: cat?.Name ?? p.CategoryName,
                barcode: p.Barcode ?? string.Empty,
                baseUnit: string.IsNullOrWhiteSpace(p.BaseUnit) ? "Cái" : p.BaseUnit,
                conversionSpec: conversionSpec,
                purchaseUnit: string.IsNullOrWhiteSpace(purchaseUnitName) ? "Cái" : purchaseUnitName,
                sellingPrice: p.SellingPrice,
                costPrice: canViewCost ? p.CostPrice : null,
                hasBatches: p.HasBatches,
                nearExpiryDays: p.HasBatches ? p.NearExpiryThresholdDays : null,
                allowRepack: p.AllowRepack,
                processedPricePerKg: p.AllowRepack ? p.ProcessedSellingPricePerKg : null,
                isActive: isActive,
                description: p.Description ?? string.Empty);

            rowIdx++;
        }

        var lastDataRow = Math.Max(rowIdx - 1, 2);
        FinalizeProductSheet(ws, lastDataRow, categories.Count, hasRows: products.Count > 0);
        BuildGuideSheet(workbook);

        using var ms = new MemoryStream();
        workbook.SaveAs(ms);
        var fileName = $"DanhMucHangHoa_{DateTime.UtcNow.AddHours(7):yyyyMMdd_HHmm}.xlsx";
        return new ProductExcelFileDto(ms.ToArray(), fileName);
    }

    public async Task<ProductExcelFileDto> GenerateTemplateAsync(
        CancellationToken cancellationToken = default)
    {
        var tenantId = RequireTenantId();
        var categories = await _db.Categories
            .AsNoTracking()
            .Where(c => c.TenantId == tenantId && !c.IsDeleted)
            .OrderBy(c => c.CategoryCode)
            .ThenBy(c => c.Name)
            .ToListAsync(cancellationToken);

        var sampleCat1 = categories.FirstOrDefault();
        var sampleCat2 = categories.Skip(1).FirstOrDefault() ?? sampleCat1;

        using var workbook = CreateStyledWorkbook("File mẫu nhập hàng hóa", "MT-GRMS Product Catalog Template");
        var ws = BuildProductSheetHeader(workbook);
        BuildCategoryReferenceSheet(workbook, categories);

        // 2 dòng ví dụ sát thực tế cửa hàng tạp hóa
        WriteProductRow(
            ws,
            2,
            productCode: string.Empty,
            name: "Nước ngọt Coca-Cola lon 320ml (Ví dụ)",
            categoryCode: sampleCat1?.CategoryCode ?? "DM001",
            categoryName: sampleCat1?.Name ?? "Nước giải khát",
            barcode: "8935049500544",
            baseUnit: "Lon",
            conversionSpec: "Lốc:6:58000:8935049500551; Thùng:24:225000:8935049500568",
            purchaseUnit: "Thùng",
            sellingPrice: 10000m,
            costPrice: 8200m,
            hasBatches: true,
            nearExpiryDays: 30,
            allowRepack: false,
            processedPricePerKg: null,
            isActive: true,
            description: "Để trống Mã hàng để hệ thống tự sinh mã SP mới; xóa 2 dòng ví dụ trước khi nhập thật.");

        WriteProductRow(
            ws,
            3,
            productCode: string.Empty,
            name: "Thịt ba rọi heo tươi (Ví dụ chia khay)",
            categoryCode: sampleCat2?.CategoryCode ?? "DM002",
            categoryName: sampleCat2?.Name ?? "Thực phẩm tươi sống",
            barcode: string.Empty,
            baseUnit: "Kg",
            conversionSpec: string.Empty,
            purchaseUnit: "Kg",
            sellingPrice: 145000m,
            costPrice: 118000m,
            hasBatches: true,
            nearExpiryDays: 3,
            allowRepack: true,
            processedPricePerKg: 155000m,
            isActive: true,
            description: "Bật chia khay yêu cầu Đơn vị nhập là Kg và tự động bật Quản lý lô & HSD.");

        FinalizeProductSheet(ws, 3, categories.Count, hasRows: true);
        BuildGuideSheet(workbook);

        using var ms = new MemoryStream();
        workbook.SaveAs(ms);
        return new ProductExcelFileDto(ms.ToArray(), $"Mau_NhapHangHoa_{DateTime.UtcNow.AddHours(7):yyyyMMdd}.xlsx");
    }

    public async Task<ProductExcelImportResultDto> ImportAsync(
        Stream fileStream,
        string fileName,
        bool previewOnly = false,
        CancellationToken cancellationToken = default)
    {
        var tenantId = RequireTenantId();
        if (fileStream == null || !fileStream.CanRead)
        {
            throw new BusinessException("INVALID_FILE", "File Excel không hợp lệ hoặc rỗng.");
        }

        var ext = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
        if (ext is not (".xlsx" or ".xlsm"))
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
            var ws = workbook.Worksheets.FirstOrDefault(w =>
                         string.Equals(w.Name, ProductSheetName, StringComparison.OrdinalIgnoreCase))
                     ?? workbook.Worksheets.FirstOrDefault(w =>
                         !string.Equals(w.Name, CategorySheetName, StringComparison.OrdinalIgnoreCase)
                         && !string.Equals(w.Name, GuideSheetName, StringComparison.OrdinalIgnoreCase))
                     ?? throw new BusinessException("INVALID_SHEET", "File Excel không có trang tính dữ liệu hợp lệ.");

            var headerMap = BuildHeaderMap(ws);
            if (!headerMap.ContainsKey("Name"))
            {
                throw new BusinessException(
                    "MISSING_REQUIRED_COLUMNS",
                    "Thiếu cột bắt buộc \"Tên hàng (*)\". Vui lòng tải file mẫu Excel từ hệ thống.");
            }
            if (!headerMap.ContainsKey("CategoryCode") && !headerMap.ContainsKey("CategoryName"))
            {
                throw new BusinessException(
                    "MISSING_REQUIRED_COLUMNS",
                    "Thiếu cột bắt buộc \"Mã nhóm hàng (*)\" hoặc \"Tên nhóm hàng\". Vui lòng tải file mẫu Excel từ hệ thống.");
            }

            var categories = await _db.Categories
                .AsNoTracking()
                .Where(c => c.TenantId == tenantId && !c.IsDeleted)
                .ToListAsync(cancellationToken);

            var categoryByKey = new Dictionary<string, Category>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in categories)
            {
                categoryByKey[c.Id.ToString()] = c;
                if (!string.IsNullOrWhiteSpace(c.CategoryCode))
                    categoryByKey[c.CategoryCode.Trim()] = c;
                var normalizedName = RemoveVietnameseTones(c.Name);
                if (!string.IsNullOrWhiteSpace(normalizedName))
                    categoryByKey.TryAdd(normalizedName, c);
            }

            var existingProducts = await _db.Products
                .Include(p => p.Units)
                .Where(p => p.TenantId == tenantId && !p.IsDeleted)
                .ToListAsync(cancellationToken);

            var existingByCode = existingProducts
                .Where(p => !string.IsNullOrWhiteSpace(p.ProductCode))
                .GroupBy(p => p.ProductCode.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // Map Barcode -> ProductId (bao gồm cả barcode sản phẩm và barcode các ĐVT quy đổi)
            var dbBarcodeOwner = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in existingProducts)
            {
                if (!string.IsNullOrWhiteSpace(p.Barcode))
                    dbBarcodeOwner.TryAdd(p.Barcode.Trim(), p.Id);
                foreach (var u in p.Units.Where(u => !u.IsDeleted && !string.IsNullOrWhiteSpace(u.Barcode)))
                {
                    dbBarcodeOwner.TryAdd(u.Barcode!.Trim(), p.Id);
                }
            }

            var seenCodesInFile = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenBarcodesInFile = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
            var parsedOperations = new List<ParsedRowOperation>();
            var rowDtos = new List<ProductExcelImportRowDto>();

            var createCount = 0;
            var updateCount = 0;
            var unchangedCount = 0;
            var errorCount = 0;

            for (var r = 2; r <= lastRow; r++)
            {
                var rawCode = GetCellString(ws, r, headerMap, "ProductCode");
                var rawName = GetCellString(ws, r, headerMap, "Name");
                var rawCatCode = GetCellString(ws, r, headerMap, "CategoryCode");
                var rawCatName = GetCellString(ws, r, headerMap, "CategoryName");
                var rawBarcode = GetCellString(ws, r, headerMap, "Barcode");
                var rawBaseUnit = GetCellString(ws, r, headerMap, "BaseUnit");
                var rawConversions = GetCellString(ws, r, headerMap, "Conversions");
                var rawPurchaseUnit = GetCellString(ws, r, headerMap, "PurchaseUnit");
                var rawSellingPrice = GetCellString(ws, r, headerMap, "SellingPrice");
                var rawCostPrice = GetCellString(ws, r, headerMap, "CostPrice");
                var rawHasBatches = GetCellString(ws, r, headerMap, "HasBatches");
                var rawNearExpiry = GetCellString(ws, r, headerMap, "NearExpiryDays");
                var rawAllowRepack = GetCellString(ws, r, headerMap, "AllowRepack");
                var rawProcessedPrice = GetCellString(ws, r, headerMap, "ProcessedPrice");
                var rawStatus = GetCellString(ws, r, headerMap, "Status");
                var rawDescription = GetCellString(ws, r, headerMap, "Description");

                // Bỏ qua dòng hoàn toàn trống
                if (string.IsNullOrWhiteSpace(rawCode)
                    && string.IsNullOrWhiteSpace(rawName)
                    && string.IsNullOrWhiteSpace(rawCatCode)
                    && string.IsNullOrWhiteSpace(rawCatName)
                    && string.IsNullOrWhiteSpace(rawBarcode)
                    && string.IsNullOrWhiteSpace(rawSellingPrice))
                {
                    continue;
                }

                var errors = new List<string>();
                var trimmedCode = rawCode.Trim();
                var trimmedName = rawName.Trim();

                Product? existing = null;
                if (!string.IsNullOrWhiteSpace(trimmedCode))
                {
                    if (trimmedCode.Length > 50)
                        errors.Add("Mã hàng tối đa 50 ký tự.");
                    else if (!seenCodesInFile.Add(trimmedCode))
                        errors.Add($"Mã hàng '{trimmedCode}' bị trùng lặp trong file Excel.");

                    existingByCode.TryGetValue(trimmedCode, out existing);
                }

                if (string.IsNullOrWhiteSpace(trimmedName))
                    errors.Add("Thiếu Tên hàng (*).");
                else if (trimmedName.Length > 200)
                    errors.Add("Tên hàng tối đa 200 ký tự.");

                // Nhóm hàng
                Category? category = null;
                var catInput = !string.IsNullOrWhiteSpace(rawCatCode) ? rawCatCode.Trim() : rawCatName.Trim();
                if (!string.IsNullOrWhiteSpace(catInput))
                {
                    categoryByKey.TryGetValue(catInput, out category);
                    if (category == null)
                        categoryByKey.TryGetValue(RemoveVietnameseTones(catInput), out category);
                }
                if (category == null && !string.IsNullOrWhiteSpace(rawCatName))
                {
                    categoryByKey.TryGetValue(rawCatName.Trim(), out category);
                    if (category == null)
                        categoryByKey.TryGetValue(RemoveVietnameseTones(rawCatName), out category);
                }
                if (category == null)
                {
                    errors.Add($"Nhóm hàng '{(string.IsNullOrWhiteSpace(catInput) ? "(trống)" : catInput)}' không tồn tại (xem sheet NhomHang).");
                }

                // Barcode sản phẩm
                string? barcode = string.IsNullOrWhiteSpace(rawBarcode)
                    ? (existing?.Barcode)
                    : rawBarcode.Trim();
                if (!string.IsNullOrWhiteSpace(rawBarcode))
                {
                    if (Regex.IsMatch(rawBarcode.Trim(), @"^\d+[.,]?\d*[eE][+\-]?\d+$"))
                    {
                        errors.Add($"Mã vạch '{rawBarcode}' đang bị Excel đổi sang dạng khoa học (E+). Vui lòng định dạng cột Mã vạch kiểu Text.");
                    }
                    else if (barcode!.Length > 50)
                    {
                        errors.Add("Mã vạch tối đa 50 ký tự.");
                    }
                    else
                    {
                        if (!seenBarcodesInFile.Add(barcode))
                            errors.Add($"Mã vạch '{barcode}' bị trùng lặp trong file Excel.");
                        else if (dbBarcodeOwner.TryGetValue(barcode, out var ownerId) && ownerId != existing?.Id)
                            errors.Add($"Mã vạch '{barcode}' đã được dùng cho sản phẩm khác trong hệ thống.");
                    }
                }

                // ĐVT cơ bản
                var baseUnit = !string.IsNullOrWhiteSpace(rawBaseUnit)
                    ? rawBaseUnit.Trim()
                    : (existing?.BaseUnit ?? "Cái");
                if (baseUnit.Length > 30)
                    errors.Add("ĐVT cơ bản tối đa 30 ký tự.");

                // Giá bán & Giá vốn
                decimal sellingPrice = existing?.SellingPrice ?? 0m;
                if (!string.IsNullOrWhiteSpace(rawSellingPrice))
                {
                    if (!TryParseDecimal(rawSellingPrice, out sellingPrice) || sellingPrice < 0m)
                        errors.Add($"Giá bán '{rawSellingPrice}' không hợp lệ (phải là số ≥ 0).");
                }
                else if (existing == null)
                {
                    errors.Add("Thiếu Giá bán (*) cho sản phẩm mới.");
                }

                decimal? costPrice = existing?.CostPrice;
                if (!string.IsNullOrWhiteSpace(rawCostPrice))
                {
                    if (!TryParseDecimal(rawCostPrice, out var parsedCost) || parsedCost < 0m)
                        errors.Add($"Giá vốn '{rawCostPrice}' không hợp lệ (phải là số ≥ 0).");
                    else
                        costPrice = parsedCost;
                }

                // Đơn vị quy đổi (chỉ đồng bộ lại nếu cột có giá trị hoặc đang tạo mới)
                var hasConversionColumn = headerMap.ContainsKey("Conversions");
                var parsedUnits = new List<ParsedConversionUnit>();
                if (!string.IsNullOrWhiteSpace(rawConversions))
                {
                    ParseConversionUnits(
                        rawConversions,
                        baseUnit,
                        sellingPrice,
                        existing?.Id,
                        dbBarcodeOwner,
                        seenBarcodesInFile,
                        parsedUnits,
                        errors);
                }

                // Đơn vị nhập
                var existingPurchaseUnitName = existing?.Units
                    .FirstOrDefault(u => !u.IsDeleted && u.IsPurchaseUnit)?.UnitName;
                var effectivePurchaseUnit = !string.IsNullOrWhiteSpace(rawPurchaseUnit)
                    ? rawPurchaseUnit.Trim()
                    : (existingPurchaseUnitName ?? baseUnit);

                var knownUnitNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { baseUnit };
                if (parsedUnits.Count > 0)
                {
                    foreach (var u in parsedUnits) knownUnitNames.Add(u.UnitName);
                }
                else if (existing != null)
                {
                    foreach (var u in existing.Units.Where(u => !u.IsDeleted && !u.IsBaseUnit))
                        knownUnitNames.Add(u.UnitName);
                }

                if (!knownUnitNames.Contains(effectivePurchaseUnit))
                {
                    errors.Add($"Đơn vị nhập '{effectivePurchaseUnit}' không khớp ĐVT cơ bản ('{baseUnit}') hay ĐVT quy đổi nào.");
                }

                var isBaseUnitPurchaseUnit = string.Equals(effectivePurchaseUnit, baseUnit, StringComparison.OrdinalIgnoreCase);
                var isPurchaseUnitKg = IsKgUnit(effectivePurchaseUnit);

                // Chia khay & Lô/HSD
                var allowRepack = ParseBoolean(rawAllowRepack, existing?.AllowRepack ?? false);
                if (allowRepack && !isPurchaseUnitKg)
                {
                    errors.Add($"Chỉ được bật 'Cho chia khay' khi Đơn vị nhập là KG (hiện tại: '{effectivePurchaseUnit}').");
                }

                var hasBatches = ParseBoolean(rawHasBatches, existing?.HasBatches ?? false) || allowRepack;

                int? nearExpiryDays = existing?.NearExpiryThresholdDays;
                if (!hasBatches)
                {
                    nearExpiryDays = null;
                }
                else if (!string.IsNullOrWhiteSpace(rawNearExpiry))
                {
                    if (!TryParseDecimal(rawNearExpiry, out var parsedDays) || parsedDays <= 0m || parsedDays != Math.Truncate(parsedDays))
                        errors.Add($"Cận hạn (ngày) '{rawNearExpiry}' phải là số nguyên dương (> 0).");
                    else
                        nearExpiryDays = (int)parsedDays;
                }

                decimal? processedPrice = existing?.ProcessedSellingPricePerKg;
                if (!allowRepack)
                {
                    processedPrice = null;
                }
                else if (!string.IsNullOrWhiteSpace(rawProcessedPrice))
                {
                    if (!TryParseDecimal(rawProcessedPrice, out var parsedProc) || parsedProc < 0m)
                        errors.Add($"Giá đóng khay (đ/kg) '{rawProcessedPrice}' không hợp lệ (phải ≥ 0).");
                    else
                        processedPrice = parsedProc > 0m ? parsedProc : null;
                }

                // Trạng thái
                var status = ParseStatus(rawStatus, existing?.Status ?? ProductStatus.Active);

                // Mô tả
                var description = !string.IsNullOrWhiteSpace(rawDescription)
                    ? rawDescription.Trim()
                    : existing?.Description;
                if (!string.IsNullOrWhiteSpace(description) && description.Length > 1000)
                    errors.Add("Mô tả / Ghi chú tối đa 1000 ký tự.");

                var unitsSummary = parsedUnits.Count > 0
                    ? $"{baseUnit} (+{string.Join(", ", parsedUnits.Select(u => $"{u.UnitName}×{u.ConversionRate:0.###}"))})"
                    : baseUnit;
                var catDisplay = category != null
                    ? $"{category.CategoryCode} - {category.Name}"
                    : (string.IsNullOrWhiteSpace(catInput) ? "—" : catInput);
                var statusDisplay = status == ProductStatus.Active ? "Đang kinh doanh" : "Ngừng kinh doanh";

                if (errors.Count > 0)
                {
                    errorCount++;
                    rowDtos.Add(new ProductExcelImportRowDto(
                        r,
                        "ERROR",
                        string.IsNullOrWhiteSpace(trimmedCode) ? "(Tự sinh)" : trimmedCode,
                        string.IsNullOrWhiteSpace(trimmedName) ? "—" : trimmedName,
                        catDisplay,
                        baseUnit,
                        unitsSummary,
                        sellingPrice,
                        statusDisplay,
                        string.Join(" ", errors)));
                    continue;
                }

                var shouldSyncUnits = hasConversionColumn && !string.IsNullOrWhiteSpace(rawConversions);
                var op = new ParsedRowOperation(
                    RowNumber: r,
                    ExistingProduct: existing,
                    RequestedCode: string.IsNullOrWhiteSpace(trimmedCode) ? null : trimmedCode,
                    Name: trimmedName,
                    Category: category!,
                    Barcode: barcode,
                    BaseUnit: baseUnit,
                    PurchaseUnit: effectivePurchaseUnit,
                    IsBaseUnitPurchaseUnit: isBaseUnitPurchaseUnit,
                    SellingPrice: sellingPrice,
                    CostPrice: costPrice,
                    HasBatches: hasBatches,
                    NearExpiryThresholdDays: nearExpiryDays,
                    AllowRepack: allowRepack,
                    ProcessedSellingPricePerKg: processedPrice,
                    Status: status,
                    Description: description,
                    ConversionUnits: parsedUnits,
                    ShouldSyncConversionUnits: shouldSyncUnits);

                if (existing == null)
                {
                    createCount++;
                    parsedOperations.Add(op);
                    rowDtos.Add(new ProductExcelImportRowDto(
                        r,
                        "CREATE",
                        op.RequestedCode ?? "(Tự sinh SP...)",
                        op.Name,
                        catDisplay,
                        op.BaseUnit,
                        unitsSummary,
                        op.SellingPrice,
                        statusDisplay,
                        "Tạo sản phẩm mới"));
                }
                else if (!HasAnyChange(existing, op))
                {
                    unchangedCount++;
                    rowDtos.Add(new ProductExcelImportRowDto(
                        r,
                        "UNCHANGED",
                        existing.ProductCode,
                        op.Name,
                        catDisplay,
                        op.BaseUnit,
                        unitsSummary,
                        op.SellingPrice,
                        statusDisplay,
                        "Không có thay đổi"));
                }
                else
                {
                    updateCount++;
                    parsedOperations.Add(op);
                    rowDtos.Add(new ProductExcelImportRowDto(
                        r,
                        "UPDATE",
                        existing.ProductCode,
                        op.Name,
                        catDisplay,
                        op.BaseUnit,
                        unitsSummary,
                        op.SellingPrice,
                        statusDisplay,
                        "Cập nhật thông tin sản phẩm"));
                }
            }

            if (rowDtos.Count == 0)
            {
                throw new BusinessException("EMPTY_FILE", "File Excel không có dòng sản phẩm nào để nhập.");
            }

            // Thực thi lưu DB trong 1 transaction khi previewOnly == false
            if (!previewOnly && parsedOperations.Count > 0)
            {
                await _unitOfWork.ExecuteInTransactionAsync(async ct =>
                {
                    var nextCodeNumber = await ResolveNextProductCodeNumberAsync(tenantId, ct);
                    var nowUtc = DateTime.UtcNow;

                    foreach (var op in parsedOperations)
                    {
                        if (op.ExistingProduct == null)
                        {
                            var code = string.IsNullOrWhiteSpace(op.RequestedCode)
                                ? null
                                : op.RequestedCode.Trim().ToUpperInvariant();
                            if (string.IsNullOrWhiteSpace(code))
                            {
                                code = $"SP{nextCodeNumber:D6}";
                                while (existingByCode.ContainsKey(code))
                                {
                                    nextCodeNumber++;
                                    code = $"SP{nextCodeNumber:D6}";
                                }
                                nextCodeNumber++;
                            }

                            var newProd = new Product
                            {
                                Id = Guid.NewGuid(),
                                TenantId = tenantId,
                                ProductCode = code,
                                Barcode = op.Barcode,
                                Name = op.Name,
                                CategoryId = op.Category.Id,
                                BaseUnit = op.BaseUnit,
                                SellingPrice = op.SellingPrice,
                                CostPrice = op.CostPrice,
                                MinStock = 0m,
                                MaxStock = 1000m,
                                VatRate = 0m,
                                TaxCategory = "STANDARD_1PCT",
                                ProductType = "STANDARD",
                                Status = op.Status,
                                Description = op.Description,
                                HasBatches = op.HasBatches,
                                NearExpiryThresholdDays = op.NearExpiryThresholdDays,
                                AllowRepack = op.AllowRepack,
                                SellRawByWeight = true,
                                ProcessedSellingPricePerKg = op.ProcessedSellingPricePerKg,
                                IsFavorite = false,
                                EligibleForVatReduction = false,
                                CreatedAt = nowUtc,
                                UpdatedAt = nowUtc,
                            };

                            await _db.Products.AddAsync(newProd, ct);
                            existingByCode[code] = newProd;

                            // ĐVT cơ bản
                            await _db.ProductUnits.AddAsync(new ProductUnit
                            {
                                Id = Guid.NewGuid(),
                                TenantId = tenantId,
                                ProductId = newProd.Id,
                                UnitName = op.BaseUnit,
                                ConversionRate = 1m,
                                Price = op.SellingPrice,
                                Barcode = op.Barcode,
                                IsBaseUnit = true,
                                IsPurchaseUnit = op.IsBaseUnitPurchaseUnit,
                                CreatedAt = nowUtc,
                                UpdatedAt = nowUtc,
                            }, ct);

                            // ĐVT quy đổi
                            foreach (var u in op.ConversionUnits)
                            {
                                await _db.ProductUnits.AddAsync(new ProductUnit
                                {
                                    Id = Guid.NewGuid(),
                                    TenantId = tenantId,
                                    ProductId = newProd.Id,
                                    UnitName = u.UnitName,
                                    ConversionRate = u.ConversionRate,
                                    Price = u.Price,
                                    Barcode = u.Barcode,
                                    IsBaseUnit = false,
                                    IsPurchaseUnit = !op.IsBaseUnitPurchaseUnit
                                        && string.Equals(u.UnitName, op.PurchaseUnit, StringComparison.OrdinalIgnoreCase),
                                    CreatedAt = nowUtc,
                                    UpdatedAt = nowUtc,
                                }, ct);
                            }

                            // Cập nhật mã SP thực tế vừa sinh vào kết quả hiển thị
                            var idx = rowDtos.FindIndex(x => x.RowNumber == op.RowNumber);
                            if (idx >= 0)
                            {
                                rowDtos[idx] = rowDtos[idx] with
                                {
                                    ProductCode = code,
                                    Message = $"Đã tạo mới ({code})"
                                };
                            }
                        }
                        else
                        {
                            var prod = op.ExistingProduct;
                            prod.Name = op.Name;
                            prod.CategoryId = op.Category.Id;
                            prod.Barcode = op.Barcode;
                            prod.BaseUnit = op.BaseUnit;
                            prod.SellingPrice = op.SellingPrice;
                            prod.CostPrice = op.CostPrice;
                            prod.Status = op.Status;
                            prod.Description = op.Description;
                            prod.HasBatches = op.HasBatches;
                            prod.NearExpiryThresholdDays = op.NearExpiryThresholdDays;
                            prod.AllowRepack = op.AllowRepack;
                            prod.ProcessedSellingPricePerKg = op.ProcessedSellingPricePerKg;
                            prod.UpdatedAt = nowUtc;

                            // Đồng bộ ĐVT cơ bản
                            var activeUnits = prod.Units.Where(u => !u.IsDeleted).ToList();
                            var baseUnitEntity = activeUnits.FirstOrDefault(u => u.IsBaseUnit);
                            if (baseUnitEntity == null)
                            {
                                baseUnitEntity = new ProductUnit
                                {
                                    Id = Guid.NewGuid(),
                                    TenantId = tenantId,
                                    ProductId = prod.Id,
                                    UnitName = op.BaseUnit,
                                    ConversionRate = 1m,
                                    Price = op.SellingPrice,
                                    Barcode = op.Barcode,
                                    IsBaseUnit = true,
                                    IsPurchaseUnit = op.IsBaseUnitPurchaseUnit,
                                    CreatedAt = nowUtc,
                                    UpdatedAt = nowUtc,
                                };
                                await _db.ProductUnits.AddAsync(baseUnitEntity, ct);
                            }
                            else
                            {
                                baseUnitEntity.UnitName = op.BaseUnit;
                                baseUnitEntity.Price = op.SellingPrice;
                                baseUnitEntity.Barcode = op.Barcode;
                                baseUnitEntity.IsPurchaseUnit = op.IsBaseUnitPurchaseUnit;
                                baseUnitEntity.UpdatedAt = nowUtc;
                            }

                            // Đồng bộ ĐVT quy đổi nếu cột có khai báo
                            if (op.ShouldSyncConversionUnits)
                            {
                                var existingConvByName = activeUnits
                                    .Where(u => !u.IsBaseUnit)
                                    .GroupBy(u => u.UnitName.Trim(), StringComparer.OrdinalIgnoreCase)
                                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                                var incomingNames = new HashSet<string>(
                                    op.ConversionUnits.Select(u => u.UnitName),
                                    StringComparer.OrdinalIgnoreCase);

                                foreach (var u in op.ConversionUnits)
                                {
                                    var isPurch = !op.IsBaseUnitPurchaseUnit
                                        && string.Equals(u.UnitName, op.PurchaseUnit, StringComparison.OrdinalIgnoreCase);
                                    if (existingConvByName.TryGetValue(u.UnitName, out var existUnit))
                                    {
                                        existUnit.ConversionRate = u.ConversionRate;
                                        existUnit.Price = u.Price;
                                        if (!string.IsNullOrWhiteSpace(u.Barcode)) existUnit.Barcode = u.Barcode;
                                        existUnit.IsPurchaseUnit = isPurch;
                                        existUnit.UpdatedAt = nowUtc;
                                    }
                                    else
                                    {
                                        await _db.ProductUnits.AddAsync(new ProductUnit
                                        {
                                            Id = Guid.NewGuid(),
                                            TenantId = tenantId,
                                            ProductId = prod.Id,
                                            UnitName = u.UnitName,
                                            ConversionRate = u.ConversionRate,
                                            Price = u.Price,
                                            Barcode = u.Barcode,
                                            IsBaseUnit = false,
                                            IsPurchaseUnit = isPurch,
                                            CreatedAt = nowUtc,
                                            UpdatedAt = nowUtc,
                                        }, ct);
                                    }
                                }

                                foreach (var oldUnit in activeUnits.Where(u => !u.IsBaseUnit && !incomingNames.Contains(u.UnitName.Trim())))
                                {
                                    oldUnit.IsPurchaseUnit = false;
                                }
                            }
                            else
                            {
                                foreach (var u in activeUnits.Where(u => !u.IsBaseUnit))
                                {
                                    u.IsPurchaseUnit = !op.IsBaseUnitPurchaseUnit
                                        && string.Equals(u.UnitName.Trim(), op.PurchaseUnit, StringComparison.OrdinalIgnoreCase);
                                    u.UpdatedAt = nowUtc;
                                }
                            }

                            var idx = rowDtos.FindIndex(x => x.RowNumber == op.RowNumber);
                            if (idx >= 0)
                            {
                                rowDtos[idx] = rowDtos[idx] with { Message = "Đã cập nhật thành công" };
                            }
                        }
                    }

                    await _unitOfWork.SaveChangesAsync(ct);
                    return true;
                }, cancellationToken);
            }

            var summary = new ProductExcelImportSummaryDto(
                TotalRows: rowDtos.Count,
                CreateCount: createCount,
                UpdateCount: updateCount,
                UnchangedCount: unchangedCount,
                ErrorCount: errorCount);

            return new ProductExcelImportResultDto(
                FileName: string.IsNullOrWhiteSpace(fileName) ? "import.xlsx" : fileName,
                IsPreview: previewOnly,
                Summary: summary,
                Rows: rowDtos);
        }
    }

    private async Task<List<ProductResponse>> FetchAllFilteredProductsAsync(
        ProductQueryFilter? filter,
        CancellationToken cancellationToken)
    {
        var result = new List<ProductResponse>();
        var pageIndex = 1;
        const int pageSize = 200;

        while (true)
        {
            var pageFilter = new ProductQueryFilter
            {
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

            var page = await _catalogService.GetProductsPagedAsync(pageFilter, cancellationToken);
            if (page.Items.Count == 0) break;
            result.AddRange(page.Items);
            if (result.Count >= page.TotalItems || page.Items.Count < pageSize) break;
            pageIndex++;
        }

        return result;
    }

    private async Task<int> ResolveNextProductCodeNumberAsync(string tenantId, CancellationToken ct)
    {
        var existingCodes = await _db.Products
            .AsNoTracking()
            .Where(p => p.TenantId == tenantId && p.ProductCode.StartsWith("SP"))
            .Select(p => p.ProductCode)
            .ToListAsync(ct);

        var maxNum = 0;
        foreach (var code in existingCodes)
        {
            if (code.Length > 2 && int.TryParse(code.AsSpan(2), out var n) && n > maxNum)
                maxNum = n;
        }
        return maxNum + 1;
    }

    private static XLWorkbook CreateStyledWorkbook(string title, string subject)
    {
        var wb = new XLWorkbook();
        wb.Properties.Title = title;
        wb.Properties.Subject = subject;
        wb.Properties.Author = "MT-GRMS";
        return wb;
    }

    private static IXLWorksheet BuildProductSheetHeader(XLWorkbook workbook)
    {
        var ws = workbook.Worksheets.Add(ProductSheetName);
        for (var i = 0; i < Headers.Length; i++)
        {
            var cell = ws.Cell(1, i + 1);
            cell.Value = Headers[i];
            cell.Style.Font.FontName = "Aptos";
            cell.Style.Font.FontSize = 11;
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = HeaderBg;
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            cell.Style.Alignment.WrapText = true;
            ApplyThinBorder(cell);
        }
        ws.Row(1).Height = 36;
        return ws;
    }

    private static void WriteProductRow(
        IXLWorksheet ws,
        int rowIdx,
        string productCode,
        string name,
        string categoryCode,
        string categoryName,
        string barcode,
        string baseUnit,
        string conversionSpec,
        string purchaseUnit,
        decimal sellingPrice,
        decimal? costPrice,
        bool hasBatches,
        int? nearExpiryDays,
        bool allowRepack,
        decimal? processedPricePerKg,
        bool isActive,
        string description)
    {
        var bg = rowIdx % 2 == 0 ? EvenRowBg : OddRowBg;

        ws.Cell(rowIdx, 1).Value = productCode;
        ws.Cell(rowIdx, 2).Value = name;
        ws.Cell(rowIdx, 3).Value = categoryCode;
        ws.Cell(rowIdx, 4).Value = categoryName;
        ws.Cell(rowIdx, 5).Value = barcode;
        ws.Cell(rowIdx, 6).Value = baseUnit;
        ws.Cell(rowIdx, 7).Value = conversionSpec;
        ws.Cell(rowIdx, 8).Value = purchaseUnit;
        ws.Cell(rowIdx, 9).Value = sellingPrice;
        if (costPrice.HasValue) ws.Cell(rowIdx, 10).Value = costPrice.Value;
        else ws.Cell(rowIdx, 10).Value = string.Empty;
        ws.Cell(rowIdx, 11).Value = hasBatches ? "Có" : "Không";
        if (nearExpiryDays.HasValue && nearExpiryDays.Value > 0) ws.Cell(rowIdx, 12).Value = nearExpiryDays.Value;
        else ws.Cell(rowIdx, 12).Value = string.Empty;
        ws.Cell(rowIdx, 13).Value = allowRepack ? "Có" : "Không";
        if (processedPricePerKg.HasValue && processedPricePerKg.Value > 0) ws.Cell(rowIdx, 14).Value = processedPricePerKg.Value;
        else ws.Cell(rowIdx, 14).Value = string.Empty;
        ws.Cell(rowIdx, 15).Value = isActive ? "Đang kinh doanh" : "Ngừng kinh doanh";
        ws.Cell(rowIdx, 16).Value = description;

        for (var c = 1; c <= Headers.Length; c++)
        {
            var cell = ws.Cell(rowIdx, c);
            cell.Style.Font.FontName = "Aptos";
            cell.Style.Font.FontSize = 10;
            cell.Style.Font.FontColor = TextColor;
            cell.Style.Fill.BackgroundColor = bg;
            cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            ApplyThinBorder(cell);

            if (c is 1 or 3 or 5)
            {
                cell.Style.NumberFormat.Format = "@";
                cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
            }
            else if (c is 9 or 10 or 12 or 14)
            {
                cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                cell.Style.NumberFormat.Format = "#,##0";
            }
            else if (c is 11 or 13 or 15)
            {
                cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            }
            else
            {
                cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
            }

            if (c is 2 or 4 or 7 or 16)
            {
                cell.Style.Alignment.WrapText = true;
            }
        }

        ws.Cell(rowIdx, 15).Style.Font.Bold = true;
        ws.Cell(rowIdx, 15).Style.Font.FontColor = isActive
            ? XLColor.FromHtml("#047857")
            : XLColor.FromHtml("#B91C1C");

        ws.Row(rowIdx).Height = 24;
    }

    private static void FinalizeProductSheet(IXLWorksheet ws, int lastDataRow, int categoryCount, bool hasRows)
    {
        double[] widths = [16, 34, 18, 22, 18, 14, 34, 14, 15, 15, 16, 15, 15, 18, 18, 32];
        for (var i = 0; i < widths.Length; i++)
        {
            ws.Column(i + 1).Width = widths[i];
        }

        // Giữ định dạng Text cho cột Mã hàng, Mã nhóm hàng, Mã vạch trên vùng nhập mở rộng (500 dòng)
        var validationEndRow = Math.Max(lastDataRow + 200, 300);
        ws.Range(2, 1, validationEndRow, 1).Style.NumberFormat.Format = "@";
        ws.Range(2, 3, validationEndRow, 3).Style.NumberFormat.Format = "@";
        ws.Range(2, 5, validationEndRow, 5).Style.NumberFormat.Format = "@";

        // Dropdown DataValidation tiện nhập liệu
        if (categoryCount > 0)
        {
            var catRange = ws.Range(2, 3, validationEndRow, 3).CreateDataValidation();
            catRange.List($"'{CategorySheetName}'!$A$2:$A${categoryCount + 1}", true);
            catRange.IgnoreBlanks = true;
        }

        var yesNo1 = ws.Range(2, 11, validationEndRow, 11).CreateDataValidation();
        yesNo1.List("\"Có,Không\"", true);
        var yesNo2 = ws.Range(2, 13, validationEndRow, 13).CreateDataValidation();
        yesNo2.List("\"Có,Không\"", true);
        var statusDv = ws.Range(2, 15, validationEndRow, 15).CreateDataValidation();
        statusDv.List("\"Đang kinh doanh,Ngừng kinh doanh\"", true);

        ws.SheetView.FreezeRows(1);
        if (hasRows)
        {
            ws.Range(1, 1, lastDataRow, Headers.Length).SetAutoFilter();
        }
    }

    private static IXLWorksheet BuildCategoryReferenceSheet(XLWorkbook workbook, List<Category> categories)
    {
        var ws = workbook.Worksheets.Add(CategorySheetName);
        string[] headers = ["Mã nhóm hàng", "Tên nhóm hàng", "Mô tả"];
        for (var i = 0; i < headers.Length; i++)
        {
            var cell = ws.Cell(1, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.FontName = "Aptos";
            cell.Style.Font.FontSize = 11;
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = HeaderBg;
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            ApplyThinBorder(cell);
        }
        ws.Row(1).Height = 30;

        var r = 2;
        foreach (var cat in categories)
        {
            ws.Cell(r, 1).Value = cat.CategoryCode;
            ws.Cell(r, 1).Style.NumberFormat.Format = "@";
            ws.Cell(r, 2).Value = cat.Name;
            ws.Cell(r, 3).Value = cat.Description ?? string.Empty;
            for (var c = 1; c <= 3; c++)
            {
                var cell = ws.Cell(r, c);
                cell.Style.Font.FontName = "Aptos";
                cell.Style.Font.FontSize = 10;
                cell.Style.Fill.BackgroundColor = r % 2 == 0 ? EvenRowBg : OddRowBg;
                ApplyThinBorder(cell);
            }
            ws.Row(r).Height = 22;
            r++;
        }

        ws.Column(1).Width = 20;
        ws.Column(2).Width = 30;
        ws.Column(3).Width = 42;
        ws.SheetView.FreezeRows(1);
        return ws;
    }

    private static void BuildGuideSheet(XLWorkbook workbook)
    {
        var ws = workbook.Worksheets.Add(GuideSheetName);
        ws.Cell(1, 1).Value = "HƯỚNG DẪN NHẬP / XUẤT EXCEL DANH MỤC HÀNG HÓA (MT-GRMS)";
        ws.Range(1, 1, 1, 2).Merge();
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 13;
        ws.Cell(1, 1).Style.Font.FontColor = XLColor.White;
        ws.Cell(1, 1).Style.Fill.BackgroundColor = HeaderBg;
        ws.Row(1).Height = 32;

        (string Title, string Detail)[] guides =
        [
            ("1. Tạo mới vs Cập nhật", "Để TRỐNG cột [Mã hàng] → hệ thống tự sinh mã SP mới (VD: SP000012). Điền [Mã hàng] đã có → hệ thống tự động CẬP NHẬT sản phẩm đó mà không làm mất lịch sử hay ảnh."),
            ("2. Các cột bắt buộc (*)", "Bắt buộc có: [Tên hàng (*)], [Mã nhóm hàng (*)] (chọn từ dropdown hoặc xem sheet NhomHang), [ĐVT cơ bản (*)], và [Giá bán (*)]."),
            ("3. Cú pháp Đơn vị quy đổi", "Định dạng: TênĐVT:HệSố:GiáBán:MãVạch, cách nhau bằng dấu chấm phẩy (;), dấu gạch đứng (|) hoặc xuống dòng (Alt+Enter). GiáBán và MãVạch có thể bỏ trống (tự nhân theo giá cơ bản). VD: Lốc:6:58000; Thùng:24:225000:8935049500568"),
            ("4. Đơn vị nhập", "Để trống sẽ mặc định là ĐVT cơ bản. Có thể điền tên 1 ĐVT quy đổi (VD: Thùng) để chọn làm đơn vị nhập mặc định khi đặt hàng NCC."),
            ("5. Quản lý lô & Cận hạn (ngày)", "Chọn 'Có' ở [Quản lý lô & HSD] để theo dõi hạn sử dụng FEFO. [Cận hạn (ngày)] là số ngày trước HSD được cảnh báo cận hạn (để trống = 30 ngày)."),
            ("6. Chia khay / Chế biến", "Chỉ bật 'Có' khi [Đơn vị nhập] là Kg (tự động bật Quản lý lô). [Giá đóng khay (đ/kg)] để trống nếu bán bằng giá nguyên quả."),
            ("7. Chống lỗi Mã vạch", "Cột [Mã vạch] đã định dạng sẵn kiểu Text (@) để không bị Excel đổi thành 8.93E+12. Không đổi format cột này sang Number/General."),
        ];

        var r = 2;
        foreach (var (title, detail) in guides)
        {
            ws.Cell(r, 1).Value = title;
            ws.Cell(r, 1).Style.Font.Bold = true;
            ws.Cell(r, 2).Value = detail;
            for (var c = 1; c <= 2; c++)
            {
                var cell = ws.Cell(r, c);
                cell.Style.Font.FontName = "Aptos";
                cell.Style.Font.FontSize = 10.5;
                cell.Style.Fill.BackgroundColor = r % 2 == 0 ? GuideBg : OddRowBg;
                cell.Style.Alignment.WrapText = true;
                cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                ApplyThinBorder(cell);
            }
            ws.Row(r).Height = 36;
            r++;
        }

        ws.Column(1).Width = 28;
        ws.Column(2).Width = 92;
    }

    private static string FormatConversionSpec(List<ProductUnit> conversionUnits)
    {
        if (conversionUnits.Count == 0) return string.Empty;
        return string.Join("; ", conversionUnits.Select(u =>
        {
            var rateStr = u.ConversionRate.ToString("0.###", CultureInfo.InvariantCulture);
            var priceStr = Math.Round(u.Price, 0).ToString("0", CultureInfo.InvariantCulture);
            return string.IsNullOrWhiteSpace(u.Barcode)
                ? $"{u.UnitName}:{rateStr}:{priceStr}"
                : $"{u.UnitName}:{rateStr}:{priceStr}:{u.Barcode.Trim()}";
        }));
    }

    private static void ParseConversionUnits(
        string rawSpec,
        string baseUnit,
        decimal baseSellingPrice,
        Guid? existingProductId,
        Dictionary<string, Guid> dbBarcodeOwner,
        HashSet<string> seenBarcodesInFile,
        List<ParsedConversionUnit> output,
        List<string> errors)
    {
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var segments = rawSpec.Split([';', '\n', '\r', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var segment in segments)
        {
            var parts = segment.Split(':', StringSplitOptions.TrimEntries);
            if (parts.Length < 2 || parts.Length > 4)
            {
                errors.Add($"Đơn vị quy đổi '{segment}' sai cú pháp (chuẩn: Tên:HệSố[:GiáBán[:MãVạch]]).");
                continue;
            }

            var unitName = parts[0].Trim();
            if (string.IsNullOrWhiteSpace(unitName))
            {
                errors.Add($"Thiếu tên đơn vị quy đổi trong '{segment}'.");
                continue;
            }
            if (unitName.Length > 50)
            {
                errors.Add($"Tên đơn vị quy đổi '{unitName}' tối đa 50 ký tự.");
                continue;
            }
            if (string.Equals(unitName, baseUnit, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"Đơn vị quy đổi '{unitName}' không được trùng với ĐVT cơ bản.");
                continue;
            }
            if (!seenNames.Add(unitName))
            {
                errors.Add($"Đơn vị quy đổi '{unitName}' bị lặp lại trên cùng sản phẩm.");
                continue;
            }

            if (!TryParseDecimal(parts[1], out var rate) || rate <= 1m || rate > 99999999m)
            {
                errors.Add($"Hệ số quy đổi của '{unitName}' phải là số > 1.");
                continue;
            }

            var unitPrice = Math.Round(baseSellingPrice * rate, 0);
            if (parts.Length >= 3 && !string.IsNullOrWhiteSpace(parts[2]))
            {
                if (!TryParseDecimal(parts[2], out var parsedUnitPrice) || parsedUnitPrice < 0m)
                {
                    errors.Add($"Giá bán của đơn vị '{unitName}' không hợp lệ.");
                    continue;
                }
                unitPrice = parsedUnitPrice;
            }

            string? unitBarcode = null;
            if (parts.Length == 4 && !string.IsNullOrWhiteSpace(parts[3]))
            {
                unitBarcode = parts[3].Trim();
                if (Regex.IsMatch(unitBarcode, @"^\d+[.,]?\d*[eE][+\-]?\d+$"))
                {
                    errors.Add($"Mã vạch '{unitBarcode}' của ĐVT '{unitName}' đang bị đổi sang dạng khoa học (E+).");
                    continue;
                }
                if (unitBarcode.Length > 50)
                {
                    errors.Add($"Mã vạch của ĐVT '{unitName}' tối đa 50 ký tự.");
                    continue;
                }
                if (!seenBarcodesInFile.Add(unitBarcode))
                {
                    errors.Add($"Mã vạch '{unitBarcode}' của ĐVT '{unitName}' bị trùng lặp trong file.");
                    continue;
                }
                if (dbBarcodeOwner.TryGetValue(unitBarcode, out var ownerId) && ownerId != existingProductId)
                {
                    errors.Add($"Mã vạch '{unitBarcode}' của ĐVT '{unitName}' đã tồn tại ở sản phẩm khác.");
                    continue;
                }
            }

            output.Add(new ParsedConversionUnit(unitName, Math.Round(rate, 2), unitPrice, unitBarcode));
        }
    }

    private static bool HasAnyChange(Product existing, ParsedRowOperation op)
    {
        if (!string.Equals(existing.Name, op.Name, StringComparison.Ordinal)) return true;
        if (existing.CategoryId != op.Category.Id) return true;
        if (!string.Equals(existing.Barcode ?? string.Empty, op.Barcode ?? string.Empty, StringComparison.Ordinal)) return true;
        if (!string.Equals(existing.BaseUnit, op.BaseUnit, StringComparison.Ordinal)) return true;
        if (existing.SellingPrice != op.SellingPrice) return true;
        if (existing.CostPrice != op.CostPrice) return true;
        if (existing.Status != op.Status) return true;
        if (!string.Equals(existing.Description ?? string.Empty, op.Description ?? string.Empty, StringComparison.Ordinal)) return true;
        if (existing.HasBatches != op.HasBatches) return true;
        if (existing.NearExpiryThresholdDays != op.NearExpiryThresholdDays) return true;
        if (existing.AllowRepack != op.AllowRepack) return true;
        if (existing.ProcessedSellingPricePerKg != op.ProcessedSellingPricePerKg) return true;

        var existingPurchaseUnit = existing.Units.FirstOrDefault(u => !u.IsDeleted && u.IsPurchaseUnit)?.UnitName ?? existing.BaseUnit;
        if (!string.Equals(existingPurchaseUnit, op.PurchaseUnit, StringComparison.OrdinalIgnoreCase)) return true;

        if (op.ShouldSyncConversionUnits)
        {
            var existingConvs = existing.Units
                .Where(u => !u.IsDeleted && !u.IsBaseUnit)
                .OrderBy(u => u.UnitName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var incomingConvs = op.ConversionUnits
                .OrderBy(u => u.UnitName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (existingConvs.Count != incomingConvs.Count) return true;
            for (var i = 0; i < existingConvs.Count; i++)
            {
                if (!string.Equals(existingConvs[i].UnitName, incomingConvs[i].UnitName, StringComparison.OrdinalIgnoreCase)
                    || existingConvs[i].ConversionRate != incomingConvs[i].ConversionRate
                    || existingConvs[i].Price != incomingConvs[i].Price
                    || (!string.IsNullOrWhiteSpace(incomingConvs[i].Barcode)
                        && !string.Equals(existingConvs[i].Barcode ?? string.Empty, incomingConvs[i].Barcode, StringComparison.Ordinal)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static Dictionary<string, int> BuildHeaderMap(IXLWorksheet ws)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var lastCol = ws.Row(1).LastCellUsed()?.Address.ColumnNumber ?? 0;

        for (var c = 1; c <= lastCol; c++)
        {
            var raw = ws.Cell(1, c).GetString()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var norm = NormalizeHeader(raw);

            if (norm is "ma hang" or "mahang" or "productcode" or "sku")
                map.TryAdd("ProductCode", c);
            else if (norm is "ten hang" or "tenhang" or "ten san pham" or "name" or "productname")
                map.TryAdd("Name", c);
            else if (norm is "ma nhom hang" or "manhomhang" or "categorycode" or "categoryid")
                map.TryAdd("CategoryCode", c);
            else if (norm is "ten nhom hang" or "tennhomhang" or "nhom hang" or "category" or "categoryname")
                map.TryAdd("CategoryName", c);
            else if (norm is "ma vach" or "mavach" or "barcode")
                map.TryAdd("Barcode", c);
            else if (norm is "dvt co ban" or "dvt" or "don vi co ban" or "baseunit" or "unitname")
                map.TryAdd("BaseUnit", c);
            else if (norm.StartsWith("don vi quy doi") || norm.StartsWith("quy cach") || norm is "conversions" or "units")
                map.TryAdd("Conversions", c);
            else if (norm is "don vi nhap" or "donvinhap" or "dvn" or "purchaseunit")
                map.TryAdd("PurchaseUnit", c);
            else if (norm is "gia ban" or "giaban" or "sellingprice" or "baseprice")
                map.TryAdd("SellingPrice", c);
            else if (norm is "gia von" or "giavon" or "costprice")
                map.TryAdd("CostPrice", c);
            else if (norm.StartsWith("quan ly lo") || norm is "hasbatches" or "lo hsd")
                map.TryAdd("HasBatches", c);
            else if (norm.StartsWith("can han") || norm.StartsWith("thoi gian can han") || norm is "nearexpirythresholddays" or "nearexpirydays")
                map.TryAdd("NearExpiryDays", c);
            else if (norm.StartsWith("cho chia khay") || norm.StartsWith("cho phep dong goi") || norm is "allowrepack")
                map.TryAdd("AllowRepack", c);
            else if (norm.StartsWith("gia dong khay") || norm.StartsWith("gia ban hang dong goi") || norm is "processedsellingpriceperkg")
                map.TryAdd("ProcessedPrice", c);
            else if (norm is "trang thai" or "trangthai" or "status")
                map.TryAdd("Status", c);
            else if (norm.StartsWith("mo ta") || norm is "description" or "ghi chu")
                map.TryAdd("Description", c);
        }

        return map;
    }

    private static string GetCellString(IXLWorksheet ws, int row, Dictionary<string, int> map, string key)
    {
        if (!map.TryGetValue(key, out var col)) return string.Empty;
        var cell = ws.Cell(row, col);
        if (cell.IsEmpty()) return string.Empty;
        if (cell.DataType == XLDataType.Number)
        {
            return cell.GetDouble().ToString("0.####", CultureInfo.InvariantCulture);
        }
        return cell.GetString()?.Trim() ?? string.Empty;
    }

    private static bool TryParseDecimal(string raw, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var cleaned = Regex.Replace(raw.Trim(), @"[^0-9,.\-]", string.Empty);
        if (string.IsNullOrWhiteSpace(cleaned)) return false;

        var lastComma = cleaned.LastIndexOf(',');
        var lastDot = cleaned.LastIndexOf('.');
        var normalized = cleaned;

        if (lastComma >= 0 && lastDot >= 0)
        {
            var decSep = lastComma > lastDot ? ',' : '.';
            var thouSep = decSep == ',' ? '.' : ',';
            normalized = cleaned.Replace(thouSep.ToString(), string.Empty).Replace(decSep, '.');
        }
        else if (lastComma >= 0 || lastDot >= 0)
        {
            var sep = lastComma >= 0 ? ',' : '.';
            var idx = cleaned.LastIndexOf(sep);
            var afterDigits = cleaned.Length - idx - 1;
            var looksLikeThousands = afterDigits == 3 && Regex.IsMatch(cleaned, @"^-?\d{1,3}([.,]\d{3})+$");
            normalized = looksLikeThousands
                ? cleaned.Replace(sep.ToString(), string.Empty)
                : cleaned.Replace(sep, '.');
        }

        return decimal.TryParse(normalized, NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value)
               || decimal.TryParse(raw.Trim(), NumberStyles.Number, ViCulture, out value);
    }

    private static bool ParseBoolean(string raw, bool fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var norm = RemoveVietnameseTones(raw);
        if (norm is "co" or "yes" or "true" or "1" or "x" or "bat") return true;
        if (norm is "khong" or "no" or "false" or "0" or "tat") return false;
        return fallback;
    }

    private static ProductStatus ParseStatus(string raw, ProductStatus fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var norm = RemoveVietnameseTones(raw);
        if (norm is "inactive" or "discontinued" or "ngung kinh doanh" or "ngung ban" or "tam ngung" or "ngung kd")
            return ProductStatus.Inactive;
        if (norm is "active" or "dang kinh doanh" or "dang ban" or "hoat dong")
            return ProductStatus.Active;
        return fallback;
    }

    private static bool IsKgUnit(string unitName)
    {
        var norm = RemoveVietnameseTones(unitName);
        return norm is "kg" or "kilogram" or "kilogam" or "ki lo gam" or "ky";
    }

    private static string NormalizeHeader(string raw)
    {
        var noAccents = RemoveVietnameseTones(raw);
        noAccents = noAccents.Replace("(*)", string.Empty).Replace("*", string.Empty);
        noAccents = Regex.Replace(noAccents, @"[&/\-_]", " ");
        noAccents = Regex.Replace(noAccents, @"\s+", " ").Trim();
        return noAccents;
    }

    private static string RemoveVietnameseTones(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var normalized = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(ch);
        }
        return sb.ToString()
            .Normalize(NormalizationForm.FormC)
            .Replace('đ', 'd')
            .Replace('Đ', 'd')
            .ToLowerInvariant()
            .Trim();
    }

    private static void ApplyThinBorder(IXLCell cell)
    {
        cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        cell.Style.Border.OutsideBorderColor = BorderColor;
    }

    private string RequireTenantId()
    {
        var tenantId = _tenantContext.CurrentTenantId;
        if (string.IsNullOrWhiteSpace(tenantId))
            throw new BusinessException("TENANT_REQUIRED", "Không xác định được cửa hàng hiện tại.");
        return tenantId;
    }

    private bool CanViewCostPrice()
    {
        var role = _tenantContext.CurrentRole ?? string.Empty;
        return role.Equals("STORE_OWNER", StringComparison.OrdinalIgnoreCase)
            || role.Equals("ADMIN", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record ParsedConversionUnit(
        string UnitName,
        decimal ConversionRate,
        decimal Price,
        string? Barcode);

    private sealed record ParsedRowOperation(
        int RowNumber,
        Product? ExistingProduct,
        string? RequestedCode,
        string Name,
        Category Category,
        string? Barcode,
        string BaseUnit,
        string PurchaseUnit,
        bool IsBaseUnitPurchaseUnit,
        decimal SellingPrice,
        decimal? CostPrice,
        bool HasBatches,
        int? NearExpiryThresholdDays,
        bool AllowRepack,
        decimal? ProcessedSellingPricePerKg,
        ProductStatus Status,
        string? Description,
        List<ParsedConversionUnit> ConversionUnits,
        bool ShouldSyncConversionUnits);
}
