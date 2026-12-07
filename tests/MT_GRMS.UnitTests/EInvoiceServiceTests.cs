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

    private static (AppDbContext Db, EInvoiceService Service, TaxExportService ExportService, Branch Branch, Order Order) CreateSut()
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
            BusinessDate = new DateOnly(2026, 2, 1),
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
        var taxService = new HouseholdTaxService(taxRepo, new Infrastructure.Services.Tax.TaxPeriodLockGuard(taxRepo), tenantCtx, uow);
        var exportService = new TaxExportService(taxService, service);
        return (db, service, exportService, branch, order);
    }

    [Fact]
    public async Task CreateExportAdjustAndImmutableAfterSubmitted_FollowsSePayRules()
    {
        var (db, service, exportService, _, order) = CreateSut();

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

        var adjExcel = await exportService.ExportEInvoicesExcelAsync(new ExportEInvoicesRequest(InvoiceIds: [adjInfo.Id, adjInc.Id], SubmissionStatus: null));
        Assert.True(adjExcel.Length > 0);
        Assert.Equal(3, await db.EInvoices.CountAsync());
    }

    [Fact]
    public async Task SePayValidator_HardBlocksExportWhenCompanyMissingAddressOrTaxCodeOrBadSeriesYear()
    {
        var (_, service, exportService, _, order) = CreateSut();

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

        var excelEx = await Assert.ThrowsAsync<BusinessException>(() =>
            exportService.ExportEInvoicesExcelAsync(new ExportEInvoicesRequest(InvoiceIds: [invalid.Id], SubmissionStatus: null)));
        Assert.Equal("EINVOICE_VALIDATION_FAILED", excelEx.ErrorCode);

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
        var (_, service, _, _, _) = CreateSut();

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
        var (_, _, _, branch, order) = CreateSut();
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
        var (_, service, _, _, order) = CreateSut();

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
        var (_, service, _, _, order) = CreateSut();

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
        var (_, service, _, _, _) = CreateSut();

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.GetPageAsync(new EInvoiceQuery(SubmissionStatus: (EInvoiceSubmissionStatus)99)));
        Assert.Equal("INVALID_FILTER", ex.ErrorCode);
    }
}
