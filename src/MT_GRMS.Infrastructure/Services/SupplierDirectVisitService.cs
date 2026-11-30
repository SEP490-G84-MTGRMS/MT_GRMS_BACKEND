using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.GoodsReceipts;
using MT_GRMS.Application.Inventory.SupplierVisits;
using MT_GRMS.Application.SupplierReturns;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Services;

public class SupplierDirectVisitService : ISupplierDirectVisitService
{
    public const string MainSheetName = "Sales_NCC";
    private const string MetaSheetName = "_meta";
    private const string SignatureSecret = "MT_GRMS_SUPPLIER_VISIT_V21";

    private static readonly XLColor HeaderBg = XLColor.FromHtml("#0F766E");
    private static readonly XLColor LockedBg = XLColor.FromHtml("#F8FAFC");
    private static readonly XLColor InputBg = XLColor.FromHtml("#FEF9C3");
    private static readonly XLColor FormulaBg = XLColor.FromHtml("#ECFDF5");
    private static readonly XLColor BorderColor = XLColor.FromHtml("#CBD5E1");
    private static readonly XLColor TextColor = XLColor.FromHtml("#0F172A");

    private readonly AppDbContext _db;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext _tenantContext;
    private readonly IGoodsReceiptRepository _goodsReceiptRepository;
    private readonly ISupplierReturnRepository _supplierReturnRepository;
    private readonly ICashbookService? _cashbookService;

    public SupplierDirectVisitService(
        AppDbContext db,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext,
        IGoodsReceiptRepository goodsReceiptRepository,
        ISupplierReturnRepository supplierReturnRepository,
        ICashbookService? cashbookService = null)
    {
        _db = db;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
        _goodsReceiptRepository = goodsReceiptRepository;
        _supplierReturnRepository = supplierReturnRepository;
        _cashbookService = cashbookService;
    }

    public async Task<SupplierVisitEligibilityDto> GetEligibilityAsync(CancellationToken cancellationToken = default)
    {
        var tenantId = RequireTenantId();
        var activeBranches = await _db.Branches
            .AsNoTracking()
            .Where(b => b.TenantId == tenantId && !b.IsDeleted && b.IsActive)
            .OrderBy(b => b.CreatedAt)
            .ToListAsync(cancellationToken);

        List<Branch> accessibleBranches;
        if (BranchScopeGuard.IsBranchScopedEmployee(_tenantContext))
        {
            var assignedBranchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, null);
            accessibleBranches = assignedBranchId.HasValue
                ? activeBranches.Where(b => b.Id == assignedBranchId.Value).ToList()
                : new List<Branch>();
        }
        else
        {
            accessibleBranches = activeBranches;
        }

        var isEligible = accessibleBranches.Count > 0;
        var defaultBranch = accessibleBranches.FirstOrDefault();

        IReadOnlyList<SupplierVisitSupplierOptionDto> suppliers = Array.Empty<SupplierVisitSupplierOptionDto>();
        if (isEligible)
        {
            suppliers = await _db.Suppliers
                .AsNoTracking()
                .Where(s => s.TenantId == tenantId
                            && !s.IsDeleted
                            && s.Status == SupplierStatus.Active
                            && (s.SupplierType == SupplierType.Goods || s.SupplierType == SupplierType.Both))
                .OrderBy(s => s.Name)
                .Select(s => new SupplierVisitSupplierOptionDto(
                    s.Id,
                    s.Code,
                    s.Name,
                    s.Phone,
                    s.CurrentDebt,
                    s.PaymentTermDays))
                .ToListAsync(cancellationToken);
        }

        var branchOptions = accessibleBranches
            .Select(b => new SupplierVisitBranchOptionDto(b.Id, b.BranchCode, b.Name))
            .ToList();

        return new SupplierVisitEligibilityDto(
            activeBranches.Count == 1,
            activeBranches.Count,
            defaultBranch?.Id,
            defaultBranch?.BranchCode ?? string.Empty,
            defaultBranch?.Name ?? string.Empty,
            suppliers,
            branchOptions,
            isEligible);
    }

    public async Task<SupplierVisitScopeDto> GetSupplierScopeAsync(
        Guid supplierId,
        Guid? branchId = null,
        CancellationToken cancellationToken = default)
    {
        var (tenantId, branch, supplier) = await EnsureSingleBranchAndSupplierAsync(supplierId, branchId, cancellationToken);
        var scopeData = await LoadSupplierCatalogAndStockAsync(tenantId, branch.Id, supplier.Id, cancellationToken);

        var lowStock = new List<SupplierVisitRestockCandidateDto>();
        var otherProducts = new List<SupplierVisitRestockCandidateDto>();

        foreach (var product in scopeData.AllowedProducts.Values.OrderBy(p => p.ProductCode))
        {
            var available = scopeData.AvailableByProduct.GetValueOrDefault(product.Id, 0m);
            var agreedPrice = scopeData.AgreedUnitPriceByProduct.GetValueOrDefault(product.Id, 0m);
            var isLow = available <= product.MinStock;
            var suggested = isLow
                ? Math.Max(1m, Math.Round(Math.Max(product.MinStock - available, 1m), 3))
                : 0m;

            var defaultReturnStock = scopeData.SupplierStocks
                .Where(s => s.ProductId == product.Id && scopeData.MaxReturnableByStockId.GetValueOrDefault(s.Id, 0m) > 0)
                .OrderBy(s => s.ExpiryDate ?? DateTime.MaxValue)
                .ThenBy(s => s.CreatedAt)
                .FirstOrDefault();
            var defaultMaxReturn = defaultReturnStock != null
                ? scopeData.MaxReturnableByStockId.GetValueOrDefault(defaultReturnStock.Id, 0m)
                : 0m;

            var dto = new SupplierVisitRestockCandidateDto(
                product.Id,
                product.ProductCode,
                product.Name,
                string.IsNullOrWhiteSpace(product.BaseUnit) ? "Cái" : product.BaseUnit.Trim(),
                product.HasBatches,
                available,
                product.MinStock,
                product.MaxStock,
                agreedPrice,
                suggested,
                isLow,
                defaultReturnStock?.Id,
                defaultReturnStock?.BatchCode,
                defaultReturnStock?.ExpiryDate,
                defaultMaxReturn,
                scopeData.UnitOptionsByProduct.GetValueOrDefault(product.Id));

            if (isLow)
                lowStock.Add(dto);
            else
                otherProducts.Add(dto);
        }

        var todayVn = BusinessDateResolver.ToLocal(DateTime.UtcNow).Date;
        var nearExpiry = new List<SupplierVisitNearExpiryBatchDto>();
        var otherReturnable = new List<SupplierVisitNearExpiryBatchDto>();
        foreach (var stock in scopeData.SupplierStocks
                     .OrderBy(s => s.ExpiryDate ?? DateTime.MaxValue)
                     .ThenBy(s => s.BatchCode))
        {
            if (!scopeData.ProductsById.TryGetValue(stock.ProductId, out var product))
                continue;

            var maxReturnable = scopeData.MaxReturnableByStockId.GetValueOrDefault(stock.Id, 0m);
            if (maxReturnable <= 0)
                continue;

            // Đồng bộ chuẩn với màn /store-owner/products & BatchRepository: NearExpiryThresholdDays > 0, ngược lại mặc định 30 ngày
            var thresholdDays = product.NearExpiryThresholdDays is > 0
                ? product.NearExpiryThresholdDays.Value
                : 30;
            var daysLeft = stock.ExpiryDate.HasValue
                ? (int)(stock.ExpiryDate.Value.Date - todayVn).TotalDays
                : 9999;

            var agreedPrice = scopeData.AgreedUnitPriceByProduct.GetValueOrDefault(product.Id, 0m);
            var hasMultiSuppliers = scopeData.MultiSupplierProductIds.Contains(product.Id);

            var batchDto = new SupplierVisitNearExpiryBatchDto(
                stock.Id,
                product.Id,
                product.ProductCode,
                product.Name,
                string.IsNullOrWhiteSpace(product.BaseUnit) ? "Cái" : product.BaseUnit.Trim(),
                product.HasBatches,
                string.IsNullOrWhiteSpace(stock.BatchCode) ? "Tồn thường" : stock.BatchCode!,
                stock.ExpiryDate,
                daysLeft,
                stock.QuantityOnHand,
                maxReturnable,
                stock.LandedCostPerUnit,
                agreedPrice,
                hasMultiSuppliers,
                scopeData.UnitOptionsByProduct.GetValueOrDefault(product.Id),
                thresholdDays);

            if (product.HasBatches && stock.ExpiryDate.HasValue && daysLeft <= thresholdDays)
                nearExpiry.Add(batchDto);
            else
                otherReturnable.Add(batchDto);
        }

        return new SupplierVisitScopeDto(
            branch.Id,
            branch.BranchCode,
            branch.Name,
            supplier.Id,
            supplier.Code,
            supplier.Name,
            supplier.CurrentDebt,
            supplier.PaymentTermDays,
            lowStock,
            otherProducts,
            nearExpiry,
            otherReturnable);
    }

    public async Task<SupplierVisitExcelFileDto> ExportExcelTemplateAsync(
        ExportSupplierVisitExcelRequest request,
        CancellationToken cancellationToken = default)
    {
        var (tenantId, branch, supplier) = await EnsureSingleBranchAndSupplierAsync(
            request.SupplierId,
            request.BranchId,
            cancellationToken);

        var restockIds = (request.RestockProductIds ?? new List<Guid>()).Where(x => x != Guid.Empty).Distinct().ToList();
        var exchangeStockIds = (request.ExchangeBranchStockIds ?? new List<Guid>()).Where(x => x != Guid.Empty).Distinct().ToList();

        if (restockIds.Count == 0 && exchangeStockIds.Count == 0)
        {
            throw new BusinessException("EMPTY_SELECTION", "Vui lòng chọn ít nhất 1 sản phẩm nhập thêm hoặc 1 lô hàng cận hạn để xuất file Excel.");
        }

        var scopeData = await LoadSupplierCatalogAndStockAsync(tenantId, branch.Id, supplier.Id, cancellationToken);

        foreach (var pid in restockIds)
        {
            if (!scopeData.AllowedProducts.ContainsKey(pid))
            {
                throw new BusinessException("PRODUCT_OUT_OF_SUPPLIER_SCOPE", "Có sản phẩm được chọn không thuộc phạm vi cung ứng của nhà cung cấp này.");
            }
        }

        var supplierStockById = scopeData.SupplierStocks.ToDictionary(s => s.Id);
        foreach (var sid in exchangeStockIds)
        {
            if (!supplierStockById.TryGetValue(sid, out var st) || scopeData.MaxReturnableByStockId.GetValueOrDefault(st.Id, 0m) <= 0)
            {
                throw new BusinessException("BATCH_OUT_OF_SUPPLIER_SCOPE", "Có lô hàng được chọn không thuộc nhà cung cấp này hoặc không còn tồn khả dụng để đổi/trả.");
            }
        }

        using var wb = new XLWorkbook();
        wb.Properties.Title = $"Phiếu làm việc Sales NCC - {supplier.Name}";
        wb.Properties.Author = "MT-GRMS";

        var ws = wb.Worksheets.Add(MainSheetName);

        // Banner & hướng dẫn
        ws.Cell(1, 1).Value = $"PHIẾU BỔ SUNG & ĐỔI TRẢ TRỰC TIẾP VỚI SALES NCC — {supplier.Name} ({supplier.Code}) | Chi nhánh: {branch.Name}";
        ws.Range(1, 1, 1, 18).Merge();
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 12;
        ws.Cell(1, 1).Style.Font.FontColor = XLColor.FromHtml("#0F766E");

        ws.Cell(2, 1).Value = "Hướng dẫn: Chỉ điền vào các cột nền VÀNG. Toàn bộ số lượng tính theo ĐVT cơ bản (cột D). Cột Phụ thu/Chênh lệch (+/-): nhập số DƯƠNG nếu cửa hàng bù thêm tiền, số ÂM nếu NCC giảm nợ/hoàn lại.";
        ws.Range(2, 1, 2, 18).Merge();
        ws.Cell(2, 1).Style.Font.Italic = true;
        ws.Cell(2, 1).Style.Font.FontSize = 10;
        ws.Cell(2, 1).Style.Font.FontColor = XLColor.FromHtml("#92400E");

        string[] headers =
        [
            "Loại dòng",                     // 1 A
            "Mã hàng",                       // 2 B
            "Tên sản phẩm",                  // 3 C
            "ĐVT cơ bản",                    // 4 D
            "Mã lô cũ",                      // 5 E
            "HSD lô cũ",                     // 6 F
            "Tối đa đổi/trả",                // 7 G
            "Giá sỉ tham chiếu",             // 8 H
            "SL nhập thêm",                  // 9 I (Input)
            "Đơn giá nhập",                  // 10 J (Input)
            "HSD lô mới (yyyy-MM-dd)",       // 11 K (Input)
            "SL thu hồi lô cũ",              // 12 L (Input)
            "SL hàng mới đổi bù",            // 13 M (Input)
            "HSD lô đổi bù (yyyy-MM-dd)",    // 14 N (Input)
            "Phụ thu / Chênh lệch (+/-)",    // 15 O (Input)
            "Tiền nhập mới",                 // 16 P (Formula)
            "Thực thanh toán dòng",          // 17 Q (Formula)
            "Ghi chú",                       // 18 R (Input)
            "ProductId",                     // 19 S (Hidden)
            "BranchStockId"                  // 20 T (Hidden)
        ];

        const int headerRow = 3;
        for (var c = 1; c <= headers.Length; c++)
        {
            var cell = ws.Cell(headerRow, c);
            cell.Value = headers[c - 1];
            cell.Style.Font.FontName = "Aptos";
            cell.Style.Font.FontSize = 10;
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = HeaderBg;
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            cell.Style.Alignment.WrapText = true;
            ApplyThinBorder(cell);
        }
        ws.Row(headerRow).Height = 32;

        var row = headerRow + 1;

        foreach (var pid in restockIds)
        {
            var product = scopeData.AllowedProducts[pid];
            var agreedPrice = scopeData.AgreedUnitPriceByProduct.GetValueOrDefault(pid, 0m);
            var available = scopeData.AvailableByProduct.GetValueOrDefault(pid, 0m);
            var suggestedQty = available <= product.MinStock
                ? Math.Max(1m, Math.Round(Math.Max(product.MinStock - available, 1m), 3))
                : 0m;

            var defaultReturnStock = scopeData.SupplierStocks
                .Where(s => s.ProductId == pid
                            && !exchangeStockIds.Contains(s.Id)
                            && scopeData.MaxReturnableByStockId.GetValueOrDefault(s.Id, 0m) > 0)
                .OrderBy(s => s.ExpiryDate ?? DateTime.MaxValue)
                .ThenBy(s => s.CreatedAt)
                .FirstOrDefault();
            var defaultMaxRet = defaultReturnStock != null
                ? scopeData.MaxReturnableByStockId.GetValueOrDefault(defaultReturnStock.Id, 0m)
                : 0m;

            ws.Cell(row, 1).Value = "RESTOCK";
            ws.Cell(row, 2).Value = product.ProductCode;
            ws.Cell(row, 3).Value = product.Name;
            ws.Cell(row, 4).Value = string.IsNullOrWhiteSpace(product.BaseUnit) ? "Cái" : product.BaseUnit.Trim();
            ws.Cell(row, 5).Value = defaultReturnStock?.BatchCode ?? string.Empty;
            ws.Cell(row, 6).Value = defaultReturnStock?.ExpiryDate?.ToString("yyyy-MM-dd") ?? string.Empty;
            ws.Cell(row, 7).Value = defaultMaxRet;
            ws.Cell(row, 8).Value = agreedPrice;
            ws.Cell(row, 9).Value = suggestedQty;
            ws.Cell(row, 10).Value = agreedPrice;
            ws.Cell(row, 11).Value = string.Empty;
            ws.Cell(row, 12).Value = 0;
            ws.Cell(row, 13).Value = 0;
            ws.Cell(row, 14).Value = string.Empty;
            ws.Cell(row, 15).Value = 0;
            ws.Cell(row, 16).FormulaA1 = $"I{row}*J{row}";
            ws.Cell(row, 17).FormulaA1 = $"P{row}+O{row}";
            ws.Cell(row, 18).Value = product.HasBatches ? "Nhập HSD mới (yyyy-MM-dd)" : string.Empty;
            ws.Cell(row, 19).Value = product.Id.ToString();
            ws.Cell(row, 20).Value = defaultReturnStock != null ? defaultReturnStock.Id.ToString() : string.Empty;

            StyleDataRow(ws, row);
            row++;
        }

        foreach (var sid in exchangeStockIds)
        {
            var stock = supplierStockById[sid];
            var product = scopeData.ProductsById[stock.ProductId];
            var maxReturnable = scopeData.MaxReturnableByStockId.GetValueOrDefault(sid, 0m);
            var agreedPrice = scopeData.AgreedUnitPriceByProduct.GetValueOrDefault(product.Id, 0m);

            ws.Cell(row, 1).Value = "EXCHANGE";
            ws.Cell(row, 2).Value = product.ProductCode;
            ws.Cell(row, 3).Value = product.Name;
            ws.Cell(row, 4).Value = string.IsNullOrWhiteSpace(product.BaseUnit) ? "Cái" : product.BaseUnit.Trim();
            ws.Cell(row, 5).Value = stock.BatchCode ?? string.Empty;
            ws.Cell(row, 6).Value = stock.ExpiryDate?.ToString("yyyy-MM-dd") ?? string.Empty;
            ws.Cell(row, 7).Value = maxReturnable;
            ws.Cell(row, 8).Value = agreedPrice;
            ws.Cell(row, 9).Value = 0;
            ws.Cell(row, 10).Value = agreedPrice;
            ws.Cell(row, 11).Value = string.Empty;
            ws.Cell(row, 12).Value = maxReturnable;
            ws.Cell(row, 13).Value = maxReturnable;
            ws.Cell(row, 14).Value = string.Empty;
            ws.Cell(row, 15).Value = 0;
            ws.Cell(row, 16).FormulaA1 = $"I{row}*J{row}";
            ws.Cell(row, 17).FormulaA1 = $"P{row}+O{row}";
            ws.Cell(row, 18).Value = "Đổi cận hạn tại quầy";
            ws.Cell(row, 19).Value = product.Id.ToString();
            ws.Cell(row, 20).Value = stock.Id.ToString();

            StyleDataRow(ws, row);
            row++;
        }

        var lastDataRow = row - 1;
        ws.Cell(row, 1).Value = "TOTAL";
        ws.Cell(row, 3).Value = "TỔNG CỘNG TẠM TÍNH";
        ws.Cell(row, 9).FormulaA1 = $"SUM(I4:I{lastDataRow})";
        ws.Cell(row, 12).FormulaA1 = $"SUM(L4:L{lastDataRow})";
        ws.Cell(row, 13).FormulaA1 = $"SUM(M4:M{lastDataRow})";
        ws.Cell(row, 15).FormulaA1 = $"SUM(O4:O{lastDataRow})";
        ws.Cell(row, 16).FormulaA1 = $"SUM(P4:P{lastDataRow})";
        ws.Cell(row, 17).FormulaA1 = $"SUM(Q4:Q{lastDataRow})";
        for (var c = 1; c <= 18; c++)
        {
            var cell = ws.Cell(row, c);
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = FormulaBg;
            ApplyThinBorder(cell);
        }
        ws.Cell(row, 15).Style.NumberFormat.Format = "#,##0";
        ws.Cell(row, 16).Style.NumberFormat.Format = "#,##0";
        ws.Cell(row, 17).Style.NumberFormat.Format = "#,##0";

        int[] widths = [12, 16, 28, 12, 18, 13, 14, 16, 14, 15, 20, 15, 16, 20, 20, 16, 18, 26, 10, 10];
        for (var i = 0; i < widths.Length; i++)
        {
            ws.Column(i + 1).Width = widths[i];
        }
        ws.Column(19).Hide();
        ws.Column(20).Hide();
        ws.SheetView.FreezeRows(headerRow);

        var meta = wb.Worksheets.Add(MetaSheetName);
        meta.Visibility = XLWorksheetVisibility.VeryHidden;
        meta.Cell(1, 1).Value = "TenantId";
        meta.Cell(1, 2).Value = tenantId;
        meta.Cell(2, 1).Value = "BranchId";
        meta.Cell(2, 2).Value = branch.Id.ToString();
        meta.Cell(3, 1).Value = "SupplierId";
        meta.Cell(3, 2).Value = supplier.Id.ToString();
        meta.Cell(4, 1).Value = "Signature";
        meta.Cell(4, 2).Value = ComputeMetaSignature(tenantId, branch.Id, supplier.Id);

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        var safeSupplier = Regex.Replace(supplier.Code ?? "NCC", @"[^\w\-]+", "_");
        var fileName = $"Sales_NCC_{safeSupplier}_{DateTime.UtcNow.AddHours(7):yyyyMMdd_HHmm}.xlsx";
        return new SupplierVisitExcelFileDto(ms.ToArray(), fileName);
    }

    public async Task<SupplierVisitPreviewResultDto> PreviewExcelImportAsync(
        Guid supplierId,
        Guid? branchId,
        Stream excelStream,
        CancellationToken cancellationToken = default)
    {
        var (tenantId, branch, supplier) = await EnsureSingleBranchAndSupplierAsync(supplierId, branchId, cancellationToken);
        var globalErrors = new List<string>();
        var parsedLines = new List<SupplierVisitLineInputDto>();

        XLWorkbook wb;
        try
        {
            wb = new XLWorkbook(excelStream);
        }
        catch
        {
            throw new BusinessException("INVALID_EXCEL_FILE", "File tải lên không đúng định dạng Excel (.xlsx).");
        }

        using (wb)
        {
            if (wb.TryGetWorksheet(MetaSheetName, out var metaWs))
            {
                var fileTenantId = metaWs.Cell(1, 2).GetString().Trim();
                var fileBranchId = metaWs.Cell(2, 2).GetString().Trim();
                var fileSupplierId = metaWs.Cell(3, 2).GetString().Trim();
                var fileSignature = metaWs.Cell(4, 2).GetString().Trim();

                if (!string.Equals(fileTenantId, tenantId, StringComparison.Ordinal))
                {
                    globalErrors.Add("File Excel thuộc gian hàng (Tenant) khác.");
                }
                if (!Guid.TryParse(fileBranchId, out var parsedBranch) || parsedBranch != branch.Id)
                {
                    globalErrors.Add("File Excel không khớp với chi nhánh hiện tại.");
                }
                if (!Guid.TryParse(fileSupplierId, out var parsedSupplier) || parsedSupplier != supplier.Id)
                {
                    globalErrors.Add($"File Excel được xuất cho nhà cung cấp khác, không khớp với {supplier.Name}.");
                }
                else
                {
                    var expectedSig = ComputeMetaSignature(tenantId, branch.Id, supplier.Id);
                    if (!string.Equals(fileSignature, expectedSig, StringComparison.OrdinalIgnoreCase))
                    {
                        globalErrors.Add("Chữ ký định danh của file Excel không hợp lệ hoặc đã bị chỉnh sửa.");
                    }
                }
            }
            else
            {
                globalErrors.Add("File Excel thiếu thông tin định danh (_meta). Vui lòng tải đúng file mẫu xuất từ Popup 'Sales NCC đến'.");
            }

            var ws = wb.Worksheets.FirstOrDefault(s => string.Equals(s.Name, MainSheetName, StringComparison.OrdinalIgnoreCase))
                     ?? wb.Worksheets.FirstOrDefault(s => s.Visibility == XLWorksheetVisibility.Visible);

            if (ws == null)
            {
                globalErrors.Add("Không tìm thấy sheet dữ liệu trong file Excel.");
            }
            else
            {
                var lastRow = ws.LastRowUsed()?.RowNumber() ?? 0;
                for (var r = 4; r <= lastRow; r++)
                {
                    var lineType = ws.Cell(r, 1).GetString().Trim().ToUpperInvariant();
                    if (string.IsNullOrWhiteSpace(lineType) || lineType == "TOTAL" || lineType.StartsWith("TỔNG", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var sku = ws.Cell(r, 2).GetString().Trim();
                    var oldBatch = ws.Cell(r, 5).GetString().Trim();
                    var productIdRaw = ws.Cell(r, 19).GetString().Trim();
                    var stockIdRaw = ws.Cell(r, 20).GetString().Trim();

                    Guid? productId = Guid.TryParse(productIdRaw, out var pid) ? pid : null;
                    Guid? stockId = Guid.TryParse(stockIdRaw, out var sid) ? sid : null;

                    var restockQty = ReadDecimalCell(ws.Cell(r, 9));
                    var importPrice = ReadDecimalCell(ws.Cell(r, 10));
                    var newExp = ReadDateCell(ws.Cell(r, 11), out var newExpInvalid);
                    var returnQty = ReadDecimalCell(ws.Cell(r, 12));
                    var exchangeRecvQty = ReadDecimalCell(ws.Cell(r, 13));
                    var exchangeNewExp = ReadDateCell(ws.Cell(r, 14), out var exExpInvalid);
                    var exchangeDiff = ReadDecimalCell(ws.Cell(r, 15));
                    var note = ws.Cell(r, 18).GetString().Trim();

                    if (newExpInvalid || exExpInvalid)
                    {
                        note = $"{note} [INVALID_DATE_FORMAT]".Trim();
                    }

                    parsedLines.Add(new SupplierVisitLineInputDto
                    {
                        RowNumber = r,
                        LineType = lineType,
                        ProductId = productId,
                        ProductCode = sku,
                        BranchStockId = stockId,
                        OldBatchCode = string.IsNullOrWhiteSpace(oldBatch) ? null : oldBatch,
                        RestockQty = restockQty,
                        ImportUnitPrice = importPrice,
                        NewExpiryDate = newExp,
                        ReturnQty = returnQty,
                        ExchangeReceivedQty = exchangeRecvQty,
                        ExchangeNewExpiryDate = exchangeNewExp,
                        ExchangeFeeOrDiff = exchangeDiff,
                        Note = string.IsNullOrWhiteSpace(note) ? null : note
                    });
                }
            }
        }

        return await ValidateAndBuildPreviewAsync(tenantId, branch, supplier, parsedLines, globalErrors, cancellationToken);
    }

    public async Task<SupplierVisitPreviewResultDto> PreviewLinesAsync(
        PreviewSupplierVisitLinesRequest request,
        CancellationToken cancellationToken = default)
    {
        var (tenantId, branch, supplier) = await EnsureSingleBranchAndSupplierAsync(
            request.SupplierId,
            request.BranchId,
            cancellationToken);

        return await ValidateAndBuildPreviewAsync(
            tenantId,
            branch,
            supplier,
            request.Lines ?? new List<SupplierVisitLineInputDto>(),
            new List<string>(),
            cancellationToken);
    }

    public async Task<ConfirmSupplierVisitResultDto> ConfirmAsync(
        ConfirmSupplierVisitCommand command,
        CancellationToken cancellationToken = default)
    {
        var (tenantId, branch, supplierSnapshot) = await EnsureSingleBranchAndSupplierAsync(
            command.SupplierId,
            command.BranchId,
            cancellationToken);

        var paymentMethod = NormalizePaymentMethod(command.PaymentMethod);
        var idempotencyBase = string.IsNullOrWhiteSpace(command.IdempotencyKey)
            ? $"SUP-VISIT-{Guid.NewGuid():N}"
            : $"SUP-VISIT-{command.IdempotencyKey.Trim()}";
        var idempotencyTag = $"[IDEM:{idempotencyBase}]";

        var existingLedger = await _db.SupplierAPLedgers
            .AsNoTracking()
            .FirstOrDefaultAsync(
                l => l.TenantId == tenantId
                     && (l.IdempotencyKey == $"{idempotencyBase}-MARKER"
                         || l.IdempotencyKey == $"{idempotencyBase}-INV"
                         || l.IdempotencyKey == $"{idempotencyBase}-ADJ"),
                cancellationToken);
        if (existingLedger != null)
        {
            throw new BusinessException("DUPLICATE_SUBMISSION", "Giao dịch Sales NCC này đã được xác nhận hoàn tất trước đó.");
        }

        // Chống gửi trùng kể cả trường hợp đổi ngang 1-1 không phát sinh dòng công nợ AP (NetPayable = 0)
        if (!string.IsNullOrWhiteSpace(command.IdempotencyKey))
        {
            var duplicateReceipt = await _db.GoodsReceipts
                .AsNoTracking()
                .AnyAsync(g => g.TenantId == tenantId && !g.IsDeleted && g.Note != null && g.Note.Contains(idempotencyTag), cancellationToken);
            var duplicateReturn = !duplicateReceipt && await _db.SupplierReturns
                .AsNoTracking()
                .AnyAsync(r => r.TenantId == tenantId && !r.IsDeleted && r.HandoverNote != null && r.HandoverNote.Contains(idempotencyTag), cancellationToken);
            if (duplicateReceipt || duplicateReturn)
            {
                throw new BusinessException("DUPLICATE_SUBMISSION", "Giao dịch Sales NCC này đã được xác nhận hoàn tất trước đó.");
            }
        }

        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var supplier = await _db.Suppliers
                .FirstOrDefaultAsync(s => s.Id == supplierSnapshot.Id && s.TenantId == tenantId && !s.IsDeleted, ct)
                ?? throw new NotFoundException("Nhà cung cấp", command.SupplierId);

            var preview = await ValidateAndBuildPreviewAsync(
                tenantId,
                branch,
                supplier,
                command.Lines ?? new List<SupplierVisitLineInputDto>(),
                new List<string>(),
                ct);

            if (!preview.CanConfirm)
            {
                var firstError = preview.GlobalErrors.FirstOrDefault()
                                 ?? preview.Rows.FirstOrDefault(r => r.Level == "ERROR")?.Messages.FirstOrDefault()
                                 ?? "Dữ liệu chưa hợp lệ để xác nhận.";
                throw new BusinessException("SUPPLIER_VISIT_VALIDATION_FAILED", firstError);
            }

            var activeRows = preview.Rows
                .Where(r => r.RestockQty > 0 || r.ReturnQty > 0 || r.ExchangeReceivedQty > 0 || r.ExchangeFeeOrDiff != 0)
                .ToList();

            var nowUtc = DateTime.UtcNow;
            var (actorUserId, actorFullName) = await ResolveValidActorAsync(ct);
            var usedBatchCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Load tracked BranchStocks for this branch + supplier products
            var involvedProductIds = activeRows
                .Where(r => r.ProductId.HasValue)
                .Select(r => r.ProductId!.Value)
                .Distinct()
                .ToList();

            var trackedStocks = await _db.BranchStocks
                .Where(s => s.TenantId == tenantId && s.BranchId == branch.Id && !s.IsDeleted && involvedProductIds.Contains(s.ProductId))
                .ToListAsync(ct);

            foreach (var st in trackedStocks)
            {
                if (!string.IsNullOrWhiteSpace(st.BatchCode))
                    usedBatchCodes.Add(st.BatchCode.Trim());
            }

            var activePackagesByStock = await LoadActivePackageWeightsAsync(
                tenantId,
                trackedStocks.Select(s => s.Id).ToList(),
                ct);

            // 1. Trừ tồn lô cũ trước (nếu có ReturnQty > 0 trên bất kỳ dòng nào) để bảo toàn số kiểm tra liveReturnable
            var oldUnitCostSnapshotByStockId = trackedStocks.ToDictionary(s => s.Id, s => s.LandedCostPerUnit);
            var oldExpirySnapshotByStockId = trackedStocks.ToDictionary(s => s.Id, s => s.ExpiryDate);
            var returnRows = activeRows.Where(r => r.ReturnQty > 0).ToList();
            foreach (var row in returnRows)
            {
                var oldStock = trackedStocks.FirstOrDefault(s => s.Id == row.BranchStockId)
                    ?? throw new BusinessException("OLD_BATCH_NOT_FOUND", $"Không tìm thấy tồn kho của {row.ProductCode} để thu hồi.");

                var pkgWeight = activePackagesByStock.GetValueOrDefault(oldStock.Id, 0m);
                var liveReturnable = Math.Max(0m, oldStock.QuantityOnHand - oldStock.QuantityReserved - oldStock.QuantityQuarantined - pkgWeight);
                if (row.ReturnQty > liveReturnable + 0.0001m)
                {
                    throw new BusinessException(
                        "INSUFFICIENT_BATCH_RETURNABLE",
                        $"Lô {row.OldBatchCode ?? row.ProductCode} chỉ còn {liveReturnable:0.###} {row.BaseUnit} khả dụng, không đủ thu hồi {row.ReturnQty:0.###}.");
                }

                oldStock.QuantityOnHand = Math.Max(0m, Math.Round(oldStock.QuantityOnHand - row.ReturnQty, 3));
                oldStock.UpdatedAt = nowUtc;
            }

            // 2. Tạo GoodsReceipt trực tiếp (PurchaseOrderId = null) nếu có hàng mới vào kho
            GoodsReceipt? createdReceipt = null;
            var hasIncomingGoods = activeRows.Any(r => r.RestockQty > 0 || r.ExchangeReceivedQty > 0);
            if (hasIncomingGoods)
            {
                var grnCode = await _goodsReceiptRepository.GenerateCodeAsync(tenantId, ct);
                var attachmentJson = string.IsNullOrWhiteSpace(command.AttachmentUrl)
                    ? null
                    : JsonSerializer.Serialize(new[] { command.AttachmentUrl.Trim() });

                var noteText = string.IsNullOrWhiteSpace(command.Note)
                    ? $"[DIRECT_RESTOCK] Nhập & đổi trả trực tiếp tại quầy với Sales NCC {idempotencyTag}"
                    : $"[DIRECT_RESTOCK] {command.Note.Trim()} {idempotencyTag}";

                createdReceipt = new GoodsReceipt
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    Code = grnCode,
                    PurchaseOrderId = null,
                    SupplierId = supplier.Id,
                    BranchId = branch.Id,
                    Status = "COMPLETED",
                    ReceivedAtUtc = nowUtc,
                    InvoiceNo = command.ReferenceNo,
                    ReceiverUserId = actorUserId,
                    ConfirmedByUserId = actorUserId,
                    ConfirmedAtUtc = nowUtc,
                    SubTotal = preview.Summary.TotalRestockAmount,
                    DiscountAmount = 0m,
                    VatPercent = 0m,
                    VatAmount = 0m,
                    GrandTotal = preview.Summary.TotalRestockAmount,
                    PaymentMethod = paymentMethod,
                    PaymentDueDate = paymentMethod == "AP" && preview.Summary.NetPayableAmount > 0
                        ? nowUtc.Date.AddDays(Math.Max(0, supplier.PaymentTermDays))
                        : null,
                    CreateApOnConfirm = false, // AP được hạch toán tập trung ở bước 4
                    AttachmentUrlsJson = attachmentJson,
                    Note = noteText,
                    CreatedAt = nowUtc
                };

                // 2a. Xử lý hàng đổi bù trước (Cách B — an toàn FEFO):
                // - Nếu lô cũ đã thu hồi hết sạch (không còn tồn, không còn giữ chỗ/cách ly/đóng khay): cập nhật thẳng HSD + cộng SL đổi bù ngay trên đúng lô cũ, không tạo lô mới.
                // - Nếu lô cũ vẫn còn dư hàng date cũ trên kệ: giữ nguyên lô cũ để bảo toàn FEFO và tách lô mới BAT-EX-... cho phần đổi bù.
                var inPlaceExchangedStockByRow = new Dictionary<int, BranchStock>();
                foreach (var row in activeRows.Where(r => r.ExchangeReceivedQty > 0))
                {
                    var productId = row.ProductId!.Value;
                    var oldStock = trackedStocks.FirstOrDefault(s => s.Id == row.BranchStockId)
                        ?? throw new BusinessException("OLD_BATCH_NOT_FOUND", $"Không tìm thấy lô cũ {row.OldBatchCode} để đối chiếu giá vốn.");

                    var oldUnitCost = oldUnitCostSnapshotByStockId.GetValueOrDefault(oldStock.Id, oldStock.LandedCostPerUnit);
                    var preservedCapital = (row.ReturnQty * oldUnitCost) + row.ExchangeFeeOrDiff;
                    var newUnitLandedCost = Math.Max(0m, Math.Round(preservedCapital / row.ExchangeReceivedQty, 4));

                    DateTime? newExp = row.HasBatches && row.ExchangeNewExpiryDate.HasValue
                        ? (row.ExchangeNewExpiryDate.Value.Kind == DateTimeKind.Unspecified
                            ? DateTime.SpecifyKind(row.ExchangeNewExpiryDate.Value.Date, DateTimeKind.Utc)
                            : row.ExchangeNewExpiryDate.Value)
                        : null;

                    var pkgWeight = activePackagesByStock.GetValueOrDefault(oldStock.Id, 0m);
                    var canUpdateOldBatchInPlace = !row.HasBatches
                        || (oldStock.QuantityOnHand <= 0.0001m
                            && oldStock.QuantityReserved <= 0.0001m
                            && oldStock.QuantityQuarantined <= 0.0001m
                            && pkgWeight <= 0.0001m);

                    string? appliedBatchCode;
                    BranchStock replacementStock;

                    if (!row.HasBatches)
                    {
                        replacementStock = oldStock;
                        var prevRemain = Math.Max(0m, oldStock.QuantityOnHand);
                        var nextQty = prevRemain + row.ExchangeReceivedQty;
                        replacementStock.LandedCostPerUnit = nextQty > 0
                            ? Math.Round(((prevRemain * replacementStock.LandedCostPerUnit) + (row.ExchangeReceivedQty * newUnitLandedCost)) / nextQty, 4)
                            : newUnitLandedCost;
                        replacementStock.QuantityOnHand = nextQty;
                        replacementStock.SupplierId ??= supplier.Id;
                        replacementStock.UpdatedAt = nowUtc;
                        appliedBatchCode = null;
                    }
                    else if (canUpdateOldBatchInPlace)
                    {
                        replacementStock = oldStock;
                        replacementStock.QuantityOnHand = Math.Round(oldStock.QuantityOnHand + row.ExchangeReceivedQty, 3);
                        replacementStock.ExpiryDate = newExp;
                        replacementStock.LandedCostPerUnit = newUnitLandedCost;
                        replacementStock.SupplierId ??= supplier.Id;
                        replacementStock.Status = "Active";
                        replacementStock.UpdatedAt = nowUtc;
                        appliedBatchCode = replacementStock.BatchCode;
                        inPlaceExchangedStockByRow[row.RowNumber] = replacementStock;
                    }
                    else
                    {
                        appliedBatchCode = GenerateDistinctBatchCode("BAT-EX", row.ProductCode, nowUtc, usedBatchCodes);
                        replacementStock = new BranchStock
                        {
                            Id = Guid.NewGuid(),
                            TenantId = tenantId,
                            BranchId = branch.Id,
                            ProductId = productId,
                            SupplierId = supplier.Id,
                            BatchCode = appliedBatchCode,
                            ExpiryDate = newExp,
                            QuantityOnHand = row.ExchangeReceivedQty,
                            QuantityReserved = 0m,
                            QuantityQuarantined = 0m,
                            LandedCostPerUnit = newUnitLandedCost,
                            Status = "Active",
                            CreatedAt = nowUtc
                        };
                        await _db.BranchStocks.AddAsync(replacementStock, ct);
                        trackedStocks.Add(replacementStock);
                    }

                    createdReceipt.Lines.Add(new GoodsReceiptLine
                    {
                        Id = Guid.NewGuid(),
                        TenantId = tenantId,
                        GoodsReceiptId = createdReceipt.Id,
                        ProductId = productId,
                        PurchaseOrderDetailId = null,
                        BranchStockId = replacementStock.Id,
                        OrderedQty = row.ExchangeReceivedQty,
                        DeliveredQty = row.ExchangeReceivedQty,
                        AcceptedQty = row.ExchangeReceivedQty,
                        RejectedQty = 0m,
                        UnitPrice = 0m,
                        LineAmount = 0m,
                        BatchCode = appliedBatchCode,
                        ExpiryDate = newExp,
                        DiscountAllocated = 0m,
                        VatAllocated = 0m,
                        PurchaseUnitCost = newUnitLandedCost,
                        QualityStatus = "ACCEPTED",
                        Note = $"[EXCHANGE_IN] Hàng đổi bù cho lô {row.OldBatchCode ?? "—"}",
                        CreatedAt = nowUtc
                    });
                }

                // 2b. Mọi dòng có RestockQty > 0
                foreach (var row in activeRows.Where(r => r.RestockQty > 0))
                {
                    var productId = row.ProductId!.Value;
                    DateTime? expiryDate = row.HasBatches && row.NewExpiryDate.HasValue
                        ? (row.NewExpiryDate.Value.Kind == DateTimeKind.Unspecified
                            ? DateTime.SpecifyKind(row.NewExpiryDate.Value.Date, DateTimeKind.Utc)
                            : row.NewExpiryDate.Value)
                        : null;

                    BranchStock? targetStock = null;
                    string? batchCode = null;

                    if (!row.HasBatches)
                    {
                        targetStock = trackedStocks.FirstOrDefault(s => s.ProductId == productId && string.IsNullOrEmpty(s.BatchCode) && s.SupplierId == supplier.Id)
                            ?? trackedStocks.FirstOrDefault(s => s.ProductId == productId && string.IsNullOrEmpty(s.BatchCode));
                    }
                    else if (inPlaceExchangedStockByRow.TryGetValue(row.RowNumber, out var refreshedBatch)
                             && refreshedBatch.ExpiryDate.HasValue
                             && expiryDate.HasValue
                             && refreshedBatch.ExpiryDate.Value.Date == expiryDate.Value.Date)
                    {
                        // Cùng dòng vừa đổi hết lô cũ + nhập thêm cùng HSD hàng nhận -> cộng gộp trực tiếp vào đúng lô đó
                        targetStock = refreshedBatch;
                        batchCode = refreshedBatch.BatchCode;
                    }
                    else
                    {
                        batchCode = GenerateDistinctBatchCode("BAT-DR", row.ProductCode, nowUtc, usedBatchCodes);
                    }

                    if (targetStock != null)
                    {
                        var prevQty = Math.Max(0m, targetStock.QuantityOnHand);
                        var nextQty = Math.Round(prevQty + row.RestockQty, 3);
                        targetStock.LandedCostPerUnit = nextQty > 0
                            ? Math.Round(((prevQty * targetStock.LandedCostPerUnit) + (row.RestockQty * row.ImportUnitPrice)) / nextQty, 4)
                            : row.ImportUnitPrice;
                        targetStock.QuantityOnHand = nextQty;
                        targetStock.SupplierId ??= supplier.Id;
                        targetStock.UpdatedAt = nowUtc;
                    }
                    else
                    {
                        targetStock = new BranchStock
                        {
                            Id = Guid.NewGuid(),
                            TenantId = tenantId,
                            BranchId = branch.Id,
                            ProductId = productId,
                            SupplierId = supplier.Id,
                            BatchCode = batchCode,
                            ExpiryDate = expiryDate,
                            QuantityOnHand = row.RestockQty,
                            QuantityReserved = 0m,
                            QuantityQuarantined = 0m,
                            LandedCostPerUnit = Math.Round(row.ImportUnitPrice, 4),
                            Status = "Active",
                            CreatedAt = nowUtc
                        };
                        await _db.BranchStocks.AddAsync(targetStock, ct);
                        trackedStocks.Add(targetStock);
                    }

                    var lineAmt = Math.Round(row.RestockQty * row.ImportUnitPrice, 2);
                    createdReceipt.Lines.Add(new GoodsReceiptLine
                    {
                        Id = Guid.NewGuid(),
                        TenantId = tenantId,
                        GoodsReceiptId = createdReceipt.Id,
                        ProductId = productId,
                        PurchaseOrderDetailId = null,
                        BranchStockId = targetStock.Id,
                        OrderedQty = row.RestockQty,
                        DeliveredQty = row.RestockQty,
                        AcceptedQty = row.RestockQty,
                        RejectedQty = 0m,
                        UnitPrice = row.ImportUnitPrice,
                        LineAmount = lineAmt,
                        BatchCode = batchCode,
                        ExpiryDate = expiryDate,
                        DiscountAllocated = 0m,
                        VatAllocated = 0m,
                        PurchaseUnitCost = row.ImportUnitPrice,
                        QualityStatus = "ACCEPTED",
                        Note = row.Note,
                        CreatedAt = nowUtc
                    });
                }

                await _db.GoodsReceipts.AddAsync(createdReceipt, ct);
            }

            // 3. Tạo chứng từ SupplierReturn (COMPLETED) nếu có ReturnQty > 0
            SupplierReturn? createdReturn = null;
            if (returnRows.Count > 0)
            {
                var returnStockIds = returnRows
                    .Where(r => r.BranchStockId.HasValue)
                    .Select(r => r.BranchStockId!.Value)
                    .Distinct()
                    .ToList();

                var originalGrnLines = await _db.GoodsReceiptLines
                    .AsNoTracking()
                    .Where(gl => gl.TenantId == tenantId && gl.BranchStockId.HasValue && returnStockIds.Contains(gl.BranchStockId.Value) && !gl.IsDeleted)
                    .OrderByDescending(gl => gl.CreatedAt)
                    .ToListAsync(ct);

                var grnLineByStockId = originalGrnLines
                    .GroupBy(gl => gl.BranchStockId!.Value)
                    .ToDictionary(g => g.Key, g => g.First());

                var fallbackGrnId = grnLineByStockId.Values.FirstOrDefault()?.GoodsReceiptId ?? createdReceipt?.Id;
                var rtvCode = await _supplierReturnRepository.GenerateCodeAsync(tenantId, ct);
                var rtvId = Guid.NewGuid();
                var anyExchangeReceived = returnRows.Any(r => r.ExchangeReceivedQty > 0);

                var rtvLines = new List<SupplierReturnLine>();
                decimal totalReturnedBookValue = 0m;

                foreach (var row in returnRows)
                {
                    var oldStock = trackedStocks.First(s => s.Id == row.BranchStockId);
                    var oldUnitCost = oldUnitCostSnapshotByStockId.GetValueOrDefault(oldStock.Id, oldStock.LandedCostPerUnit);

                    grnLineByStockId.TryGetValue(oldStock.Id, out var origGrnLine);
                    var lineBookVal = Math.Round(row.ReturnQty * oldUnitCost, 2);
                    totalReturnedBookValue += lineBookVal;

                    var storePayableLine = Math.Max(0m, row.ExchangeFeeOrDiff);
                    var supplierBearLine = Math.Max(0m, lineBookVal - storePayableLine);

                    rtvLines.Add(new SupplierReturnLine
                    {
                        Id = Guid.NewGuid(),
                        TenantId = tenantId,
                        SupplierReturnId = rtvId,
                        ProductId = row.ProductId!.Value,
                        GoodsReceiptLineId = origGrnLine?.Id,
                        BranchStockId = oldStock.Id,
                        BatchCode = oldStock.BatchCode,
                        ExpiryDate = oldExpirySnapshotByStockId.GetValueOrDefault(oldStock.Id, oldStock.ExpiryDate),
                        RequestedQty = row.ReturnQty,
                        SupplierAcceptedQty = row.ReturnQty,
                        ApprovedQty = row.ReturnQty,
                        RejectedQty = 0m,
                        HandedOverQty = row.ReturnQty,
                        ExchangePoOrderedQty = row.ExchangeReceivedQty,
                        UnitCost = oldUnitCost,
                        ReplacementUnitPrice = oldUnitCost,
                        LineReplacementValue = lineBookVal,
                        StorePayableAmount = storePayableLine,
                        SupplierBearAmount = supplierBearLine,
                        Notes = string.IsNullOrWhiteSpace(row.Note)
                            ? $"Đổi/trả tại chỗ với Sales NCC (nhận bù: {row.ExchangeReceivedQty:0.###})"
                            : row.Note,
                        CreatedAt = nowUtc
                    });
                }

                var totalReturnQty = rtvLines.Sum(l => l.RequestedQty);
                var storePayableTotal = Math.Max(0m, preview.Summary.TotalExchangeAdjustment);
                var supplierBearTotal = Math.Max(0m, totalReturnedBookValue - storePayableTotal);

                createdReturn = new SupplierReturn
                {
                    Id = rtvId,
                    TenantId = tenantId,
                    Code = rtvCode,
                    GoodsReceiptId = fallbackGrnId,
                    SupplierId = supplier.Id,
                    BranchId = branch.Id,
                    Status = "COMPLETED",
                    Reason = "Sắp hết hạn",
                    ReasonNotes = "[REASON:NEAR_EXPIRY] Đổi/trả trực tiếp tại cửa hàng khi Sales NCC ghé",
                    SupplierResponseNote = "Sales NCC đã kiểm nhận, thu hồi và đối trừ trực tiếp tại quầy.",
                    AttachmentUrl = command.AttachmentUrl,
                    ResolutionType = anyExchangeReceived ? "EXCHANGE" : "REDUCE_PAYABLE",
                    SettlementStatus = "SETTLED",
                    ReplacementStatus = anyExchangeReceived ? "COMPLETED" : "NOT_REQUIRED",
                    ReplacementValue = totalReturnedBookValue,
                    StorePayableAmount = storePayableTotal,
                    StorePaidAmount = paymentMethod is "CASH" or "BANK" ? storePayableTotal : 0m,
                    SupplierBearAmount = supplierBearTotal,
                    TotalRequestedQty = totalReturnQty,
                    TotalApprovedQty = totalReturnQty,
                    TotalHandedOverQty = totalReturnQty,
                    TotalEstimatedAmount = totalReturnedBookValue,
                    SubmittedAt = nowUtc,
                    RespondedAt = nowUtc,
                    SupplierConfirmedBy = actorFullName,
                    HandedOverAt = nowUtc,
                    HandedOverBy = actorFullName,
                    HandoverNote = string.IsNullOrWhiteSpace(command.Note)
                        ? idempotencyTag
                        : $"{command.Note.Trim()} {idempotencyTag}",
                    CreatedAt = nowUtc,
                    Lines = rtvLines
                };

                await _db.SupplierReturns.AddAsync(createdReturn, ct);
            }

            // 3. Hạch toán Công nợ AP & Thanh toán đối ứng (hỗ trợ trả 1 phần & đồng bộ Sổ quỹ)
            var runningDebt = supplier.CurrentDebt;
            var totalRestock = preview.Summary.TotalRestockAmount;
            var totalExchangeAdj = preview.Summary.TotalExchangeAdjustment;
            var netPayable = preview.Summary.NetPayableAmount;
            var absNetPayable = Math.Abs(netPayable);
            var docRef = createdReceipt?.Code ?? createdReturn?.Code ?? $"SV-{nowUtc:yyyyMMddHHmmss}";

            decimal settledAmount = 0m;
            if (paymentMethod is "CASH" or "BANK" && absNetPayable > 0)
            {
                if (command.PaidAmount.HasValue)
                {
                    if (command.PaidAmount.Value < 0m)
                    {
                        throw new BusinessException("INVALID_PAID_AMOUNT", "Số tiền thanh toán ngay không được âm.");
                    }
                    if (command.PaidAmount.Value > absNetPayable + 0.01m)
                    {
                        throw new BusinessException("INVALID_PAID_AMOUNT", $"Số tiền thanh toán ngay ({command.PaidAmount.Value:N0}đ) không được vượt quá số tiền phát sinh ({absNetPayable:N0}đ).");
                    }
                    settledAmount = Math.Min(absNetPayable, Math.Round(command.PaidAmount.Value, 2));
                }
                else
                {
                    settledAmount = absNetPayable;
                }
            }

            if (createdReturn != null && paymentMethod is "CASH" or "BANK" && netPayable > 0)
            {
                createdReturn.StorePaidAmount = Math.Min(createdReturn.StorePayableAmount, settledAmount);
            }

            if (totalRestock > 0)
            {
                runningDebt = Math.Round(runningDebt + totalRestock, 2);
                await _db.SupplierAPLedgers.AddAsync(new SupplierAPLedger
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    SupplierId = supplier.Id,
                    TransactionDate = nowUtc,
                    DocType = APDocType.PurchaseInvoice,
                    DocNo = createdReceipt?.Code ?? docRef,
                    Description = $"Nhập bổ sung trực tiếp từ Sales NCC ({createdReceipt?.Code ?? docRef})",
                    Amount = totalRestock,
                    Direction = 1,
                    BalanceAfter = runningDebt,
                    CreatedByName = actorFullName,
                    IdempotencyKey = $"{idempotencyBase}-INV",
                    ReferenceNo = command.ReferenceNo,
                    CreatedAt = nowUtc
                }, ct);
            }

            if (totalExchangeAdj != 0)
            {
                var dir = totalExchangeAdj > 0 ? 1 : -1;
                var absAdj = Math.Abs(totalExchangeAdj);
                runningDebt = Math.Round(runningDebt + totalExchangeAdj, 2);

                await _db.SupplierAPLedgers.AddAsync(new SupplierAPLedger
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    SupplierId = supplier.Id,
                    TransactionDate = nowUtc,
                    DocType = APDocType.ReturnAdjustment,
                    DocNo = createdReturn?.Code ?? docRef,
                    Description = totalExchangeAdj > 0
                        ? $"Phụ thu chênh lệch đổi hàng cận hạn ({createdReturn?.Code ?? docRef})"
                        : $"Giảm trừ chênh lệch đổi/trả hàng cận hạn ({createdReturn?.Code ?? docRef})",
                    Amount = absAdj,
                    Direction = dir,
                    BalanceAfter = runningDebt,
                    CreatedByName = actorFullName,
                    IdempotencyKey = $"{idempotencyBase}-ADJ",
                    ReferenceNo = command.ReferenceNo,
                    CreatedAt = nowUtc
                }, ct);
            }

            Guid? cashSettlementLedgerId = null;
            string cashSettlementRef = string.IsNullOrWhiteSpace(command.ReferenceNo) ? docRef : command.ReferenceNo.Trim();
            string cashSettlementDesc = string.Empty;

            if (paymentMethod is "CASH" or "BANK" && settledAmount > 0 && netPayable != 0)
            {
                var payMethodCode = paymentMethod == "CASH" ? "CASH" : "BANK_TRANSFER";
                var ledgerId = Guid.NewGuid();
                cashSettlementLedgerId = ledgerId;

                if (netPayable > 0)
                {
                    runningDebt = Math.Round(runningDebt - settledAmount, 2);
                    cashSettlementDesc = settledAmount < absNetPayable
                        ? $"Thanh toán trước tại quầy cho Sales NCC {supplier.Name} ({docRef})"
                        : $"Thanh toán ngay tại quầy cho Sales NCC {supplier.Name} ({docRef})";
                    var payDocNo = $"PAY-{docRef}";
                    if (string.IsNullOrWhiteSpace(command.ReferenceNo)) cashSettlementRef = payDocNo;

                    await _db.SupplierAPLedgers.AddAsync(new SupplierAPLedger
                    {
                        Id = ledgerId,
                        TenantId = tenantId,
                        SupplierId = supplier.Id,
                        TransactionDate = nowUtc,
                        DocType = APDocType.PaymentVoucher,
                        DocNo = payDocNo,
                        Description = cashSettlementDesc,
                        Amount = settledAmount,
                        Direction = -1,
                        BalanceAfter = runningDebt,
                        CreatedByName = actorFullName,
                        IdempotencyKey = $"{idempotencyBase}-MARKER",
                        PaymentMethod = payMethodCode,
                        ReferenceNo = command.ReferenceNo,
                        CreatedAt = nowUtc
                    }, ct);
                }
                else
                {
                    runningDebt = Math.Round(runningDebt + settledAmount, 2);
                    cashSettlementDesc = $"Sales NCC {supplier.Name} hoàn tiền trực tiếp tại quầy ({docRef})";
                    var rfdDocNo = $"RFD-{docRef}";
                    if (string.IsNullOrWhiteSpace(command.ReferenceNo)) cashSettlementRef = rfdDocNo;

                    await _db.SupplierAPLedgers.AddAsync(new SupplierAPLedger
                    {
                        Id = ledgerId,
                        TenantId = tenantId,
                        SupplierId = supplier.Id,
                        TransactionDate = nowUtc,
                        DocType = APDocType.ReturnAdjustment,
                        DocNo = rfdDocNo,
                        Description = cashSettlementDesc,
                        Amount = settledAmount,
                        Direction = 1,
                        BalanceAfter = runningDebt,
                        CreatedByName = actorFullName,
                        IdempotencyKey = $"{idempotencyBase}-MARKER",
                        PaymentMethod = payMethodCode,
                        ReferenceNo = command.ReferenceNo,
                        CreatedAt = nowUtc
                    }, ct);
                }
            }

            if (totalRestock > 0 || totalExchangeAdj != 0)
            {
                supplier.CurrentDebt = runningDebt;
                supplier.UpdatedAt = nowUtc;
            }

            await _unitOfWork.SaveChangesAsync(ct);

            // 4. Đồng bộ phiếu chi / phiếu thu sang Sổ quỹ (/store-owner/cashbook) khi có thu/chi tiền thật
            if (paymentMethod is "CASH" or "BANK" && settledAmount > 0 && netPayable != 0 && _cashbookService != null)
            {
                Guid accountId;
                FinanceAccountType accountType;

                if (command.PaymentSourceAccountId.HasValue && command.PaymentSourceAccountId.Value != Guid.Empty)
                {
                    accountId = command.PaymentSourceAccountId.Value;
                    accountType = command.PaymentSourceType
                        ?? (paymentMethod == "BANK" ? FinanceAccountType.Bank : FinanceAccountType.Safe);

                    var validMatch = paymentMethod == "CASH"
                        ? accountType is FinanceAccountType.Till or FinanceAccountType.Safe
                        : accountType == FinanceAccountType.Bank;
                    if (!validMatch)
                    {
                        throw new BusinessException(
                            "PAYMENT_SOURCE_MISMATCH",
                            "Hình thức thanh toán không khớp loại tài khoản quỹ (Tiền mặt → Két/Quầy, Chuyển khoản → Ngân hàng).");
                    }
                }
                else
                {
                    var resolved = await _cashbookService.ResolveDisbursementAccountAsync(branch.Id, paymentMethod, null, ct);
                    accountId = resolved.Id;
                    accountType = resolved.AccountType;
                }

                if (netPayable > 0)
                {
                    await _cashbookService.DisburseCashAsync(
                        accountId,
                        accountType,
                        settledAmount,
                        "SUPPLIER_PAYMENT",
                        cashSettlementLedgerId,
                        cashSettlementRef,
                        cashSettlementDesc,
                        ct);
                }
                else
                {
                    await _cashbookService.ReceiveCashAsync(
                        accountId,
                        accountType,
                        settledAmount,
                        "SUPPLIER_REFUND",
                        cashSettlementLedgerId,
                        cashSettlementRef,
                        cashSettlementDesc,
                        ct);
                }
            }

            return new ConfirmSupplierVisitResultDto(
                createdReceipt?.Id,
                createdReceipt?.Code,
                createdReturn?.Id,
                createdReturn?.Code,
                totalRestock,
                totalExchangeAdj,
                netPayable,
                paymentMethod,
                supplier.CurrentDebt,
                settledAmount);
        }, cancellationToken);
    }

    private async Task<SupplierVisitPreviewResultDto> ValidateAndBuildPreviewAsync(
        string tenantId,
        Branch branch,
        Supplier supplier,
        IReadOnlyList<SupplierVisitLineInputDto> lines,
        List<string> globalErrors,
        CancellationToken cancellationToken)
    {
        var scopeData = await LoadSupplierCatalogAndStockAsync(tenantId, branch.Id, supplier.Id, cancellationToken);
        var productByCode = scopeData.AllowedProducts.Values
            .GroupBy(p => p.ProductCode.Trim().ToUpperInvariant())
            .ToDictionary(g => g.Key, g => g.First());
        var supplierStockById = scopeData.SupplierStocks.ToDictionary(s => s.Id);

        var todayVn = BusinessDateResolver.ToLocal(DateTime.UtcNow).Date;
        var cumulativeReturnByStock = new Dictionary<Guid, decimal>();
        var previewRows = new List<SupplierVisitPreviewRowDto>();

        decimal totalRestockQty = 0m;
        decimal totalReturnQty = 0m;
        decimal totalExchangeRecvQty = 0m;
        decimal totalRestockAmount = 0m;
        decimal totalExchangeAdjustment = 0m;
        var validActiveLines = 0;

        var rowIndex = 1;
        foreach (var line in lines)
        {
            var rowNo = line.RowNumber > 0 ? line.RowNumber : rowIndex;
            rowIndex++;

            var messages = new List<string>();
            var hasError = false;
            var hasWarning = false;

            var normalizedType = (line.LineType ?? string.Empty).Trim().ToUpperInvariant();
            if (normalizedType is not ("RESTOCK" or "EXCHANGE"))
            {
                messages.Add($"Loại dòng '{line.LineType}' không hợp lệ (chỉ chấp nhận RESTOCK hoặc EXCHANGE).");
                hasError = true;
            }

            var cleanNote = line.Note;
            if (!string.IsNullOrWhiteSpace(cleanNote) && cleanNote.Contains("[INVALID_DATE_FORMAT]", StringComparison.Ordinal))
            {
                cleanNote = cleanNote.Replace("[INVALID_DATE_FORMAT]", string.Empty, StringComparison.Ordinal).Trim();
                messages.Add("Định dạng ngày hạn sử dụng không hợp lệ (cần theo chuẩn yyyy-MM-dd).");
                hasError = true;
            }

            Product? product = null;
            if (line.ProductId.HasValue && scopeData.AllowedProducts.TryGetValue(line.ProductId.Value, out var byId))
            {
                product = byId;
            }
            else if (!string.IsNullOrWhiteSpace(line.ProductCode)
                     && productByCode.TryGetValue(line.ProductCode.Trim().ToUpperInvariant(), out var byCode))
            {
                product = byCode;
            }

            if (product == null)
            {
                messages.Add($"Sản phẩm '{line.ProductCode}' không tồn tại hoặc không thuộc nhà cung cấp {supplier.Name}.");
                hasError = true;
            }

            var hasExchangeInput = line.ReturnQty > 0 || line.ExchangeReceivedQty > 0 || line.ExchangeFeeOrDiff != 0;
            BranchStock? oldStock = null;
            decimal maxReturnable = 0m;

            if (line.BranchStockId.HasValue && supplierStockById.TryGetValue(line.BranchStockId.Value, out var stById))
            {
                oldStock = stById;
            }
            else if (product != null && !string.IsNullOrWhiteSpace(line.OldBatchCode))
            {
                oldStock = scopeData.SupplierStocks.FirstOrDefault(s =>
                    s.ProductId == product.Id &&
                    string.Equals(s.BatchCode?.Trim(), line.OldBatchCode.Trim(), StringComparison.OrdinalIgnoreCase));
            }
            else if (product != null)
            {
                // Tự động gắn lô FEFO khả dụng của đúng NCC này nếu dòng RESTOCK cũng có phát sinh thu hồi/đổi bù
                oldStock = scopeData.SupplierStocks
                    .Where(s => s.ProductId == product.Id && scopeData.MaxReturnableByStockId.GetValueOrDefault(s.Id, 0m) > 0)
                    .OrderBy(s => s.ExpiryDate ?? DateTime.MaxValue)
                    .ThenBy(s => s.CreatedAt)
                    .FirstOrDefault();
            }

            if (oldStock != null)
            {
                if (product != null && oldStock.ProductId != product.Id)
                {
                    messages.Add("Mã lô cũ không khớp với mã sản phẩm trên cùng dòng.");
                    hasError = true;
                }
                else
                {
                    maxReturnable = scopeData.MaxReturnableByStockId.GetValueOrDefault(oldStock.Id, 0m);
                }
            }
            else if (normalizedType == "EXCHANGE" || hasExchangeInput)
            {
                messages.Add($"Sản phẩm '{product?.Name ?? line.ProductCode}' hiện không có tồn kho khả dụng thuộc {supplier.Name} để thu hồi/đổi trả.");
                hasError = true;
            }

            if (line.RestockQty < 0 || line.ImportUnitPrice < 0 || line.ReturnQty < 0 || line.ExchangeReceivedQty < 0)
            {
                messages.Add("Số lượng và đơn giá nhập không được phép âm.");
                hasError = true;
            }

            var agreedPrice = product != null
                ? scopeData.AgreedUnitPriceByProduct.GetValueOrDefault(product.Id, 0m)
                : 0m;

            var restockQty = Math.Round(line.RestockQty, 3);
            var importPrice = Math.Round(line.ImportUnitPrice, 4);
            var returnQty = Math.Round(line.ReturnQty, 3);
            var exRecvQty = Math.Round(line.ExchangeReceivedQty, 3);
            var exDiff = Math.Round(line.ExchangeFeeOrDiff, 2);

            if (restockQty > 0 && product != null)
            {
                if (product.HasBatches)
                {
                    if (!line.NewExpiryDate.HasValue)
                    {
                        messages.Add("Sản phẩm quản lý theo lô bắt buộc phải nhập HSD lô mới.");
                        hasError = true;
                    }
                    else if (line.NewExpiryDate.Value.Date <= todayVn)
                    {
                        messages.Add("HSD lô nhập mới phải lớn hơn ngày hôm nay.");
                        hasError = true;
                    }
                }

                if (agreedPrice > 0 && importPrice > agreedPrice)
                {
                    messages.Add($"Đơn giá nhập ({importPrice:N0}đ) cao hơn giá sỉ thỏa thuận ({agreedPrice:N0}đ).");
                    hasWarning = true;
                }

                var currentAvail = scopeData.AvailableByProduct.GetValueOrDefault(product.Id, 0m);
                if (product.MaxStock > 0 && currentAvail + restockQty > product.MaxStock)
                {
                    messages.Add($"Tổng tồn sau nhập ({currentAvail + restockQty:0.###}) vượt định mức tồn tối đa ({product.MaxStock:0.###}).");
                    hasWarning = true;
                }
            }

            if (hasExchangeInput || normalizedType == "EXCHANGE")
            {
                if (oldStock != null && returnQty > 0)
                {
                    var nextCum = cumulativeReturnByStock.GetValueOrDefault(oldStock.Id) + returnQty;
                    cumulativeReturnByStock[oldStock.Id] = nextCum;
                    if (nextCum > maxReturnable + 0.0001m)
                    {
                        messages.Add($"SL thu hồi ({nextCum:0.###}) vượt quá tồn khả dụng thực tế của lô ({maxReturnable:0.###}).");
                        hasError = true;
                    }
                }

                if (exRecvQty > 0 && returnQty <= 0)
                {
                    messages.Add("Không thể nhận hàng đổi bù khi SL thu hồi lô cũ = 0.");
                    hasError = true;
                }

                if (exRecvQty > 0 && product != null && product.HasBatches)
                {
                    if (!line.ExchangeNewExpiryDate.HasValue)
                    {
                        messages.Add("Sản phẩm quản lý theo lô bắt buộc phải nhập HSD cho lô hàng đổi bù.");
                        hasError = true;
                    }
                    else if (line.ExchangeNewExpiryDate.Value.Date <= todayVn)
                    {
                        messages.Add("HSD của lô hàng đổi bù phải lớn hơn ngày hôm nay.");
                        hasError = true;
                    }
                    else if (oldStock?.ExpiryDate != null && line.ExchangeNewExpiryDate.Value.Date <= oldStock.ExpiryDate.Value.Date)
                    {
                        messages.Add("HSD lô đổi bù không xa hơn HSD lô cũ — vui lòng kiểm tra lại.");
                        hasWarning = true;
                    }
                }

                if (returnQty > 0 && exRecvQty == 0 && exDiff == 0)
                {
                    messages.Add("Thu hồi lô cũ không nhận hàng bù nhưng Chênh lệch tiền = 0đ (nhập số âm nếu NCC giảm nợ).");
                    hasWarning = true;
                }
            }

            var restockAmt = Math.Round(restockQty * importPrice, 2);
            var netLine = restockAmt + exDiff;
            var isActiveRow = restockQty > 0 || returnQty > 0 || exRecvQty > 0 || exDiff != 0;

            if (!hasError && isActiveRow)
            {
                validActiveLines++;
                totalRestockQty += restockQty;
                totalReturnQty += returnQty;
                totalExchangeRecvQty += exRecvQty;
                totalRestockAmount += restockAmt;
                totalExchangeAdjustment += exDiff;
                if (messages.Count == 0)
                {
                    messages.Add("Hợp lệ — sẵn sàng xác nhận.");
                }
            }
            else if (!hasError && !isActiveRow)
            {
                messages.Add("Dòng trống (SL = 0) — sẽ được bỏ qua khi xác nhận.");
            }

            var level = hasError ? "ERROR" : (hasWarning ? "WARNING" : "OK");
            previewRows.Add(new SupplierVisitPreviewRowDto(
                rowNo,
                level,
                normalizedType,
                product?.Id ?? line.ProductId,
                product?.ProductCode ?? line.ProductCode,
                product?.Name ?? "Không xác định",
                product != null && !string.IsNullOrWhiteSpace(product.BaseUnit) ? product.BaseUnit.Trim() : "Cái",
                product?.HasBatches ?? false,
                oldStock?.Id ?? line.BranchStockId,
                oldStock?.BatchCode ?? line.OldBatchCode,
                oldStock?.ExpiryDate,
                maxReturnable,
                agreedPrice,
                restockQty,
                importPrice,
                line.NewExpiryDate,
                returnQty,
                exRecvQty,
                line.ExchangeNewExpiryDate,
                exDiff,
                restockAmt,
                netLine,
                string.IsNullOrWhiteSpace(cleanNote) ? null : cleanNote,
                messages,
                product != null ? scopeData.UnitOptionsByProduct.GetValueOrDefault(product.Id) : null));
        }

        if (validActiveLines == 0 && globalErrors.Count == 0 && previewRows.All(r => r.Level != "ERROR"))
        {
            globalErrors.Add("Chưa có dòng nào phát sinh số lượng nhập thêm hoặc đổi/trả (> 0).");
        }

        var errorCount = globalErrors.Count + previewRows.Count(r => r.Level == "ERROR");
        var warningCount = previewRows.Count(r => r.Level == "WARNING");
        var netPayable = totalRestockAmount + totalExchangeAdjustment;

        var summary = new SupplierVisitFinancialSummaryDto(
            totalRestockQty,
            totalReturnQty,
            totalExchangeRecvQty,
            totalRestockAmount,
            totalExchangeAdjustment,
            netPayable,
            supplier.CurrentDebt,
            Math.Round(supplier.CurrentDebt + netPayable, 2));

        return new SupplierVisitPreviewResultDto(
            branch.Id,
            branch.BranchCode,
            branch.Name,
            supplier.Id,
            supplier.Code,
            supplier.Name,
            errorCount == 0 && validActiveLines > 0,
            errorCount,
            warningCount,
            validActiveLines,
            globalErrors,
            previewRows,
            summary);
    }

    private async Task<(string TenantId, Branch Branch, Supplier Supplier)> EnsureSingleBranchAndSupplierAsync(
        Guid supplierId,
        Guid? requestedBranchId,
        CancellationToken cancellationToken)
    {
        var tenantId = RequireTenantId();
        var activeBranches = await _db.Branches
            .AsNoTracking()
            .Where(b => b.TenantId == tenantId && !b.IsDeleted && b.IsActive)
            .OrderBy(b => b.CreatedAt)
            .ToListAsync(cancellationToken);

        if (activeBranches.Count == 0)
        {
            throw new BusinessException("NO_ACTIVE_BRANCH", "Không tìm thấy chi nhánh hoạt động cho cửa hàng.");
        }

        // Nhân viên bị khóa phạm vi về đúng chi nhánh phân công; Chủ cửa hàng chọn được mọi chi nhánh active
        var effectiveBranchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, requestedBranchId);

        Branch? branch;
        if (effectiveBranchId.HasValue && effectiveBranchId.Value != Guid.Empty)
        {
            branch = activeBranches.FirstOrDefault(b => b.Id == effectiveBranchId.Value);
            if (branch == null)
            {
                throw new BusinessException("BRANCH_MISMATCH", "Chi nhánh yêu cầu không tồn tại hoặc đã ngừng hoạt động.");
            }
        }
        else
        {
            branch = activeBranches[0];
        }

        BranchScopeGuard.EnsureCanAccessBranch(_tenantContext, branch.Id);

        var supplier = await _db.Suppliers
            .AsNoTracking()
            .FirstOrDefaultAsync(
                s => s.Id == supplierId && s.TenantId == tenantId && !s.IsDeleted && s.Status == SupplierStatus.Active,
                cancellationToken)
            ?? throw new NotFoundException("Nhà cung cấp", supplierId);

        return (tenantId, branch, supplier);
    }

    private sealed record ScopeCatalogData(
        Dictionary<Guid, Product> ProductsById,
        Dictionary<Guid, Product> AllowedProducts,
        Dictionary<Guid, decimal> AgreedUnitPriceByProduct,
        Dictionary<Guid, IReadOnlyList<SupplierVisitUnitOptionDto>> UnitOptionsByProduct,
        Dictionary<Guid, decimal> AvailableByProduct,
        List<BranchStock> SupplierStocks,
        Dictionary<Guid, decimal> MaxReturnableByStockId,
        HashSet<Guid> MultiSupplierProductIds);

    private async Task<ScopeCatalogData> LoadSupplierCatalogAndStockAsync(
        string tenantId,
        Guid branchId,
        Guid supplierId,
        CancellationToken cancellationToken)
    {
        var allSupplierProducts = await _db.SupplierProducts
            .AsNoTracking()
            .Where(sp => sp.TenantId == tenantId && !sp.IsDeleted && sp.Status == SupplierProductStatus.Active)
            .ToListAsync(cancellationToken);

        var branchProducts = await _db.BranchProducts
            .AsNoTracking()
            .Where(bp => bp.TenantId == tenantId && bp.BranchId == branchId && !bp.IsDeleted && bp.Status == "Active")
            .ToListAsync(cancellationToken);

        var branchStocks = await _db.BranchStocks
            .AsNoTracking()
            .Where(bs => bs.TenantId == tenantId && bs.BranchId == branchId && !bs.IsDeleted)
            .ToListAsync(cancellationToken);

        var activePkgByStock = await LoadActivePackageWeightsAsync(
            tenantId,
            branchStocks.Select(s => s.Id).ToList(),
            cancellationToken);

        var allowedProductIds = new HashSet<Guid>();
        var agreedPriceByProduct = new Dictionary<Guid, decimal>();
        var primarySupplierProductByProduct = new Dictionary<Guid, SupplierProduct>();
        var supplierSetsByProduct = new Dictionary<Guid, HashSet<Guid>>();

        void TrackProductSupplier(Guid productId, Guid supId)
        {
            if (supId == Guid.Empty) return;
            if (!supplierSetsByProduct.TryGetValue(productId, out var set))
            {
                set = new HashSet<Guid>();
                supplierSetsByProduct[productId] = set;
            }
            set.Add(supId);
        }

        foreach (var sp in allSupplierProducts)
        {
            TrackProductSupplier(sp.ProductId, sp.SupplierId);
            if (sp.SupplierId == supplierId)
            {
                allowedProductIds.Add(sp.ProductId);
                primarySupplierProductByProduct.TryAdd(sp.ProductId, sp);
                if (sp.AgreedWholesalePrice.HasValue && sp.AgreedWholesalePrice.Value > 0)
                {
                    var rate = sp.ConversionRate > 0 ? sp.ConversionRate : 1m;
                    agreedPriceByProduct[sp.ProductId] = Math.Round(sp.AgreedWholesalePrice.Value / rate, 2);
                }
            }
        }

        foreach (var bp in branchProducts)
        {
            var allowedSups = bp.GetAllowedSupplierIds();
            if (allowedSups != null)
            {
                foreach (var sid in allowedSups)
                {
                    TrackProductSupplier(bp.ProductId, sid);
                }
                if (allowedSups.Contains(supplierId))
                {
                    allowedProductIds.Add(bp.ProductId);
                }
            }
        }

        foreach (var st in branchStocks)
        {
            if (st.SupplierId.HasValue)
            {
                TrackProductSupplier(st.ProductId, st.SupplierId.Value);
                if (st.SupplierId.Value == supplierId)
                {
                    allowedProductIds.Add(st.ProductId);
                }
            }
        }

        var products = await _db.Products
            .AsNoTracking()
            .Include(p => p.Units)
            .Where(p => p.TenantId == tenantId && !p.IsDeleted && p.Status == ProductStatus.Active && allowedProductIds.Contains(p.Id))
            .ToListAsync(cancellationToken);

        var productsById = products.ToDictionary(p => p.Id);
        var unitOptionsByProduct = products.ToDictionary(
            p => p.Id,
            p => (IReadOnlyList<SupplierVisitUnitOptionDto>)BuildUnitOptions(
                p,
                primarySupplierProductByProduct.GetValueOrDefault(p.Id))
        );
        var availableByProduct = new Dictionary<Guid, decimal>();
        var maxReturnableByStockId = new Dictionary<Guid, decimal>();
        var todayVn = BusinessDateResolver.ToLocal(DateTime.UtcNow).Date;

        foreach (var st in branchStocks)
        {
            var pkgWeight = activePkgByStock.GetValueOrDefault(st.Id, 0m);
            var rawUncommitted = Math.Max(0m, st.QuantityOnHand - st.QuantityReserved - st.QuantityQuarantined - pkgWeight);
            maxReturnableByStockId[st.Id] = rawUncommitted;

            var isExpired = st.ExpiryDate.HasValue && st.ExpiryDate.Value.Date < todayVn;
            if (!isExpired)
            {
                availableByProduct[st.ProductId] = availableByProduct.GetValueOrDefault(st.ProductId, 0m) + rawUncommitted;
            }
        }

        var multiSupplierProducts = supplierSetsByProduct
            .Where(kv => kv.Value.Count > 1)
            .Select(kv => kv.Key)
            .ToHashSet();

        var supplierStocks = branchStocks
            .Where(s => productsById.ContainsKey(s.ProductId)
                        && (s.SupplierId == supplierId
                            || (!s.SupplierId.HasValue && !multiSupplierProducts.Contains(s.ProductId))))
            .ToList();

        return new ScopeCatalogData(
            productsById,
            productsById,
            agreedPriceByProduct,
            unitOptionsByProduct,
            availableByProduct,
            supplierStocks,
            maxReturnableByStockId,
            multiSupplierProducts);
    }

    private async Task<Dictionary<Guid, decimal>> LoadActivePackageWeightsAsync(
        string tenantId,
        List<Guid> stockIds,
        CancellationToken cancellationToken)
    {
        if (stockIds.Count == 0)
            return new Dictionary<Guid, decimal>();

        var rows = await _db.Packages
            .AsNoTracking()
            .Where(p => p.TenantId == tenantId
                        && stockIds.Contains(p.BranchStockId)
                        && !p.IsDeleted
                        && (p.Status == "AVAILABLE" || p.Status == "QUARANTINED"))
            .GroupBy(p => p.BranchStockId)
            .Select(g => new { StockId = g.Key, TotalWeight = g.Sum(x => x.NetWeight) })
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(x => x.StockId, x => x.TotalWeight);
    }

    private async Task<(string UserId, string FullName)> ResolveValidActorAsync(CancellationToken cancellationToken)
    {
        var candidateIds = new List<string>();
        if (!string.IsNullOrWhiteSpace(_tenantContext.CurrentRawUserId))
            candidateIds.Add(_tenantContext.CurrentRawUserId.Trim());
        if (_tenantContext.CurrentUserId != Guid.Empty)
            candidateIds.Add(_tenantContext.CurrentUserId.ToString());

        var role = (_tenantContext.CurrentRole ?? string.Empty).Trim().ToUpperInvariant();
        var isStaff = role is "EMPLOYEE" or "STAFF" or "CASHIER";
        candidateIds.AddRange(isStaff
            ? new[] { "usr_cashier", "user-cashier-001", "user-employee-001", "usr_store_owner", "user-owner-001" }
            : new[] { "usr_store_owner", "user-owner-001", "usr_cashier", "user-cashier-001" });

        foreach (var id in candidateIds.Distinct(StringComparer.Ordinal))
        {
            if (await _goodsReceiptRepository.UserExistsAsync(id, cancellationToken))
            {
                var fullName = await ResolveActorDisplayNameAsync(id, cancellationToken);
                return (id, fullName);
            }
        }

        var anyUser = await _db.Users.AsNoTracking()
            .Select(u => new { u.Id, u.FullName, u.UserName, u.Email })
            .FirstOrDefaultAsync(cancellationToken);
        if (anyUser != null && !string.IsNullOrWhiteSpace(anyUser.Id))
        {
            var display = !string.IsNullOrWhiteSpace(anyUser.FullName)
                ? anyUser.FullName.Trim()
                : (!string.IsNullOrWhiteSpace(anyUser.UserName) ? anyUser.UserName.Trim() : anyUser.Email ?? "Hệ thống");
            return (anyUser.Id, display);
        }

        throw new BusinessException("ACTOR_USER_MISSING", "Không xác định được tài khoản người dùng hợp lệ để ghi sổ.");
    }

    private async Task<string> ResolveActorDisplayNameAsync(string userId, CancellationToken cancellationToken)
    {
        var user = await _db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.FullName, u.UserName, u.Email })
            .FirstOrDefaultAsync(cancellationToken);

        if (user != null)
        {
            if (!string.IsNullOrWhiteSpace(user.FullName)) return user.FullName.Trim();
            if (!string.IsNullOrWhiteSpace(user.UserName)) return user.UserName.Trim();
            if (!string.IsNullOrWhiteSpace(user.Email)) return user.Email.Trim();
        }

        var ctxName = _tenantContext.CurrentUserName;
        if (!string.IsNullOrWhiteSpace(ctxName) && !Guid.TryParse(ctxName.Trim(), out _))
            return ctxName.Trim();

        return "Chủ cửa hàng";
    }

    private static string GenerateDistinctBatchCode(
        string prefix,
        string productCode,
        DateTime nowUtc,
        HashSet<string> usedCodes)
    {
        var cleanSku = Regex.Replace(productCode ?? "SKU", @"[^\w\-]+", "").ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(cleanSku))
            cleanSku = "SKU";
        var baseCode = $"{prefix}-{cleanSku}-{nowUtc.AddHours(7):yyyyMMdd}";
        var candidate = baseCode;
        var seq = 1;
        while (usedCodes.Contains(candidate))
        {
            seq++;
            candidate = $"{baseCode}-{seq}";
        }
        usedCodes.Add(candidate);
        return candidate;
    }

    private static List<SupplierVisitUnitOptionDto> BuildUnitOptions(Product product, SupplierProduct? supplierProduct)
    {
        var baseUnit = string.IsNullOrWhiteSpace(product.BaseUnit) ? "Cái" : product.BaseUnit.Trim();
        var options = new List<SupplierVisitUnitOptionDto>
        {
            new(baseUnit, 1m, true)
        };
        var extraByName = new Dictionary<string, SupplierVisitUnitOptionDto>(StringComparer.OrdinalIgnoreCase);

        if (product.Units != null)
        {
            foreach (var unit in product.Units.Where(u => !u.IsDeleted && !string.IsNullOrWhiteSpace(u.UnitName) && u.ConversionRate > 0m))
            {
                var name = unit.UnitName.Trim();
                if (string.Equals(name, baseUnit, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!extraByName.TryGetValue(name, out var existing) || unit.ConversionRate > existing.ConversionRate)
                {
                    extraByName[name] = new SupplierVisitUnitOptionDto(name, unit.ConversionRate, false);
                }
            }
        }

        var deliveryUnit = supplierProduct?.DeliveryUoM?.Trim();
        var deliveryRate = supplierProduct?.ConversionRate > 0 ? supplierProduct.ConversionRate : 1m;
        if (!string.IsNullOrWhiteSpace(deliveryUnit) &&
            !string.Equals(deliveryUnit, baseUnit, StringComparison.OrdinalIgnoreCase))
        {
            if (!extraByName.TryGetValue(deliveryUnit, out var existing))
            {
                extraByName[deliveryUnit] = new SupplierVisitUnitOptionDto(deliveryUnit, deliveryRate, false);
            }
            else if (deliveryRate > 1m && existing.ConversionRate <= 1m)
            {
                extraByName[deliveryUnit] = new SupplierVisitUnitOptionDto(deliveryUnit, deliveryRate, false);
            }
        }

        options.AddRange(extraByName.Values.OrderBy(u => u.ConversionRate).ThenBy(u => u.UnitName));
        return options;
    }

    private static string NormalizePaymentMethod(string? raw)
    {
        var upper = (raw ?? "AP").Trim().ToUpperInvariant();
        return upper switch
        {
            "CASH" => "CASH",
            "BANK" or "BANK_TRANSFER" or "TRANSFER" => "BANK",
            "AP" or "DEBT" or "CREDIT" => "AP",
            _ => throw new BusinessException("INVALID_PAYMENT_METHOD", $"Phương thức thanh toán '{raw}' không hợp lệ (CASH | BANK | AP).")
        };
    }

    private static decimal ReadDecimalCell(IXLCell cell)
    {
        if (cell.IsEmpty()) return 0m;
        if (cell.DataType == XLDataType.Number)
            return Convert.ToDecimal(cell.GetDouble(), CultureInfo.InvariantCulture);

        var text = cell.GetString().Trim().Replace("₫", "").Replace(" ", "");
        if (string.IsNullOrWhiteSpace(text)) return 0m;

        if (decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var inv))
            return inv;
        if (decimal.TryParse(text, NumberStyles.Any, new CultureInfo("vi-VN"), out var vn))
            return vn;
        return 0m;
    }

    private static DateTime? ReadDateCell(IXLCell cell, out bool invalid)
    {
        invalid = false;
        if (cell.IsEmpty()) return null;
        if (cell.DataType == XLDataType.DateTime)
        {
            var dt = cell.GetDateTime();
            return DateTime.SpecifyKind(dt.Date, DateTimeKind.Utc);
        }

        var raw = cell.GetString().Trim();
        if (string.IsNullOrWhiteSpace(raw)) return null;

        string[] formats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "yyyy/MM/dd"];
        if (DateTime.TryParseExact(raw, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            || DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
        {
            return DateTime.SpecifyKind(parsed.Date, DateTimeKind.Utc);
        }

        invalid = true;
        return null;
    }

    private static void StyleDataRow(IXLWorksheet ws, int row)
    {
        int[] inputCols = [9, 10, 11, 12, 13, 14, 15, 18];
        int[] formulaCols = [16, 17];

        for (var c = 1; c <= 18; c++)
        {
            var cell = ws.Cell(row, c);
            cell.Style.Font.FontName = "Aptos";
            cell.Style.Font.FontSize = 10;
            cell.Style.Font.FontColor = TextColor;
            cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            cell.Style.Fill.BackgroundColor = inputCols.Contains(c)
                ? InputBg
                : (formulaCols.Contains(c) ? FormulaBg : LockedBg);
            ApplyThinBorder(cell);
        }

        ws.Cell(row, 7).Style.NumberFormat.Format = "#,##0.###";
        ws.Cell(row, 8).Style.NumberFormat.Format = "#,##0";
        ws.Cell(row, 9).Style.NumberFormat.Format = "#,##0.###";
        ws.Cell(row, 10).Style.NumberFormat.Format = "#,##0";
        ws.Cell(row, 12).Style.NumberFormat.Format = "#,##0.###";
        ws.Cell(row, 13).Style.NumberFormat.Format = "#,##0.###";
        ws.Cell(row, 15).Style.NumberFormat.Format = "#,##0";
        ws.Cell(row, 16).Style.NumberFormat.Format = "#,##0";
        ws.Cell(row, 17).Style.NumberFormat.Format = "#,##0";
        ws.Row(row).Height = 24;
    }

    private static void ApplyThinBorder(IXLCell cell)
    {
        cell.Style.Border.TopBorder = XLBorderStyleValues.Thin;
        cell.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        cell.Style.Border.LeftBorder = XLBorderStyleValues.Thin;
        cell.Style.Border.RightBorder = XLBorderStyleValues.Thin;
        cell.Style.Border.TopBorderColor = BorderColor;
        cell.Style.Border.BottomBorderColor = BorderColor;
        cell.Style.Border.LeftBorderColor = BorderColor;
        cell.Style.Border.RightBorderColor = BorderColor;
    }

    private static string ComputeMetaSignature(string tenantId, Guid branchId, Guid supplierId)
    {
        var payload = $"{SignatureSecret}|{tenantId}|{branchId:D}|{supplierId:D}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(bytes)[..24];
    }

    private string RequireTenantId()
    {
        var tenantId = _tenantContext.CurrentTenantId;
        if (string.IsNullOrWhiteSpace(tenantId))
            throw new BusinessException("TENANT_REQUIRED", "Không xác định được gian hàng hiện tại.");
        return tenantId;
    }
}
