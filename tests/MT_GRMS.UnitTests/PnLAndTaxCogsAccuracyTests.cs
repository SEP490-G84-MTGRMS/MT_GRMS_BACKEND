using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.PosOrders.Dtos;
using MT_GRMS.Application.Tax;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using Xunit;

namespace MT_GRMS.UnitTests;

public class PnLAndTaxCogsAccuracyTests
{
    private sealed class OwnerTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-cogs-audit";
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

    private static AppDbContext CreateDb(OwnerTenantContext tenant)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"MT_GRMS_CogsAudit_{Guid.NewGuid()}")
            .Options;
        return new AppDbContext(options, tenant);
    }

    [Fact]
    public async Task FallbackProductCostPrice_ShouldMultiplyByConversionRate_AcrossDashboardCogsAndTopProducts()
    {
        var tenant = new OwnerTenantContext();
        await using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var now = new DateTime(2026, 2, 15, 5, 0, 0, DateTimeKind.Utc);
        var fromUtc = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        var toUtc = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);

        db.Branches.Add(new Branch { Id = branchId, TenantId = tenant.CurrentTenantId, BranchCode = "CN1", Name = "CN1", IsActive = true });
        db.Products.Add(new Product
        {
            Id = productId,
            TenantId = tenant.CurrentTenantId,
            ProductCode = "SP-CASE",
            Name = "Nước ngọt lon",
            BaseUnit = "Lon",
            CostPrice = 10_000m
        });

        // Đơn cũ thiếu CostPriceAtSale (0), bán 2 Thùng (ConversionRate = 24) -> COGS = 2 * (10,000 * 24) = 480,000
        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "HD-CASE-01",
            OrderDate = now,
            TotalAmount = 560_000m,
            FinalAmount = 560_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            CreatedAt = now,
            Details = new List<OrderDetail>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    ProductId = productId,
                    Qty = 2m,
                    UnitPrice = 280_000m,
                    ActualPrice = 280_000m,
                    CostPriceAtSale = 0m,
                    UnitName = "Thùng",
                    ConversionRate = 24m
                }
            }
        });
        await db.SaveChangesAsync();

        var repo = new StoreOwnerDashboardRepository(db);
        var activeSet = new HashSet<Guid> { branchId };

        var cogs = await repo.GetCogsSummaryAsync(branchId, activeSet, fromUtc, toUtc);
        var topProducts = await repo.GetTopSellingProductsAsync(branchId, activeSet, fromUtc, toUtc, 5);

        Assert.Equal(480_000m, cogs.Cogs);
        Assert.Equal(560_000m, Assert.Single(topProducts).Revenue);
    }

    [Fact]
    public async Task TopProducts_ShouldNotDoubleSubtractDiscount_WhenActualPriceIsPopulated()
    {
        var tenant = new OwnerTenantContext();
        await using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var now = new DateTime(2026, 10, 15, 5, 0, 0, DateTimeKind.Utc);

        db.Branches.Add(new Branch { Id = branchId, TenantId = tenant.CurrentTenantId, BranchCode = "CN1", Name = "CN1", IsActive = true });
        db.Products.Add(new Product
        {
            Id = productId,
            TenantId = tenant.CurrentTenantId,
            ProductCode = "SP-PROMO",
            Name = "Sữa khuyến mãi",
            CostPrice = 60_000m
        });

        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "HD-PROMO-01",
            OrderDate = now,
            TotalAmount = 200_000m,
            DiscountAmount = 40_000m,
            FinalAmount = 160_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            CreatedAt = now,
            Details = new List<OrderDetail>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    ProductId = productId,
                    Qty = 2m,
                    UnitPrice = 100_000m,
                    DiscountAmount = 40_000m,
                    ActualPrice = 80_000m,
                    CostPriceAtSale = 60_000m
                }
            }
        });
        await db.SaveChangesAsync();

        var repo = new StoreOwnerDashboardRepository(db);
        var activeSet = new HashSet<Guid> { branchId };
        var top = Assert.Single(await repo.GetTopSellingProductsAsync(branchId, activeSet, now.AddDays(-1), now.AddDays(1), 5));
        var cogs = await repo.GetCogsSummaryAsync(branchId, activeSet, now.AddDays(-1), now.AddDays(1));

        Assert.Equal(160_000m, top.Revenue);
        Assert.Equal(2m, top.QuantitySold);
        Assert.Equal(120_000m, cogs.Cogs);
    }

    [Fact]
    public async Task MethodB_ExplicitLineReturns_ShouldDeductExactLotCogs_AndPreventDtDoubleCount()
    {
        var tenant = new OwnerTenantContext();
        await using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var milkId = Guid.NewGuid();
        var accessoryId = Guid.NewGuid();
        var now = new DateTime(2026, 10, 15, 5, 0, 0, DateTimeKind.Utc);
        var fromUtc = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        var toUtc = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);

        db.Branches.Add(new Branch { Id = branchId, TenantId = tenant.CurrentTenantId, BranchCode = "CN1", Name = "CN1", IsActive = true });
        db.Products.AddRange(
            new Product { Id = milkId, TenantId = tenant.CurrentTenantId, ProductCode = "SP-MILK", Name = "Sữa", CostPrice = 90_000m },
            new Product { Id = accessoryId, TenantId = tenant.CurrentTenantId, ProductCode = "SP-ACC", Name = "Phụ kiện", CostPrice = 40_000m });

        var milkAllocs = JsonSerializer.Serialize(new List<OrderStockAllocationDto>
        {
            new(Guid.NewGuid(), "LOT-M1", QuantityBase: 2m, ReturnedBase: 1m, CostPerBase: 90_000m)
        });
        var accAllocs = JsonSerializer.Serialize(new List<OrderStockAllocationDto>
        {
            new(Guid.NewGuid(), "LOT-A1", QuantityBase: 2m, ReturnedBase: 0m, CostPerBase: 40_000m)
        });

        var origOrder = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "ORD-B-01",
            OrderDate = now,
            TotalAmount = 400_000m,
            DiscountAmount = 0m,
            FinalAmount = 400_000m,
            ReturnedAmount = 100_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            CreatedAt = now,
            Details = new List<OrderDetail>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    ProductId = milkId,
                    Qty = 2m,
                    UnitPrice = 100_000m,
                    ActualPrice = 100_000m,
                    CostPriceAtSale = 90_000m,
                    StockAllocationsJson = milkAllocs
                },
                new()
                {
                    Id = Guid.NewGuid(),
                    ProductId = accessoryId,
                    Qty = 2m,
                    UnitPrice = 100_000m,
                    ActualPrice = 100_000m,
                    CostPriceAtSale = 40_000m,
                    StockAllocationsJson = accAllocs
                }
            }
        };

        var dtOrder = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "DT261015001",
            OrderDate = now.AddHours(1),
            TotalAmount = 0m,
            DiscountAmount = 0m,
            FinalAmount = 0m,
            ReturnedAmount = 100_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            Note = "Đổi/Trả từ đơn 'ORD-B-01'. Tiền hàng trả: 100,000 đ.",
            CreatedAt = now.AddHours(1)
        };
        db.Orders.AddRange(origOrder, dtOrder);
        await db.SaveChangesAsync();

        var repo = new StoreOwnerDashboardRepository(db);
        var activeSet = new HashSet<Guid> { branchId };
        var tz = HouseholdTaxService.GetVietnamTimeZone();

        var summary = await repo.GetOrderSummaryAsync(branchId, activeSet, fromUtc, toUtc);
        Assert.Equal(100_000m, summary.ReturnAmount);
        Assert.Equal(300_000m, summary.GrossSales - summary.DiscountAmount - summary.ReturnAmount);

        var cogs = await repo.GetCogsSummaryAsync(branchId, activeSet, fromUtc, toUtc);
        var trend = await repo.GetRevenueTrendAsync(branchId, activeSet, fromUtc, toUtc, hourly: false, tz);

        Assert.Equal(170_000m, cogs.Cogs);
        Assert.Equal(300_000m, trend.Sum(x => x.Revenue));
    }

    [Fact]
    public async Task LegacyDiscountedOrderFullReturn_ShouldReverse100PercentCogs()
    {
        var tenant = new OwnerTenantContext();
        await using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var prodId = Guid.NewGuid();
        var now = new DateTime(2026, 10, 15, 5, 0, 0, DateTimeKind.Utc);
        var fromUtc = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        var toUtc = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);

        db.Branches.Add(new Branch { Id = branchId, TenantId = tenant.CurrentTenantId, BranchCode = "CN1", Name = "CN1", IsActive = true });
        db.Products.Add(new Product { Id = prodId, TenantId = tenant.CurrentTenantId, ProductCode = "SP-1", Name = "SP 1", CostPrice = 60_000m });

        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "ORD-LEGACY-RET",
            OrderDate = now,
            TotalAmount = 1_000_000m,
            DiscountAmount = 200_000m,
            FinalAmount = 800_000m,
            ReturnedAmount = 800_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            CreatedAt = now,
            Details = new List<OrderDetail>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    ProductId = prodId,
                    Qty = 10m,
                    UnitPrice = 100_000m,
                    ActualPrice = 80_000m,
                    CostPriceAtSale = 60_000m
                }
            }
        });
        await db.SaveChangesAsync();

        var repo = new StoreOwnerDashboardRepository(db);
        var cogs = await repo.GetCogsSummaryAsync(branchId, new HashSet<Guid> { branchId }, fromUtc, toUtc);

        Assert.Equal(0m, cogs.Cogs);
    }

    [Fact]
    public async Task ExclusiveBoundary_DashboardOrdersAndCashbook_ShouldUseHalfOpenBounds()
    {
        var tenant = new OwnerTenantContext();
        await using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var prodId = Guid.NewGuid();
        var q1FromUtc = new DateTime(2025, 12, 31, 17, 0, 0, DateTimeKind.Utc);
        var q1ToUtc = new DateTime(2026, 3, 31, 17, 0, 0, DateTimeKind.Utc);

        db.Branches.Add(new Branch { Id = branchId, TenantId = tenant.CurrentTenantId, BranchCode = "CN1", Name = "CN1", IsActive = true });
        db.Products.Add(new Product { Id = prodId, TenantId = tenant.CurrentTenantId, ProductCode = "SP-BOX", Name = "Sữa", CostPrice = 25_000m });

        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "HD-Q1-01",
            OrderDate = new DateTime(2026, 2, 15, 5, 0, 0, DateTimeKind.Utc),
            TotalAmount = 600_000m,
            FinalAmount = 600_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            CreatedAt = new DateTime(2026, 2, 15, 5, 0, 0, DateTimeKind.Utc),
            Details = new List<OrderDetail>
            {
                new() { Id = Guid.NewGuid(), ProductId = prodId, Qty = 20m, UnitPrice = 30_000m, ActualPrice = 30_000m, CostPriceAtSale = 25_000m, ConversionRate = 1m }
            }
        });
        db.CashbookEntries.Add(new CashbookEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            AccountId = Guid.NewGuid(),
            EntryCode = "PC-Q2-BOUNDARY",
            EntryType = CashbookEntryType.Payment,
            SourceType = "MANUAL",
            CategoryCode = "OTHER_PAYMENT",
            CategoryName = "Tiền điện",
            Amount = 2_000_000m,
            BalanceAfter = 8_000_000m,
            IsTaxApplicable = true,
            OccurredAtUtc = q1ToUtc
        });
        await db.SaveChangesAsync();

        var repo = new StoreOwnerDashboardRepository(db);
        var activeSet = new HashSet<Guid> { branchId };
        var summary = await repo.GetOrderSummaryAsync(branchId, activeSet, q1FromUtc, q1ToUtc);
        var flows = await repo.GetCashbookPnlFlowsAsync(branchId, activeSet, q1FromUtc, q1ToUtc);

        Assert.Equal(600_000m, summary.GrossSales);
        Assert.Empty(flows.ExpenseBreakdown);
    }

    [Fact]
    public async Task BillableOrderFilter_IncludesPartiallyPaid_ExcludesPendingPickupAndTaxExcluded_AcrossDashboardAndTax()
    {
        var tenant = new OwnerTenantContext();
        await using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var txUtc = new DateTime(2026, 11, 15, 5, 0, 0, DateTimeKind.Utc);
        var fromUtc = new DateTime(2026, 10, 31, 17, 0, 0, DateTimeKind.Utc);
        var toUtc = new DateTime(2026, 11, 30, 17, 0, 0, DateTimeKind.Utc);

        db.Branches.Add(new Branch { Id = branchId, TenantId = tenant.CurrentTenantId, BranchCode = "CN1", Name = "CN1", IsActive = true });
        db.Orders.AddRange(
            new Order { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, OrderCode = "HD-PARTIAL", OrderDate = txUtc, TotalAmount = 1_000_000m, FinalAmount = 1_000_000m, PaymentStatus = "PARTIALLY_PAID", Status = "Completed" },
            new Order { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, OrderCode = "HD-PICKUP", OrderDate = txUtc, TotalAmount = 500_000m, FinalAmount = 500_000m, PaymentStatus = "PAID", Status = "PendingPickup" },
            new Order { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, OrderCode = "HD-EXCLUDED", OrderDate = txUtc, TotalAmount = 300_000m, FinalAmount = 300_000m, PaymentStatus = "PAID", Status = "Completed", TaxExcludeReason = "Xuất dùng nội bộ" });
        await db.SaveChangesAsync();

        var dashRepo = new StoreOwnerDashboardRepository(db);
        var taxRepo = new HouseholdTaxRepository(db, tenant);

        var dashSummary = await dashRepo.GetOrderSummaryAsync(branchId, new HashSet<Guid> { branchId }, fromUtc, toUtc);
        var taxSource = await taxRepo.GetAnnualTaxSourceDataAsync(2026);

        Assert.Equal(1, dashSummary.TotalOrders);
        Assert.Equal(1_000_000m, dashSummary.GrossSales);
        var taxOrder = Assert.Single(taxSource.Orders);
        Assert.Equal(1_000_000m, taxOrder.GrossAmount);
    }

    [Fact]
    public async Task ShrinkageLoss_IncludesApprovedStocktakeAndTransferDiscrepancy()
    {
        var tenant = new OwnerTenantContext();
        await using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var txUtc = new DateTime(2026, 11, 15, 5, 0, 0, DateTimeKind.Utc);
        var fromUtc = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var toUtc = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

        var stocktake = new Stocktake
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            Code = "KK-01",
            Status = "COMPLETED",
            StartedAt = txUtc,
            CompletedAt = txUtc,
            Lines = new List<StocktakeDetail>
            {
                new() { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, ProductId = Guid.NewGuid(), VarianceQty = -2m, UnitCost = 50_000m }
            }
        };
        var transfer = new Transfer
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            TransferCode = "DC-01",
            FromBranchId = Guid.NewGuid(),
            ToBranchId = branchId,
            Status = TransferStatus.Completed,
            CompletedAt = txUtc,
            Details = new List<TransferDetail>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenant.CurrentTenantId,
                    SourceBranchStockId = Guid.NewGuid(),
                    SentQuantity = 5m,
                    ReceivedQuantity = 3m,
                    UnitCost = 20_000m
                }
            }
        };
        db.Stocktakes.Add(stocktake);
        db.Transfers.Add(transfer);
        await db.SaveChangesAsync();

        var repo = new StoreOwnerDashboardRepository(db);
        var loss = await repo.GetShrinkageLossAsync(branchId, new HashSet<Guid> { branchId }, fromUtc, toUtc);

        Assert.Equal(140_000m, loss); // (2 * 50k) + (2 * 20k)
    }

    [Fact]
    public async Task ManualTaxableRevenueInDashboard_ReconcilesWithMinimalTaxRevenue()
    {
        var tenant = new OwnerTenantContext();
        await using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var prodId = Guid.NewGuid();

        var novFromUtc = new DateTime(2026, 10, 31, 17, 0, 0, DateTimeKind.Utc);
        var novToUtc = new DateTime(2026, 11, 30, 17, 0, 0, DateTimeKind.Utc);
        var txTimeUtc = new DateTime(2026, 11, 15, 5, 0, 0, DateTimeKind.Utc);

        db.Branches.Add(new Branch { Id = branchId, TenantId = tenant.CurrentTenantId, BranchCode = "CN1", Name = "CN1", IsActive = true });
        db.Products.Add(new Product { Id = prodId, TenantId = tenant.CurrentTenantId, ProductCode = "SP-NOV", Name = "Gạo", CostPrice = 80_000m });
        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "HD-NOV-01",
            OrderDate = txTimeUtc,
            TotalAmount = 500_000m,
            FinalAmount = 500_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            CreatedAt = txTimeUtc,
            Details = new List<OrderDetail>
            {
                new() { Id = Guid.NewGuid(), ProductId = prodId, Qty = 5m, UnitPrice = 100_000m, ActualPrice = 100_000m, CostPriceAtSale = 80_000m }
            }
        });
        var safeAcc = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            AccountType = FinanceAccountType.Safe,
            AccountName = "Két sắt",
            IsActive = true
        };
        db.FinanceAccounts.Add(safeAcc);
        db.CashbookEntries.Add(new CashbookEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            AccountId = safeAcc.Id,
            Account = safeAcc,
            EntryCode = "CB-MANUAL-01",
            EntryType = CashbookEntryType.Receipt,
            Amount = 2_500_000m,
            SourceType = "MANUAL",
            CategoryCode = "OFF_POS_SALE",
            IsTaxApplicable = true,
            Description = "Thu bán sỉ ngoài POS",
            OccurredAtUtc = txTimeUtc
        });
        await db.SaveChangesAsync();

        var dashRepo = new StoreOwnerDashboardRepository(db);
        var taxRepo = new HouseholdTaxRepository(db, tenant);
        var activeSet = new HashSet<Guid> { branchId };
        var tz = HouseholdTaxService.GetVietnamTimeZone();

        var orderSummary = await dashRepo.GetOrderSummaryAsync(branchId, activeSet, novFromUtc, novToUtc);
        var flows = await dashRepo.GetCashbookPnlFlowsAsync(branchId, activeSet, novFromUtc, novToUtc);
        var trend = await dashRepo.GetRevenueTrendAsync(branchId, activeSet, novFromUtc, novToUtc, hourly: false, tz);
        var taxSource = await taxRepo.GetAnnualTaxSourceDataAsync(2026);
        var taxNet = taxSource.Orders.Sum(o => o.GrossAmount - o.DiscountAmount - o.ReturnAmount)
                     + taxSource.CashbookReceipts.Sum(c => c.NetAmount);

        var dashGross = orderSummary.GrossSales + flows.OffPosSales;
        var dashNet = dashGross - orderSummary.DiscountAmount - orderSummary.ReturnAmount;

        Assert.Equal(3_000_000m, dashGross);
        Assert.Equal(3_000_000m, trend.Sum(x => x.Revenue));
        Assert.Equal(taxNet, dashNet);
    }
}
