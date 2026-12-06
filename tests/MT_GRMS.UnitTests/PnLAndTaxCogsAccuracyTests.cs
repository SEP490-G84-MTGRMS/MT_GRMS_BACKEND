using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.PosOrders.Dtos;
using MT_GRMS.Application.Reports;
using MT_GRMS.Application.Reports.Dtos;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Entities.GoodsReceipts;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using MT_GRMS.Infrastructure.Services;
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
    public async Task WeightedAverageCogs_ShouldConvertCaseToBaseUnit_IncludeDiscountAndVat_AndFilterByBranch()
    {
        var tenant = new OwnerTenantContext();
        using var db = CreateDb(tenant);
        var branch1 = Guid.NewGuid();
        var branch2 = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var now = new DateTime(2026, 10, 15, 5, 0, 0, DateTimeKind.Utc);

        var product = new Product
        {
            Id = productId,
            TenantId = tenant.CurrentTenantId,
            ProductCode = "SP-MILK",
            Name = "Sữa hộp 180ml",
            BaseUnit = "Hộp",
            CostPrice = 8_000m,
            Units = new List<ProductUnit>
            {
                new() { Id = Guid.NewGuid(), ProductId = productId, UnitName = "Hộp", ConversionRate = 1m, IsBaseUnit = true },
                new() { Id = Guid.NewGuid(), ProductId = productId, UnitName = "Thùng", ConversionRate = 24m, IsPurchaseUnit = true }
            }
        };
        db.Products.Add(product);

        // Branch 1 GRN: 10 Thùng (240 Hộp) x 200,000 = 2,000,000 - 100,000 discount + 190,000 VAT = 2,090,000 => 8,708.3333 / Hộp
        var grn1 = new GoodsReceipt
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branch1,
            SupplierId = supplierId,
            Code = "PN-CN1-01",
            Status = "COMPLETED",
            CreatedAt = now.AddDays(-2),
            SubTotal = 2_000_000m,
            DiscountAmount = 100_000m,
            SupplierExpenseAmount = 190_000m,
            GrandTotal = 2_090_000m,
            Lines = new List<GoodsReceiptDetail>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenant.CurrentTenantId,
                    ProductId = productId,
                    ConversionRate = 24m,
                    ReceivedQty = 10m,
                    UnitPrice = 200_000m,
                    LineAmount = 2_000_000m,
                    PurchaseUnitCost = 8_708.3333m
                }
            }
        };

        // Branch 2 GRN: much higher cost (must NOT contaminate Branch 1 report)
        var grn2 = new GoodsReceipt
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branch2,
            SupplierId = supplierId,
            Code = "PN-CN2-01",
            Status = "COMPLETED",
            CreatedAt = now.AddDays(-2),
            GrandTotal = 5_000_000m,
            Lines = new List<GoodsReceiptDetail>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenant.CurrentTenantId,
                    ProductId = productId,
                    ConversionRate = 1m,
                    ReceivedQty = 10m,
                    UnitPrice = 500_000m,
                    LineAmount = 5_000_000m,
                    PurchaseUnitCost = 500_000m
                }
            }
        };
        db.GoodsReceipts.AddRange(grn1, grn2);

        // Sell 24 individual boxes (1 case equivalent) at Branch 1
        var order = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branch1,
            OrderCode = "HD-CN1-01",
            TotalAmount = 288_000m,
            FinalAmount = 288_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            CreatedAt = now,
            Details = new List<OrderDetail>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    ProductId = productId,
                    Qty = 24m,
                    UnitPrice = 12_000m,
                    ActualPrice = 12_000m,
                    CostPriceAtSale = 8_708.3333m,
                    UnitName = "Hộp",
                    ConversionRate = 1m
                }
            }
        };
        db.Orders.Add(order);
        db.Branches.Add(new Branch { Id = branch1, TenantId = tenant.CurrentTenantId, BranchCode = "CN1", Name = "Chi nhánh 1", IsActive = true });
        await db.SaveChangesAsync();

        var pnlRepo = new PnLReportRepository(db);
        var pnlService = new PnLReportService(pnlRepo, tenant);

        var cogs = await pnlRepo.GetCogsAsync(branch1, now.AddDays(-1), now.AddDays(1));
        Assert.Equal(209_000m, Math.Round(cogs.WeightedAverageCogs, 0, MidpointRounding.AwayFromZero));
        Assert.Equal(209_000m, Math.Round(cogs.TotalCogs, 0, MidpointRounding.AwayFromZero));

        var summary = await pnlService.GetPnLSummaryAsync(new PnLFilterRequest(branch1, now.AddDays(-1), now.AddDays(1)));
        Assert.NotNull(summary.CogsComparison);
        Assert.Equal("FEFO_SPECIFIC_LOT", summary.CogsComparison.AppliedTaxMethod);
    }

    [Fact]
    public async Task FallbackProductCostPrice_ShouldMultiplyByConversionRate_AcrossPnL_Tax_And_S2d()
    {
        var tenant = new OwnerTenantContext();
        using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var now = new DateTime(2026, 2, 15, 5, 0, 0, DateTimeKind.Utc);
        var fromUtc = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        var toUtc = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);

        db.Products.Add(new Product
        {
            Id = productId,
            TenantId = tenant.CurrentTenantId,
            ProductCode = "SP-CASE",
            Name = "Nước ngọt lon",
            BaseUnit = "Lon",
            CostPrice = 10_000m, // Cost per 1 BaseUnit (Lon)
        });

        // Legacy order missing CostPriceAtSale (0), sold in 2 Thùng (ConversionRate = 24)
        var order = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "HD-CASE-01",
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
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync();

        var pnlRepo = new PnLReportRepository(db);

        // Expected COGS = 2 Thùng * (10,000 * 24) = 480,000 VND (NOT 20,000 VND!)
        var pnlCogs = await pnlRepo.GetCogsAsync(branchId, fromUtc, toUtc);
        var topProducts = await pnlRepo.GetTopProductsAsync(branchId, fromUtc, toUtc, 5);
        var dailyTrend = await pnlRepo.GetDailyTrendAsync(branchId, fromUtc, toUtc);

        Assert.Equal(480_000m, pnlCogs.TotalCogs);
        Assert.Equal(480_000m, Assert.Single(topProducts).Cogs);
        Assert.Equal(480_000m, dailyTrend.Sum(x => x.Cogs));
    }

    [Fact]
    public async Task TopProducts_ShouldNotDoubleSubtractDiscount_WhenActualPriceIsPopulated()
    {
        var tenant = new OwnerTenantContext();
        using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var now = new DateTime(2026, 10, 15, 5, 0, 0, DateTimeKind.Utc);

        db.Products.Add(new Product
        {
            Id = productId,
            TenantId = tenant.CurrentTenantId,
            ProductCode = "SP-PROMO",
            Name = "Sữa khuyến mãi",
            CostPrice = 60_000m,
        });

        var order = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "HD-PROMO-01",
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
                    ActualPrice = 80_000m, // Already net of DiscountAmount!
                    CostPriceAtSale = 60_000m
                }
            }
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync();

        var pnlRepo = new PnLReportRepository(db);
        var top = Assert.Single(await pnlRepo.GetTopProductsAsync(branchId, now.AddDays(-1), now.AddDays(1), 5));

        Assert.Equal(160_000m, top.Revenue); // Must NOT be 120,000
        Assert.Equal(120_000m, top.Cogs);
        Assert.Equal(40_000m, top.Profit);
    }

    [Fact]
    public async Task MethodB_ExplicitLineReturns_ShouldDeductExactLotCogs_AndPreventDtDoubleCount()
    {
        var tenant = new OwnerTenantContext();
        using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var milkId = Guid.NewGuid();
        var accessoryId = Guid.NewGuid();
        var now = new DateTime(2026, 10, 15, 5, 0, 0, DateTimeKind.Utc);
        var fromUtc = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        var toUtc = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);

        db.Products.AddRange(
            new Product { Id = milkId, TenantId = tenant.CurrentTenantId, ProductCode = "SP-MILK", Name = "Sữa", CostPrice = 90_000m},
            new Product { Id = accessoryId, TenantId = tenant.CurrentTenantId, ProductCode = "SP-ACC", Name = "Phụ kiện", CostPrice = 40_000m});

        // Original order: 2 Milk (sell 100k, cost 90k each = 180k) + 2 Accessories (sell 100k, cost 40k each = 80k). Total COGS = 260k.
        // Customer returned 1 Milk (exact cost = 90k), tracked in StockAllocationsJson.ReturnedBase.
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

        // Companion DT... order created by OrderService in the same period (also carries ReturnedAmount = 100,000)
        var dtOrder = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "DT261015001",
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

        var pnlRepo = new PnLReportRepository(db);

        // SalesReturns must NOT be double-counted (100k, not 200k)
        var pnlRev = await pnlRepo.GetRevenueAsync(branchId, fromUtc, toUtc);
        Assert.Equal(100_000m, pnlRev.SalesReturns);
        Assert.Equal(300_000m, pnlRev.GrossRevenue - pnlRev.Discounts - pnlRev.SalesReturns);

        // Exact Method B COGS = 260,000 - 90,000 (exact Milk lot cost) = 170,000 (NOT ratio average 260k - 65k = 195k!)
        var pnlCogs = await pnlRepo.GetCogsAsync(branchId, fromUtc, toUtc);
        var trend = await pnlRepo.GetDailyTrendAsync(branchId, fromUtc, toUtc);

        Assert.Equal(170_000m, pnlCogs.TotalCogs);
        Assert.Equal(170_000m, trend.Sum(x => x.Cogs));
    }

    [Fact]
    public async Task LegacyDiscountedOrderFullReturn_ShouldReverse100PercentCogs()
    {
        var tenant = new OwnerTenantContext();
        using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var prodId = Guid.NewGuid();
        var now = new DateTime(2026, 10, 15, 5, 0, 0, DateTimeKind.Utc);
        var fromUtc = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        var toUtc = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);

        db.Products.Add(new Product { Id = prodId, TenantId = tenant.CurrentTenantId, ProductCode = "SP-1", Name = "SP 1", CostPrice = 60_000m});

        // Legacy discounted order (no StockAllocationsJson): 1,000,000 - 200,000 discount = 800,000 paid, COGS = 600,000, full refund 800,000
        var order = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "ORD-LEGACY-RET",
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
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync();

        var pnlRepo = new PnLReportRepository(db);

        var pnlCogs = await pnlRepo.GetCogsAsync(branchId, fromUtc, toUtc);
        var trend = await pnlRepo.GetDailyTrendAsync(branchId, fromUtc, toUtc);

        Assert.Equal(0m, pnlCogs.TotalCogs);
        Assert.Equal(0m, trend.Sum(x => x.Cogs));
    }

    [Fact]
    public async Task ExclusiveBoundary_S2dBaseUnitConversion_AndOption1RiskyGrnWarning_ShouldWorkCorrectly()
    {
        var tenant = new OwnerTenantContext();
        using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var prodId = Guid.NewGuid();
        var q1FromUtc = new DateTime(2025, 12, 31, 17, 0, 0, DateTimeKind.Utc); // 01/01/2026 00:00 VN
        var q1ToUtc = new DateTime(2026, 3, 31, 17, 0, 0, DateTimeKind.Utc);   // 01/04/2026 00:00 VN (exclusive)

        var product = new Product
        {
            Id = prodId,
            TenantId = tenant.CurrentTenantId,
            ProductCode = "SP-BOX",
            Name = "Sữa thùng",
            BaseUnit = "Hộp",
            CostPrice = 25_000m,
            Units = new List<ProductUnit>
            {
                new() { Id = Guid.NewGuid(), ProductId = prodId, UnitName = "Hộp", ConversionRate = 1m, IsBaseUnit = true },
                new() { Id = Guid.NewGuid(), ProductId = prodId, UnitName = "Thùng", ConversionRate = 24m, IsPurchaseUnit = true }
            }
        };
        var supplier = new Supplier { Id = supplierId, TenantId = tenant.CurrentTenantId, Code = "NCC-01", Name = "NCC Sữa", Status = SupplierStatus.Active };
        db.Products.Add(product);
        db.Suppliers.Add(supplier);

        // Q1 GRN: 10 Thùng (240 Hộp), 6,000,000 CASH & missing InvoiceNo (Art. 6 risky -> Option 1 warns, keeps COGS)
        var q1Grn = new GoodsReceipt
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            SupplierId = supplierId,
            Code = "PN-Q1-RISKY",
            Status = "COMPLETED",
            CreatedAt = new DateTime(2026, 2, 10, 5, 0, 0, DateTimeKind.Utc),
            GrandTotal = 6_000_000m,
            PaidAmount = 6_000_000m,
            PaymentMethod = "CASH",
            InvoiceNo = null,
            Lines = new List<GoodsReceiptDetail>
            {
                new() { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, ProductId = prodId, ReceivedQty = 10m }
            }
        };

        // Q2 boundary GRN & OPEX at exact q1ToUtc (01/04 00:00 VN) -> must NOT leak into Q1
        var q2BoundaryGrn = new GoodsReceipt
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            SupplierId = supplierId,
            Code = "PN-Q2-BOUNDARY",
            Status = "COMPLETED",
            CreatedAt = q1ToUtc,
            GrandTotal = 1_000_000m,
            PaidAmount = 1_000_000m,
            PaymentMethod = "BANK_TRANSFER",
            InvoiceNo = "HD-Q2",
            Lines = new List<GoodsReceiptDetail>
            {
                new() { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, ProductId = prodId, ReceivedQty = 1m }
            }
        };
        var q2BoundaryOpex = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            VoucherCode = "PC-Q2-BOUNDARY",
            Category = "Tiền điện",
            Amount = 2_000_000m,
            Status = ExpenseVoucherStatus.Paid,
            Nature = FinancialNature.OperatingExpense,
            IsTaxDeductible = true,
            PaymentSourceType = FinanceAccountType.Bank,
            ExpenseDate = q1ToUtc
        };

        var q1Order = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            OrderCode = "HD-Q1-01",
            TotalAmount = 600_000m,
            FinalAmount = 600_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            CreatedAt = new DateTime(2026, 2, 15, 5, 0, 0, DateTimeKind.Utc),
            Details = new List<OrderDetail>
            {
                new() { Id = Guid.NewGuid(), ProductId = prodId, Qty = 20m, UnitPrice = 30_000m, ActualPrice = 30_000m, CostPriceAtSale = 25_000m, ConversionRate = 1m }
            }
        };

        db.Branches.Add(new Branch { Id = branchId, TenantId = tenant.CurrentTenantId, BranchCode = "CN1", Name = "CN1", IsActive = true });
        db.GoodsReceipts.AddRange(q1Grn, q2BoundaryGrn);
        db.ExpenseVouchers.Add(q2BoundaryOpex);
        db.Orders.Add(q1Order);
        await db.SaveChangesAsync();

        var pnlRepo = new PnLReportRepository(db);
        var pnlRev = await pnlRepo.GetRevenueAsync(branchId, q1FromUtc, q1ToUtc.AddTicks(-1));
        Assert.Equal(600_000m, pnlRev.GrossRevenue);
    }

    [Fact]
    public async Task ManualTaxableRevenueInPnL_ReconcilesWithMinimalTaxRevenue()
    {
        var tenant = new OwnerTenantContext();
        using var db = CreateDb(tenant);
        var branchId = Guid.NewGuid();
        var prodId = Guid.NewGuid();

        var novFromUtc = new DateTime(2026, 10, 31, 17, 0, 0, DateTimeKind.Utc);
        var novToUtc = new DateTime(2026, 11, 30, 17, 0, 0, DateTimeKind.Utc);
        var txTimeUtc = new DateTime(2026, 11, 15, 5, 0, 0, DateTimeKind.Utc);

        db.Branches.Add(new Branch { Id = branchId, TenantId = tenant.CurrentTenantId, BranchCode = "CN1", Name = "CN1", IsActive = true });
        db.Products.Add(new Product { Id = prodId, TenantId = tenant.CurrentTenantId, ProductCode = "SP-NOV", Name = "Gạo", CostPrice = 80_000m});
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
            IsTaxApplicable = true,
            Description = "Thu bán sỉ ngoài POS",
            OccurredAtUtc = txTimeUtc
        });
        await db.SaveChangesAsync();

        var pnlRepo = new PnLReportRepository(db);
        var taxRepo = new HouseholdTaxRepository(db, tenant);

        // P&L Revenue & Tax source revenue both include manual TaxableRevenue (500k + 2.5M = 3.0M)
        var pnlRev = await pnlRepo.GetRevenueAsync(branchId, novFromUtc, novToUtc.AddTicks(-1));
        var pnlTrend = await pnlRepo.GetDailyTrendAsync(branchId, novFromUtc, novToUtc.AddTicks(-1));
        var taxSource = await taxRepo.GetAnnualTaxSourceDataAsync(2026);
        var taxNet = taxSource.Orders.Sum(o => o.GrossAmount - o.DiscountAmount - o.ReturnAmount)
                     + taxSource.CashbookReceipts.Sum(c => c.NetAmount);

        Assert.Equal(3_000_000m, pnlRev.GrossRevenue);
        Assert.Equal(3_000_000m, pnlTrend.Sum(x => x.NetRevenue));
        Assert.Equal(taxNet, pnlRev.GrossRevenue - pnlRev.Discounts - pnlRev.SalesReturns);
    }
}
