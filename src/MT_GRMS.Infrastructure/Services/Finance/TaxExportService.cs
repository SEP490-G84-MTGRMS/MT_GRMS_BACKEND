using ClosedXML.Excel;
using MT_GRMS.Application.Tax;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Infrastructure.Services;

/// <summary>
/// Service xuất Excel tối giản chuẩn nghiệp vụ 2026:
/// - Sheet 1: Tờ khai 01/TKN-CNKD (Nhóm 1) hoặc 01/CNKD (Nhóm 2).
/// - Sheet 2: Sổ chi tiết doanh thu S1a-HKD hoặc S2a-HKD (TT 152/2025/TT-BTC).
/// - Xuất bảng kê Hóa đơn điện tử chuẩn các cột SePay Sandbox mẫu 2.
/// </summary>
public sealed class TaxExportService : ITaxExportService
{
    private readonly IHouseholdTaxService _taxService;
    private readonly IEInvoiceService _eInvoiceService;

    public TaxExportService(IHouseholdTaxService taxService, IEInvoiceService eInvoiceService)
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

        if (!quarter.HasValue)
        {
            var refRow = rowIdx + 2;
            wsDec.Cell(refRow, 1).Value = "Đã thực nộp thuế (từ Sổ quỹ)";
            wsDec.Cell(refRow, 11).Value = summary.TotalTaxPaidFromCashbook;
            wsDec.Cell(refRow, 11).Style.NumberFormat.Format = "#,##0";

            wsDec.Cell(refRow + 1, 1).Value = "Ước tính còn phải nộp";
            wsDec.Cell(refRow + 1, 11).Value = summary.EstimatedRemainingTax;
            wsDec.Cell(refRow + 1, 11).Style.NumberFormat.Format = "#,##0";
            wsDec.Range(refRow, 1, refRow + 1, 11).Style.Font.Bold = true;
        }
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

    public async Task<byte[]> ExportEInvoicesExcelAsync(
        ExportEInvoicesRequest request,
        CancellationToken cancellationToken = default)
    {
        // Dùng chung luồng kiểm duyệt Hard-Block và tải toàn bộ bản ghi không giới hạn 200 dòng
        var items = await _eInvoiceService.GetValidatedListForExportAsync(request, cancellationToken);

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("BangKe_HDDT_SePay");
        ws.Cell(1, 1).Value = "BẢNG KÊ HÓA ĐƠN ĐIỆN TỬ BÁN HÀNG (MẪU 2 — CHUẨN SEPAY SANDBOX)";
        ws.Cell(1, 1).Style.Font.Bold = true;

        string[] headers = ["Mã tham chiếu", "Ký hiệu", "Số hóa đơn", "Ngày hóa đơn", "Tính chất", "Loại điều chỉnh", "Hóa đơn gốc", "Tổng tiền", "Hình thức TT", "Loại khách", "Tên khách / Đơn vị", "MST bên mua", "CCCD bên mua", "Địa chỉ", "Trạng thái nộp", "Lý do điều chỉnh"];
        for (var i = 0; i < headers.Length; i++)
        {
            var cell = ws.Cell(3, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromArgb(235, 241, 250);
        }

        var row = 4;
        foreach (var inv in items)
        {
            ws.Cell(row, 1).Value = inv.ReferenceCode;
            ws.Cell(row, 2).Value = inv.InvoiceSymbol;
            ws.Cell(row, 3).Value = inv.InvoiceNumber ?? string.Empty;
            ws.Cell(row, 4).Value = inv.InvoiceDate.ToString("yyyy-MM-dd");
            ws.Cell(row, 5).Value = inv.Nature == EInvoiceNature.Original ? "Hóa đơn gốc" : "Hóa đơn điều chỉnh";
            ws.Cell(row, 6).Value = inv.AdjustmentType switch
            {
                EInvoiceAdjustmentType.Increase => "Điều chỉnh tăng",
                EInvoiceAdjustmentType.Decrease => "Điều chỉnh giảm",
                EInvoiceAdjustmentType.Info => "Điều chỉnh thông tin",
                _ => string.Empty
            };
            ws.Cell(row, 7).Value = inv.OriginalReferenceCode ?? string.Empty;
            ws.Cell(row, 8).Value = inv.Amount;
            ws.Cell(row, 8).Style.NumberFormat.Format = "#,##0";
            ws.Cell(row, 9).Value = MapPaymentMethodLabel(inv.PaymentMethod);
            ws.Cell(row, 10).Value = inv.BuyerType == EInvoiceBuyerType.Company ? "Doanh nghiệp" : "Cá nhân";
            ws.Cell(row, 11).Value = inv.BuyerLegalName ?? inv.BuyerName ?? string.Empty;
            ws.Cell(row, 12).Value = inv.BuyerTaxCode ?? string.Empty;
            ws.Cell(row, 13).Value = inv.BuyerNationalId ?? string.Empty;
            ws.Cell(row, 14).Value = inv.BuyerAddress ?? string.Empty;
            ws.Cell(row, 15).Value = inv.SubmissionStatus == EInvoiceSubmissionStatus.Submitted ? "Đã nộp" : "Chưa nộp";
            ws.Cell(row, 16).Value = inv.AdjustmentReason ?? string.Empty;
            row++;
        }

        ws.Columns().AdjustToContents();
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

    private static string MapPaymentMethodLabel(string? paymentMethod) => paymentMethod?.Trim().ToUpperInvariant() switch
    {
        "TM" => "Tiền mặt",
        "CK" => "Chuyển khoản",
        "TM/CK" => "Tiền mặt / Chuyển khoản",
        "KHAC" => "Khác",
        _ => paymentMethod ?? string.Empty
    };

    private static string MapEInvoiceStatusLabel(EInvoiceSubmissionStatus? status) => status switch
    {
        EInvoiceSubmissionStatus.Submitted => "Đã nộp",
        EInvoiceSubmissionStatus.Unsubmitted => "Chưa nộp",
        _ => "Chưa lập hóa đơn"
    };
}
