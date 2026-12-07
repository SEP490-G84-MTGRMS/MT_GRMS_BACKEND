using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Moq;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.PosOrders;
using MT_GRMS.Application.PosOrders.Dtos;
using MT_GRMS.Application.Tax;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using MT_GRMS.Infrastructure.Services.Tax;

namespace MT_GRMS.UnitTests;

public class Wave0TaxPosAuditProbeTests
{
    private const string TenantId = "tenant-wave0-audit";

    private sealed class TestTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = TenantId;
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public Guid? CurrentBranchId { get; set; }
        public string CurrentRole { get; set; } = SystemRoles.StoreOwner;

        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }

        public void SetRole(string? role) => CurrentRole = role ?? string.Empty;
    }

    private static (
        AppDbContext Db,
        HouseholdTaxService TaxService,
        EInvoiceService EInvoiceService,
        HouseholdTaxRepository TaxRepo,
        EInvoiceRepository EInvRepo,
        TestTenantContext TenantCtx,
        Branch Branch) CreateTaxSut(bool branchActive = true)
    {
        var tenantCtx = new TestTenantContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"Wave0TaxPos_{Guid.NewGuid()}")
            .Options;
        var db = new AppDbContext(options, tenantCtx);
        var branch = new Branch
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchCode = "CN-AUDIT-01",
            Name = "Chi nhánh Audit 01",
            IsHeadquarter = true,
            IsActive = branchActive,
            IsDeleted = false
        };
        tenantCtx.CurrentBranchId = branch.Id;

        db.Tenants.Add(new Tenant
        {
            Id = TenantId,
            Name = "Hộ kinh doanh Audit",
            Subdomain = "audit",
            Code = "AUDIT",
            TaxCode = "0312345678",
            Address = "123 Lê Lợi, Q1, TP.HCM",
            Hotline = "0901234567",
            TaxAuthorityName = "Chi cục Thuế Q1",
            TaxSignerName = "Chủ Hộ Audit",
            DefaultInvoiceSymbol = "2C26MMT",
            TaxApprovedDate = new DateOnly(2026, 1, 1)
        });
        db.Branches.Add(branch);
        db.SaveChanges();

        var taxRepo = new HouseholdTaxRepository(db, tenantCtx);
        var eInvRepo = new EInvoiceRepository(db);
        var uow = new UnitOfWork(db);
        var lockGuard = new TaxPeriodLockGuard(taxRepo);
        var taxService = new HouseholdTaxService(taxRepo, lockGuard, tenantCtx, uow);
        var eInvService = CreateEInvoiceService(eInvRepo, taxRepo, tenantCtx, uow, lockGuard);
        return (db, taxService, eInvService, taxRepo, eInvRepo, tenantCtx, branch);
    }

    private static EInvoiceService CreateEInvoiceService(
        IEInvoiceRepository eInvRepo,
        IHouseholdTaxRepository taxRepo,
        ITenantContext tenantCtx,
        IUnitOfWork uow,
        ITaxPeriodLockGuard lockGuard)
    {
        var ctor = typeof(EInvoiceService)
            .GetConstructors()
            .OrderByDescending(c => c.GetParameters().Length)
            .First();
        var parameters = ctor.GetParameters();
        var args = new object?[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            var pt = parameters[i].ParameterType;
            if (pt == typeof(IEInvoiceRepository)) args[i] = eInvRepo;
            else if (pt == typeof(IHouseholdTaxRepository)) args[i] = taxRepo;
            else if (pt == typeof(ITenantContext)) args[i] = tenantCtx;
            else if (pt == typeof(IUnitOfWork)) args[i] = uow;
            else if (pt == typeof(ITaxPeriodLockGuard)) args[i] = lockGuard;
            else args[i] = parameters[i].HasDefaultValue ? parameters[i].DefaultValue : null;
        }
        return (EInvoiceService)ctor.Invoke(args);
    }

    private static OrderService CreateOrderService(
        IOrderRepository orderRepo,
        IUnitOfWork uow,
        IThermalPrintService printService,
        ITenantContext tenantContext,
        ITaxPeriodLockGuard taxPeriodLockGuard,
        IHouseholdTaxRepository taxRepo,
        IEInvoiceRepository eInvRepo)
    {
        var ctor = typeof(OrderService)
            .GetConstructors()
            .OrderByDescending(c => c.GetParameters().Length)
            .First();
        var parameters = ctor.GetParameters();
        var args = new object?[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            var pt = parameters[i].ParameterType;
            if (pt == typeof(IOrderRepository)) args[i] = orderRepo;
            else if (pt == typeof(IUnitOfWork)) args[i] = uow;
            else if (pt == typeof(IThermalPrintService)) args[i] = printService;
            else if (pt == typeof(ITenantContext)) args[i] = tenantContext;
            else if (pt == typeof(ITaxPeriodLockGuard)) args[i] = taxPeriodLockGuard;
            else if (pt == typeof(IHouseholdTaxRepository)) args[i] = taxRepo;
            else if (pt == typeof(IEInvoiceRepository)) args[i] = eInvRepo;
            else args[i] = parameters[i].HasDefaultValue ? parameters[i].DefaultValue : null;
        }
        return (OrderService)ctor.Invoke(args);
    }

    [Fact]
    public async Task PureReturnDtOrder_DeductsFromTaxSummary_ToZeroNetRevenue()
    {
        var (db, taxService, _, _, _, _, branch) = CreateTaxSut();
        var prodId = Guid.NewGuid();
        db.Products.Add(new Product
        {
            Id = prodId,
            TenantId = TenantId,
            BranchId = branch.Id,
            ProductCode = "SP-01",
            Name = "Nước ngọt",
            CategoryId = Guid.NewGuid(),
            VatRate = 0.01m
        });

        var saleOrder = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "HD-260210-001",
            OrderDate = new DateTime(2026, 2, 10, 5, 0, 0, DateTimeKind.Utc),
            BusinessDate = new DateOnly(2026, 2, 10),
            TotalAmount = 1_000_000m,
            DiscountAmount = 0m,
            FinalAmount = 1_000_000m,
            ReturnedAmount = 0m,
            PaymentStatus = "PAID",
            Status = "Completed",
            Details =
            [
                new OrderDetail
                {
                    Id = Guid.NewGuid(),
                    ProductId = prodId,
                    Qty = 10,
                    UnitPrice = 100_000m,
                    ActualPrice = 100_000m,
                    AppliedVatRate = 0.01m
                }
            ]
        };

        var pureReturnDt = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "DT260215001",
            OrderDate = new DateTime(2026, 2, 15, 5, 0, 0, DateTimeKind.Utc),
            BusinessDate = new DateOnly(2026, 2, 15),
            TotalAmount = 0m,
            DiscountAmount = 0m,
            ReturnedAmount = 1_000_000m,
            FinalAmount = 0m,
            PaymentStatus = "PAID",
            Status = "Completed",
            Note = "Đổi/Trả từ đơn 'HD-260210-001'. Tiền hàng trả: 1,000,000 đ. Tiền hàng mới: 0 đ. Chênh lệch: -1,000,000 đ."
        };

        db.Orders.AddRange(saleOrder, pureReturnDt);
        await db.SaveChangesAsync();

        var summary = await taxService.GetTaxSummaryAsync(2026);

        Assert.Equal(0m, summary.PosNetRevenue);
        Assert.Equal(0m, summary.ConsolidatedAnnualRevenue);
        Assert.Equal(0m, summary.Quarters[0].TotalRevenue);
    }

    [Fact]
    public async Task PureReturnDtOrder_ReturningZeroVatItem_UsesOriginalOrderVatSplit()
    {
        var (db, taxService, _, _, _, _, branch) = CreateTaxSut();
        var prodVat = new Product
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            ProductCode = "SP-VAT1",
            Name = "Sữa hộp",
            CategoryId = Guid.NewGuid(),
            VatRate = 0.01m
        };
        var prodKct = new Product
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            ProductCode = "SP-KCT0",
            Name = "Gạo nông sản",
            CategoryId = Guid.NewGuid(),
            VatRate = 0m
        };
        db.Products.AddRange(prodVat, prodKct);

        var vatOrder = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "HD-VAT1",
            OrderDate = new DateTime(2026, 2, 10, 5, 0, 0, DateTimeKind.Utc),
            BusinessDate = new DateOnly(2026, 2, 10),
            TotalAmount = 1_000_000m,
            FinalAmount = 1_000_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            Details =
            [
                new OrderDetail
                {
                    Id = Guid.NewGuid(),
                    ProductId = prodVat.Id,
                    Qty = 1,
                    UnitPrice = 1_000_000m,
                    ActualPrice = 1_000_000m,
                    AppliedVatRate = 0.01m
                }
            ]
        };

        var kctOrder = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "HD-KCT0",
            OrderDate = new DateTime(2026, 2, 11, 5, 0, 0, DateTimeKind.Utc),
            BusinessDate = new DateOnly(2026, 2, 11),
            TotalAmount = 600_000m,
            FinalAmount = 600_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            Details =
            [
                new OrderDetail
                {
                    Id = Guid.NewGuid(),
                    ProductId = prodKct.Id,
                    Qty = 1,
                    UnitPrice = 600_000m,
                    ActualPrice = 600_000m,
                    AppliedVatRate = 0m
                }
            ]
        };

        // Pure return of the 0% VAT order HD-KCT0 (no Details on DT order itself)
        var returnKctDt = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "DT260216001",
            OrderDate = new DateTime(2026, 2, 16, 5, 0, 0, DateTimeKind.Utc),
            BusinessDate = new DateOnly(2026, 2, 16),
            TotalAmount = 0m,
            DiscountAmount = 0m,
            ReturnedAmount = 600_000m,
            FinalAmount = 0m,
            PaymentStatus = "PAID",
            Status = "Completed",
            Note = "Đổi/Trả từ đơn 'HD-KCT0'. Tiền hàng trả: 600,000 đ. Tiền hàng mới: 0 đ. Chênh lệch: -600,000 đ."
        };

        db.Orders.AddRange(vatOrder, kctOrder, returnKctDt);
        await db.SaveChangesAsync();

        var summary = await taxService.GetTaxSummaryAsync(2026);
        var q1 = summary.Quarters[0];

        Assert.Equal(1_000_000m, q1.TotalRevenue);
        Assert.Equal(1_000_000m, q1.VatTaxableRevenue);
        Assert.Equal(0m, q1.VatNonTaxableRevenue);
    }

    [Fact]
    public async Task QuarterlyAndAnnualVatSplit_MaintainsExactConservationInvariant()
    {
        var (db, taxService, _, _, _, _, branch) = CreateTaxSut();
        var prodVat = Guid.NewGuid();
        var prodKct = Guid.NewGuid();

        db.Orders.AddRange(
            new Order
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchId = branch.Id,
                OrderCode = "HD-Q1-VAT",
                OrderDate = new DateTime(2026, 2, 10, 5, 0, 0, DateTimeKind.Utc),
                BusinessDate = new DateOnly(2026, 2, 10),
                TotalAmount = 500_000m,
                FinalAmount = 500_000m,
                PaymentStatus = "PAID",
                Status = "Completed",
                Details =
                [
                    new OrderDetail
                    {
                        Id = Guid.NewGuid(),
                        ProductId = prodVat,
                        Qty = 1,
                        UnitPrice = 500_000m,
                        ActualPrice = 500_000m,
                        AppliedVatRate = 0.01m
                    }
                ]
            },
            new Order
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchId = branch.Id,
                OrderCode = "HD-Q2-KCT",
                OrderDate = new DateTime(2026, 4, 10, 5, 0, 0, DateTimeKind.Utc),
                BusinessDate = new DateOnly(2026, 4, 10),
                TotalAmount = 1_000_000m,
                FinalAmount = 1_000_000m,
                PaymentStatus = "PAID",
                Status = "Completed",
                Details =
                [
                    new OrderDetail
                    {
                        Id = Guid.NewGuid(),
                        ProductId = prodKct,
                        Qty = 1,
                        UnitPrice = 1_000_000m,
                        ActualPrice = 1_000_000m,
                        AppliedVatRate = 0m
                    }
                ]
            },
            new Order
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchId = branch.Id,
                OrderCode = "DT260415001",
                OrderDate = new DateTime(2026, 4, 15, 5, 0, 0, DateTimeKind.Utc),
                BusinessDate = new DateOnly(2026, 4, 15),
                TotalAmount = 0m,
                ReturnedAmount = 300_000m,
                FinalAmount = 0m,
                PaymentStatus = "PAID",
                Status = "Completed",
                Note = "Đổi/Trả từ đơn 'HD-Q1-VAT'. Tiền hàng trả: 300,000 đ. Tiền hàng mới: 0 đ. Chênh lệch: -300,000 đ."
            });
        await db.SaveChangesAsync();

        var summary = await taxService.GetTaxSummaryAsync(2026);

        Assert.Equal(1_200_000m, summary.ConsolidatedAnnualRevenue);
        Assert.Equal(700_000m, summary.Quarters[1].TotalRevenue);
        Assert.Equal(summary.ConsolidatedAnnualRevenue, summary.Quarters.Sum(q => q.TotalRevenue));
        foreach (var q in summary.Quarters)
        {
            Assert.Equal(q.TotalRevenue, q.VatTaxableRevenue + q.VatNonTaxableRevenue);
        }
    }

    [Fact]
    public async Task ClosedBranch_RetainsHistoricalTaxSummaryAndAllowsHistoricalSePayExport_WhileRejectingNewCreation()
    {
        var (db, taxService, eInvService, _, _, _, branch) = CreateTaxSut(branchActive: false);
        var prodId = Guid.NewGuid();
        db.Products.Add(new Product
        {
            Id = prodId,
            TenantId = TenantId,
            BranchId = branch.Id,
            ProductCode = "SP-HIST",
            Name = "Hàng hóa lịch sử",
            CategoryId = Guid.NewGuid(),
            VatRate = 0.01m
        });

        var q1Order = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "HD-HIST-Q1",
            OrderDate = new DateTime(2026, 2, 10, 5, 0, 0, DateTimeKind.Utc),
            BusinessDate = new DateOnly(2026, 2, 10),
            TotalAmount = 900_000m,
            FinalAmount = 900_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            Details =
            [
                new OrderDetail
                {
                    Id = Guid.NewGuid(),
                    ProductId = prodId,
                    Qty = 1,
                    UnitPrice = 900_000m,
                    ActualPrice = 900_000m,
                    AppliedVatRate = 0.01m
                }
            ]
        };

        var q3Order = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "HD-HIST-Q3",
            OrderDate = new DateTime(2026, 8, 5, 5, 0, 0, DateTimeKind.Utc),
            BusinessDate = new DateOnly(2026, 8, 5),
            TotalAmount = 600_000m,
            FinalAmount = 600_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            Details =
            [
                new OrderDetail
                {
                    Id = Guid.NewGuid(),
                    ProductId = prodId,
                    Qty = 1,
                    UnitPrice = 600_000m,
                    ActualPrice = 600_000m,
                    AppliedVatRate = 0.01m
                }
            ]
        };

        var historicalSubmitted = new EInvoice
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderId = q1Order.Id,
            ReferenceCode = "HD-HIST-Q1",
            InvoiceSymbol = "2C26MMT",
            InvoiceNumber = "00000001",
            InvoiceDate = new DateOnly(2026, 2, 10),
            Nature = EInvoiceNature.Original,
            Amount = 900_000m,
            VatTaxable = true,
            PaymentMethod = "TM",
            BuyerType = EInvoiceBuyerType.Personal,
            BuyerName = "Khách lẻ",
            SubmissionStatus = EInvoiceSubmissionStatus.Submitted,
            SubmittedAtUtc = new DateTime(2026, 2, 10, 6, 0, 0, DateTimeKind.Utc)
        };

        db.Orders.AddRange(q1Order, q3Order);
        db.EInvoices.Add(historicalSubmitted);
        await db.SaveChangesAsync();

        // 1. Q1/Q5: Closed branch historical revenue must be retained in tax summary
        var summary = await taxService.GetTaxSummaryAsync(2026);
        Assert.Equal(1_500_000m, summary.ConsolidatedAnnualRevenue);

        // 2. Q1: Historical Submitted E-Invoice on closed branch passes ValidateForSePay & ExportSePayJsonBundleAsync
        var detail = await eInvService.GetByIdAsync(historicalSubmitted.Id);
        Assert.True(detail.Invoice.IsValidForSePay);

        var bundle = await eInvService.ExportSePayJsonBundleAsync(
            new ExportEInvoicesRequest(InvoiceIds: [historicalSubmitted.Id]));
        Assert.Single(bundle.CreatePayloads);

        // 3. Q1: Creating a NEW E-Invoice on closed branch must still be rejected
        var createEx = await Assert.ThrowsAsync<BusinessException>(() =>
            eInvService.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(OrderId: q3Order.Id)));
        Assert.Equal("BRANCH_INACTIVE", createEx.ErrorCode);
    }

    [Fact]
    public async Task ExportSePayJson_UsesActualPrice_ZeroesGift_FormatsDateTime_IncludesSellerStoreXid_AndNegativeDecrease()
    {
        var (db, _, eInvService, _, _, _, branch) = CreateTaxSut();
        var prod = new Product
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            ProductCode = "SP-DISC",
            Name = "Cà phê rang xay",
            CategoryId = Guid.NewGuid(),
            VatRate = 0.01m
        };
        var giftProd = new Product
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            ProductCode = "SP-GIFT",
            Name = "Ly sứ quà tặng",
            CategoryId = Guid.NewGuid(),
            VatRate = 0m
        };
        db.Products.AddRange(prod, giftProd);

        // OrderDiscount = 50,000đ allocated into OrderDetails.ActualPrice, plus 1 gift item with DiscountAmount recorded
        var order = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "HD-SEPAY-01",
            OrderDate = new DateTime(2026, 3, 5, 8, 0, 0, DateTimeKind.Utc),
            BusinessDate = new DateOnly(2026, 3, 5),
            TotalAmount = 300_000m,
            DiscountAmount = 50_000m,
            FinalAmount = 250_000m,
            PaymentMethod = "BANK",
            PaymentStatus = "PAID",
            Status = "Completed",
            Details =
            [
                new OrderDetail
                {
                    Id = Guid.NewGuid(),
                    ProductId = prod.Id,
                    Product = prod,
                    LineNumber = 1,
                    UnitName = "Hộp",
                    Qty = 2m,
                    UnitPrice = 100_000m,
                    DiscountAmount = 0m,
                    ActualPrice = 83_333.33m,
                    IsGift = false,
                    AppliedVatRate = 0.01m
                },
                new OrderDetail
                {
                    Id = Guid.NewGuid(),
                    ProductId = prod.Id,
                    Product = prod,
                    LineNumber = 2,
                    UnitName = "Hộp",
                    Qty = 1m,
                    UnitPrice = 100_000m,
                    DiscountAmount = 0m,
                    ActualPrice = 83_333.34m,
                    IsGift = false,
                    AppliedVatRate = 0.01m
                },
                new OrderDetail
                {
                    Id = Guid.NewGuid(),
                    ProductId = giftProd.Id,
                    Product = giftProd,
                    LineNumber = 3,
                    UnitName = "Cái",
                    Qty = 1m,
                    UnitPrice = 0m,
                    DiscountAmount = 20_000m,
                    ActualPrice = 0m,
                    IsGift = true,
                    AppliedVatRate = 0m
                }
            ]
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync();

        var created = await eInvService.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(
            OrderId: order.Id,
            BuyerType: EInvoiceBuyerType.Personal,
            BuyerName: "Khách SePay"));

        await eInvService.MarkSubmittedAsync(
            new MarkEInvoicesSubmittedRequest([new MarkEInvoiceSubmittedItem(created.Id, "00000101")]));

        var adjDecrease = await eInvService.CreateAdjustmentAsync(new CreateAdjustmentEInvoiceRequest(
            OriginalInvoiceId: created.Id,
            AdjustmentType: EInvoiceAdjustmentType.Decrease,
            Amount: 50_000m,
            VatTaxable: true,
            InvoiceDate: new DateOnly(2026, 3, 10),
            AdjustmentReason: "Giảm giá hàng bán"));

        var bundle = await eInvService.ExportSePayJsonBundleAsync(
            new ExportEInvoicesRequest(InvoiceIds: [created.Id, adjDecrease.Id]));

        Assert.Single(bundle.CreatePayloads);
        Assert.Single(bundle.AdjustPayloads);

        using var createDoc = JsonDocument.Parse(JsonSerializer.Serialize(bundle.CreatePayloads[0]));
        var createRoot = createDoc.RootElement;

        Assert.EndsWith(" 00:00:00", createRoot.GetProperty("issued_date").GetString());
        Assert.True(createRoot.TryGetProperty("seller_store_xid", out var createStoreXid));
        Assert.Equal(branch.BranchCode, createStoreXid.GetString());

        var createTotal = createRoot.GetProperty("total_amount").GetInt64();
        Assert.Equal(250_000L, createTotal);

        var items = createRoot.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(3, items.Count);
        var itemsSum = items.Sum(it => it.GetProperty("total_amount").GetInt64());
        Assert.Equal(createTotal, itemsSum);

        var giftItem = items.Single(it => it.GetProperty("line_type").GetInt32() == 2);
        Assert.Equal(0m, giftItem.GetProperty("unit_price").GetDecimal());
        Assert.Equal(0m, giftItem.GetProperty("discount_amount").GetDecimal());
        Assert.Equal(0L, giftItem.GetProperty("total_amount").GetInt64());

        using var adjDoc = JsonDocument.Parse(JsonSerializer.Serialize(bundle.AdjustPayloads[0]));
        var adjRoot = adjDoc.RootElement;

        Assert.EndsWith(" 00:00:00", adjRoot.GetProperty("issued_date").GetString());
        Assert.True(adjRoot.TryGetProperty("seller_store_xid", out var adjStoreXid));
        Assert.Equal(branch.BranchCode, adjStoreXid.GetString());
        Assert.Equal("decrease", adjRoot.GetProperty("adjustment_type").GetString());
        Assert.Equal(-50_000L, adjRoot.GetProperty("total_amount").GetInt64());
    }

    [Fact]
    public async Task CreateFromOrder_OnExchangeReturnOrder_UsesFinalAmountWithoutDoubleSubtraction()
    {
        var (db, _, eInvService, _, _, _, branch) = CreateTaxSut();
        var dtOrder = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "DT260301001",
            OrderDate = new DateTime(2026, 3, 1, 6, 0, 0, DateTimeKind.Utc),
            BusinessDate = new DateOnly(2026, 3, 1),
            TotalAmount = 500_000m,
            DiscountAmount = 0m,
            ReturnedAmount = 200_000m,
            FinalAmount = 300_000m,
            PaymentMethod = "CASH",
            PaymentStatus = "PAID",
            Status = "Completed"
        };
        db.Orders.Add(dtOrder);
        await db.SaveChangesAsync();

        var created = await eInvService.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(
            OrderId: dtOrder.Id,
            BuyerType: EInvoiceBuyerType.Personal,
            BuyerName: "Khách đổi hàng"));

        Assert.Equal(300_000m, created.Amount);
    }

    [Fact]
    public async Task CreateAdjustment_EnforcesNetValueLimit_OriginDate_LockedOriginPeriod_AndAllowsClearingInfoFields()
    {
        var (db, _, eInvService, _, _, _, branch) = CreateTaxSut();
        var origin = new EInvoice
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            ReferenceCode = "HD-ADJ-GUARD",
            InvoiceSymbol = "2C26MMT",
            InvoiceNumber = "00000201",
            InvoiceDate = new DateOnly(2026, 2, 10),
            Nature = EInvoiceNature.Original,
            Amount = 200_000m,
            VatTaxable = true,
            PaymentMethod = "TM",
            BuyerType = EInvoiceBuyerType.Personal,
            BuyerName = "Nguyễn Văn A",
            BuyerNationalId = "012345678901",
            BuyerAddress = "123 Đường Cũ",
            BuyerEmail = "old@example.com",
            BuyerPhone = "0901112222",
            BuyerCode = "KH-OLD",
            SubmissionStatus = EInvoiceSubmissionStatus.Submitted,
            SubmittedAtUtc = new DateTime(2026, 2, 10, 8, 0, 0, DateTimeKind.Utc)
        };
        var prevInc = new EInvoice
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OriginalInvoiceId = origin.Id,
            ReferenceCode = "HD-ADJ-GUARD-DC1",
            InvoiceSymbol = "2C26MMT",
            InvoiceNumber = "00000202",
            InvoiceDate = new DateOnly(2026, 2, 12),
            Nature = EInvoiceNature.Adjusted,
            AdjustmentType = EInvoiceAdjustmentType.Increase,
            Amount = 50_000m,
            VatTaxable = true,
            PaymentMethod = "TM",
            BuyerType = EInvoiceBuyerType.Personal,
            BuyerName = "Nguyễn Văn A",
            AdjustmentReason = "Tăng 50k",
            SubmissionStatus = EInvoiceSubmissionStatus.Submitted,
            SubmittedAtUtc = new DateTime(2026, 2, 12, 8, 0, 0, DateTimeKind.Utc)
        };
        var prevDec = new EInvoice
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OriginalInvoiceId = origin.Id,
            ReferenceCode = "HD-ADJ-GUARD-DC2",
            InvoiceSymbol = "2C26MMT",
            InvoiceNumber = "00000203",
            InvoiceDate = new DateOnly(2026, 2, 13),
            Nature = EInvoiceNature.Adjusted,
            AdjustmentType = EInvoiceAdjustmentType.Decrease,
            Amount = 100_000m,
            VatTaxable = true,
            PaymentMethod = "TM",
            BuyerType = EInvoiceBuyerType.Personal,
            BuyerName = "Nguyễn Văn A",
            AdjustmentReason = "Giảm 100k",
            SubmissionStatus = EInvoiceSubmissionStatus.Submitted,
            SubmittedAtUtc = new DateTime(2026, 2, 13, 8, 0, 0, DateTimeKind.Utc)
        };
        // Seed a legacy/imported draft with InvoiceDate < origin.InvoiceDate to verify ValidateForSePay
        var badDateDraft = new EInvoice
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OriginalInvoiceId = origin.Id,
            ReferenceCode = "HD-ADJ-GUARD-DC3",
            InvoiceSymbol = "2C26MMT",
            InvoiceDate = new DateOnly(2026, 2, 1),
            Nature = EInvoiceNature.Adjusted,
            AdjustmentType = EInvoiceAdjustmentType.Info,
            Amount = 0m,
            VatTaxable = true,
            PaymentMethod = "TM",
            BuyerType = EInvoiceBuyerType.Personal,
            BuyerName = "Nguyễn Văn A",
            AdjustmentReason = "Sai ngày sớm hơn gốc",
            SubmissionStatus = EInvoiceSubmissionStatus.Unsubmitted
        };
        db.EInvoices.AddRange(origin, prevInc, prevDec, badDateDraft);
        await db.SaveChangesAsync();

        // 1. Remaining net = 200k + 50k - 100k = 150k -> Decrease 160k must be rejected
        await Assert.ThrowsAsync<BusinessException>(() =>
            eInvService.CreateAdjustmentAsync(new CreateAdjustmentEInvoiceRequest(
                OriginalInvoiceId: origin.Id,
                AdjustmentType: EInvoiceAdjustmentType.Decrease,
                Amount: 160_000m,
                VatTaxable: true,
                InvoiceDate: new DateOnly(2026, 2, 20),
                AdjustmentReason: "Giảm vượt giá trị thuần còn lại")));

        // 2. InvoiceDate < origin.InvoiceDate must be blocked both on CreateAdjustment and ValidateForSePay
        await Assert.ThrowsAsync<BusinessException>(() =>
            eInvService.CreateAdjustmentAsync(new CreateAdjustmentEInvoiceRequest(
                OriginalInvoiceId: origin.Id,
                AdjustmentType: EInvoiceAdjustmentType.Info,
                Amount: 0m,
                VatTaxable: true,
                InvoiceDate: new DateOnly(2026, 2, 5),
                AdjustmentReason: "Ngày điều chỉnh sớm hơn gốc")));

        var badDateDetail = await eInvService.GetByIdAsync(badDateDraft.Id);
        Assert.False(badDateDetail.Invoice.IsValidForSePay);

        // 3. Info adjustment allows clearing optional buyer fields (empty string -> null, not fallback to origin)
        var clearedInfo = await eInvService.CreateAdjustmentAsync(new CreateAdjustmentEInvoiceRequest(
            OriginalInvoiceId: origin.Id,
            AdjustmentType: EInvoiceAdjustmentType.Info,
            Amount: 0m,
            VatTaxable: true,
            InvoiceDate: new DateOnly(2026, 2, 21),
            AdjustmentReason: "Xóa trắng thông tin phụ người mua",
            BuyerName: "Nguyễn Văn A",
            BuyerNationalId: "",
            BuyerAddress: "",
            BuyerEmail: "",
            BuyerPhone: "",
            BuyerCode: ""));

        Assert.Null(clearedInfo.BuyerNationalId);
        Assert.Null(clearedInfo.BuyerAddress);
        Assert.Null(clearedInfo.BuyerEmail);
        Assert.Null(clearedInfo.BuyerPhone);
        Assert.Null(clearedInfo.BuyerCode);

        // 4. Locking Q1/2026 (origin.InvoiceDate period) must block adjustment even if adjustment InvoiceDate is in Q2/2026
        db.TaxPeriodFilings.Add(new TaxPeriodFiling
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            Year = 2026,
            Quarter = 1,
            Status = TaxFilingStatus.Submitted,
            FiledAtUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var lockEx = await Assert.ThrowsAsync<BusinessException>(() =>
            eInvService.CreateAdjustmentAsync(new CreateAdjustmentEInvoiceRequest(
                OriginalInvoiceId: origin.Id,
                AdjustmentType: EInvoiceAdjustmentType.Increase,
                Amount: 10_000m,
                VatTaxable: true,
                InvoiceDate: new DateOnly(2026, 4, 15),
                AdjustmentReason: "Điều chỉnh vào kỳ Q1 đã khóa")));
        Assert.Equal("TAX_PERIOD_LOCKED", lockEx.ErrorCode);
    }

    [Fact]
    public async Task PosOrderService_EnforcesTaxPeriodLockAndActiveEInvoiceChecks()
    {
        var (db, _, _, taxRepo, eInvRepo, tenantCtx, branch) = CreateTaxSut();
        var orderRepo = new FakeOrderRepository();
        orderRepo.Branches.Add(branch);

        var prodId = Guid.NewGuid();
        var stockId = Guid.NewGuid();
        var prod = new Product
        {
            Id = prodId,
            TenantId = TenantId,
            BranchId = branch.Id,
            ProductCode = "SP-POS",
            Name = "Sản phẩm POS",
            BaseUnit = "Cái",
            VatRate = 0.01m,
            Status = ProductStatus.Active
        };
        orderRepo.Products.Add(prod);
        orderRepo.BranchStocks.Add(new BranchStock
        {
            Id = stockId,
            TenantId = TenantId,
            BranchId = branch.Id,
            ProductId = prodId,
            BatchCode = "LOT-POS-1",
            QuantityOnHand = 50m,
            ExpiryDate = new DateTime(2027, 12, 31)
        });

        var lockGuardMock = new Mock<ITaxPeriodLockGuard>();
        var printMock = new Mock<IThermalPrintService>();
        var uow = new FakeUnitOfWork();
        var orderService = CreateOrderService(
            orderRepo, uow, printMock.Object, tenantCtx, lockGuardMock.Object, taxRepo, eInvRepo);

        var allocJson = JsonSerializer.Serialize(new List<OrderStockAllocationDto>
        {
            new(stockId, "LOT-POS-1", 2m, 0m)
        });

        // Order 1: Locked period test for ProcessReturnExchangeAsync & ConfirmOrderPaymentAsync
        var lockedDate = new DateTime(2026, 2, 10, 5, 0, 0, DateTimeKind.Utc);
        var lockedCompletedOrder = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "HD-LOCK-RET",
            OrderDate = lockedDate,
            BusinessDate = new DateOnly(2026, 2, 10),
            TotalAmount = 100_000m,
            FinalAmount = 100_000m,
            PaymentMethod = "CASH",
            PaymentStatus = "PAID",
            Status = "Completed",
            Details =
            [
                new OrderDetail
                {
                    Id = Guid.NewGuid(),
                    ProductId = prodId,
                    Product = prod,
                    ProductName = prod.Name,
                    UnitName = "Cái",
                    Qty = 2m,
                    UnitPrice = 50_000m,
                    ActualPrice = 50_000m,
                    StockAllocationsJson = allocJson
                }
            ]
        };
        var lockedPendingPaymentOrder = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "HD-LOCK-PAY",
            OrderDate = lockedDate,
            BusinessDate = new DateOnly(2026, 2, 10),
            TotalAmount = 100_000m,
            FinalAmount = 100_000m,
            PaymentMethod = "VIETQR",
            PaymentStatus = "PENDING_PAYMENT",
            Status = "PendingPayment"
        };

        // Order 2 & 3: Submitted & Unsubmitted E-Invoice tests for CancelOrderAsync & ProcessReturnExchangeAsync
        var unlockedDate = new DateTime(2026, 5, 10, 5, 0, 0, DateTimeKind.Utc);
        var completedWithSubmittedInv = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "HD-EINV-SUB",
            OrderDate = unlockedDate,
            BusinessDate = new DateOnly(2026, 5, 10),
            TotalAmount = 100_000m,
            FinalAmount = 100_000m,
            PaymentMethod = "CASH",
            PaymentStatus = "PAID",
            Status = "Completed",
            Details =
            [
                new OrderDetail
                {
                    Id = Guid.NewGuid(),
                    ProductId = prodId,
                    Product = prod,
                    ProductName = prod.Name,
                    UnitName = "Cái",
                    Qty = 2m,
                    UnitPrice = 50_000m,
                    ActualPrice = 50_000m,
                    StockAllocationsJson = allocJson
                }
            ]
        };
        var completedWithDraftInv = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "HD-EINV-DRAFT",
            OrderDate = unlockedDate,
            BusinessDate = new DateOnly(2026, 5, 10),
            TotalAmount = 100_000m,
            FinalAmount = 100_000m,
            PaymentMethod = "CASH",
            PaymentStatus = "PAID",
            Status = "Completed",
            Details =
            [
                new OrderDetail
                {
                    Id = Guid.NewGuid(),
                    ProductId = prodId,
                    Product = prod,
                    ProductName = prod.Name,
                    UnitName = "Cái",
                    Qty = 2m,
                    UnitPrice = 50_000m,
                    ActualPrice = 50_000m,
                    StockAllocationsJson = allocJson
                }
            ]
        };
        var cancelWithSubmittedInv = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "PO-EINV-SUB",
            OrderDate = unlockedDate,
            BusinessDate = new DateOnly(2026, 5, 10),
            TotalAmount = 100_000m,
            FinalAmount = 100_000m,
            DepositAmount = 0m,
            PaymentMethod = "CASH",
            PaymentStatus = "PENDING",
            Status = "PendingPickup"
        };
        var cancelWithDraftInv = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "HD-CANCEL-DRAFT",
            OrderDate = unlockedDate,
            BusinessDate = new DateOnly(2026, 5, 10),
            TotalAmount = 100_000m,
            FinalAmount = 100_000m,
            DepositAmount = 0m,
            PaymentMethod = "VIETQR",
            PaymentStatus = "PENDING_PAYMENT",
            Status = "PendingPayment"
        };

        orderRepo.Orders.AddRange(new[]
        {
            lockedCompletedOrder,
            lockedPendingPaymentOrder,
            completedWithSubmittedInv,
            completedWithDraftInv,
            cancelWithSubmittedInv,
            cancelWithDraftInv
        });

        db.EInvoices.AddRange(
            new EInvoice
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchId = branch.Id,
                OrderId = completedWithSubmittedInv.Id,
                ReferenceCode = "HD-EINV-SUB",
                InvoiceSymbol = "2C26MMT",
                InvoiceNumber = "00000301",
                InvoiceDate = new DateOnly(2026, 5, 10),
                Nature = EInvoiceNature.Original,
                Amount = 100_000m,
                SubmissionStatus = EInvoiceSubmissionStatus.Submitted,
                SubmittedAtUtc = DateTime.UtcNow
            },
            new EInvoice
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchId = branch.Id,
                OrderId = completedWithDraftInv.Id,
                ReferenceCode = "HD-EINV-DRAFT",
                InvoiceSymbol = "2C26MMT",
                InvoiceDate = new DateOnly(2026, 5, 10),
                Nature = EInvoiceNature.Original,
                Amount = 100_000m,
                SubmissionStatus = EInvoiceSubmissionStatus.Unsubmitted
            },
            new EInvoice
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchId = branch.Id,
                OrderId = cancelWithSubmittedInv.Id,
                ReferenceCode = "PO-EINV-SUB",
                InvoiceSymbol = "2C26MMT",
                InvoiceNumber = "00000302",
                InvoiceDate = new DateOnly(2026, 5, 10),
                Nature = EInvoiceNature.Original,
                Amount = 100_000m,
                SubmissionStatus = EInvoiceSubmissionStatus.Submitted,
                SubmittedAtUtc = DateTime.UtcNow
            },
            new EInvoice
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchId = branch.Id,
                OrderId = cancelWithDraftInv.Id,
                ReferenceCode = "HD-CANCEL-DRAFT",
                InvoiceSymbol = "2C26MMT",
                InvoiceDate = new DateOnly(2026, 5, 10),
                Nature = EInvoiceNature.Original,
                Amount = 100_000m,
                SubmissionStatus = EInvoiceSubmissionStatus.Unsubmitted
            });
        await db.SaveChangesAsync();

        lockGuardMock
            .Setup(g => g.ValidateTaxPeriodUnlockedAsync(lockedDate, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BusinessException("TAX_PERIOD_LOCKED", "Kỳ tính thuế Quý 1/2026 đã nộp."));
        lockGuardMock
            .Setup(g => g.ValidateTaxPeriodUnlockedAsync(unlockedDate, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // 1. ProcessReturnExchangeAsync must enforce ITaxPeriodLockGuard
        var retLockEx = await Assert.ThrowsAsync<BusinessException>(() =>
            orderService.ProcessReturnExchangeAsync(
                lockedCompletedOrder.Id,
                new ReturnExchangeRequest(
                    ReturnedItems: [new ReturnItemDto(prodId, 1m, 50_000m)],
                    NewItems: [],
                    SettlementMethod: "CASH",
                    Reason: "Khách trả hàng",
                    CashFundSource: "SAFE")));
        Assert.Equal("TAX_PERIOD_LOCKED", retLockEx.ErrorCode);

        // 2. ConfirmOrderPaymentAsync must enforce ITaxPeriodLockGuard
        var payLockEx = await Assert.ThrowsAsync<BusinessException>(() =>
            orderService.ConfirmOrderPaymentAsync(lockedPendingPaymentOrder.Id, new ConfirmOrderPaymentRequest("BANK")));
        Assert.Equal("TAX_PERIOD_LOCKED", payLockEx.ErrorCode);
        Assert.Equal("PendingPayment", lockedPendingPaymentOrder.Status);

        // 3. CancelOrderAsync must forbid Submitted & block Unsubmitted E-Invoice per HasActiveEInvoiceForOrderAsync
        await Assert.ThrowsAsync<BusinessException>(() =>
            orderService.CancelOrderAsync(cancelWithSubmittedInv.Id, new CancelOrderRequest("Hủy đơn đã nộp HĐĐT", "STORE_OWNER")));
        Assert.Equal("PendingPickup", cancelWithSubmittedInv.Status);

        await Assert.ThrowsAsync<BusinessException>(() =>
            orderService.CancelOrderAsync(cancelWithDraftInv.Id, new CancelOrderRequest("Hủy đơn đang có nháp HĐĐT", "STORE_OWNER")));
        Assert.Equal("PendingPayment", cancelWithDraftInv.Status);

        // 4. ProcessReturnExchangeAsync must forbid Submitted & block Unsubmitted E-Invoice
        await Assert.ThrowsAsync<BusinessException>(() =>
            orderService.ProcessReturnExchangeAsync(
                completedWithSubmittedInv.Id,
                new ReturnExchangeRequest(
                    ReturnedItems: [new ReturnItemDto(prodId, 1m, 50_000m)],
                    NewItems: [],
                    SettlementMethod: "CASH",
                    Reason: "Trả đơn đã nộp HĐĐT",
                    CashFundSource: "SAFE")));

        await Assert.ThrowsAsync<BusinessException>(() =>
            orderService.ProcessReturnExchangeAsync(
                completedWithDraftInv.Id,
                new ReturnExchangeRequest(
                    ReturnedItems: [new ReturnItemDto(prodId, 1m, 50_000m)],
                    NewItems: [],
                    SettlementMethod: "CASH",
                    Reason: "Trả đơn có nháp HĐĐT",
                    CashFundSource: "SAFE")));
    }

    [Fact]
    public async Task RevenueBook_AdjustmentRow_ReferencesOriginalInvoiceAndQuarter_AndQ6CAndTotalInvalidCount()
    {
        var (db, taxService, eInvService, _, _, _, branch) = CreateTaxSut();

        var origInv = new EInvoice
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            ReferenceCode = "HD-GOC-Q1",
            InvoiceSymbol = "2C26MMT",
            InvoiceNumber = "00000401",
            InvoiceDate = new DateOnly(2026, 2, 10),
            Nature = EInvoiceNature.Original,
            Amount = 500_000m,
            VatTaxable = true,
            PaymentMethod = "TM",
            BuyerType = EInvoiceBuyerType.Personal,
            BuyerName = "Khách lẻ",
            SubmissionStatus = EInvoiceSubmissionStatus.Submitted,
            SubmittedAtUtc = new DateTime(2026, 2, 10, 6, 0, 0, DateTimeKind.Utc)
        };
        var adjInv = new EInvoice
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OriginalInvoiceId = origInv.Id,
            ReferenceCode = "HD-GOC-Q1-DC1",
            InvoiceSymbol = "2C26MMT",
            InvoiceNumber = "00000402",
            InvoiceDate = new DateOnly(2026, 7, 15),
            Nature = EInvoiceNature.Adjusted,
            AdjustmentType = EInvoiceAdjustmentType.Decrease,
            Amount = 100_000m,
            VatTaxable = true,
            PaymentMethod = "TM",
            BuyerType = EInvoiceBuyerType.Personal,
            BuyerName = "Khách lẻ",
            AdjustmentReason = "Giảm giá hàng lỗi",
            SubmissionStatus = EInvoiceSubmissionStatus.Submitted,
            SubmittedAtUtc = new DateTime(2026, 7, 15, 6, 0, 0, DateTimeKind.Utc)
        };
        // Add 2 invalid drafts to verify TotalInvalidCount across all pages when PageSize = 1
        var invalid1 = new EInvoice
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            ReferenceCode = "HD-INV-1",
            InvoiceSymbol = "INVALID",
            InvoiceDate = new DateOnly(2026, 2, 11),
            Nature = EInvoiceNature.Original,
            Amount = 100_000m,
            PaymentMethod = "TM",
            BuyerType = EInvoiceBuyerType.Personal,
            BuyerName = "Khách 1",
            SubmissionStatus = EInvoiceSubmissionStatus.Unsubmitted
        };
        var invalid2 = new EInvoice
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            ReferenceCode = "HD-INV-2",
            InvoiceSymbol = "INVALID",
            InvoiceDate = new DateOnly(2026, 2, 12),
            Nature = EInvoiceNature.Original,
            Amount = 100_000m,
            PaymentMethod = "TM",
            BuyerType = EInvoiceBuyerType.Personal,
            BuyerName = "Khách 2",
            SubmissionStatus = EInvoiceSubmissionStatus.Unsubmitted
        };
        db.EInvoices.AddRange(origInv, adjInv, invalid1, invalid2);
        await db.SaveChangesAsync();

        // 1. Q4: Revenue book keeps adjustment date and references original invoice, original date, and Q{q}/{year}
        var book = await taxService.GetRevenueBookPageAsync(new TaxRevenueBookQuery(2026, Quarter: 1));
        var adjRow = Assert.Single(book.Items, r => r.SourceKind == "EINVOICE_ADJUSTMENT");
        Assert.Equal(new DateOnly(2026, 7, 15), adjRow.DocumentDate);
        Assert.Contains("HD-GOC-Q1", adjRow.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("10/02/2026", adjRow.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Q1/2026", adjRow.Description, StringComparison.OrdinalIgnoreCase);

        // 2. Q6-C: TotalTaxPaidFromCashbook and EstimatedRemainingTax must be removed from DTOs
        Assert.Null(typeof(HouseholdTaxSummaryResponse).GetProperty("TotalTaxPaidFromCashbook"));
        Assert.Null(typeof(HouseholdTaxSummaryResponse).GetProperty("EstimatedRemainingTax"));
        Assert.Null(typeof(AnnualTaxSourceData).GetProperty("TotalTaxPaidFromCashbook"));

        // 3. TotalInvalidCount must be exposed on EInvoiceService.GetPageAsync return object across full filtered set
        var page = await eInvService.GetPageAsync(new EInvoiceQuery(Year: 2026, Page: 1, PageSize: 1));
        var totalInvalidProp = page.GetType().GetProperty("TotalInvalidCount");
        Assert.NotNull(totalInvalidProp);
        var totalInvalidCount = (int)totalInvalidProp!.GetValue(page)!;
        Assert.Equal(2, totalInvalidCount);
    }
}
