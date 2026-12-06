using ClosedXML.Excel;
using Moq;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Tax;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Services;

namespace MT_GRMS.UnitTests;

public class TaxExportServiceTests
{
    private static TaxProfileResponse CreateProfile() => new(
        TaxpayerName: "Tạp hóa Lan Anh",
        TaxCode: "0312345678",
        BusinessLocation: "12 Nguyễn Trãi, Q1",
        PhoneNumber: "0901234567",
        TaxAuthorityName: "Chi cục Thuế Q1",
        TaxSignerName: "Nguyễn Lan Anh",
        DefaultInvoiceSymbol: "2C26MMT",
        TaxApprovedDate: new DateOnly(2026, 1, 1),
        IsProfileComplete: true,
        MissingFields: []);

    private static HouseholdTaxSummaryResponse CreateSummary() => new(
        Year: 2026,
        HouseholdGroup: HouseholdTaxGroup.Group2_RevenuePercent,
        HouseholdGroupLabel: "Nhóm 2: Doanh thu vượt 1 tỷ/năm",
        DeclarationFormCode: "01/CNKD",
        AccountingBookCode: "S2a-HKD",
        ExemptionThreshold: 1_000_000_000m,
        ConsolidatedAnnualRevenue: 1_400_000_000m,
        PosNetRevenue: 1_400_000_000m,
        OffPosTaxableRevenue: 0m,
        AdjustmentNetDelta: 0m,
        VatTaxableRevenue: 1_400_000_000m,
        VatNonTaxableRevenue: 0m,
        TotalVatAmount: 14_000_000m,
        PitExemptQuotaUsed: 1_000_000_000m,
        PitTaxableRevenue: 400_000_000m,
        TotalPitAmount: 2_000_000m,
        TotalTaxAmount: 16_000_000m,
        TotalTaxPaidFromCashbook: 5_000_000m,
        EstimatedRemainingTax: 11_000_000m,
        AnnualFiling: new TaxPeriodFilingDto(2026, 0, "Cả năm 2026", TaxFilingStatus.Unsubmitted, null, new DateOnly(2027, 1, 31), false),
        Quarters:
        [
            new(2026, 1, "Quý 1/2026", 400_000_000m, 0m, 0m, 0, 400_000_000m, 400_000_000m, 0m, 4_000_000m, 400_000_000m, 0m, 0m, 4_000_000m, TaxFilingStatus.Unsubmitted, null, new DateOnly(2026, 4, 30), false),
            new(2026, 2, "Quý 2/2026", 1_000_000_000m, 0m, 0m, 0, 1_000_000_000m, 1_000_000_000m, 0m, 10_000_000m, 600_000_000m, 400_000_000m, 2_000_000m, 12_000_000m, TaxFilingStatus.Unsubmitted, null, new DateOnly(2026, 7, 31), false),
        ],
        BranchBreakdowns: []);

    [Fact]
    public async Task ExportTaxReportExcelAsync_ExportsAll250RowsAcrossPages_AndComputesSelectedQuarterTotal()
    {
        var taxSvcMock = new Mock<IHouseholdTaxService>();
        var eInvSvcMock = new Mock<IEInvoiceService>();

        taxSvcMock.Setup(s => s.GetTaxProfileAsync(It.IsAny<CancellationToken>())).ReturnsAsync(CreateProfile());
        taxSvcMock.Setup(s => s.GetTaxSummaryAsync(2026, It.IsAny<CancellationToken>())).ReturnsAsync(CreateSummary());

        var allRows = Enumerable.Range(1, 250).Select(i => new TaxRevenueBookRowDto(
            SourceKind: "POS_ORDER",
            SourceId: Guid.NewGuid(),
            DocumentCode: $"HD-{i:D4}",
            DocumentDate: new DateOnly(2026, 2, 1),
            Description: "Bán lẻ",
            BranchId: Guid.NewGuid(),
            BranchName: "CN1",
            GrossAmount: 100_000m,
            DiscountAmount: 0m,
            ReturnAmount: 0m,
            NetAmount: 100_000m,
            VatTaxableAmount: 100_000m,
            VatNonTaxableAmount: 0m,
            PaymentMethod: "TM",
            IsExcluded: false,
            ExcludeReason: null,
            EInvoiceId: null,
            EInvoiceReferenceCode: null,
            EInvoiceStatus: null)).ToList();

        taxSvcMock.Setup(s => s.GetRevenueBookPageAsync(It.Is<TaxRevenueBookQuery>(q => q.Page == 1), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedResult<TaxRevenueBookRowDto> { Items = allRows.Take(200).ToList(), Page = 1, PageSize = 200, TotalItems = 250 });
        taxSvcMock.Setup(s => s.GetRevenueBookPageAsync(It.Is<TaxRevenueBookQuery>(q => q.Page == 2), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedResult<TaxRevenueBookRowDto> { Items = allRows.Skip(200).ToList(), Page = 2, PageSize = 200, TotalItems = 250 });

        var exporter = new TaxExportService(taxSvcMock.Object, eInvSvcMock.Object);

        // 1. Xuất riêng Quý 1 -> TỔNG CỘNG phải là 400M (không được bị lấy 1.4 tỷ cả năm) + đủ 250 dòng sổ
        var q1Bytes = await exporter.ExportTaxReportExcelAsync(2026, quarter: 1);
        using var msQ1 = new MemoryStream(q1Bytes);
        using var wbQ1 = new XLWorkbook(msQ1);

        var wsDec = wbQ1.Worksheet("ToKhai_01-CNKD");
        Assert.Equal("TỔNG CỘNG", wsDec.Cell(8, 1).GetString());
        Assert.Equal(400_000_000m, wsDec.Cell(8, 2).GetValue<decimal>());
        Assert.Equal(4_000_000m, wsDec.Cell(8, 11).GetValue<decimal>());

        var wsBook = wbQ1.Worksheet("So_S2a-HKD");
        Assert.Equal("HD-0250", wsBook.Cell(254, 2).GetString());

        // 2. Xuất cả năm -> có thêm 2 dòng tham khảo Phương án 2A
        var fullYearBytes = await exporter.ExportTaxReportExcelAsync(2026);
        using var msYear = new MemoryStream(fullYearBytes);
        using var wbYear = new XLWorkbook(msYear);
        var wsYearDec = wbYear.Worksheet("ToKhai_01-CNKD");
        Assert.Equal("TỔNG CỘNG", wsYearDec.Cell(9, 1).GetString());
        Assert.Equal(1_400_000_000m, wsYearDec.Cell(9, 2).GetValue<decimal>());
        Assert.Equal("Đã thực nộp thuế (từ Sổ quỹ)", wsYearDec.Cell(11, 1).GetString());
        Assert.Equal(5_000_000m, wsYearDec.Cell(11, 11).GetValue<decimal>());
        Assert.Equal(11_000_000m, wsYearDec.Cell(12, 11).GetValue<decimal>());
    }

    [Fact]
    public async Task ExportEInvoicesExcelAsync_ExportsMoreThan200Rows_AndFormatsPaymentMethodInVietnamese()
    {
        var taxSvcMock = new Mock<IHouseholdTaxService>();
        var eInvSvcMock = new Mock<IEInvoiceService>();

        var rows = Enumerable.Range(1, 220).Select(i => new EInvoiceDto(
            Id: Guid.NewGuid(),
            BranchId: Guid.NewGuid(),
            BranchName: "CN1",
            OrderId: Guid.NewGuid(),
            OrderCode: $"ORD-{i:D4}",
            OriginalInvoiceId: null,
            OriginalReferenceCode: null,
            ReferenceCode: $"HD-2602-{i:D4}",
            InvoiceSymbol: "2C26MMT",
            InvoiceNumber: null,
            InvoiceDate: new DateOnly(2026, 2, 1),
            Nature: EInvoiceNature.Original,
            AdjustmentType: null,
            Amount: 100_000m,
            VatTaxable: true,
            PaymentMethod: i % 2 == 0 ? "CK" : "TM",
            BuyerType: EInvoiceBuyerType.Personal,
            BuyerName: "Khách lẻ",
            BuyerLegalName: null,
            BuyerTaxCode: null,
            BuyerNationalId: null,
            BuyerAddress: null,
            BuyerEmail: null,
            BuyerPhone: null,
            BuyerCode: null,
            AdjustmentReason: null,
            SubmissionStatus: EInvoiceSubmissionStatus.Unsubmitted,
            SubmittedAtUtc: null,
            CreatedAt: DateTime.UtcNow,
            IsValidForSePay: true,
            ValidationErrors: [])).ToList();

        eInvSvcMock.Setup(s => s.GetValidatedListForExportAsync(It.IsAny<ExportEInvoicesRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(rows);

        var exporter = new TaxExportService(taxSvcMock.Object, eInvSvcMock.Object);
        var bytes = await exporter.ExportEInvoicesExcelAsync(new ExportEInvoicesRequest(Year: 2026));

        using var ms = new MemoryStream(bytes);
        using var wb = new XLWorkbook(ms);
        var ws = wb.Worksheet("BangKe_HDDT_SePay");

        Assert.Equal("Tiền mặt", ws.Cell(4, 9).GetString());
        Assert.Equal("Chuyển khoản", ws.Cell(5, 9).GetString());
        Assert.Equal("HD-2602-0220", ws.Cell(223, 1).GetString());
    }
}
