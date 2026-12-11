using ClosedXML.Excel;
using MT_GRMS.Application.Tax;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Infrastructure.Services;

/// <summary>
/// Service xuất Excel tối giản chuẩn nghiệp vụ 2026:
/// - Sheet 1: Tờ khai 01/TKN-CNKD (Nhóm 1) hoặc 01/CNKD (Nhóm 2).
/// - Sheet 2: Sổ chi tiết doanh thu S1a-HKD hoặc S2a-HKD (TT 152/2025/TT-BTC).
/// </summary>
public sealed class TaxExportService : ITaxExportService
{
    private readonly IHouseholdTaxService _taxService;
    private readonly IEInvoiceService? _eInvoiceService;

    public TaxExportService(IHouseholdTaxService taxService)
        : this(taxService, null)
    {
    }

    public TaxExportService(IHouseholdTaxService taxService, IEInvoiceService? eInvoiceService)
    {
        _taxService = taxService;
        _eInvoiceService = eInvoiceService;
    }

    public async Task<byte[]> ExportTaxReportExcelAsync(
        int year,
        int? quarter = null,
        CancellationToken cancellationToken = default)
    {
        var profile = await _taxService.GetTaxProfileAsync(cancellationToken);
        var summary = await _taxService.GetTaxSummaryAsync(year, cancellationToken);

        // Lặp tải toàn bộ chứng từ theo từng lô 200 dòng để không bao giờ bị cắt mất dữ liệu khi vượt 1 trang
        var allBookRows = new List<TaxRevenueBookRowDto>();
        var currentPage = 1;
        int totalBookItems;
        do
        {
            var pageResult = await _taxService.GetRevenueBookPageAsync(
                new TaxRevenueBookQuery(Year: year, Quarter: quarter, Page: currentPage, PageSize: 200),
                cancellationToken);
            totalBookItems = pageResult.TotalItems;
            if (pageResult.Items.Count == 0) break;

            allBookRows.AddRange(pageResult.Items);
            currentPage++;
        }
        while (allBookRows.Count < totalBookItems);

        using var wb = new XLWorkbook();

        // 1. Sheet Tờ khai thuế (01/TKN-CNKD hoặc 01/CNKD)
        var wsDec = wb.Worksheets.Add($"ToKhai_{summary.DeclarationFormCode.Replace("/", "-")}");
        wsDec.Cell(1, 1).Value = $"TỜ KHAI THUẾ HỘ KINH DOANH — MẪU {summary.DeclarationFormCode}";
        wsDec.Cell(1, 1).Style.Font.Bold = true;
        wsDec.Cell(1, 1).Style.Font.FontSize = 14;
        wsDec.Cell(2, 1).Value = $"Hộ kinh doanh: {profile.TaxpayerName} | MST: {profile.TaxCode}";
        wsDec.Cell(3, 1).Value = $"Địa chỉ: {profile.BusinessLocation} | Cơ quan thuế: {profile.TaxAuthorityName}";
        wsDec.Cell(4, 1).Value = summary.HouseholdGroupLabel;

        string[] decHeaders = ["Kỳ", "Doanh thu POS ròng", "Thu ngoài POS", "Điều chỉnh HĐĐT", "Chịu GTGT 1%", "Không chịu GTGT", "Thuế GTGT (1%)", "Giảm trừ 1 tỷ (FIFO)", "Chịu TNCN (0,5%)", "Thuế TNCN (0,5%)", "Tổng thuế"];
        for (var i = 0; i < decHeaders.Length; i++)
        {
            var cell = wsDec.Cell(6, i + 1);
            cell.Value = decHeaders[i];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromArgb(235, 241, 250);
        }

        var selectedQuarters = quarter.HasValue
            ? summary.Quarters.Where(q => q.Quarter == quarter.Value).ToList()
            : summary.Quarters.ToList();

        var rowIdx = 7;
        foreach (var q in selectedQuarters)
        {
            wsDec.Cell(rowIdx, 1).Value = q.QuarterLabel;
            wsDec.Cell(rowIdx, 2).Value = q.PosNetRevenue;
            wsDec.Cell(rowIdx, 3).Value = q.OffPosTaxableRevenue;
            wsDec.Cell(rowIdx, 4).Value = q.AdjustmentNetDelta;
            wsDec.Cell(rowIdx, 5).Value = q.VatTaxableRevenue;
            wsDec.Cell(rowIdx, 6).Value = q.VatNonTaxableRevenue;
            wsDec.Cell(rowIdx, 7).Value = q.VatAmount;
            wsDec.Cell(rowIdx, 8).Value = q.PitExemptQuotaUsed;
            wsDec.Cell(rowIdx, 9).Value = q.PitTaxableRevenue;
            wsDec.Cell(rowIdx, 10).Value = q.PitAmount;
            wsDec.Cell(rowIdx, 11).Value = q.TotalTaxAmount;
            wsDec.Range(rowIdx, 2, rowIdx, 11).Style.NumberFormat.Format = "#,##0";
            rowIdx++;
        }

        // Dòng TỔNG CỘNG phản ánh đúng phạm vi kỳ được xuất (1 quý hoặc cả năm)
        wsDec.Cell(rowIdx, 1).Value = "TỔNG CỘNG";
        wsDec.Cell(rowIdx, 2).Value = selectedQuarters.Sum(x => x.PosNetRevenue);
        wsDec.Cell(rowIdx, 3).Value = selectedQuarters.Sum(x => x.OffPosTaxableRevenue);
        wsDec.Cell(rowIdx, 4).Value = selectedQuarters.Sum(x => x.AdjustmentNetDelta);
        wsDec.Cell(rowIdx, 5).Value = selectedQuarters.Sum(x => x.VatTaxableRevenue);
        wsDec.Cell(rowIdx, 6).Value = selectedQuarters.Sum(x => x.VatNonTaxableRevenue);
        wsDec.Cell(rowIdx, 7).Value = selectedQuarters.Sum(x => x.VatAmount);
        wsDec.Cell(rowIdx, 8).Value = selectedQuarters.Sum(x => x.PitExemptQuotaUsed);
        wsDec.Cell(rowIdx, 9).Value = selectedQuarters.Sum(x => x.PitTaxableRevenue);
        wsDec.Cell(rowIdx, 10).Value = selectedQuarters.Sum(x => x.PitAmount);
        wsDec.Cell(rowIdx, 11).Value = selectedQuarters.Sum(x => x.TotalTaxAmount);
        wsDec.Range(rowIdx, 1, rowIdx, 11).Style.Font.Bold = true;
        wsDec.Range(rowIdx, 2, rowIdx, 11).Style.NumberFormat.Format = "#,##0";
        wsDec.Columns().AdjustToContents();

        // 2. Sheet Sổ doanh thu (S1a-HKD hoặc S2a-HKD)
        var wsBook = wb.Worksheets.Add($"So_{summary.AccountingBookCode}");
        wsBook.Cell(1, 1).Value = $"SỔ DOANH THU BÁN HÀNG HÓA, DỊCH VỤ — MẪU {summary.AccountingBookCode} (TT 152/2025/TT-BTC)";
        wsBook.Cell(1, 1).Style.Font.Bold = true;
        wsBook.Cell(2, 1).Value = $"Kỳ dữ liệu: {(quarter.HasValue ? $"Quý {quarter}/{year}" : $"Cả năm {year}")}";

        string[] bookHeaders = ["Ngày chứng từ", "Số hiệu", "Diễn giải", "Chi nhánh", "Nguồn", "Doanh thu thuần", "Chịu GTGT 1%", "Không chịu GTGT", "Trạng thái HĐĐT"];
        for (var i = 0; i < bookHeaders.Length; i++)
        {
            var cell = wsBook.Cell(4, i + 1);
            cell.Value = bookHeaders[i];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromArgb(235, 241, 250);
        }

        var bRow = 5;
        foreach (var item in allBookRows)
        {
            wsBook.Cell(bRow, 1).Value = item.DocumentDate.ToString("dd/MM/yyyy");
            wsBook.Cell(bRow, 2).Value = item.DocumentCode;
            wsBook.Cell(bRow, 3).Value = item.Description;
            wsBook.Cell(bRow, 4).Value = item.BranchName ?? string.Empty;
            wsBook.Cell(bRow, 5).Value = MapSourceKindLabel(item.SourceKind);
            wsBook.Cell(bRow, 6).Value = item.NetAmount;
            wsBook.Cell(bRow, 7).Value = item.VatTaxableAmount;
            wsBook.Cell(bRow, 8).Value = item.VatNonTaxableAmount;
            wsBook.Cell(bRow, 9).Value = MapEInvoiceStatusLabel(item.EInvoiceStatus);
            wsBook.Range(bRow, 6, bRow, 8).Style.NumberFormat.Format = "#,##0";
            bRow++;
        }
        wsBook.Columns().AdjustToContents();

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static string MapSourceKindLabel(string sourceKind) => sourceKind switch
    {
        "POS_ORDER" => "Đơn bán hàng POS",
        "CASHBOOK_RECEIPT" => "Thu ngoài POS (Sổ quỹ)",
        "EINVOICE_ADJUSTMENT" => "Điều chỉnh hóa đơn điện tử",
        _ => sourceKind
    };

    private static string MapEInvoiceStatusLabel(EInvoiceSubmissionStatus? status) => status switch
    {
        EInvoiceSubmissionStatus.Submitted => "Đã nộp",
        EInvoiceSubmissionStatus.Unsubmitted => "Chưa nộp",
        _ => "Chưa lập hóa đơn"
    };

    public async Task<byte[]> ExportEInvoicesExcelAsync(
        ExportEInvoicesRequest request,
        CancellationToken cancellationToken = default)
    {
        if (_eInvoiceService is null)
            throw new InvalidOperationException("Dịch vụ Hóa đơn điện tử chưa được khởi tạo.");

        var profile = await _taxService.GetTaxProfileAsync(cancellationToken);
        var details = await _eInvoiceService.GetValidatedDetailsForExportAsync(request, cancellationToken);

        using var wb = new XLWorkbook();
        BuildOriginalEInvoicesSheet(wb, profile, details.Where(d => d.Invoice.Nature == EInvoiceNature.Original).ToList());
        BuildAdjustedEInvoicesSheet(wb, profile, details.Where(d => d.Invoice.Nature == EInvoiceNature.Adjusted).ToList());

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static void BuildOriginalEInvoicesSheet(
        XLWorkbook wb,
        TaxProfileResponse profile,
        IReadOnlyList<EInvoiceDetailDto> originals)
    {
        var ws = wb.Worksheets.Add("HoaDon_Goc");
        WriteEInvoiceSheetTitle(ws, "BẢNG KÊ HÓA ĐƠN ĐIỆN TỬ BÁN HÀNG (MẪU 2 — NĐ 70/2025)", profile);

        string[] headers =
        [
            "Mã tham chiếu", "Mẫu số", "Ký hiệu", "Số hóa đơn", "Ngày lập", "Chi nhánh", "HT thanh toán",
            "Loại người mua", "Tên người mua", "Tên đơn vị", "MST người mua", "CCCD (12 số)", "Địa chỉ", "Email", "SĐT",
            "STT dòng", "Tính chất dòng", "Mã hàng", "Tên hàng hóa / dịch vụ", "ĐVT", "Số lượng", "Đơn giá",
            "Thành tiền dòng", "Tổng tiền HĐ", "Trạng thái"
        ];
        WriteSheetHeaders(ws, row: 5, headers);

        var rowIdx = 6;
        foreach (var entry in originals)
        {
            var inv = entry.Invoice;
            var totalRounded = Math.Round(inv.Amount, 0, MidpointRounding.AwayFromZero);
            foreach (var it in entry.Items)
            {
                var lineRounded = Math.Round(it.LineTotal, 0, MidpointRounding.AwayFromZero);
                ws.Cell(rowIdx, 1).Value = inv.ReferenceCode;
                ws.Cell(rowIdx, 2).Value = "2";
                ws.Cell(rowIdx, 3).Value = inv.InvoiceSymbol;
                ws.Cell(rowIdx, 4).Value = inv.InvoiceNumber ?? string.Empty;
                ws.Cell(rowIdx, 5).Value = inv.InvoiceDate.ToString("dd/MM/yyyy");
                ws.Cell(rowIdx, 6).Value = inv.BranchName ?? string.Empty;
                ws.Cell(rowIdx, 7).Value = inv.PaymentMethod;
                ws.Cell(rowIdx, 8).Value = MapBuyerTypeLabel(inv.BuyerType);
                ws.Cell(rowIdx, 9).Value = inv.BuyerName ?? string.Empty;
                ws.Cell(rowIdx, 10).Value = inv.BuyerLegalName ?? string.Empty;
                ws.Cell(rowIdx, 11).Value = inv.BuyerTaxCode ?? string.Empty;
                ws.Cell(rowIdx, 12).Value = inv.BuyerNationalId ?? string.Empty;
                ws.Cell(rowIdx, 13).Value = inv.BuyerAddress ?? string.Empty;
                ws.Cell(rowIdx, 14).Value = inv.BuyerEmail ?? string.Empty;
                ws.Cell(rowIdx, 15).Value = inv.BuyerPhone ?? string.Empty;
                ws.Cell(rowIdx, 16).Value = it.LineNumber;
                ws.Cell(rowIdx, 17).Value = MapLineTypeLabel(it.LineType);
                ws.Cell(rowIdx, 18).Value = it.ItemCode;
                ws.Cell(rowIdx, 19).Value = it.ItemName;
                ws.Cell(rowIdx, 20).Value = it.UnitName;
                ws.Cell(rowIdx, 21).Value = it.Quantity;
                ws.Cell(rowIdx, 22).Value = it.UnitPrice;
                ws.Cell(rowIdx, 23).Value = lineRounded;
                ws.Cell(rowIdx, 24).Value = totalRounded;
                ws.Cell(rowIdx, 25).Value = MapEInvoiceStatusLabel(inv.SubmissionStatus);
                ws.Range(rowIdx, 22, rowIdx, 24).Style.NumberFormat.Format = "#,##0";
                rowIdx++;
            }
        }
        ws.Columns().AdjustToContents();
    }

    private static void BuildAdjustedEInvoicesSheet(
        XLWorkbook wb,
        TaxProfileResponse profile,
        IReadOnlyList<EInvoiceDetailDto> adjustments)
    {
        var ws = wb.Worksheets.Add("HoaDon_DieuChinh");
        WriteEInvoiceSheetTitle(ws, "BẢNG KÊ HÓA ĐƠN ĐIỆN TỬ ĐIỀU CHỈNH (MẪU 2 — NĐ 70/2025)", profile);

        string[] headers =
        [
            "Mã tham chiếu", "Mã HĐ gốc", "Loại điều chỉnh", "Lý do điều chỉnh", "Mẫu số", "Ký hiệu", "Số hóa đơn",
            "Ngày lập", "Chi nhánh", "HT thanh toán", "Loại người mua", "Tên người mua", "Tên đơn vị",
            "MST người mua", "CCCD (12 số)", "Địa chỉ", "Email", "SĐT",
            "STT dòng", "Tính chất dòng", "Mã hàng", "Tên hàng hóa / nội dung", "ĐVT", "Số lượng", "Đơn giá",
            "Thành tiền dòng", "Tổng tiền điều chỉnh", "Trạng thái"
        ];
        WriteSheetHeaders(ws, row: 5, headers);

        var rowIdx = 6;
        foreach (var entry in adjustments)
        {
            var inv = entry.Invoice;
            var sign = inv.AdjustmentType == EInvoiceAdjustmentType.Decrease ? -1m : 1m;
            var totalSigned = Math.Round(inv.Amount * sign, 0, MidpointRounding.AwayFromZero);
            foreach (var it in entry.Items)
            {
                var lineSigned = Math.Round(it.LineTotal * sign, 0, MidpointRounding.AwayFromZero);
                ws.Cell(rowIdx, 1).Value = inv.ReferenceCode;
                ws.Cell(rowIdx, 2).Value = inv.OriginalReferenceCode ?? string.Empty;
                ws.Cell(rowIdx, 3).Value = MapAdjustmentTypeLabel(inv.AdjustmentType);
                ws.Cell(rowIdx, 4).Value = inv.AdjustmentReason ?? string.Empty;
                ws.Cell(rowIdx, 5).Value = "2";
                ws.Cell(rowIdx, 6).Value = inv.InvoiceSymbol;
                ws.Cell(rowIdx, 7).Value = inv.InvoiceNumber ?? string.Empty;
                ws.Cell(rowIdx, 8).Value = inv.InvoiceDate.ToString("dd/MM/yyyy");
                ws.Cell(rowIdx, 9).Value = inv.BranchName ?? string.Empty;
                ws.Cell(rowIdx, 10).Value = inv.PaymentMethod;
                ws.Cell(rowIdx, 11).Value = MapBuyerTypeLabel(inv.BuyerType);
                ws.Cell(rowIdx, 12).Value = inv.BuyerName ?? string.Empty;
                ws.Cell(rowIdx, 13).Value = inv.BuyerLegalName ?? string.Empty;
                ws.Cell(rowIdx, 14).Value = inv.BuyerTaxCode ?? string.Empty;
                ws.Cell(rowIdx, 15).Value = inv.BuyerNationalId ?? string.Empty;
                ws.Cell(rowIdx, 16).Value = inv.BuyerAddress ?? string.Empty;
                ws.Cell(rowIdx, 17).Value = inv.BuyerEmail ?? string.Empty;
                ws.Cell(rowIdx, 18).Value = inv.BuyerPhone ?? string.Empty;
                ws.Cell(rowIdx, 19).Value = it.LineNumber;
                ws.Cell(rowIdx, 20).Value = MapLineTypeLabel(it.LineType);
                ws.Cell(rowIdx, 21).Value = it.ItemCode;
                ws.Cell(rowIdx, 22).Value = it.ItemName;
                ws.Cell(rowIdx, 23).Value = it.UnitName;
                ws.Cell(rowIdx, 24).Value = it.Quantity;
                ws.Cell(rowIdx, 25).Value = it.UnitPrice * sign;
                ws.Cell(rowIdx, 26).Value = lineSigned;
                ws.Cell(rowIdx, 27).Value = totalSigned;
                ws.Cell(rowIdx, 28).Value = MapEInvoiceStatusLabel(inv.SubmissionStatus);
                ws.Range(rowIdx, 25, rowIdx, 27).Style.NumberFormat.Format = "#,##0";
                rowIdx++;
            }
        }
        ws.Columns().AdjustToContents();
    }

    private static void WriteEInvoiceSheetTitle(IXLWorksheet ws, string title, TaxProfileResponse profile)
    {
        ws.Cell(1, 1).Value = title;
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 13;
        ws.Cell(2, 1).Value = $"Hộ kinh doanh: {profile.TaxpayerName} | MST: {profile.TaxCode} | Ký hiệu mặc định: {profile.DefaultInvoiceSymbol}";
        ws.Cell(3, 1).Value = $"Địa chỉ: {profile.BusinessLocation} | Cơ quan thuế: {profile.TaxAuthorityName}";
    }

    private static void WriteSheetHeaders(IXLWorksheet ws, int row, IReadOnlyList<string> headers)
    {
        for (var i = 0; i < headers.Count; i++)
        {
            var cell = ws.Cell(row, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromArgb(235, 241, 250);
        }
    }

    private static string MapBuyerTypeLabel(EInvoiceBuyerType buyerType) =>
        buyerType == EInvoiceBuyerType.Company ? "Tổ chức" : "Cá nhân";

    private static string MapAdjustmentTypeLabel(EInvoiceAdjustmentType? adjType) => adjType switch
    {
        EInvoiceAdjustmentType.Increase => "Điều chỉnh tăng",
        EInvoiceAdjustmentType.Decrease => "Điều chỉnh giảm",
        EInvoiceAdjustmentType.Info => "Điều chỉnh thông tin",
        _ => string.Empty
    };

    private static string MapLineTypeLabel(int lineType) => lineType switch
    {
        1 => "1 - Hàng hóa",
        2 => "2 - Khuyến mãi",
        3 => "3 - Chiết khấu",
        4 => "4 - Ghi chú",
        _ => lineType.ToString()
    };
}
