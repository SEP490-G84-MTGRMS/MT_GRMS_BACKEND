using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Reports;
using MT_GRMS.Application.Reports.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using Xunit;

namespace MT_GRMS.UnitTests;

public class PnLReportServiceTests
{
    private sealed class OwnerTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-test";
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public Guid? CurrentBranchId { get; set; }
        public string CurrentRole { get; set; } = "STORE_OWNER";
        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }
        public void SetRole(string? role) => CurrentRole = role ?? string.Empty;
    }

    private class FakePnLReportRepository : IPnLReportRepository
    {
        public RevenueAggregation Revenue { get; set; } = new(100_000_000m, 5_000_000m, 2_000_000m, 320);
        public CogsAggregation Cogs { get; set; } = new(60_000_000m, "ACTUAL", 0m, null, 60_000_000m, 61_200_000m);
        public List<CategoryExpenseItem> Expenses { get; set; } = new()
        {
            new("Mặt bằng", 6_000_000m),
            new("Điện nước", 4_000_000m)
        };
        public decimal BadDebt { get; set; } = 1_000_000m;
        public List<TopProductPnLItem> TopProducts { get; set; } = new()
        {
            new(Guid.NewGuid(), "SP-001", "Sữa tươi Vinamilk 1L", 120m, 4_200_000m, 3_150_000m, 1_050_000m, 25.0m)
        };

        public Task<RevenueAggregation> GetRevenueAsync(Guid? branchId, DateTime fromDate, DateTime toDate, CancellationToken ct = default) =>
            Task.FromResult(Revenue);

        public Task<CogsAggregation> GetCogsAsync(Guid? branchId, DateTime fromDate, DateTime toDate, CancellationToken ct = default) =>
            Task.FromResult(Cogs);

        public Task<List<CategoryExpenseItem>> GetOperatingExpensesAsync(Guid? branchId, DateTime fromDate, DateTime toDate, CancellationToken ct = default) =>
            Task.FromResult(Expenses);

        public Task<decimal> GetBadDebtExpenseAsync(Guid? branchId, DateTime fromDate, DateTime toDate, CancellationToken ct = default) =>
            Task.FromResult(BadDebt);

        public Task<List<DailyPnLItem>> GetDailyTrendAsync(Guid? branchId, DateTime fromDate, DateTime toDate, CancellationToken ct = default)
        {
            var result = new List<DailyPnLItem>();
            var current = fromDate.Date;
            var end = toDate.Date;
            while (current <= end)
            {
                result.Add(new DailyPnLItem(
                    current,
                    93_000_000m,
                    60_000_000m,
                    10_000_000m
                ));
                current = current.AddDays(1);
            }
            return Task.FromResult(result);
        }

        public bool MissingBranch { get; set; }

        public Task<string?> GetBranchNameAsync(Guid branchId, CancellationToken ct = default) =>
            Task.FromResult<string?>(MissingBranch ? null : $"Chi nhánh {branchId.ToString()[..8]}");

        public Task<List<TopProductPnLItem>> GetTopProductsAsync(Guid? branchId, DateTime fromDate, DateTime toDate, int limit = 10, CancellationToken ct = default) =>
            Task.FromResult(TopProducts.Take(limit).ToList());
    }

    private readonly FakePnLReportRepository _fakeRepo = new();
    private readonly PnLReportService _service;

    public PnLReportServiceTests()
    {
        _service = new PnLReportService(_fakeRepo, new OwnerTenantContext());
    }

    [Fact]
    public async Task GetPnLSummaryAsync_StandardCase_ShouldCalculateCorrectMetrics()
    {
        // GIVEN
        var request = new PnLFilterRequest(null, new DateTime(2026, 10, 1), new DateTime(2026, 10, 31));

        // WHEN
        var response = await _service.GetPnLSummaryAsync(request);

        // THEN
        // NetRevenue = 100tr - 5tr - 2tr = 93tr
        Assert.Equal(93_000_000m, response.NetRevenue);
        // COGS = 60tr
        Assert.Equal(60_000_000m, response.Cogs);
        // GrossProfit = 93tr - 60tr = 33tr
        Assert.Equal(33_000_000m, response.GrossProfit);
        // GrossMargin % = (33tr / 93tr) * 100 = 35.48%
        Assert.Equal(35.48m, response.GrossMarginPercentage);

        // OPEX = 6tr + 4tr = 10tr
        Assert.Equal(10_000_000m, response.OperatingExpenses.TotalAmount);
        Assert.Equal(2, response.OperatingExpenses.Categories.Count);

        // NetProfit = 33tr - 10tr (OPEX) = 23tr
        Assert.Equal(23_000_000m, response.NetProfit);
        // NetMargin % = (23tr / 93tr) * 100 = 24.73%
        Assert.Equal(24.73m, response.NetMarginPercentage);

        Assert.Equal("Toàn chuỗi (Consolidated)", response.BranchName);
        Assert.Equal("ACTUAL", response.CogsSource);
        Assert.Equal(0m, response.CogsEstimatedPercentage);
        Assert.Null(response.CogsWarningNotice);

        // Kiểm tra TotalOrders, AOV, CogsComparison, TopProducts
        Assert.Equal(320, response.TotalOrders);
        Assert.Equal(290_625m, response.AverageOrderValue);
        Assert.NotNull(response.CogsComparison);
        Assert.Equal(60_000_000m, response.CogsComparison.WeightedAverageCogs);
        Assert.Equal(61_200_000m, response.CogsComparison.FefoSpecificCogs);
        Assert.Equal(1_200_000m, response.CogsComparison.CogsVariance);
        Assert.NotNull(response.TopProducts);
        Assert.Single(response.TopProducts);
    }

    [Fact]
    public async Task GetPnLSummaryAsync_WhenNetRevenueIsZero_ShouldReturnZeroMarginsWithoutDividingByZero()
    {
        // GIVEN: Không có đơn hàng bán ra
        _fakeRepo.Revenue = new RevenueAggregation(0, 0, 0, 0);
        _fakeRepo.Cogs = new CogsAggregation(0);
        _fakeRepo.Expenses = new List<CategoryExpenseItem> { new("Điện", 500_000m) };
        _fakeRepo.BadDebt = 0;

        var request = new PnLFilterRequest(null, new DateTime(2026, 10, 1), new DateTime(2026, 10, 31));

        // WHEN
        var response = await _service.GetPnLSummaryAsync(request);

        // THEN
        Assert.Equal(0, response.NetRevenue);
        Assert.Equal(0, response.GrossMarginPercentage);
        Assert.Equal(0, response.NetMarginPercentage);
        Assert.Equal(-500_000m, response.NetProfit); // Lỗ 500k chi phí điện
        Assert.Equal(0, response.TotalOrders);
        Assert.Equal(0m, response.AverageOrderValue);
    }

    [Fact]
    public async Task GetPnLSummaryAsync_WithSpecificBranch_ShouldIncludeBranchName()
    {
        var branchId = Guid.NewGuid();
        var request = new PnLFilterRequest(branchId, new DateTime(2026, 10, 1), new DateTime(2026, 10, 31));

        var response = await _service.GetPnLSummaryAsync(request);

        Assert.Equal(branchId, response.BranchId);
        Assert.Contains(branchId.ToString()[..8], response.BranchName);
    }

    [Fact]
    public async Task GetExpenseBreakdownAsync_ShouldReturnCategoryRatiosCorrectly()
    {
        var request = new PnLFilterRequest(null, new DateTime(2026, 10, 1), new DateTime(2026, 10, 31));

        var breakdown = await _service.GetExpenseBreakdownAsync(request);

        Assert.Equal(10_000_000m, breakdown.TotalAmount);
        var rent = breakdown.Categories.First(c => c.Category == "Mặt bằng");
        // (6tr / 93tr) * 100 = 6.45%
        Assert.Equal(6.45m, rent.PercentageOfRevenue);
    }

    [Fact]
    public async Task GetComparisonAsync_ShouldCalculateGrowthPercentages()
    {
        var request = new PnLFilterRequest(null, new DateTime(2026, 10, 1), new DateTime(2026, 10, 10));

        var comparison = await _service.GetComparisonAsync(request);

        Assert.NotNull(comparison.CurrentPeriod);
        Assert.NotNull(comparison.PreviousPeriod);
        Assert.Equal(0, comparison.RevenueGrowthPercentage); // Vì repo trả về hằng số giống nhau nên tăng trưởng = 0%
    }

    [Fact]
    public async Task GetTrendAsync_ShouldReturnDataPointsForDateRange()
    {
        var from = new DateTime(2026, 10, 1);
        var to = new DateTime(2026, 10, 3);
        var request = new PnLFilterRequest(null, from, to);

        var trend = await _service.GetTrendAsync(request);

        Assert.Equal(3, trend.Count); // 3 ngày: mùng 1, 2, 3
        Assert.Equal(from.Date, trend[0].Date);
        Assert.Equal(93_000_000m, trend[0].Revenue);
    }

    [Fact]
    public async Task GetTrendAsync_WhenBranchDoesNotExist_ThrowsNotFoundException()
    {
        _fakeRepo.MissingBranch = true;
        var request = new PnLFilterRequest(Guid.NewGuid(), new DateTime(2026, 10, 1), new DateTime(2026, 10, 3));

        await Assert.ThrowsAsync<MT_GRMS.Domain.Exceptions.NotFoundException>(() => _service.GetTrendAsync(request));
    }

    [Fact]
    public async Task GetPnLSummaryAsync_IncludesEstimatedTaxAmountAndShrinkageLoss()
    {
        var request = new PnLFilterRequest(null, new DateTime(2026, 10, 1), new DateTime(2026, 10, 31));
        var response = await _service.GetPnLSummaryAsync(request);

        Assert.Equal(0m, response.ShrinkageLoss);
        // 93,000,000 <= 1B VND exemption threshold (Decree 68/2026) -> 0 estimated tax
        Assert.Equal(0m, response.EstimatedTaxAmount);
    }

    [Fact]
    public async Task GetPnLSummaryAsync_WhenRevenueOver1BAndUnder10B_ShouldApplyVatTotalAndPitExcessWith30PctReduction()
    {
        _fakeRepo.Revenue = new RevenueAggregation(1_500_000_000m, 0m, 0m, 5000);
        var request = new PnLFilterRequest(null, new DateTime(2026, 1, 1), new DateTime(2026, 12, 31));

        var response = await _service.GetPnLSummaryAsync(request);

        // VAT = 1.5B * 1.0% = 15,000,000; PIT = (500M * 0.5%) * 70% (NĐ 398) = 1,750,000 -> Total = 16,750,000
        Assert.Equal(16_750_000m, response.EstimatedTaxAmount);
    }

    [Fact]
    public async Task GetPnLSummaryAsync_WhenRevenueOver10B_ShouldNotApplyPit30PctReduction()
    {
        _fakeRepo.Revenue = new RevenueAggregation(12_000_000_000m, 0m, 0m, 40000);
        var request = new PnLFilterRequest(null, new DateTime(2026, 1, 1), new DateTime(2026, 12, 31));

        var response = await _service.GetPnLSummaryAsync(request);

        // VAT = 12B * 1.0% = 120,000,000; PIT = (11B * 0.5%) = 55,000,000 (no 30% reduction > 10B) -> Total = 175,000,000
        Assert.Equal(175_000_000m, response.EstimatedTaxAmount);
    }

    [Theory]
    [InlineData("ADMIN")]
    [InlineData("STAFF")]
    [InlineData("MANAGER")]
    [InlineData("CASHIER")]
    [InlineData("StoreOwner")]
    public async Task GetPnLSummaryAsync_WhenRoleIsNotCanonicalOwner_ShouldReject(string role)
    {
        var service = new PnLReportService(_fakeRepo, new OwnerTenantContext { CurrentRole = role });
        var request = new PnLFilterRequest(null, new DateTime(2026, 10, 1), new DateTime(2026, 10, 2));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetPnLSummaryAsync(request));
    }

    [Fact]
    public async Task PnLReportRepository_WhenCostMissing_DoesNotEstimate70Pct_AndShrinkageIncludesTransferMissingLoss()
    {
        var tenant = new OwnerTenantContext { CurrentTenantId = "tenant-pnl-real-cost" };
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"PnLRealCost_{Guid.NewGuid()}")
            .Options;
        using var db = new AppDbContext(options, tenant);
        var branchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var now = new DateTime(2026, 11, 15, 5, 0, 0, DateTimeKind.Utc);

        db.Products.Add(new Product
        {
            Id = productId,
            TenantId = tenant.CurrentTenantId,
            ProductCode = "SP-NOCOST",
            Name = "Hàng chưa nhập giá gốc",
            CostPrice = null,
            SellingPrice = 100_000m
        });

        var order = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "HD-NOCOST-01",
            TotalAmount = 1_000_000m,
            FinalAmount = 1_000_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            CreatedAt = now
        };
        order.Details.Add(new OrderDetail
        {
            Id = Guid.NewGuid(),
            OrderId = order.Id,
            ProductId = productId,
            ProductName = "Hàng chưa nhập giá gốc",
            Qty = 10m,
            UnitPrice = 100_000m,
            ActualPrice = 100_000m,
            CostPriceAtSale = 0m
        });
        db.Orders.Add(order);

        // Completed inter-branch transfer with 100 sent, 90 good received, 5 damaged (quarantined), 5 missing in transit
        var transfer = new Transfer
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            TransferCode = "TRF-LOSS-01",
            FromBranchId = Guid.NewGuid(),
            ToBranchId = branchId,
            Status = TransferStatus.Completed,
            CompletionResult = TransferCompletionResult.ReceivedWithDiscrepancy,
            HasDiscrepancy = true,
            ReceivedAt = now,
            Details = new List<TransferDetail>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenant.CurrentTenantId,
                    ProductId = productId,
                    SentQuantity = 100m,
                    ReceivedQuantity = 90m,
                    DamagedQuantity = 5m,
                    UnitPrice = 10_000m
                }
            }
        };
        db.Transfers.Add(transfer);
        await db.SaveChangesAsync();

        var repo = new PnLReportRepository(db);
        var from = now.AddDays(-1);
        var to = now.AddDays(1);

        // 1. Missing cost -> 0 VND COGS (NO 70% estimation!) with clear warning
        var cogs = await repo.GetCogsAsync(branchId, from, to);
        Assert.Equal(0m, cogs.TotalCogs);
        Assert.Equal("MISSING_COST", cogs.Source);
        Assert.Equal(0m, cogs.EstimatedPercentage);
        Assert.Contains("không ước tính 70%", cogs.WarningNotice);

        var trend = await repo.GetDailyTrendAsync(branchId, from, to);
        Assert.Equal(0m, trend.Sum(x => x.Cogs));

        var topProducts = await repo.GetTopProductsAsync(branchId, from, to, 5);
        Assert.Equal(0m, Assert.Single(topProducts).Cogs);

        // 2. Shrinkage loss automatically includes 5 missing-in-transit units * 10,000 = 50,000 VND (without double-counting 5 damaged units)
        var shrinkage = await repo.GetShrinkageLossAsync(branchId, from, to);
        Assert.Equal(50_000m, shrinkage);
    }
}
