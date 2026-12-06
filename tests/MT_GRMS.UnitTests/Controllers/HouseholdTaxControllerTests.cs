using Microsoft.AspNetCore.Mvc;
using Moq;
using MT_GRMS.Api.Controllers;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Tax;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.UnitTests.Controllers;

public class HouseholdTaxControllerTests
{
    private readonly Mock<IHouseholdTaxService> _taxServiceMock = new();
    private readonly Mock<IEInvoiceService> _eInvServiceMock = new();
    private readonly Mock<ITaxExportService> _exportServiceMock = new();

    [Fact]
    public async Task GetSummary_ReturnsOkWithSummaryResponse()
    {
        var controller = new HouseholdTaxController(_taxServiceMock.Object, _exportServiceMock.Object);
        var expected = new HouseholdTaxSummaryResponse(
            2026, HouseholdTaxGroup.Group1_Exempt, "Nhóm 1", "01/TKN-CNKD", "S1a-HKD", 1_000_000_000m,
            500_000_000m, 500_000_000m, 0m, 0m, 500_000_000m, 0m, 0m, 500_000_000m, 0m, 0m, 0m, 0m, 0m,
            new TaxPeriodFilingDto(2026, 0, "Cả năm 2026", TaxFilingStatus.Unsubmitted, null, new DateOnly(2027, 2, 1), false),
            Array.Empty<QuarterlyTaxBreakdownDto>(),
            Array.Empty<BranchTaxBreakdownDto>());
        _taxServiceMock.Setup(s => s.GetTaxSummaryAsync(2026, It.IsAny<CancellationToken>())).ReturnsAsync(expected);

        var action = await controller.GetSummary(2026, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(action.Result);
        var api = Assert.IsType<ApiResponse<HouseholdTaxSummaryResponse>>(ok.Value);
        Assert.Equal("01/TKN-CNKD", api.Data!.DeclarationFormCode);
    }

    [Fact]
    public async Task EInvoiceExportExcel_ReturnsFileContentResult()
    {
        var controller = new EInvoiceController(_eInvServiceMock.Object, _exportServiceMock.Object);
        var bytes = new byte[] { 1, 2, 3 };
        _exportServiceMock.Setup(s => s.ExportEInvoicesExcelAsync(It.IsAny<ExportEInvoicesRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(bytes);

        var result = await controller.ExportExcel(new ExportEInvoicesRequest(Year: 2026), CancellationToken.None);
        var file = Assert.IsType<FileContentResult>(result);
        Assert.Equal(bytes, file.FileContents);
    }
}
