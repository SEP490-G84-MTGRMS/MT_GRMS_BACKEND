using Moq;
using MT_GRMS.Application.Tax;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Services.Tax;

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

        Assert.True(await _guard.IsPeriodFinalizedAsync(dateUtc));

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

        Assert.False(await _guard.IsPeriodFinalizedAsync(dateUtc));
        await _guard.ValidateTaxPeriodUnlockedAsync(dateUtc, "lập phiếu thu có tính thuế");
    }
}
