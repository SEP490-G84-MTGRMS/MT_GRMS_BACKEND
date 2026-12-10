using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MT_GRMS.Api.Controllers;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Finance.Payments;
using MT_GRMS.Application.Finance.Payments.Dtos;
using MT_GRMS.Application.PosOrders;
using MT_GRMS.Application.PosOrders.Dtos;
using MT_GRMS.Application.PosShifts;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using Xunit;

namespace MT_GRMS.UnitTests;

/// <summary>
/// Kiểm thử các API v1 màn Bán hàng POS (Products + ProductUnits + BranchStocks, Orders, Payments QR).
/// </summary>
public class PosSalesApiV1Tests
{
    [Fact]
    public async Task GetPosProductsAsync_ReadsDirectlyFromProductsUnitsAndBranchStocks()
    {
        var branchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var baseUnitId = Guid.NewGuid();
        var packUnitId = Guid.NewGuid();

        var product = new Product
        {
            Id = productId,
            BranchId = branchId,
            CategoryId = Guid.NewGuid(),
            Category = new Category { Name = "Đồ uống" },
            ProductCode = "SP-001",
            Barcode = "8930001",
            Name = "Nước suối 500ml",
            BaseUnit = "Chai",
            CostPrice = 3000m,
            Status = ProductStatus.Active,
            HasBatches = true,
            Units = new List<ProductUnit>
            {
                new ProductUnit(productId, "Chai", 1m, 5000m, "8930001", isBaseUnit: true, isPurchaseUnit: false) { Id = baseUnitId },
                new ProductUnit(productId, "Thùng 24", 24m, 110000m, "8930001-BOX", isBaseUnit: false, isPurchaseUnit: true) { Id = packUnitId },
            }
        };

        var stocks = new List<BranchStock>
        {
            new BranchStock
            {
                Id = Guid.NewGuid(),
                BranchId = branchId,
                ProductId = productId,
                BatchCode = "LOT-01",
                ExpiryDate = DateTime.UtcNow.AddDays(15),
                QuantityOnHand = 43m,
                FefoDiscountPercent = 10m,
                IsFefoDiscountActive = true,
            }
        };

        var orderRepo = new Mock<IOrderRepository>();
        orderRepo.Setup(r => r.GetBranchByIdAsync(branchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Branch { Id = branchId, Name = "CN1" });
        orderRepo.Setup(r => r.GetPosProductsPagedAsync(branchId, null, 1, 50, It.IsAny<CancellationToken>()))
            .ReturnsAsync((new List<Product> { product }, stocks, 1));

        var uow = new Mock<IUnitOfWork>();
        var tenant = new Mock<ITenantContext>();
        tenant.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");
        tenant.SetupGet(t => t.CurrentRole).Returns("STORE_OWNER");

        var service = new OrderService(
            orderRepo.Object,
            uow.Object,
            cashbookService: null,
            validator: null,
            shiftRepository: null,
            shiftService: null,
            promotionRepository: null,
            tenantContext: tenant.Object);

        var result = await service.GetPosProductsAsync(new PosProductQueryFilter
        {
            BranchId = branchId,
            PageIndex = 1,
            PageSize = 50
        });

        Assert.Single(result.Items);
        var item = result.Items[0];
        Assert.Equal(5000m, item.BasePrice);
        Assert.Equal(43m, item.QuantityOnHand);
        Assert.Equal(10m, item.FefoDiscountPercent);
        Assert.Equal("LOT-01", item.NearestBatchCode);
        Assert.Equal(2, item.UnitPrices.Count);
        Assert.Equal(packUnitId, item.UnitPrices[1].UnitId);
        Assert.Equal(110000m, item.UnitPrices[1].Price);
    }

    [Fact]
    public async Task GetPosProductByBarcodeAsync_MatchesProductUnitBarcode_AndReturnsMatchedUnitId()
    {
        var branchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var packUnitId = Guid.NewGuid();

        var product = new Product
        {
            Id = productId,
            BranchId = branchId,
            ProductCode = "SP-002",
            Barcode = "8930002",
            Name = "Sữa tươi",
            BaseUnit = "Hộp",
            Status = ProductStatus.Active,
            Units = new List<ProductUnit>
            {
                new ProductUnit(productId, "Hộp", 1m, 8000m, "8930002", isBaseUnit: true),
                new ProductUnit(productId, "Lốc 4", 4m, 30000m, "8930002-PACK4", isBaseUnit: false) { Id = packUnitId },
            }
        };

        var orderRepo = new Mock<IOrderRepository>();
        orderRepo.Setup(r => r.GetPosProductByBarcodeAsync(branchId, "8930002-PACK4", It.IsAny<CancellationToken>()))
            .ReturnsAsync((product, (IReadOnlyList<BranchStock>)Array.Empty<BranchStock>()));

        var tenant = new Mock<ITenantContext>();
        tenant.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");
        tenant.SetupGet(t => t.CurrentRole).Returns("STAFF");
        tenant.SetupGet(t => t.CurrentBranchId).Returns(branchId);

        var service = new OrderService(
            orderRepo.Object,
            new Mock<IUnitOfWork>().Object,
            tenantContext: tenant.Object);

        var dto = await service.GetPosProductByBarcodeAsync(branchId, "8930002-PACK4");

        Assert.Equal(productId, dto.Id);
        Assert.Equal(packUnitId, dto.MatchedUnitId);
        Assert.Equal(2, dto.UnitPrices.Count);
    }

    [Fact]
    public async Task PosPaymentService_GetPublicQrConfig_AndCheckOrderStatus_EnforceBranchAndReturnCleanDto()
    {
        var branchId = Guid.NewGuid();
        var otherBranchId = Guid.NewGuid();
        var bankId = Guid.NewGuid();

        var repo = new Mock<IPosPaymentRepository>();
        repo.Setup(r => r.GetTenantByIdAsync("tenant_an_nhien_02", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant { Id = "tenant_an_nhien_02" });
        repo.Setup(r => r.GetBranchByIdAsync("tenant_an_nhien_02", branchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Branch { Id = branchId, TenantId = "tenant_an_nhien_02", CurrentBankFinanceAccountId = bankId });
        repo.Setup(r => r.GetBranchBankAccountAsync("tenant_an_nhien_02", branchId, bankId, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FinanceAccount
            {
                Id = bankId,
                TenantId = "tenant_an_nhien_02",
                BranchId = branchId,
                AccountType = FinanceAccountType.Bank,
                BankCode = "MB",
                BankName = "MBBank",
                AccountNumber = "0987654321",
                AccountHolderName = "NGUYEN VAN A",
                IsActive = true
            });
        repo.Setup(r => r.FindOrderByCodeAsync("HD001", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Order
            {
                BranchId = otherBranchId,
                OrderCode = "HD001",
                Status = "PendingPayment",
                PaymentStatus = "PENDING_PAYMENT",
                FinalAmount = 100000m,
                DepositAmount = 0m
            });

        var tenant = new Mock<ITenantContext>();
        tenant.SetupGet(t => t.CurrentTenantId).Returns("tenant_an_nhien_02");
        tenant.SetupGet(t => t.CurrentRole).Returns("STAFF");
        tenant.SetupGet(t => t.CurrentBranchId).Returns(branchId);

        var service = new PosPaymentService(repo.Object, tenant.Object);

        var qr = await service.GetPublicQrConfigAsync(new PublicQrConfigQuery { BranchId = branchId }, null);
        Assert.Equal("AN02", qr.TenantPrefix);
        Assert.Equal("MANUAL", qr.VerificationMode);
        Assert.Equal("MB", qr.BankCode);

        // Nhân viên chi nhánh khác không được xem trạng thái đơn
        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CheckOrderPaymentStatusAsync("HD001"));
        Assert.Equal("FORBIDDEN", ex.ErrorCode);
    }

    [Fact]
    public async Task PosSalesController_CreateOrder_Returns201CreatedEnvelope()
    {
        var orderId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var orderService = new Mock<IOrderService>();
        var paymentService = new Mock<IPosPaymentService>();
        var tenant = new Mock<ITenantContext>();
        tenant.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");

        var request = new OrderCreateRequest(
            BranchId: branchId,
            CustomerId: null,
            PaymentMethod: "CASH",
            Items: new List<OrderItemCreateDto> { new(Guid.NewGuid(), 1, 10000m) });
        var expected = new OrderResponse(
            orderId, "HD001", branchId, "CN1", null, "Khách lẻ", DateTime.UtcNow,
            10000m, 0m, 10000m, 10000m, 0m, "CASH", "PAID", "Completed", new List<OrderItemResponse>());

        orderService.Setup(s => s.CreateOrderAsync(request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var controller = new PosSalesController(orderService.Object, paymentService.Object, tenant.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var actionResult = await controller.CreateOrder(request, CancellationToken.None);
        var objResult = Assert.IsType<ObjectResult>(actionResult.Result);
        Assert.Equal(201, objResult.StatusCode);
        var apiRes = Assert.IsType<ApiResponse<OrderResponse>>(objResult.Value);
        Assert.True(apiRes.Success);
        Assert.Equal("HD001", apiRes.Data?.OrderCode);
    }

    [Fact]
    public async Task CreateOrderAsync_BlocksRawMaterial_AndEnforcesSellRawByWeight()
    {
        var branchId = Guid.NewGuid();
        var rawProductId = Guid.NewGuid();
        var integerOnlyProductId = Guid.NewGuid();

        var rawProduct = new Product
        {
            Id = rawProductId,
            BranchId = branchId,
            ProductCode = "NL-01",
            Name = "Thịt nguyên liệu",
            BaseUnit = "Kg",
            Status = ProductStatus.Active,
            IsRawMaterial = true,
            SellRawByWeight = true,
            Units = new List<ProductUnit> { new(rawProductId, "Kg", 1m, 100000m, isBaseUnit: true) }
        };

        var integerProduct = new Product
        {
            Id = integerOnlyProductId,
            BranchId = branchId,
            ProductCode = "SP-09",
            Name = "Lon Coca",
            BaseUnit = "Lon",
            Status = ProductStatus.Active,
            IsRawMaterial = false,
            SellRawByWeight = false,
            Units = new List<ProductUnit> { new(integerOnlyProductId, "Lon", 1m, 10000m, isBaseUnit: true) }
        };

        var orderRepo = new Mock<IOrderRepository>();
        orderRepo.Setup(r => r.GetBranchByIdAsync(branchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Branch { Id = branchId, TenantId = "tenant-1", Name = "CN1" });
        orderRepo.Setup(r => r.GetProductsByIdsAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product>
            {
                [rawProductId] = rawProduct,
                [integerOnlyProductId] = integerProduct,
            });

        var tenant = new Mock<ITenantContext>();
        tenant.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");
        tenant.SetupGet(t => t.CurrentRole).Returns("STORE_OWNER");

        var service = new OrderService(
            orderRepo.Object,
            new Mock<IUnitOfWork>().Object,
            tenantContext: tenant.Object);

        // 1. Nguyên liệu chế biến (IsRawMaterial = true) phải bị chặn bán tại POS
        var rawEx = await Assert.ThrowsAsync<BusinessException>(() => service.CreateOrderAsync(
            new OrderCreateRequest(branchId, null, "CASH", new List<OrderItemCreateDto> { new(rawProductId, 1m, 100000m) }, 100000m)));
        Assert.Equal("PRODUCT_RAW_MATERIAL_NOT_FOR_SALE", rawEx.ErrorCode);

        // 2. Sản phẩm SellRawByWeight = false không được bán số lẻ (0.5)
        var fracEx = await Assert.ThrowsAsync<BusinessException>(() => service.CreateOrderAsync(
            new OrderCreateRequest(branchId, null, "CASH", new List<OrderItemCreateDto> { new(integerOnlyProductId, 0.5m, 10000m) }, 10000m)));
        Assert.Equal("FRACTIONAL_QUANTITY_NOT_ALLOWED", fracEx.ErrorCode);
    }

    [Fact]
    public async Task SplitPayment_MixedCashAndBank_CreatesPendingOrderAndCompletesBothSources()
    {
        var branchId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var safeAccountId = Guid.NewGuid();
        var productId = Guid.NewGuid();

        var repo = new FakeOrderRepository();
        repo.Branches.Add(new Branch
        {
            Id = branchId,
            TenantId = "tenant-1",
            Name = "CN1",
            CurrentBankFinanceAccountId = bankAccountId
        });
        repo.Products.Add(new Product
        {
            Id = productId,
            TenantId = "tenant-1",
            BranchId = branchId,
            ProductCode = "SP-SPLIT",
            Name = "Sữa tươi",
            BaseUnit = "Thùng",
            Status = ProductStatus.Active,
            Units = new List<ProductUnit> { new(productId, "Thùng", 1m, 250000m, isBaseUnit: true) }
        });
        repo.BranchStocks.Add(new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-1",
            BranchId = branchId,
            ProductId = productId,
            BatchCode = "LOT-01",
            QuantityOnHand = 10m
        });

        var cashbook = new Mock<ICashbookService>();
        cashbook.Setup(c => c.GetOrCreateSafeAsync(branchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FinanceAccount { Id = safeAccountId, BranchId = branchId, AccountType = FinanceAccountType.Safe });

        var tenant = new Mock<ITenantContext>();
        tenant.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");
        tenant.SetupGet(t => t.CurrentRole).Returns("STORE_OWNER");

        var service = new OrderService(
            repo,
            new Mock<IUnitOfWork>().Object,
            tenantContext: tenant.Object,
            cashbookService: cashbook.Object);

        // Đơn 250.000đ: Tiền mặt 100.000đ + Chuyển khoản 150.000đ (chờ QR)
        var created = await service.CreateOrderAsync(new OrderCreateRequest(
            BranchId: branchId,
            CustomerId: null,
            PaymentMethod: "MIXED",
            Items: new List<OrderItemCreateDto> { new(productId, 1m, 250000m) },
            CashTendered: 100000m,
            IsPendingPayment: true,
            PaymentSplits: new List<OrderPaymentSplitDto>
            {
                new("CASH", 100000m),
                new("BANK", 150000m)
            }));

        Assert.Equal("PendingPayment", created.Status);
        Assert.Equal("MIXED", created.PaymentMethod);
        Assert.NotNull(created.PaymentSplits);
        Assert.Equal(2, created.PaymentSplits!.Count);

        // Xác nhận đã nhận phần chuyển khoản 150.000đ -> ghi nhận cả Ngân hàng (150k) và Két sắt (100k)
        var confirmed = await service.ConfirmOrderPaymentAsync(created.Id);
        Assert.Equal("Completed", confirmed.Status);
        Assert.Equal("PAID", confirmed.PaymentStatus);

        cashbook.Verify(c => c.ReceiveCashAsync(
            It.Is<MT_GRMS.Application.Cashbook.Dtos.SystemCashReceiptRequest>(r =>
                r.AccountId == bankAccountId &&
                r.Amount == 150000m &&
                r.SourceType == "POS_SALE" &&
                r.SourceId == created.Id &&
                r.ReferenceCode == created.OrderCode &&
                r.BranchId == branchId),
            It.IsAny<CancellationToken>()),
            Times.Once);
        cashbook.Verify(c => c.ReceiveCashAsync(
            It.Is<MT_GRMS.Application.Cashbook.Dtos.SystemCashReceiptRequest>(r =>
                r.AccountId == safeAccountId &&
                r.Amount == 100000m &&
                r.SourceType == "POS_SALE" &&
                r.SourceId == created.Id &&
                r.ReferenceCode == created.OrderCode &&
                r.BranchId == branchId),
            It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task CreditSale_PartialPrepayment_RecordsOnlyPrepaidCashAndRemainingDebt()
    {
        var branchId = Guid.NewGuid();
        var safeAccountId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var productId = Guid.NewGuid();

        var repo = new FakeOrderRepository();
        repo.Branches.Add(new Branch { Id = branchId, TenantId = "tenant-1", Name = "CN1" });
        var customer = new Customer
        {
            Id = customerId,
            TenantId = "tenant-1",
            CustomerCode = "KH001",
            Name = "Nguyễn Văn Khách",
            TotalDebt = 50000m
        };
        repo.Customers.Add(customer);
        repo.Products.Add(new Product
        {
            Id = productId,
            TenantId = "tenant-1",
            BranchId = branchId,
            ProductCode = "SP-DEBT",
            Name = "Gạo ST25",
            BaseUnit = "Bao",
            Status = ProductStatus.Active,
            Units = new List<ProductUnit> { new(productId, "Bao", 1m, 150000m, isBaseUnit: true) }
        });
        repo.BranchStocks.Add(new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-1",
            BranchId = branchId,
            ProductId = productId,
            BatchCode = "LOT-GAO",
            QuantityOnHand = 5m
        });

        var cashbook = new Mock<ICashbookService>();
        cashbook.Setup(c => c.GetOrCreateSafeAsync(branchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FinanceAccount { Id = safeAccountId, BranchId = branchId, AccountType = FinanceAccountType.Safe });

        var tenant = new Mock<ITenantContext>();
        tenant.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");
        tenant.SetupGet(t => t.CurrentRole).Returns("STORE_OWNER");

        var service = new OrderService(
            repo,
            new Mock<IUnitOfWork>().Object,
            tenantContext: tenant.Object,
            cashbookService: cashbook.Object);

        // Đơn 150.000đ: trả trước 50.000đ tiền mặt, ghi nợ phần còn lại 100.000đ
        var order = await service.CreateOrderAsync(new OrderCreateRequest(
            BranchId: branchId,
            CustomerId: customerId,
            PaymentMethod: "CREDIT",
            Items: new List<OrderItemCreateDto> { new(productId, 1m, 150000m) },
            CashTendered: 50000m));

        Assert.Equal("PARTIALLY_PAID", order.PaymentStatus);
        Assert.Equal(50000m, order.CashTendered);
        Assert.Equal(100000m, order.DebtAmount);
        Assert.Equal(150000m, customer.TotalDebt); // 50k cũ + 100k nợ mới
        Assert.Equal(4m, repo.BranchStocks[0].QuantityOnHand);

        // Sổ quỹ CHỈ ghi nhận đúng 50.000đ khách thực trả
        cashbook.Verify(c => c.ReceiveCashAsync(
            safeAccountId, FinanceAccountType.Safe, 50000m, "POS_SALE", order.Id, order.OrderCode, It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task QuickCreatePosProduct_CreatesRealStock_AllowsImmediateSale_AndStillBlocksNegativeStock()
    {
        var branchId = Guid.NewGuid();
        var otherBranchId = Guid.NewGuid();
        var repo = new FakeOrderRepository();
        repo.Branches.Add(new Branch { Id = branchId, TenantId = "tenant-1", Name = "CN1" });

        // Sản phẩm mẫu ở chi nhánh khác để test gợi ý tự động
        var templateProdId = Guid.NewGuid();
        repo.Products.Add(new Product
        {
            Id = templateProdId,
            TenantId = "tenant-1",
            BranchId = otherBranchId,
            ProductCode = "SP-TPL",
            Barcode = "8938500009999",
            Name = "Nước khoáng Lavie 500ml",
            BaseUnit = "Chai",
            CostPrice = 3500m,
            Status = ProductStatus.Active,
            Units = new List<ProductUnit> { new(templateProdId, "Chai", 1m, 6000m, "8938500009999", isBaseUnit: true) }
        });

        var tenant = new Mock<ITenantContext>();
        tenant.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");
        tenant.SetupGet(t => t.CurrentRole).Returns("STORE_OWNER");

        var service = new OrderService(
            repo,
            new Mock<IUnitOfWork>().Object,
            tenantContext: tenant.Object);

        // 1. Gợi ý thông tin hàng hóa theo mã vạch từ dữ liệu mẫu
        var suggestion = await service.SuggestProductByBarcodeAsync(branchId, "8938500009999");
        Assert.NotNull(suggestion);
        Assert.Equal("Nước khoáng Lavie 500ml", suggestion!.Name);
        Assert.Equal(6000m, suggestion.SellingPrice);

        // 2. Thêm nhanh sản phẩm kèm nhập tồn ban đầu = 5 chai
        var createdProd = await service.QuickCreatePosProductAsync(new QuickCreatePosProductRequest(
            BranchId: branchId,
            Name: suggestion.Name,
            Barcode: suggestion.Barcode,
            BaseUnit: suggestion.BaseUnit,
            SellingPrice: 6000m,
            CostPrice: 3500m,
            InitialStock: 5m));

        Assert.Equal(5m, createdProd.QuantityOnHand);

        // 3. Bán ngay 3 chai -> thành công, còn tồn 2 chai
        var sale = await service.CreateOrderAsync(new OrderCreateRequest(
            branchId, null, "CASH", new List<OrderItemCreateDto> { new(createdProd.Id, 3m, 6000m) }, 20000m));
        Assert.Equal("Completed", sale.Status);
        Assert.Equal(2m, repo.BranchStocks.First(s => s.ProductId == createdProd.Id).QuantityOnHand);

        // 4. Cố bán thêm 3 chai (vượt tồn 2) -> VẪN CHẶN BÁN ÂM
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateOrderAsync(new OrderCreateRequest(
            branchId, null, "CASH", new List<OrderItemCreateDto> { new(createdProd.Id, 3m, 6000m) }, 20000m)));
    }

    [Fact]
    public async Task QrUnderpaymentAndOverpayment_SettlesShortfallByCash_AndRefundsExcessFromShiftDrawer()
    {
        var branchId = Guid.NewGuid();
        var shiftId = Guid.NewGuid();
        var repo = new FakeOrderRepository();
        repo.Branches.Add(new Branch { Id = branchId, TenantId = "tenant-1", Name = "CN1" });

        // Đơn 1: Quét QR chuyển thiếu (120.000đ / 125.000đ) -> thu 5.000đ tiền mặt
        var underpaidOrder = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-1",
            BranchId = branchId,
            ShiftId = shiftId,
            OrderCode = "HD-UNDER-01",
            FinalAmount = 125000m,
            DepositAmount = 120000m,
            PaymentMethod = "VIETQR",
            PaymentStatus = "PARTIALLY_PAID",
            Status = "PendingPayment"
        };
        repo.Orders.Add(underpaidOrder);

        // Đơn 2: Quét QR chuyển thừa (150.000đ / 125.000đ -> dư 25.000đ) -> thối 25.000đ từ két ca
        var overpaidOrder = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-1",
            BranchId = branchId,
            ShiftId = shiftId,
            OrderCode = "HD-OVER-01",
            FinalAmount = 125000m,
            DepositAmount = 125000m,
            OverpaidAmount = 25000m,
            OverpaidRefunded = false,
            PaymentMethod = "VIETQR",
            PaymentStatus = "PAID",
            Status = "Completed"
        };
        repo.Orders.Add(overpaidOrder);

        var shift = new ShiftZReport { Id = shiftId, TenantId = "tenant-1", BranchId = branchId, TotalCashOut = 0m, ExpectedCash = 100000m };
        var shiftRepo = new Mock<IShiftRepository>();
        shiftRepo.Setup(s => s.GetByIdAsync(shiftId, It.IsAny<CancellationToken>())).ReturnsAsync(shift);

        var tenant = new Mock<ITenantContext>();
        tenant.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");
        tenant.SetupGet(t => t.CurrentRole).Returns("STAFF");
        tenant.SetupGet(t => t.CurrentBranchId).Returns(branchId);

        var service = new OrderService(
            repo,
            new Mock<IUnitOfWork>().Object,
            tenantContext: tenant.Object,
            shiftRepository: shiftRepo.Object);

        // Test 1: Thu phần thiếu 5.000đ bằng tiền mặt
        var settled = await service.ConfirmOrderPaymentAsync(underpaidOrder.Id, new ConfirmOrderPaymentRequest("CASH"));
        Assert.Equal("Completed", settled.Status);
        Assert.Equal("MIXED", settled.PaymentMethod);
        Assert.Contains("5,000", settled.Note ?? string.Empty);
        Assert.Equal(5000m, OrderPaymentSplitHelper.GetCashAmount(underpaidOrder));
        Assert.Equal(120000m, OrderPaymentSplitHelper.GetBankAmount(underpaidOrder));

        // Test 2: Thối lại 25.000đ tiền mặt từ két ca cho phần chuyển thừa
        var refunded = await service.RefundOverpaymentAsync(overpaidOrder.Id, new RefundOverpaymentRequest("Thối tiền lẻ 25k"));
        Assert.True(refunded.OverpaidRefunded);
        Assert.Contains("ĐÃ THỐI TIỀN MẶT CHUYỂN THỪA", refunded.Note ?? string.Empty);
        Assert.Equal(25000m, shift.TotalCashRefunds);
        Assert.Equal(0m, shift.TotalCashOut);
        Assert.Equal(75000m, shift.ExpectedCash);
        shiftRepo.Verify(s => s.AddCashMovementAsync(
            It.Is<ShiftCashMovement>(m => m.MovementType == CashMovementType.OUT && m.Amount == 25000m),
            It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task RefundOverpayment_OnClosedShift_FallsBackToSafeForOwner_AndBlocksStaff()
    {
        var branchId = Guid.NewGuid();
        var shiftId = Guid.NewGuid();
        var repo = new FakeOrderRepository();
        repo.Branches.Add(new Branch { Id = branchId, TenantId = "tenant-1", Name = "CN1" });

        var order = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-1",
            BranchId = branchId,
            ShiftId = shiftId,
            OrderCode = "HD-CLOSED-OVER",
            FinalAmount = 100000m,
            DepositAmount = 100000m,
            OverpaidAmount = 15000m,
            OverpaidRefunded = false,
            PaymentMethod = "VIETQR",
            PaymentStatus = "PAID",
            Status = "Completed"
        };
        repo.Orders.Add(order);

        var closedShift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = "tenant-1",
            BranchId = branchId,
            Status = ShiftState.Closed
        };
        var shiftRepo = new Mock<IShiftRepository>();
        shiftRepo.Setup(s => s.GetByIdAsync(shiftId, It.IsAny<CancellationToken>())).ReturnsAsync(closedShift);

        var safeId = Guid.NewGuid();
        var cashbook = new Mock<ICashbookService>();
        cashbook.Setup(c => c.GetOrCreateSafeAsync(branchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FinanceAccount
            {
                Id = safeId,
                AccountName = "Két sắt",
                AccountType = FinanceAccountType.Safe,
                BranchId = branchId,
                CurrentBalance = 500000m,
                IsActive = true
            });

        // 1. Nhân viên không được thối tiền trên ca đã đóng
        var staffTenant = new Mock<ITenantContext>();
        staffTenant.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");
        staffTenant.SetupGet(t => t.CurrentRole).Returns("STAFF");
        staffTenant.SetupGet(t => t.CurrentBranchId).Returns(branchId);
        var staffService = new OrderService(
            repo,
            new Mock<IUnitOfWork>().Object,
            cashbookService: cashbook.Object,
            tenantContext: staffTenant.Object,
            shiftRepository: shiftRepo.Object);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => staffService.RefundOverpaymentAsync(order.Id));
        Assert.Equal("SHIFT_CLOSED", ex.ErrorCode);

        // 2. Chủ cửa hàng thối tự động từ Két sắt chi nhánh
        var ownerTenant = new Mock<ITenantContext>();
        ownerTenant.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");
        ownerTenant.SetupGet(t => t.CurrentRole).Returns("STORE_OWNER");
        ownerTenant.SetupGet(t => t.CurrentBranchId).Returns(branchId);
        var ownerService = new OrderService(
            repo,
            new Mock<IUnitOfWork>().Object,
            cashbookService: cashbook.Object,
            tenantContext: ownerTenant.Object,
            shiftRepository: shiftRepo.Object);

        var refunded = await ownerService.RefundOverpaymentAsync(order.Id);
        Assert.True(refunded.OverpaidRefunded);
        cashbook.Verify(c => c.DisburseCashAsync(
            safeId,
            FinanceAccountType.Safe,
            15000m,
            "OVERPAYMENT_REFUND",
            order.Id,
            order.OrderCode,
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task RefundOverpayment_EnforcesTenantApprovalThreshold_AndShiftCashBalanceForStaff()
    {
        var branchId = Guid.NewGuid();
        var shiftId = Guid.NewGuid();
        var repo = new FakeOrderRepository();
        repo.Branches.Add(new Branch { Id = branchId, TenantId = "tenant-1", Name = "CN1" });

        var bigOverpaid = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-1",
            BranchId = branchId,
            ShiftId = shiftId,
            OrderCode = "HD-OVER-BIG",
            FinalAmount = 50000m,
            DepositAmount = 50000m,
            OverpaidAmount = 150000m,
            OverpaidRefunded = false,
            PaymentMethod = "VIETQR",
            PaymentStatus = "PAID",
            Status = "Completed"
        };
        var smallOverpaid = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-1",
            BranchId = branchId,
            ShiftId = shiftId,
            OrderCode = "HD-OVER-LOWCASH",
            FinalAmount = 50000m,
            DepositAmount = 50000m,
            OverpaidAmount = 40000m,
            OverpaidRefunded = false,
            PaymentMethod = "VIETQR",
            PaymentStatus = "PAID",
            Status = "Completed"
        };
        repo.Orders.Add(bigOverpaid);
        repo.Orders.Add(smallOverpaid);

        var openShift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = "tenant-1",
            BranchId = branchId,
            Status = ShiftState.Open,
            OpeningFloat = 20000m
        };
        var shiftRepo = new Mock<IShiftRepository>();
        shiftRepo.Setup(s => s.GetByIdAsync(shiftId, It.IsAny<CancellationToken>())).ReturnsAsync(openShift);
        shiftRepo.Setup(s => s.GetPaymentConfigAsync("tenant-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant { Id = "tenant-1", CashOutApprovalThreshold = 100000m });
        shiftRepo.Setup(s => s.GetShiftSalesMetricsAsync(shiftId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((0m, 100000m, 2));

        var staffTenant = new Mock<ITenantContext>();
        staffTenant.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");
        staffTenant.SetupGet(t => t.CurrentRole).Returns("STAFF");
        staffTenant.SetupGet(t => t.CurrentBranchId).Returns(branchId);

        var staffService = new OrderService(
            repo,
            new Mock<IUnitOfWork>().Object,
            tenantContext: staffTenant.Object,
            shiftRepository: shiftRepo.Object);

        // 1. Vượt hạn mức Chủ cấu hình (100.000đ) -> chặn nhân viên
        var thresholdEx = await Assert.ThrowsAsync<BusinessException>(() => staffService.RefundOverpaymentAsync(bigOverpaid.Id));
        Assert.Equal("OVERPAYMENT_APPROVAL_REQUIRED", thresholdEx.ErrorCode);
        Assert.False(bigOverpaid.OverpaidRefunded);

        // 2. Trong hạn mức (40.000đ <= 100.000đ) nhưng két quầy chỉ có 20.000đ -> chặn âm két
        var cashEx = await Assert.ThrowsAsync<BusinessException>(() => staffService.RefundOverpaymentAsync(smallOverpaid.Id));
        Assert.Equal("INSUFFICIENT_SHIFT_CASH", cashEx.ErrorCode);
        Assert.False(smallOverpaid.OverpaidRefunded);

        // 3. Sau khi nạp thêm 50.000đ vào két ca (tổng 70.000đ >= 40.000đ) -> nhân viên thối thừa thành công
        openShift.TotalCashIn += 50000m;
        var refunded = await staffService.RefundOverpaymentAsync(smallOverpaid.Id);
        Assert.True(refunded.OverpaidRefunded);
        Assert.Equal(40000m, openShift.TotalCashRefunds);
        Assert.Equal(0m, openShift.TotalCashOut);
        Assert.Equal(30000m, openShift.ExpectedCash);
    }

    [Fact]
    public async Task RefundOverpayment_ShiftlessOrder_BlocksStaffWithBusinessException()
    {
        var branchId = Guid.NewGuid();
        var repo = new FakeOrderRepository();
        repo.Branches.Add(new Branch { Id = branchId, TenantId = "tenant-1", Name = "CN1" });

        var shiftlessOrder = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-1",
            BranchId = branchId,
            ShiftId = null,
            OrderCode = "HD-OWNER-OVER",
            FinalAmount = 100000m,
            DepositAmount = 100000m,
            OverpaidAmount = 20000m,
            OverpaidRefunded = false,
            PaymentMethod = "VIETQR",
            PaymentStatus = "PAID",
            Status = "Completed"
        };
        repo.Orders.Add(shiftlessOrder);

        var staffTenant = new Mock<ITenantContext>();
        staffTenant.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");
        staffTenant.SetupGet(t => t.CurrentRole).Returns("STAFF");
        staffTenant.SetupGet(t => t.CurrentBranchId).Returns(branchId);

        var service = new OrderService(
            repo,
            new Mock<IUnitOfWork>().Object,
            cashbookService: new Mock<ICashbookService>().Object,
            tenantContext: staffTenant.Object);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.RefundOverpaymentAsync(shiftlessOrder.Id));
        Assert.Equal("OWNER_ONLY_SAFE_REFUND", ex.ErrorCode);
        Assert.False(shiftlessOrder.OverpaidRefunded);
    }

    [Fact]
    public async Task SaleAndQuickStockIn_PrioritizeProductCostPrice_AndCreateGoodsReceipt()
    {
        var branchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var repo = new FakeOrderRepository();
        repo.Branches.Add(new Branch { Id = branchId, TenantId = "tenant-1", Name = "CN1" });

        // Sản phẩm có Products.CostPrice = 7.500đ (giá vốn bình quân), khác LandedCostPerUnit = 6.000đ
        repo.Products.Add(new Product
        {
            Id = productId,
            TenantId = "tenant-1",
            BranchId = branchId,
            ProductCode = "SP-COST",
            Name = "Sữa hộp",
            BaseUnit = "Hộp",
            CostPrice = 7500m,
            Status = ProductStatus.Active,
            Units = new List<ProductUnit>
            {
                new(productId, "Hộp", 1m, 10000m, isBaseUnit: true),
                new(productId, "Lốc 4", 4m, 38000m, isBaseUnit: false)
            }
        });
        repo.BranchStocks.Add(new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-1",
            BranchId = branchId,
            ProductId = productId,
            BatchCode = "LOT-OLD",
            QuantityOnHand = 4m
        });

        var tenant = new Mock<ITenantContext>();
        tenant.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");
        tenant.SetupGet(t => t.CurrentRole).Returns("STORE_OWNER");

        var service = new OrderService(
            repo,
            new Mock<IUnitOfWork>().Object,
            tenantContext: tenant.Object);

        // 1. Bán 1 Lốc 4 (ConversionRate = 4) -> CostPriceAtSale ưu tiên lấy Products.CostPrice (7.500 * 4 = 30.000đ)
        var packUnitId = repo.Products[0].Units.First(u => !u.IsBaseUnit).Id;
        var order = await service.CreateOrderAsync(new OrderCreateRequest(
            branchId, null, "CASH",
            new List<OrderItemCreateDto> { new(productId, 1m, 38000m, UnitId: packUnitId, UnitName: "Lốc 4", ConversionRate: 4m) },
            CashTendered: 40000m));

        Assert.Equal(30000m, order.Items[0].CostPriceAtSale);
        Assert.Equal(0m, repo.BranchStocks[0].QuantityOnHand);

        // 2. Nhập nhanh 10 hộp khi hết tồn (không truyền CostPrice) -> tự lấy giá vốn 7.500đ từ Products.CostPrice & tạo phiếu GoodsReceipt
        var stocked = await service.QuickStockInPosProductAsync(productId, new QuickStockInPosProductRequest(
            BranchId: branchId,
            Quantity: 10m,
            CostPrice: null));

        Assert.Equal(10m, stocked.QuantityOnHand);
        Assert.Single(repo.GoodsReceipts);
        Assert.StartsWith("GRN-QUICK-", repo.GoodsReceipts[0].Code);
        Assert.Null(repo.GoodsReceipts[0].SupplierId);
        Assert.Equal("COMPLETED", repo.GoodsReceipts[0].Status);
        Assert.Equal(75000m, repo.GoodsReceipts[0].GrandTotal);
        Assert.Equal(7500m, repo.GoodsReceipts[0].Lines.First().UnitPrice);
    }

    [Fact]
    public async Task QuickImportPos_RequiresPositiveCostPriceAndSellingPrice_AndLeavesSupplierNull()
    {
        var branchId = Guid.NewGuid();
        var repo = new FakeOrderRepository();
        repo.Branches.Add(new Branch { Id = branchId, TenantId = "tenant-1", Name = "CN1" });

        var noCostProdId = Guid.NewGuid();
        repo.Products.Add(new Product
        {
            Id = noCostProdId,
            TenantId = "tenant-1",
            BranchId = branchId,
            ProductCode = "SP-NOCOST",
            Name = "Sản phẩm chưa có giá vốn",
            BaseUnit = "Cái",
            CostPrice = 0m,
            Status = ProductStatus.Active,
            Units = new List<ProductUnit> { new(noCostProdId, "Cái", 1m, 22000m, null, isBaseUnit: true) }
        });

        var tenant = new Mock<ITenantContext>();
        tenant.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");
        tenant.SetupGet(t => t.CurrentRole).Returns("STORE_OWNER");
        var service = new OrderService(repo, new Mock<IUnitOfWork>().Object, tenantContext: tenant.Object);

        // QuickCreate: thiếu giá bán hoặc giá vốn đều bị chặn
        await Assert.ThrowsAsync<BusinessException>(() => service.QuickCreatePosProductAsync(
            new QuickCreatePosProductRequest(branchId, "Món mới", SellingPrice: 0m, CostPrice: 10000m, InitialStock: 5m)));
        await Assert.ThrowsAsync<BusinessException>(() => service.QuickCreatePosProductAsync(
            new QuickCreatePosProductRequest(branchId, "Món mới", SellingPrice: 20000m, CostPrice: 0m, InitialStock: 5m)));

        // QuickStockIn: SP chưa có giá vốn và không truyền giá vốn -> bị chặn; truyền giá vốn <= 0 -> bị chặn
        await Assert.ThrowsAsync<BusinessException>(() => service.QuickStockInPosProductAsync(
            noCostProdId, new QuickStockInPosProductRequest(branchId, Quantity: 5m, CostPrice: null)));
        await Assert.ThrowsAsync<BusinessException>(() => service.QuickStockInPosProductAsync(
            noCostProdId, new QuickStockInPosProductRequest(branchId, Quantity: 5m, CostPrice: 0m)));

        // Nhập đủ giá vốn > 0 -> thành công, phiếu nhập nhanh có SupplierId = null
        var ok = await service.QuickStockInPosProductAsync(
            noCostProdId, new QuickStockInPosProductRequest(branchId, Quantity: 5m, CostPrice: 14000m));
        Assert.Equal(5m, ok.QuantityOnHand);
        Assert.Single(repo.GoodsReceipts);
        Assert.Null(repo.GoodsReceipts[0].SupplierId);
    }

    [Fact]
    public void PosRequestRecords_ValidationMetadata_DoesNotThrowInAspNetCoreModelBinding()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddControllers();
        using var sp = services.BuildServiceProvider();
        var provider = sp.GetRequiredService<IModelMetadataProvider>();

        var recordTypes = new[]
        {
            typeof(OrderCreateRequest),
            typeof(OrderItemCreateDto),
            typeof(OrderPaymentSplitDto),
            typeof(ConfirmOrderPaymentRequest),
            typeof(RefundOverpaymentRequest),
            typeof(QuickStockInPosProductRequest),
            typeof(QuickCreatePosProductRequest),
            typeof(CancelOrderRequest),
            typeof(ReturnExchangeRequest)
        };

        foreach (var type in recordTypes)
        {
            var metadata = provider.GetMetadataForType(type);
            Assert.NotNull(metadata);
            foreach (var prop in metadata.Properties)
            {
                _ = prop.ValidatorMetadata;
            }
        }
    }

    [Fact]
    public async Task CreateOrder_OwnerSellingInOpenShift_RecordsOwnerAsShiftParticipant()
    {
        var branchId = Guid.NewGuid();
        var shiftId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var productId = Guid.NewGuid();

        var repo = new FakeOrderRepository();
        repo.Branches.Add(new Branch { Id = branchId, TenantId = "tenant-1", Name = "CN1" });
        repo.Products.Add(new Product
        {
            Id = productId,
            TenantId = "tenant-1",
            BranchId = branchId,
            ProductCode = "SP01",
            Name = "Nước suối",
            BaseUnit = "Chai",
            Status = ProductStatus.Active,
            Units = new List<ProductUnit>
            {
                new() { Id = Guid.NewGuid(), ProductId = productId, UnitName = "Chai", ConversionRate = 1m, Price = 10000m, IsBaseUnit = true }
            }
        });
        repo.BranchStocks.Add(new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-1",
            BranchId = branchId,
            ProductId = productId,
            BatchCode = "LOT-01",
            QuantityOnHand = 20m
        });

        var shiftRepo = new Mock<IShiftRepository>();
        shiftRepo.Setup(r => r.GetByIdAsync(shiftId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShiftZReport
            {
                Id = shiftId,
                TenantId = "tenant-1",
                BranchId = branchId,
                Status = ShiftState.Open
            });

        var shiftService = new Mock<IShiftService>();
        var tenant = new Mock<ITenantContext>();
        tenant.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");
        tenant.SetupGet(t => t.CurrentRole).Returns("STORE_OWNER");
        tenant.SetupGet(t => t.CurrentUserId).Returns(ownerId);

        var service = new OrderService(
            repo,
            new Mock<IUnitOfWork>().Object,
            shiftRepository: shiftRepo.Object,
            tenantContext: tenant.Object,
            shiftService: shiftService.Object);

        await service.CreateOrderAsync(new OrderCreateRequest(
            BranchId: branchId,
            CustomerId: null,
            PaymentMethod: "CASH",
            Items: new List<OrderItemCreateDto> { new(productId, 1m, 10000m) },
            CashTendered: 10000m,
            CashierName: "Chủ cửa hàng An",
            ShiftId: shiftId));

        shiftService.Verify(s => s.RecordParticipantAsync(
            shiftId,
            ownerId,
            "Chủ cửa hàng An",
            "Chủ cửa hàng An",
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task QuickImport_EnforcesBatchValidationAndMergesOrCreatesLotMatchingGoodsReceiptRules()
    {
        var branchId = Guid.NewGuid();
        var nonBatchProdId = Guid.NewGuid();
        var batchProdId = Guid.NewGuid();
        var todayVn = MT_GRMS.Application.Inventory.BranchStockAvailability.StoreToday;
        var existingLotExpiry = DateTime.SpecifyKind(todayVn.AddDays(30), DateTimeKind.Utc);
        var newLotExpiry = DateTime.SpecifyKind(todayVn.AddDays(90), DateTimeKind.Utc);
        var pastExpiry = DateTime.SpecifyKind(todayVn.AddDays(-1), DateTimeKind.Utc);

        var repo = new FakeOrderRepository();
        repo.Branches.Add(new Branch { Id = branchId, TenantId = "tenant-1", Name = "CN1" });

        // SP 1: Không quản lý theo lô
        repo.Products.Add(new Product
        {
            Id = nonBatchProdId,
            TenantId = "tenant-1",
            BranchId = branchId,
            ProductCode = "SP-NOBATCH",
            Name = "Nước suối không lô",
            BaseUnit = "Chai",
            CostPrice = 4000m,
            HasBatches = false,
            Status = ProductStatus.Active,
            Units = new List<ProductUnit> { new(nonBatchProdId, "Chai", 1m, 8000m, null, isBaseUnit: true) }
        });

        // SP 2: Có quản lý theo lô, đã có sẵn 1 lô còn hạn
        repo.Products.Add(new Product
        {
            Id = batchProdId,
            TenantId = "tenant-1",
            BranchId = branchId,
            ProductCode = "SP-BATCH",
            Name = "Sữa tươi quản lý lô",
            BaseUnit = "Hộp",
            CostPrice = 20000m,
            HasBatches = true,
            Status = ProductStatus.Active,
            Units = new List<ProductUnit> { new(batchProdId, "Hộp", 1m, 32000m, null, isBaseUnit: true) }
        });
        repo.BranchStocks.Add(new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-1",
            BranchId = branchId,
            ProductId = batchProdId,
            BatchCode = existingLotExpiry.ToString("yyyyMMdd"),
            ExpiryDate = existingLotExpiry,
            QuantityOnHand = 4m
        });

        var tenant = new Mock<ITenantContext>();
        tenant.SetupGet(t => t.CurrentTenantId).Returns("tenant-1");
        tenant.SetupGet(t => t.CurrentRole).Returns("STORE_OWNER");

        var service = new OrderService(repo, new Mock<IUnitOfWork>().Object, tenantContext: tenant.Object);

        // 1. SP không quản lý theo lô: không cần HSD, và nếu FE gửi nhầm HSD thì BE vẫn ép ExpiryDate = null
        var nonBatchRes = await service.QuickStockInPosProductAsync(
            nonBatchProdId,
            new QuickStockInPosProductRequest(branchId, Quantity: 5m, CostPrice: 4000m, ExpiryDate: newLotExpiry));
        Assert.Equal(5m, nonBatchRes.QuantityOnHand);
        var nonBatchStock = Assert.Single(repo.BranchStocks.Where(s => s.ProductId == nonBatchProdId));
        Assert.Null(nonBatchStock.ExpiryDate);

        // 2. SP có quản lý theo lô: thiếu HSD -> BATCH_REQUIRED; HSD quá khứ -> EXPIRY_DATE_IN_PAST
        var missingEx = await Assert.ThrowsAsync<BusinessException>(() => service.QuickStockInPosProductAsync(
            batchProdId,
            new QuickStockInPosProductRequest(branchId, Quantity: 3m, CostPrice: 20000m, ExpiryDate: null)));
        Assert.Equal("BATCH_REQUIRED", missingEx.ErrorCode);

        var pastEx = await Assert.ThrowsAsync<BusinessException>(() => service.QuickStockInPosProductAsync(
            batchProdId,
            new QuickStockInPosProductRequest(branchId, Quantity: 3m, CostPrice: 20000m, ExpiryDate: pastExpiry)));
        Assert.Equal("EXPIRY_DATE_IN_PAST", pastEx.ErrorCode);

        // 3. Nhập vào đúng lô có sẵn -> cộng dồn số lượng vào lô đó (vẫn chỉ 1 lô)
        await service.QuickStockInPosProductAsync(
            batchProdId,
            new QuickStockInPosProductRequest(branchId, Quantity: 6m, CostPrice: 20000m, ExpiryDate: existingLotExpiry));
        var mergedLot = Assert.Single(repo.BranchStocks.Where(s => s.ProductId == batchProdId));
        Assert.Equal(10m, mergedLot.QuantityOnHand);

        // 4. Thêm lô mới (HSD khác) -> tạo dòng BranchStock thứ 2 với BatchCode = yyyyMMdd
        await service.QuickStockInPosProductAsync(
            batchProdId,
            new QuickStockInPosProductRequest(branchId, Quantity: 5m, CostPrice: 21000m, ExpiryDate: newLotExpiry));
        var lots = repo.BranchStocks.Where(s => s.ProductId == batchProdId).ToList();
        Assert.Equal(2, lots.Count);
        Assert.Contains(lots, l => l.BatchCode == newLotExpiry.ToString("yyyyMMdd") && l.QuantityOnHand == 5m);

        // 5. QuickCreate SP mới bật quản lý theo lô: thiếu HSD hoặc HSD quá khứ -> bị chặn; HSD hợp lệ -> thành công
        var createMissingEx = await Assert.ThrowsAsync<BusinessException>(() => service.QuickCreatePosProductAsync(
            new QuickCreatePosProductRequest(branchId, "Sữa chua mới", SellingPrice: 12000m, CostPrice: 8000m, InitialStock: 4m, HasBatches: true, ExpiryDate: null)));
        Assert.Equal("BATCH_REQUIRED", createMissingEx.ErrorCode);

        var createPastEx = await Assert.ThrowsAsync<BusinessException>(() => service.QuickCreatePosProductAsync(
            new QuickCreatePosProductRequest(branchId, "Sữa chua mới", SellingPrice: 12000m, CostPrice: 8000m, InitialStock: 4m, HasBatches: true, ExpiryDate: pastExpiry)));
        Assert.Equal("EXPIRY_DATE_IN_PAST", createPastEx.ErrorCode);

        var createdBatchProd = await service.QuickCreatePosProductAsync(
            new QuickCreatePosProductRequest(branchId, "Sữa chua mới", SellingPrice: 12000m, CostPrice: 8000m, InitialStock: 4m, HasBatches: true, ExpiryDate: newLotExpiry));
        Assert.True(createdBatchProd.HasBatches);
        Assert.Equal(4m, createdBatchProd.QuantityOnHand);
    }
}
