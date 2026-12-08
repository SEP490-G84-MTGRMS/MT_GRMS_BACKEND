using Moq;
using MT_GRMS.Application.Tax;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.UnitTests;

public class TaxPeriodLockGuardTests
{
    private readonly Mock<IHouseholdTaxRepository> _repoMock = new();
    private readonly TaxPeriodLockGuard _guard;

    public TaxPeriodLockGuardTests()
    {
        _guard = new TaxPeriodLockGuard(_repoMock.Object);
    }

    [Fact]
    public async Task ValidateTaxPeriodUnlockedAsync_WhenQuarterSubmitted_ThrowsTaxPeriodLocked()
    {
        // Ngày 15/02/2026 (giờ VN) thuộc Quý 1/2026
        var dateUtc = new DateTime(2026, 2, 15, 8, 0, 0, DateTimeKind.Utc);
        _repoMock.Setup(r => r.GetPeriodFilingsByYearAsync(2026, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new TaxPeriodFiling { Year = 2026, Quarter = 1, Status = TaxFilingStatus.Submitted }]);

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            _guard.ValidateTaxPeriodUnlockedAsync(dateUtc, "lập phiếu thu có tính thuế"));
        Assert.Equal("TAX_PERIOD_LOCKED", ex.ErrorCode);
        Assert.Contains("Quý 1/2026", ex.Message);
    }

    [Fact]
    public async Task ValidateTaxPeriodUnlockedAsync_WhenPeriodUnsubmitted_DoesNotThrow()
    {
        var dateUtc = new DateTime(2026, 5, 10, 8, 0, 0, DateTimeKind.Utc);
        _repoMock.Setup(r => r.GetPeriodFilingsByYearAsync(2026, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new TaxPeriodFiling { Year = 2026, Quarter = 1, Status = TaxFilingStatus.Submitted }]);

        await _guard.ValidateTaxPeriodUnlockedAsync(dateUtc, "lập phiếu thu có tính thuế");
    }

    [Fact]
    public async Task ValidateTaxPeriodUnlockedAsync_WhenGroup2HasStaleAnnualSubmittedAndQuarterUnsubmitted_DoesNotThrow()
    {
        var dateUtc = new DateTime(2026, 12, 7, 8, 0, 0, DateTimeKind.Utc);
        _repoMock.Setup(r => r.GetPeriodFilingsByYearAsync(2026, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new TaxPeriodFiling { Year = 2026, Quarter = 0, Status = TaxFilingStatus.Submitted }]);
        _repoMock.Setup(r => r.GetAnnualTaxSourceDataAsync(2026, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AnnualTaxSourceData(
                Orders:
                [
                    new TaxOrderRevenueRow(
                        Guid.NewGuid(), Guid.NewGuid(), "CN1", "Chi nhánh 1",
                        dateUtc, 1_500_000_000m, 0m, 0m, 1_500_000_000m, 0m)
                ],
                CashbookReceipts: [],
                Adjustments: [],
                Filings: [new TaxPeriodFiling { Year = 2026, Quarter = 0, Status = TaxFilingStatus.Submitted }]));

        await _guard.ValidateTaxPeriodUnlockedAsync(dateUtc, "loại trừ đơn hàng khỏi sổ thuế");
    }

    [Fact]
    public async Task ValidateTaxPeriodUnlockedAsync_WhenGroup1HasAnnualSubmitted_ThrowsTaxPeriodLocked()
    {
        var dateUtc = new DateTime(2026, 12, 7, 8, 0, 0, DateTimeKind.Utc);
        _repoMock.Setup(r => r.GetPeriodFilingsByYearAsync(2026, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new TaxPeriodFiling { Year = 2026, Quarter = 0, Status = TaxFilingStatus.Submitted }]);
        _repoMock.Setup(r => r.GetAnnualTaxSourceDataAsync(2026, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AnnualTaxSourceData(
                Orders:
                [
                    new TaxOrderRevenueRow(
                        Guid.NewGuid(), Guid.NewGuid(), "CN1", "Chi nhánh 1",
                        dateUtc, 300_000_000m, 0m, 0m, 300_000_000m, 0m)
                ],
                CashbookReceipts: [],
                Adjustments: [],
                Filings: [new TaxPeriodFiling { Year = 2026, Quarter = 0, Status = TaxFilingStatus.Submitted }]));

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            _guard.ValidateTaxPeriodUnlockedAsync(dateUtc, "loại trừ đơn hàng khỏi sổ thuế"));
        Assert.Equal("TAX_PERIOD_LOCKED", ex.ErrorCode);
        Assert.Contains("cả năm 2026", ex.Message);
    }
}
