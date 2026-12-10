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
            Status = StocktakeStatus.Completed,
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
    public async Task OffPosSales_AreExcludedFromDashboardPnlAndTrend_WhileIncludedInTaxRevenue()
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
        var netRev = await dashRepo.GetNetRevenueAsync(branchId, novFromUtc, novToUtc);
        var taxSource = await taxRepo.GetAnnualTaxSourceDataAsync(2026);
        var taxNet = taxSource.Orders.Sum(o => o.GrossAmount - o.DiscountAmount - o.ReturnAmount)
                     + taxSource.CashbookReceipts.Sum(c => c.NetAmount);

        var dashPosNet = orderSummary.GrossSales - orderSummary.DiscountAmount - orderSummary.ReturnAmount;

        Assert.Equal(500_000m, dashPosNet);
        Assert.Equal(500_000m, netRev);
        Assert.Equal(500_000m, trend.Sum(x => x.Revenue));
        Assert.Equal(2_500_000m, flows.OffPosSales);
        Assert.Equal(dashPosNet + flows.OffPosSales, taxNet);
    }

    [Fact]
    public async Task CrossDayPureReturn_ShouldKeepDay1Immutable_AndDeductExactLotCogsOnDay2_ReconcilingWith7Days()
    {
        var tenant = new OwnerTenantContext();
        await using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var milkId = Guid.NewGuid();

        var day1From = new DateTime(2026, 11, 10, 0, 0, 0, DateTimeKind.Utc);
        var day2From = new DateTime(2026, 11, 11, 0, 0, 0, DateTimeKind.Utc);
        var day3From = new DateTime(2026, 11, 12, 0, 0, 0, DateTimeKind.Utc);

        db.Branches.Add(new Branch { Id = branchId, TenantId = tenant.CurrentTenantId, BranchCode = "CN1", Name = "CN1", IsActive = true });
        db.Products.Add(new Product { Id = milkId, TenantId = tenant.CurrentTenantId, ProductCode = "SP-MILK", Name = "Thùng sữa", CostPrice = 70_000m });

        var milkAllocs = JsonSerializer.Serialize(new List<OrderStockAllocationDto>
        {
            new(Guid.NewGuid(), "LOT-MILK-1", QuantityBase: 1m, ReturnedBase: 1m, CostPerBase: 70_000m)
        });

        // Day 1: POS sale HD-D1-01 (ReturnedAmount stays 0 per OrderService behavior; ReturnedBase mutated on Day 2)
        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "HD-D1-01",
            OrderDate = day1From.AddHours(3),
            TotalAmount = 100_000m,
            FinalAmount = 100_000m,
            ReturnedAmount = 0m,
            PaymentStatus = "PAID",
            Status = "Completed",
            CreatedAt = day1From.AddHours(3),
            Details = new List<OrderDetail>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    ProductId = milkId,
                    ProductName = "Thùng sữa",
                    Qty = 1m,
                    UnitPrice = 100_000m,
                    ActualPrice = 100_000m,
                    CostPriceAtSale = 70_000m,
                    StockAllocationsJson = milkAllocs
                }
            }
        });

        // Day 2: Pure return slip DT-D2-01 referencing HD-D1-01 (POS snapshots ReturnedCogs = 70k)
        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "DT261111001",
            OrderDate = day2From.AddHours(4),
            TotalAmount = 0m,
            FinalAmount = 0m,
            ReturnedAmount = 100_000m,
            ReturnedCogs = 70_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            Note = "Đổi/Trả từ đơn 'HD-D1-01'. Tiền hàng trả: 100,000 đ.",
            CreatedAt = day2From.AddHours(4)
        });
        await db.SaveChangesAsync();

        var repo = new StoreOwnerDashboardRepository(db);
        var activeSet = new HashSet<Guid> { branchId };

        var d1Summary = await repo.GetOrderSummaryAsync(branchId, activeSet, day1From, day2From);
        var d1Cogs = await repo.GetCogsSummaryAsync(branchId, activeSet, day1From, day2From);
        var d1Top = await repo.GetTopSellingProductsAsync(branchId, activeSet, day1From, day2From, 5);

        var d2Summary = await repo.GetOrderSummaryAsync(branchId, activeSet, day2From, day3From);
        var d2Cogs = await repo.GetCogsSummaryAsync(branchId, activeSet, day2From, day3From);

        var rangeSummary = await repo.GetOrderSummaryAsync(branchId, activeSet, day1From, day3From);
        var rangeCogs = await repo.GetCogsSummaryAsync(branchId, activeSet, day1From, day3From);
        var rangeTop = await repo.GetTopSellingProductsAsync(branchId, activeSet, day1From, day3From, 5);

        var d1NetRev = d1Summary.GrossSales - d1Summary.DiscountAmount - d1Summary.ReturnAmount;
        var d2NetRev = d2Summary.GrossSales - d2Summary.DiscountAmount - d2Summary.ReturnAmount;
        var rangeNetRev = rangeSummary.GrossSales - rangeSummary.DiscountAmount - rangeSummary.ReturnAmount;

        // Day 1 remains immutable (+100k rev, 70k COGS, +30k GP, still in Top Products)
        Assert.Equal(100_000m, d1NetRev);
        Assert.Equal(70_000m, d1Cogs.Cogs);
        Assert.Equal(30_000m, d1NetRev - d1Cogs.Cogs);
        var d1TopItem = Assert.Single(d1Top);
        Assert.Equal(1m, d1TopItem.QuantitySold);
        Assert.Equal(100_000m, d1TopItem.Revenue);

        // Day 2 records return on return date (-100k rev, -70k COGS reversal, -30k GP)
        Assert.Equal(-100_000m, d2NetRev);
        Assert.Equal(-70_000m, d2Cogs.Cogs);
        Assert.Equal(-30_000m, d2NetRev - d2Cogs.Cogs);

        // Multi-day period equals exact Day 1 + Day 2 (0 rev, 0 COGS, 0 GP, empty Top Products)
        Assert.Equal(d1NetRev + d2NetRev, rangeNetRev);
        Assert.Equal(d1Cogs.Cogs + d2Cogs.Cogs, rangeCogs.Cogs);
        Assert.Equal(0m, rangeNetRev);
        Assert.Equal(0m, rangeCogs.Cogs);
        Assert.Empty(rangeTop);
    }

    [Fact]
    public async Task CrossDayExchangeAndMultiDaySplitReturns_ShouldReconcileExactlyAcrossPeriods()
    {
        var tenant = new OwnerTenantContext();
        await using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var itemA = Guid.NewGuid();
        var itemB = Guid.NewGuid();
        var itemNew = Guid.NewGuid();

        var day1From = new DateTime(2026, 11, 10, 0, 0, 0, DateTimeKind.Utc);
        var day2From = new DateTime(2026, 11, 11, 0, 0, 0, DateTimeKind.Utc);
        var day3From = new DateTime(2026, 11, 12, 0, 0, 0, DateTimeKind.Utc);
        var day4From = new DateTime(2026, 11, 13, 0, 0, 0, DateTimeKind.Utc);

        db.Branches.Add(new Branch { Id = branchId, TenantId = tenant.CurrentTenantId, BranchCode = "CN1", Name = "CN1", IsActive = true });
        db.Products.AddRange(
            new Product { Id = itemA, TenantId = tenant.CurrentTenantId, ProductCode = "SP-A", Name = "Món A", CostPrice = 90_000m },
            new Product { Id = itemB, TenantId = tenant.CurrentTenantId, ProductCode = "SP-B", Name = "Món B", CostPrice = 40_000m },
            new Product { Id = itemNew, TenantId = tenant.CurrentTenantId, ProductCode = "SP-NEW", Name = "Món Đổi", CostPrice = 105_000m });

        var allocA = JsonSerializer.Serialize(new List<OrderStockAllocationDto> { new(Guid.NewGuid(), "LOT-A", 1m, 1m, 90_000m) });
        var allocB = JsonSerializer.Serialize(new List<OrderStockAllocationDto> { new(Guid.NewGuid(), "LOT-B", 1m, 1m, 40_000m) });

        // Day 1: Sold A (100k, cost 90k) + B (100k, cost 40k) => total COGS = 130k
        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "HD-SPLIT-01",
            OrderDate = day1From.AddHours(2),
            TotalAmount = 200_000m,
            FinalAmount = 200_000m,
            ReturnedAmount = 0m,
            PaymentStatus = "PAID",
            Status = "Completed",
            CreatedAt = day1From.AddHours(2),
            Details = new List<OrderDetail>
            {
                new() { Id = Guid.NewGuid(), ProductId = itemA, Qty = 1m, UnitPrice = 100_000m, ActualPrice = 100_000m, CostPriceAtSale = 90_000m, StockAllocationsJson = allocA },
                new() { Id = Guid.NewGuid(), ProductId = itemB, Qty = 1m, UnitPrice = 100_000m, ActualPrice = 100_000m, CostPriceAtSale = 40_000m, StockAllocationsJson = allocB }
            }
        });

        // Day 2: Return Item A (100k, ReturnedCogs = 90k) & exchange for new item 150k (cost 105k)
        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "DT261111002",
            OrderDate = day2From.AddHours(2),
            TotalAmount = 150_000m,
            FinalAmount = 50_000m,
            ReturnedAmount = 100_000m,
            ReturnedCogs = 90_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            Note = "Đổi/Trả từ đơn 'HD-SPLIT-01'. Tiền hàng trả: 100,000 đ.",
            CreatedAt = day2From.AddHours(2),
            Details = new List<OrderDetail>
            {
                new() { Id = Guid.NewGuid(), ProductId = itemNew, Qty = 1m, UnitPrice = 150_000m, ActualPrice = 150_000m, CostPriceAtSale = 105_000m }
            }
        });

        // Day 3: Return remaining Item B (100k, ReturnedCogs = 40k)
        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "DT261112003",
            OrderDate = day3From.AddHours(2),
            TotalAmount = 0m,
            FinalAmount = 0m,
            ReturnedAmount = 100_000m,
            ReturnedCogs = 40_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            Note = "Đổi/Trả từ đơn 'HD-SPLIT-01'. Tiền hàng trả: 100,000 đ.",
            CreatedAt = day3From.AddHours(2)
        });
        await db.SaveChangesAsync();

        var repo = new StoreOwnerDashboardRepository(db);
        var activeSet = new HashSet<Guid> { branchId };

        var d1Cogs = (await repo.GetCogsSummaryAsync(branchId, activeSet, day1From, day2From)).Cogs;
        var d2Cogs = (await repo.GetCogsSummaryAsync(branchId, activeSet, day2From, day3From)).Cogs;
        var d3Cogs = (await repo.GetCogsSummaryAsync(branchId, activeSet, day3From, day4From)).Cogs;
        var allCogs = (await repo.GetCogsSummaryAsync(branchId, activeSet, day1From, day4From)).Cogs;

        Assert.Equal(130_000m, d1Cogs);
        Assert.Equal(15_000m, d2Cogs);  // 105k new item - 90k exact Item A ReturnedCogs
        Assert.Equal(-40_000m, d3Cogs); // -40k exact Item B ReturnedCogs
        Assert.Equal(105_000m, allCogs);
        Assert.Equal(allCogs, d1Cogs + d2Cogs + d3Cogs);
    }

    [Fact]
    public async Task ShrinkageLoss_UsesDirectUnitCostWithoutCatalogFallback()
    {
        var tenant = new OwnerTenantContext();
        await using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var productWithCostId = Guid.NewGuid();
        var productZeroUnitCostId = Guid.NewGuid();
        var txUtc = new DateTime(2026, 11, 15, 5, 0, 0, DateTimeKind.Utc);
        var fromUtc = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var toUtc = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

        db.Products.Add(new Product
        {
            Id = productZeroUnitCostId,
            TenantId = tenant.CurrentTenantId,
            ProductCode = "SP-NO-FALLBACK",
            Name = "SP không fallback",
            CostPrice = 99_000m
        });

        db.Stocktakes.Add(new Stocktake
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            Code = "KK-DIRECT-01",
            Status = StocktakeStatus.Completed,
            ReasonType = StocktakeReasonType.Periodic,
            StartedAt = txUtc,
            CompletedAt = txUtc,
            Lines = new List<StocktakeDetail>
            {
                new() { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, ProductId = productWithCostId, VarianceQty = -3m, UnitCost = 40_000m },
                new() { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, ProductId = productZeroUnitCostId, VarianceQty = -2m, UnitCost = 0m }
            }
        });
        await db.SaveChangesAsync();

        var repo = new StoreOwnerDashboardRepository(db);
        var loss = await repo.GetShrinkageLossAsync(branchId, new HashSet<Guid> { branchId }, fromUtc, toUtc);

        Assert.Equal(120_000m, loss); // Only 3 * 40k; no fallback to Product.CostPrice (99k)
    }

    [Fact]
    public async Task ShrinkageLoss_SplitOrMergeLotInSameStocktake_NetsToZero_AndExcludesOffPosSaleStocktakes()
    {
        var tenant = new OwnerTenantContext();
        await using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var milkId = Guid.NewGuid();
        var snackId = Guid.NewGuid();
        var offPosProdId = Guid.NewGuid();
        var txUtc = new DateTime(2026, 11, 15, 5, 0, 0, DateTimeKind.Utc);
        var fromUtc = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var toUtc = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

        // 1. Periodic stocktake with pure lot split (-10 / +10 = 0 loss) + 1 real shortage (-10 / +9 = 25k loss)
        db.Stocktakes.Add(new Stocktake
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            Code = "KK-SPLIT-01",
            Status = StocktakeStatus.Completed,
            ReasonType = StocktakeReasonType.Periodic,
            StartedAt = txUtc,
            CompletedAt = txUtc,
            Lines = new List<StocktakeDetail>
            {
                new() { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, ProductId = milkId, VarianceQty = -10m, UnitCost = 25_000m },
                new() { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, ProductId = milkId, VarianceQty = 10m, UnitCost = 25_000m },
                new() { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, ProductId = snackId, VarianceQty = -10m, UnitCost = 25_000m },
                new() { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, ProductId = snackId, VarianceQty = 9m, UnitCost = 25_000m }
            }
        });

        // 2. OffPosSale stocktake must be excluded from Dashboard P&L shrinkage (tracked outside P&L)
        db.Stocktakes.Add(new Stocktake
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            Code = "KK-OFFPOS-01",
            Status = StocktakeStatus.Completed,
            ReasonType = StocktakeReasonType.OffPosSale,
            StartedAt = txUtc,
            CompletedAt = txUtc,
            Lines = new List<StocktakeDetail>
            {
                new() { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, ProductId = offPosProdId, VarianceQty = -5m, UnitCost = 80_000m }
            }
        });
        await db.SaveChangesAsync();

        var repo = new StoreOwnerDashboardRepository(db);
        var loss = await repo.GetShrinkageLossAsync(branchId, new HashSet<Guid> { branchId }, fromUtc, toUtc);

        Assert.Equal(25_000m, loss); // Milk split = 0, Snack net -1 = 25k, OffPosSale = excluded
    }

    [Fact]
    public async Task CrossDayReturn_KeepsDay1CogsAndProfitIntact_AndAppliesReturnedCogsOnDay2()
    {
        var tenant = new OwnerTenantContext();
        await using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var prodId = Guid.NewGuid();
        var stockId = Guid.NewGuid();
        var day1Start = new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);
        var day2Start = new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc);
        var day3Start = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);

        db.Branches.Add(new Branch { Id = branchId, TenantId = tenant.CurrentTenantId, BranchCode = "CN01", Name = "CN 1", IsActive = true });
        db.Products.Add(new Product { Id = prodId, TenantId = tenant.CurrentTenantId, BranchId = branchId, ProductCode = "SP01", Name = "Sữa tươi", CostPrice = 70_000m });

        // Ngày 1: bán 100k, vốn 70k (lãi +30k); sau đó Ngày 2 đã cập nhật ReturnedBase = 1 trên HD01 để chặn trả lặp
        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "HD01",
            Status = "Completed",
            PaymentStatus = "PAID",
            TotalAmount = 100_000m,
            DiscountAmount = 0m,
            FinalAmount = 100_000m,
            ReturnedAmount = 0m,
            ReturnedCogs = 0m,
            OrderDate = day1Start.AddHours(3),
            CreatedAt = day1Start.AddHours(3),
            Details = new List<OrderDetail>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    ProductId = prodId,
                    Qty = 1m,
                    UnitPrice = 100_000m,
                    ActualPrice = 100_000m,
                    CostPriceAtSale = 70_000m,
                    StockAllocationsJson = $"[{{\"BranchStockId\":\"{stockId}\",\"QuantityBase\":1,\"ReturnedBase\":1,\"CostPerBase\":70000}}]"
                }
            }
        });

        // Ngày 2: khách trả hàng 100k, ReturnedCogs = 70k được chốt ngay trên DT02
        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "DT02",
            Status = "Completed",
            PaymentStatus = "PAID",
            TotalAmount = 0m,
            DiscountAmount = 0m,
            FinalAmount = 0m,
            ReturnedAmount = 100_000m,
            ReturnedCogs = 70_000m,
            Note = "Đổi/Trả từ đơn 'HD01'.",
            OrderDate = day2Start.AddHours(3),
            CreatedAt = day2Start.AddHours(3),
            Details = new List<OrderDetail>()
        });
        await db.SaveChangesAsync();

        var repo = new StoreOwnerDashboardRepository(db);
        var activeSet = new HashSet<Guid> { branchId };

        // Xem riêng Ngày 1: Doanh thu 100k, Giá vốn 70k -> Lãi gộp +30k (không bị phồng ảo lên +100k)
        var d1Rev = await repo.GetOrderSummaryAsync(branchId, activeSet, day1Start, day2Start);
        var d1Cogs = await repo.GetCogsSummaryAsync(branchId, activeSet, day1Start, day2Start);
        Assert.Equal(100_000m, d1Rev.GrossSales - d1Rev.DiscountAmount - d1Rev.ReturnAmount);
        Assert.Equal(70_000m, d1Cogs.Cogs);
        Assert.Equal(30_000m, (d1Rev.GrossSales - d1Rev.DiscountAmount - d1Rev.ReturnAmount) - d1Cogs.Cogs);

        // Xem riêng Ngày 2: Doanh thu -100k, Giá vốn -70k -> Lãi gộp -30k (không bị âm nặng -100k)
        var d2Rev = await repo.GetOrderSummaryAsync(branchId, activeSet, day2Start, day3Start);
        var d2Cogs = await repo.GetCogsSummaryAsync(branchId, activeSet, day2Start, day3Start);
        Assert.Equal(-100_000m, d2Rev.GrossSales - d2Rev.DiscountAmount - d2Rev.ReturnAmount);
        Assert.Equal(-70_000m, d2Cogs.Cogs);
        Assert.Equal(-30_000m, (d2Rev.GrossSales - d2Rev.DiscountAmount - d2Rev.ReturnAmount) - d2Cogs.Cogs);

        // Xem gộp 2 ngày: Doanh thu 0, Giá vốn 0 -> Lãi gộp 0
        var bothRev = await repo.GetOrderSummaryAsync(branchId, activeSet, day1Start, day3Start);
        var bothCogs = await repo.GetCogsSummaryAsync(branchId, activeSet, day1Start, day3Start);
        Assert.Equal(0m, bothRev.GrossSales - bothRev.DiscountAmount - bothRev.ReturnAmount);
        Assert.Equal(0m, bothCogs.Cogs);
    }

    [Fact]
    public async Task ChainedReturnExchange_HD01_To_DT02_To_DT03_KeepsZeroNetRevenueTrendAndCogs()
    {
        var tenant = new OwnerTenantContext();
        await using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var prodAId = Guid.NewGuid();
        var prodBId = Guid.NewGuid();

        var day1Start = new DateTime(2026, 12, 7, 17, 0, 0, DateTimeKind.Utc);
        var day2Start = day1Start.AddDays(1);
        var day3Start = day1Start.AddDays(2);
        var day4Start = day1Start.AddDays(3);

        db.Branches.Add(new Branch { Id = branchId, TenantId = tenant.CurrentTenantId, BranchCode = "CN1", Name = "CN1", IsActive = true });
        db.Products.AddRange(
            new Product { Id = prodAId, TenantId = tenant.CurrentTenantId, ProductCode = "SPA", Name = "Sữa A", CostPrice = 70_000m },
            new Product { Id = prodBId, TenantId = tenant.CurrentTenantId, ProductCode = "SPB", Name = "Sữa B", CostPrice = 100_000m });

        // Ngày 1: bán Sữa A 100k (vốn 70k)
        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "HD01",
            Status = "Completed",
            PaymentStatus = "PAID",
            TotalAmount = 100_000m,
            FinalAmount = 100_000m,
            OrderDate = day1Start.AddHours(2),
            CreatedAt = day1Start.AddHours(2),
            Details = new List<OrderDetail>
            {
                new() { Id = Guid.NewGuid(), ProductId = prodAId, Qty = 1m, UnitPrice = 100_000m, ActualPrice = 100_000m, CostPriceAtSale = 70_000m }
            }
        });

        // Ngày 2: đổi Sữa A (100k / vốn 70k) sang Sữa B (150k / vốn 100k)
        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "DT02",
            Status = "Completed",
            PaymentStatus = "PAID",
            TotalAmount = 150_000m,
            FinalAmount = 50_000m,
            ReturnedAmount = 100_000m,
            ReturnedCogs = 70_000m,
            Note = "Đổi/Trả từ đơn 'HD01'.",
            OrderDate = day2Start.AddHours(2),
            CreatedAt = day2Start.AddHours(2),
            Details = new List<OrderDetail>
            {
                new() { Id = Guid.NewGuid(), ProductId = prodBId, Qty = 1m, UnitPrice = 150_000m, ActualPrice = 150_000m, CostPriceAtSale = 100_000m }
            }
        });

        // Ngày 3: trả lại Sữa B (150k / vốn 100k) từ chính phiếu DT02
        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "DT03",
            Status = "Completed",
            PaymentStatus = "PAID",
            TotalAmount = 0m,
            FinalAmount = 0m,
            ReturnedAmount = 150_000m,
            ReturnedCogs = 100_000m,
            Note = "Đổi/Trả từ đơn 'DT02'.",
            OrderDate = day3Start.AddHours(2),
            CreatedAt = day3Start.AddHours(2),
            Details = new List<OrderDetail>()
        });
        await db.SaveChangesAsync();

        var repo = new StoreOwnerDashboardRepository(db);
        var activeSet = new HashSet<Guid> { branchId };

        var summary = await repo.GetOrderSummaryAsync(branchId, activeSet, day1Start, day4Start);
        var cogs = await repo.GetCogsSummaryAsync(branchId, activeSet, day1Start, day4Start);
        var vnTz = TimeZoneInfo.CreateCustomTimeZone("VN", TimeSpan.FromHours(7), "VN", "VN");
        var trend = await repo.GetRevenueTrendAsync(branchId, activeSet, day1Start, day4Start, hourly: false, tz: vnTz);

        Assert.Equal(250_000m, summary.GrossSales);
        Assert.Equal(250_000m, summary.ReturnAmount);
        Assert.Equal(0m, summary.GrossSales - summary.DiscountAmount - summary.ReturnAmount);
        Assert.Equal(0m, cogs.Cogs);
        Assert.Equal(0m, trend.Sum(p => p.Revenue));
    }

    [Fact]
    public async Task DashboardCogs_PreservesHistoricalCostPriceAtSale_AndMarksLegacyCatalogFallbackAsEstimatedWithWarning()
    {
        var tenant = new OwnerTenantContext();
        await using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var prodId = Guid.NewGuid();
        var fromUtc = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        var toUtc = new DateTime(2026, 10, 31, 23, 59, 59, DateTimeKind.Utc);
        db.Branches.Add(new Branch { Id = branchId, TenantId = tenant.CurrentTenantId, BranchCode = "CN1", Name = "CN1", IsActive = true });

        // Sản phẩm ban đầu nhập giá 80k, sau đổi sang lô mới giá vốn 120k
        var product = new Product
        {
            Id = prodId,
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            ProductCode = "SP-HIST-COGS",
            Name = "Sữa lịch sử",
            BaseUnit = "Hộp",
            CostPrice = 120_000m,
            CreatedAt = fromUtc
        };
        db.Products.Add(product);

        // 1. Đơn có snapshot CostPriceAtSale = 80k -> phải giữ nguyên 80k (ACTUAL, không đổi theo giá mới 120k)
        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "HD-SNAP-01",
            Status = "Completed",
            PaymentStatus = "PAID",
            TotalAmount = 150_000m,
            FinalAmount = 150_000m,
            OrderDate = fromUtc.AddDays(1),
            CreatedAt = fromUtc.AddDays(1),
            Details = [new OrderDetail { Id = Guid.NewGuid(), ProductId = prodId, Qty = 1m, UnitPrice = 150_000m, ActualPrice = 150_000m, CostPriceAtSale = 80_000m }]
        });
        await db.SaveChangesAsync();

        var repo = new StoreOwnerDashboardRepository(db);
        var activeSet = new HashSet<Guid> { branchId };
        var snapshotCogs = await repo.GetCogsSummaryAsync(branchId, activeSet, fromUtc, toUtc);
        Assert.Equal(80_000m, snapshotCogs.Cogs);
        Assert.Equal("ACTUAL", snapshotCogs.CogsSource);
        Assert.Null(snapshotCogs.CogsWarningNotice);

        // 2. Thêm đơn dữ liệu cũ thiếu CostPriceAtSale (= 0) -> ước tính từ Product.CostPrice và trả ESTIMATED + cảnh báo rõ
        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "HD-LEGACY-02",
            Status = "Completed",
            PaymentStatus = "PAID",
            TotalAmount = 150_000m,
            FinalAmount = 150_000m,
            OrderDate = fromUtc.AddDays(2),
            CreatedAt = fromUtc.AddDays(2),
            Details = [new OrderDetail { Id = Guid.NewGuid(), ProductId = prodId, Qty = 1m, UnitPrice = 150_000m, ActualPrice = 150_000m, CostPriceAtSale = 0m }]
        });
        await db.SaveChangesAsync();

        var mixedCogs = await repo.GetCogsSummaryAsync(branchId, activeSet, fromUtc, toUtc);
        Assert.Equal(200_000m, mixedCogs.Cogs);
        Assert.Equal("ESTIMATED", mixedCogs.CogsSource);
        Assert.False(string.IsNullOrWhiteSpace(mixedCogs.CogsWarningNotice));
        Assert.Contains("ước tính", mixedCogs.CogsWarningNotice!, StringComparison.OrdinalIgnoreCase);
    }
}
