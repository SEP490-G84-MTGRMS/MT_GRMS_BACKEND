using Microsoft.EntityFrameworkCore;
using Moq;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Tax;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using MT_GRMS.Infrastructure.Services;

namespace MT_GRMS.UnitTests;

public class EInvoiceServiceTests
{
    private const string TenantId = "tenant-einv-2026";

    private sealed class TestTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = TenantId;
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public Guid? CurrentBranchId { get; set; }
        public string CurrentRole { get; set; } = SystemRoles.StoreOwner;
        public void SetContext(string tenantId, Guid userId, Guid? branchId) { CurrentTenantId = tenantId; CurrentUserId = userId; CurrentBranchId = branchId; }
        public void SetRole(string? role) => CurrentRole = role ?? string.Empty;
    }

    private static (AppDbContext Db, EInvoiceService Service, Branch Branch, Order Order) CreateSut()
    {
        var tenantCtx = new TestTenantContext();
        var db = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase($"EInvTests_{Guid.NewGuid()}").Options,
            tenantCtx);

        var branch = new Branch { Id = Guid.NewGuid(), TenantId = TenantId, BranchCode = "CN-01", Name = "Cửa hàng Chính", IsActive = true };
        var product = new Product { Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, ProductCode = "SP-01", Name = "Nước suối 500ml", CategoryId = Guid.NewGuid() };
        var order = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "HD-260201-001",
            OrderDate = new DateTime(2026, 2, 1, 6, 0, 0, DateTimeKind.Utc),
            TotalAmount = 100_000m,
            FinalAmount = 100_000m,
            PaymentMethod = "BANK",
            PaymentStatus = "PAID",
            Status = "Completed",
            Details =
            [
                new OrderDetail { Id = Guid.NewGuid(), ProductId = product.Id, LineNumber = 1, UnitName = "Chai", Qty = 10m, UnitPrice = 10_000m, ActualPrice = 10_000m, IsGift = false, AppliedVatRate = 0.01m },
                new OrderDetail { Id = Guid.NewGuid(), ProductId = product.Id, LineNumber = 2, UnitName = "Chai", Qty = 1m, UnitPrice = 0m, ActualPrice = 0m, IsGift = true, AppliedVatRate = 0m }
            ]
        };

        db.Tenants.Add(new Tenant
        {
            Id = TenantId,
            Name = "Tạp hóa Lan Anh",
            Subdomain = "lananh",
            Code = "LANANH",
            TaxCode = "0319998887",
            DefaultInvoiceSymbol = "2C26MMT",
            TaxApprovedDate = new DateOnly(2026, 1, 15)
        });
        db.Branches.Add(branch);
        db.Products.Add(product);
        db.Orders.Add(order);
        db.SaveChanges();

        var taxRepo = new HouseholdTaxRepository(db, tenantCtx);
        var eInvRepo = new EInvoiceRepository(db);
        var uow = new UnitOfWork(db);
        var service = new EInvoiceService(eInvRepo, taxRepo, tenantCtx, uow);
        return (db, service, branch, order);
    }

    [Fact]
    public async Task CreateExportAdjustAndImmutableAfterSubmitted_FollowsSePayRules()
    {
        var (db, service, _, order) = CreateSut();

        // 1. Tạo HĐ gốc từ đơn POS (tự chuẩn hóa BANK -> CK, IsGift -> line_type=2)
        var created = await service.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(
            OrderId: order.Id,
            BuyerType: EInvoiceBuyerType.Personal,
            BuyerName: "Nguyễn Văn Mua"));

        Assert.True(created.IsValidForSePay);
        Assert.Equal("CK", created.PaymentMethod);
        Assert.Equal("2C26MMT", created.InvoiceSymbol);

        // 2. Xuất JSON SePay Sandbox template_code = "2" (Hard-Block pass)
        var bundle = await service.ExportSePayJsonBundleAsync(new ExportEInvoicesRequest(InvoiceIds: [created.Id], SubmissionStatus: null));
        Assert.Single(bundle.CreatePayloads);
        Assert.Empty(bundle.AdjustPayloads);

        // 3. Đánh dấu đã nộp kèm số hóa đơn -> khóa bất biến (sửa/xóa phải bị chặn)
        var submitted = await service.MarkSubmittedAsync(new MarkEInvoicesSubmittedRequest([new MarkEInvoiceSubmittedItem(created.Id, "00000018")]));
        Assert.Equal(EInvoiceSubmissionStatus.Submitted, submitted[0].SubmissionStatus);
        Assert.Equal("00000018", submitted[0].InvoiceNumber);

        var editBlocked = await Assert.ThrowsAsync<BusinessException>(() =>
            service.UpdateBuyerAsync(created.Id, new UpdateEInvoiceBuyerRequest(null, null, null, EInvoiceBuyerType.Personal, "Đổi tên", null, null, null, null, null, null, null)));
        Assert.Equal("EINVOICE_ALREADY_SUBMITTED", editBlocked.ErrorCode);

        var deleteBlocked = await Assert.ThrowsAsync<BusinessException>(() => service.DeleteDraftAsync(created.Id));
        Assert.Equal("EINVOICE_ALREADY_SUBMITTED", deleteBlocked.ErrorCode);

        // 4. Lập điều chỉnh thông tin 0đ (-DC1) và tăng giá trị (-DC2)
        var adjInfo = await service.CreateAdjustmentAsync(new CreateAdjustmentEInvoiceRequest(
            OriginalInvoiceId: created.Id,
            AdjustmentType: EInvoiceAdjustmentType.Info,
            Amount: 0m,
            VatTaxable: true,
            InvoiceDate: new DateOnly(2026, 2, 10),
            AdjustmentReason: "Điều chỉnh địa chỉ người mua"));
        Assert.Equal("HD-260201-001-DC1", adjInfo.ReferenceCode);
        Assert.True(adjInfo.IsValidForSePay);

        var adjInc = await service.CreateAdjustmentAsync(new CreateAdjustmentEInvoiceRequest(
            OriginalInvoiceId: created.Id,
            AdjustmentType: EInvoiceAdjustmentType.Increase,
            Amount: 50_000m,
            VatTaxable: true,
            InvoiceDate: new DateOnly(2026, 2, 12),
            AdjustmentReason: "Bổ sung số lượng thiếu"));
        Assert.Equal("HD-260201-001-DC2", adjInc.ReferenceCode);

        var adjBundle = await service.ExportSePayJsonBundleAsync(new ExportEInvoicesRequest(InvoiceIds: [adjInfo.Id, adjInc.Id], SubmissionStatus: null));
        Assert.Empty(adjBundle.CreatePayloads);
        Assert.Equal(2, adjBundle.AdjustPayloads.Count);
        Assert.Equal(3, await db.EInvoices.CountAsync());
    }

    [Fact]
    public async Task SePayValidator_HardBlocksExportWhenCompanyMissingAddressOrTaxCodeOrBadSeriesYear()
    {
        var (_, service, _, order) = CreateSut();

        var invalid = await service.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(
            OrderId: order.Id,
            InvoiceSymbol: "2C25MMT", // Sai năm so với InvoiceDate 2026
            InvoiceDate: new DateOnly(2026, 1, 10), // Trước TaxApprovedDate 2026-01-15
            BuyerType: EInvoiceBuyerType.Company,
            BuyerLegalName: "Công ty ABC",
            BuyerTaxCode: "123", // MST sai
            BuyerAddress: null)); // Thiếu địa chỉ

        Assert.False(invalid.IsValidForSePay);
        Assert.Contains(invalid.ValidationErrors, e => e.Contains("ký hiệu hóa đơn", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(invalid.ValidationErrors, e => e.Contains("sớm hơn ngày cơ quan thuế chấp nhận", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(invalid.ValidationErrors, e => e.Contains("Mã số thuế", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(invalid.ValidationErrors, e => e.Contains("địa chỉ", StringComparison.OrdinalIgnoreCase));

        var jsonEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.ExportSePayJsonBundleAsync(new ExportEInvoicesRequest(InvoiceIds: [invalid.Id], SubmissionStatus: null)));
        Assert.Equal("EINVOICE_VALIDATION_FAILED", jsonEx.ErrorCode);

        // Chặn đánh dấu Đã nộp khi hóa đơn còn lỗi kiểm duyệt
        var submitInvalidEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.MarkSubmittedAsync(new MarkEInvoicesSubmittedRequest([new MarkEInvoiceSubmittedItem(invalid.Id, "00000019")])));
        Assert.Equal("EINVOICE_VALIDATION_FAILED", submitInvalidEx.ErrorCode);

        // Chặn số hóa đơn sai định dạng
        var badNumberEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.MarkSubmittedAsync(new MarkEInvoicesSubmittedRequest([new MarkEInvoiceSubmittedItem(invalid.Id, "ABC-999")])));
        Assert.Equal("INVALID_INVOICE_NUMBER", badNumberEx.ErrorCode);
    }

    [Fact]
    public async Task GetPageAsync_InvalidQuarterOrDateRange_ThrowsBusinessException()
    {
        var (_, service, _, _) = CreateSut();

        var qEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.GetPageAsync(new EInvoiceQuery(Year: 2026, Quarter: 5)));
        Assert.Equal("INVALID_TAX_PERIOD", qEx.ErrorCode);

        var dEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.GetPageAsync(new EInvoiceQuery(FromDate: new DateOnly(2026, 5, 1), ToDate: new DateOnly(2026, 4, 1))));
        Assert.Equal("INVALID_DATE_RANGE", dEx.ErrorCode);
    }

    [Fact]
    public async Task ExportSePayJsonBundleAsync_BatchesOrderDetailsInSingleQuery()
    {
        var (_, _, branch, order) = CreateSut();
        var inv1 = new EInvoice
        {
            Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, OrderId = order.Id,
            ReferenceCode = "HD-BATCH-01", InvoiceSymbol = "2C26MMT", InvoiceDate = new DateOnly(2026, 2, 1),
            Nature = EInvoiceNature.Original, Amount = 100_000m, PaymentMethod = "TM", BuyerType = EInvoiceBuyerType.Personal,
            BuyerName = "Khách lẻ"
        };
        var inv2 = new EInvoice
        {
            Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, OrderId = order.Id,
            ReferenceCode = "HD-BATCH-02", InvoiceSymbol = "2C26MMT", InvoiceDate = new DateOnly(2026, 2, 2),
            Nature = EInvoiceNature.Original, Amount = 100_000m, PaymentMethod = "CK", BuyerType = EInvoiceBuyerType.Personal,
            BuyerName = "Khách B"
        };

        var repoMock = new Mock<IEInvoiceRepository>();
        var taxRepoMock = new Mock<IHouseholdTaxRepository>();
        var uowMock = new Mock<IUnitOfWork>();
        var tenantCtx = new TestTenantContext();

        taxRepoMock.Setup(r => r.GetCurrentTenantAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant { Id = TenantId, DefaultInvoiceSymbol = "2C26MMT", TaxApprovedDate = new DateOnly(2026, 1, 1) });
        repoMock.Setup(r => r.GetListForExportAsync(It.IsAny<ExportEInvoicesRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([inv1, inv2]);
        repoMock.Setup(r => r.GetBranchesMapAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Branch> { [branch.Id] = branch });
        repoMock.Setup(r => r.GetOrderCodesMapAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, string> { [order.Id] = order.OrderCode });
        repoMock.Setup(r => r.GetByIdsAsNoTrackingMapAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, EInvoice>());
        repoMock.Setup(r => r.GetOrderDetailsByOrderIdsMapAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, IReadOnlyList<OrderDetail>> { [order.Id] = order.Details.ToList() });

        var svc = new EInvoiceService(repoMock.Object, taxRepoMock.Object, tenantCtx, uowMock.Object);
        var bundle = await svc.ExportSePayJsonBundleAsync(new ExportEInvoicesRequest(Year: 2026));

        Assert.Equal(2, bundle.TotalInvoices);
        repoMock.Verify(
            r => r.GetOrderDetailsByOrderIdsMapAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()),
            Times.Once);
        repoMock.Verify(
            r => r.GetOrderDetailsByOrderIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task CreateFromOrder_CompanyWithoutName_DoesNotFallbackToRetailName_AndFailsValidation()
    {
        var (_, service, _, order) = CreateSut();

        var created = await service.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(
            OrderId: order.Id,
            BuyerType: EInvoiceBuyerType.Company,
            BuyerTaxCode: "0312345678",
            BuyerAddress: "123 Lê Lợi, Q1"));

        Assert.Null(created.BuyerName);
        Assert.False(created.IsValidForSePay);
        Assert.Contains(created.ValidationErrors, e => e.Contains("tên đơn vị", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CreateAdjustment_AfterSoftDeletingFirstDraft_GeneratesNextSequenceWithoutCollision()
    {
        var (_, service, _, order) = CreateSut();

        var origin = await service.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(
            OrderId: order.Id,
            BuyerType: EInvoiceBuyerType.Personal,
            BuyerName: "Khách A"));
        await service.MarkSubmittedAsync(new MarkEInvoicesSubmittedRequest([new MarkEInvoiceSubmittedItem(origin.Id, "00000001")]));

        var dc1 = await service.CreateAdjustmentAsync(new CreateAdjustmentEInvoiceRequest(
            OriginalInvoiceId: origin.Id,
            AdjustmentType: EInvoiceAdjustmentType.Info,
            Amount: 0m,
            VatTaxable: true,
            InvoiceDate: new DateOnly(2026, 2, 10),
            AdjustmentReason: "Sai địa chỉ lần 1"));
        Assert.Equal("HD-260201-001-DC1", dc1.ReferenceCode);

        await service.DeleteDraftAsync(dc1.Id);

        var dc2 = await service.CreateAdjustmentAsync(new CreateAdjustmentEInvoiceRequest(
            OriginalInvoiceId: origin.Id,
            AdjustmentType: EInvoiceAdjustmentType.Info,
            Amount: 0m,
            VatTaxable: true,
            InvoiceDate: new DateOnly(2026, 2, 11),
            AdjustmentReason: "Sai địa chỉ lần 2"));
        Assert.Equal("HD-260201-001-DC2", dc2.ReferenceCode);
    }

    [Fact]
    public async Task GetPage_WithInvalidEnumFilter_ThrowsInvalidFilter()
    {
        var (_, service, _, _) = CreateSut();

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.GetPageAsync(new EInvoiceQuery(SubmissionStatus: (EInvoiceSubmissionStatus)99)));
        Assert.Equal("INVALID_FILTER", ex.ErrorCode);
    }

    [Fact]
    public async Task BuildItemsAndExport_ReproHeader3VsLineSum4_MatchesHeaderExactlyWithNoNegativeLine()
    {
        var (db, service, branch, _) = CreateSut();
        var product = await db.Products.FirstAsync();

        // Ca tái hiện thực tế: 5 dòng cùng 10đ (tổng 50đ), tổng đầu hóa đơn = 3đ.
        // Cách cũ làm tròn AwayFromZero từng dòng (0.6 -> 1) làm tổng dòng = 4 != 3.
        var order = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "HD-ROUND-3",
            OrderDate = new DateTime(2026, 2, 15, 6, 0, 0, DateTimeKind.Utc),
            TotalAmount = 50m,
            DiscountAmount = 47m,
            FinalAmount = 3m,
            PaymentMethod = "CASH",
            PaymentStatus = "PAID",
            Status = "Completed",
            Details = Enumerable.Range(1, 5).Select(i => new OrderDetail
            {
                Id = Guid.NewGuid(),
                ProductId = product.Id,
                LineNumber = i,
                UnitName = "Cái",
                Qty = 1m,
                UnitPrice = 10m,
                ActualPrice = 10m,
                IsGift = false,
                AppliedVatRate = 0.01m
            }).ToList()
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync();

        var created = await service.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(
            OrderId: order.Id,
            BuyerType: EInvoiceBuyerType.Personal,
            BuyerName: "Khách lẻ"));
        var detail = await service.GetByIdAsync(created.Id);

        Assert.Equal(3m, detail.Invoice.Amount);
        Assert.Equal(3m, detail.Items.Sum(x => x.LineTotal));
        Assert.All(detail.Items, it => Assert.True(it.LineTotal >= 0m));

        var bundle = await service.ExportSePayJsonBundleAsync(new ExportEInvoicesRequest(InvoiceIds: [created.Id], SubmissionStatus: null));
        var json = System.Text.Json.JsonSerializer.Serialize(bundle.CreatePayloads[0]);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal(3L, doc.RootElement.GetProperty("total_amount").GetInt64());
        var exportedLineSum = doc.RootElement.GetProperty("items").EnumerateArray().Sum(x => x.GetProperty("total_amount").GetInt64());
        Assert.Equal(3L, exportedLineSum);
    }

    [Fact]
    public async Task BuildItemsAndExport_MultiLineWithDiscountAndGift_KeepsGiftZeroAndMatchesHeader()
    {
        var (db, service, branch, _) = CreateSut();
        var product = await db.Products.FirstAsync();

        var order = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "HD-DISC-GIFT",
            OrderDate = new DateTime(2026, 2, 16, 6, 0, 0, DateTimeKind.Utc),
            TotalAmount = 200_000m,
            DiscountAmount = 33_333m,
            FinalAmount = 166_667m,
            PaymentMethod = "CASH",
            PaymentStatus = "PAID",
            Status = "Completed",
            Details =
            [
                new OrderDetail { Id = Guid.NewGuid(), ProductId = product.Id, LineNumber = 1, UnitName = "Chai", Qty = 3m, UnitPrice = 33_333.33m, ActualPrice = 33_333.33m, IsGift = false, AppliedVatRate = 0.01m },
                new OrderDetail { Id = Guid.NewGuid(), ProductId = product.Id, LineNumber = 2, UnitName = "Hộp", Qty = 2m, UnitPrice = 50_000m, ActualPrice = 50_000m, IsGift = false, AppliedVatRate = 0.01m },
                new OrderDetail { Id = Guid.NewGuid(), ProductId = product.Id, LineNumber = 3, UnitName = "Gói", Qty = 1m, UnitPrice = 0m, ActualPrice = 0m, IsGift = true, AppliedVatRate = 0m }
            ]
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync();

        var created = await service.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(
            OrderId: order.Id,
            BuyerType: EInvoiceBuyerType.Personal,
            BuyerName: "Khách lẻ"));
        var detail = await service.GetByIdAsync(created.Id);

        var giftLine = Assert.Single(detail.Items, x => x.LineType == 2);
        Assert.Equal(0m, giftLine.LineTotal);
        Assert.Equal(0m, giftLine.UnitPrice);

        var paidLines = detail.Items.Where(x => x.LineType == 1).ToList();
        Assert.Equal(2, paidLines.Count);
        Assert.All(paidLines, l => Assert.True(l.LineTotal >= 0m));
        Assert.Equal(166_667m, paidLines.Sum(l => l.LineTotal));
    }

    [Fact]
    public async Task PaymentMethodMapping_DebtPartialAndLegacyMixed_FollowsActualCollectedMoneyRule()
    {
        var (db, service, branch, _) = CreateSut();
        var taxRepo = new HouseholdTaxRepository(db, new TestTenantContext());

        var debtOrder = new Order
        {
            Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, OrderCode = "HD-DEBT-FULL",
            OrderDate = new DateTime(2026, 2, 18, 6, 0, 0, DateTimeKind.Utc),
            TotalAmount = 500_000m, FinalAmount = 500_000m, PaymentMethod = "DEBT", PaymentStatus = "DEBT", Status = "Completed"
        };
        var cashDebtOrder = new Order
        {
            Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, OrderCode = "HD-CASH-DEBT",
            OrderDate = new DateTime(2026, 2, 18, 7, 0, 0, DateTimeKind.Utc),
            TotalAmount = 500_000m, FinalAmount = 500_000m, PaymentMethod = "MIXED", PaymentStatus = "PARTIALLY_PAID", Status = "Completed",
            PaymentSplitsJson = "[{\"Method\":\"CASH\",\"Amount\":200000},{\"Method\":\"CREDIT\",\"Amount\":300000}]"
        };
        var bankDebtOrder = new Order
        {
            Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, OrderCode = "HD-BANK-DEBT",
            OrderDate = new DateTime(2026, 2, 18, 8, 0, 0, DateTimeKind.Utc),
            TotalAmount = 500_000m, FinalAmount = 500_000m, PaymentMethod = "MIXED", PaymentStatus = "PARTIALLY_PAID", Status = "Completed",
            PaymentSplitsJson = "[{\"Method\":\"BANK\",\"Amount\":200000},{\"Method\":\"CREDIT\",\"Amount\":300000}]"
        };
        var cashBankDebtOrder = new Order
        {
            Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, OrderCode = "HD-ALL-SPLIT",
            OrderDate = new DateTime(2026, 2, 18, 9, 0, 0, DateTimeKind.Utc),
            TotalAmount = 500_000m, FinalAmount = 500_000m, PaymentMethod = "MIXED", PaymentStatus = "PARTIALLY_PAID", Status = "Completed",
            PaymentSplitsJson = "[{\"Method\":\"CASH\",\"Amount\":100000},{\"Method\":\"BANK\",\"Amount\":200000},{\"Method\":\"CREDIT\",\"Amount\":200000}]"
        };
        var legacyMixedNoSplit = new Order
        {
            Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, OrderCode = "HD-LEGACY-MIX",
            OrderDate = new DateTime(2026, 2, 18, 10, 0, 0, DateTimeKind.Utc),
            TotalAmount = 500_000m, FinalAmount = 500_000m, PaymentMethod = "MIXED", PaymentSplitsJson = null, PaymentStatus = "PAID", Status = "Completed"
        };

        db.Orders.AddRange(debtOrder, cashDebtOrder, bankDebtOrder, cashBankDebtOrder, legacyMixedNoSplit);
        await db.SaveChangesAsync();

        // 1. Kiểm tra danh sách Sổ doanh thu (dữ liệu cấp cho form lập HĐĐT)
        var book = await taxRepo.GetRevenueBookPageAsync(new TaxRevenueBookQuery(2026, Quarter: 1, Page: 1, PageSize: 50));
        Assert.Equal("KHAC", book.Items.Single(x => x.DocumentCode == "HD-DEBT-FULL").PaymentMethod);
        Assert.Equal("TM", book.Items.Single(x => x.DocumentCode == "HD-CASH-DEBT").PaymentMethod);
        Assert.Equal("CK", book.Items.Single(x => x.DocumentCode == "HD-BANK-DEBT").PaymentMethod);
        Assert.Equal("TM/CK", book.Items.Single(x => x.DocumentCode == "HD-ALL-SPLIT").PaymentMethod);
        Assert.Null(book.Items.Single(x => x.DocumentCode == "HD-LEGACY-MIX").PaymentMethod);

        // 2. Kiểm tra tạo HĐĐT và xuất JSON cho từng loại đơn
        var invDebt = await service.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(debtOrder.Id, BuyerType: EInvoiceBuyerType.Personal, BuyerName: "Khách Nợ"));
        var invCashDebt = await service.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(cashDebtOrder.Id, BuyerType: EInvoiceBuyerType.Personal, BuyerName: "Khách TM+Nợ"));
        var invBankDebt = await service.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(bankDebtOrder.Id, BuyerType: EInvoiceBuyerType.Personal, BuyerName: "Khách CK+Nợ"));
        var invAllSplit = await service.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(cashBankDebtOrder.Id, BuyerType: EInvoiceBuyerType.Personal, BuyerName: "Khách TM/CK+Nợ"));

        Assert.Equal("KHAC", invDebt.PaymentMethod);
        Assert.Equal("TM", invCashDebt.PaymentMethod);
        Assert.Equal("CK", invBankDebt.PaymentMethod);
        Assert.Equal("TM/CK", invAllSplit.PaymentMethod);

        var bundle = await service.ExportSePayJsonBundleAsync(new ExportEInvoicesRequest(InvoiceIds: [invDebt.Id], SubmissionStatus: null));
        using var doc = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(bundle.CreatePayloads[0]));
        Assert.Equal("KHAC", doc.RootElement.GetProperty("payment_method").GetString());

        // 3. Đơn cũ MIXED thiếu chi tiết chia tiền: không tự điền TM khi lập mới
        var missingEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(legacyMixedNoSplit.Id, BuyerType: EInvoiceBuyerType.Personal, BuyerName: "Khách cũ")));
        Assert.Equal("PAYMENT_METHOD_REQUIRED", missingEx.ErrorCode);

        var confirmedLegacy = await service.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(
            legacyMixedNoSplit.Id, PaymentMethod: "TM/CK", BuyerType: EInvoiceBuyerType.Personal, BuyerName: "Khách cũ"));
        Assert.Equal("TM/CK", confirmedLegacy.PaymentMethod);
    }

    [Fact]
    public async Task ExportSePayJsonBundle_AdjustmentPayload_UsesOriginalInvoiceReferenceCodeAndIsDraft()
    {
        var (_, service, _, order) = CreateSut();

        var origin = await service.CreateFromOrderAsync(new CreateEInvoiceFromOrderRequest(
            OrderId: order.Id, BuyerType: EInvoiceBuyerType.Personal, BuyerName: "Nguyễn Văn A"));
        await service.MarkSubmittedAsync(new MarkEInvoicesSubmittedRequest([new MarkEInvoiceSubmittedItem(origin.Id, "00000101")]));

        var adj = await service.CreateAdjustmentAsync(new CreateAdjustmentEInvoiceRequest(
            OriginalInvoiceId: origin.Id,
            AdjustmentType: EInvoiceAdjustmentType.Decrease,
            Amount: 20_000m,
            VatTaxable: true,
            InvoiceDate: new DateOnly(2026, 2, 10),
            AdjustmentReason: "Giảm giá hàng lỗi"));

        var bundle = await service.ExportSePayJsonBundleAsync(new ExportEInvoicesRequest(InvoiceIds: [origin.Id, adj.Id], SubmissionStatus: null));
        using var origDoc = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(bundle.CreatePayloads[0]));
        using var adjDoc = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(bundle.AdjustPayloads[0]));

        var origRef = origDoc.RootElement.GetProperty("reference_code").GetString();
        Assert.Equal("HD-260201-001", origRef);
        Assert.Equal(origRef, adjDoc.RootElement.GetProperty("original_invoice_reference_code").GetString());
        Assert.False(adjDoc.RootElement.TryGetProperty("origin_invoice_code", out _));
        Assert.False(adjDoc.RootElement.GetProperty("is_draft").GetBoolean());
        Assert.Equal(-20_000L, adjDoc.RootElement.GetProperty("total_amount").GetInt64());
    }
}
