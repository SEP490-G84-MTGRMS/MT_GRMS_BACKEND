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

        var exporter = new TaxExportService(taxSvcMock.Object);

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

        // 2. Xuất cả năm -> TỔNG CỘNG phải là 1.4 tỷ (không còn 2 dòng Phương án 2A theo Q6-C)
        var fullYearBytes = await exporter.ExportTaxReportExcelAsync(2026);
        using var msYear = new MemoryStream(fullYearBytes);
        using var wbYear = new XLWorkbook(msYear);
        var wsYearDec = wbYear.Worksheet("ToKhai_01-CNKD");
        Assert.Equal("TỔNG CỘNG", wsYearDec.Cell(9, 1).GetString());
        Assert.Equal(1_400_000_000m, wsYearDec.Cell(9, 2).GetValue<decimal>());
        Assert.True(wsYearDec.Cell(11, 1).IsEmpty());
    }

    [Fact]
    public async Task ExportEInvoicesExcelAsync_WritesOriginalAndAdjustmentSheets_WithSignedDecreaseAmounts()
    {
        var taxSvcMock = new Mock<IHouseholdTaxService>();
        var eInvSvcMock = new Mock<IEInvoiceService>();
        taxSvcMock.Setup(s => s.GetTaxProfileAsync(It.IsAny<CancellationToken>())).ReturnsAsync(CreateProfile());

        var branchId = Guid.NewGuid();
        var origDto = new EInvoiceDto(
            Id: Guid.NewGuid(),
            BranchId: branchId,
            BranchName: "CN1",
            OrderId: Guid.NewGuid(),
            OrderCode: "HD-001",
            OriginalInvoiceId: null,
            OriginalReferenceCode: null,
            ReferenceCode: "HD-001",
            InvoiceSymbol: "2C26MMT",
            InvoiceNumber: "00000012",
            InvoiceDate: new DateOnly(2026, 5, 10),
            Nature: EInvoiceNature.Original,
            AdjustmentType: null,
            Amount: 64_000m,
            VatTaxable: true,
            PaymentMethod: "TM",
            BuyerType: EInvoiceBuyerType.Personal,
            BuyerName: "Nguyễn Văn A",
            BuyerLegalName: null,
            BuyerTaxCode: null,
            BuyerNationalId: "079123456789",
            BuyerAddress: "Q1, TP.HCM",
            BuyerEmail: "a@example.com",
            BuyerPhone: "0909123456",
            BuyerCode: null,
            AdjustmentReason: null,
            SubmissionStatus: EInvoiceSubmissionStatus.Submitted,
            SubmittedAtUtc: DateTime.UtcNow,
            CreatedAt: DateTime.UtcNow,
            IsValidForSePay: true,
            ValidationErrors: []);

        var adjDecDto = origDto with
        {
            Id = Guid.NewGuid(),
            OriginalInvoiceId = origDto.Id,
            OriginalReferenceCode = "HD-001",
            ReferenceCode = "HD-001-DC1",
            InvoiceNumber = null,
            Nature = EInvoiceNature.Adjusted,
            AdjustmentType = EInvoiceAdjustmentType.Decrease,
            Amount = 10_000m,
            AdjustmentReason = "Giảm giá hàng lỗi",
            SubmissionStatus = EInvoiceSubmissionStatus.Unsubmitted
        };

        eInvSvcMock.Setup(s => s.GetValidatedDetailsForExportAsync(It.IsAny<ExportEInvoicesRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new EInvoiceDetailDto(origDto,
                [
                    new EInvoiceItemDto(1, "SP-01", "Sữa tươi", "Hộp", 2m, 32_000m, 0m, 64_000m, 1),
                    new EInvoiceItemDto(2, "SP-KM", "Ống hút tặng", "Cái", 1m, 0m, 0m, 0m, 2)
                ]),
                new EInvoiceDetailDto(adjDecDto,
                [
                    new EInvoiceItemDto(1, "DC-01", "Giảm giá hàng lỗi", "Lần", 1m, 10_000m, 0m, 10_000m, 1)
                ])
            ]);

        var exporter = new TaxExportService(taxSvcMock.Object, eInvSvcMock.Object);
        var bytes = await exporter.ExportEInvoicesExcelAsync(new ExportEInvoicesRequest(Year: 2026));

        using var ms = new MemoryStream(bytes);
        using var wb = new XLWorkbook(ms);

        var wsOrig = wb.Worksheet("HoaDon_Goc");
        Assert.Equal("HD-001", wsOrig.Cell(6, 1).GetString());
        Assert.Equal("2C26MMT", wsOrig.Cell(6, 3).GetString());
        Assert.Equal("079123456789", wsOrig.Cell(6, 12).GetString());
        Assert.Equal("Sữa tươi", wsOrig.Cell(6, 19).GetString());
        Assert.Equal(64_000m, wsOrig.Cell(6, 23).GetValue<decimal>());
        Assert.Equal("2 - Khuyến mãi", wsOrig.Cell(7, 17).GetString());
        Assert.Equal(0m, wsOrig.Cell(7, 23).GetValue<decimal>());

        var wsAdj = wb.Worksheet("HoaDon_DieuChinh");
        Assert.Equal("HD-001-DC1", wsAdj.Cell(6, 1).GetString());
        Assert.Equal("HD-001", wsAdj.Cell(6, 2).GetString());
        Assert.Equal("Điều chỉnh giảm", wsAdj.Cell(6, 3).GetString());
        Assert.Equal(-10_000m, wsAdj.Cell(6, 26).GetValue<decimal>());
        Assert.Equal(-10_000m, wsAdj.Cell(6, 27).GetValue<decimal>());
    }
}
