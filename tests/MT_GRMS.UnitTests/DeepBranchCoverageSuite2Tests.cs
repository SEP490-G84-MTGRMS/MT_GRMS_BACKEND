using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using Xunit;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Application.GoodsReceipts;
using MT_GRMS.Application.GoodsReceipts.Dtos;
using MT_GRMS.Application.PosOrders;
using MT_GRMS.Application.PosOrders.Dtos;
using MT_GRMS.Application.PosShifts;
using MT_GRMS.Application.PosShifts.Dtos;
using MT_GRMS.Application.Promotions;
using MT_GRMS.Application.Stocktakes;
using MT_GRMS.Application.Stocktakes.Dtos;
using MT_GRMS.Application.Suppliers;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.UnitTests;

public class DeepBranchCoverageSuite2Tests
{
    private class FakeTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-cov-suite2";
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public string CurrentRole { get; set; } = "STORE_OWNER";
        public Guid? CurrentBranchId { get; set; } = Guid.NewGuid();
        public string? CustomRawUserId { get; set; } = null;
        public string CurrentRawUserId => CustomRawUserId ?? (CurrentUserId != Guid.Empty ? CurrentUserId.ToString() : string.Empty);

        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }

        public void SetRole(string? role) => CurrentRole = role ?? string.Empty;
    }

    private class LocalUnitOfWork : IUnitOfWork
    {
        public bool SaveChangesCalled { get; private set; }
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveChangesCalled = true;
            return Task.FromResult(1);
        }
    }

    // =========================================================================
    // SECTION 1: OrderService Deep Branches
    // =========================================================================

    [Fact]
    public async Task OrderService_BatchStock_BatchNotFound_ThrowsBusinessException()
    {
        var tenantContext = new FakeTenantContext();
        var fakeOrderRepo = new FakeOrderRepository();
        var uow = new LocalUnitOfWork();
        var printMock = new Mock<IThermalPrintService>();

        var branchId = tenantContext.CurrentBranchId!.Value;
        var prodId = Guid.NewGuid();
        var missingBatchId = Guid.NewGuid();

        fakeOrderRepo.Branches.Add(new Branch { Id = branchId, TenantId = tenantContext.CurrentTenantId, Name = "Branch 1", IsActive = true });
        fakeOrderRepo.Products.Add(new Product { Id = prodId, Name = "SP 1", SellingPrice = 50000m, IsActive = true, Units = new List<ProductUnit>() });
        fakeOrderRepo.BranchProducts.Add(new BranchProduct { BranchId = branchId, ProductId = prodId, Status = "Active" });

        var service = new OrderService(fakeOrderRepo, uow, printMock.Object, tenantContext: tenantContext);

        var req = new OrderCreateRequest(
            BranchId: branchId,
            CustomerId: null,
            PaymentMethod: "CASH",
            Items: new List<OrderItemCreateDto>
            {
                new OrderItemCreateDto(ProductId: prodId, Quantity: 2, UnitPrice: 50000m, BatchId: missingBatchId)
            }
        );

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateOrderAsync(req));
        Assert.Equal("BATCH_NOT_FOUND", ex.ErrorCode);
    }

    [Fact]
    public async Task OrderService_BatchStock_BatchExpired_ThrowsBusinessException()
    {
        var tenantContext = new FakeTenantContext();
        var fakeOrderRepo = new FakeOrderRepository();
        var uow = new LocalUnitOfWork();
        var printMock = new Mock<IThermalPrintService>();

        var branchId = tenantContext.CurrentBranchId!.Value;
        var prodId = Guid.NewGuid();
        var batchId = Guid.NewGuid();

        fakeOrderRepo.Branches.Add(new Branch { Id = branchId, TenantId = tenantContext.CurrentTenantId, Name = "Branch 1", IsActive = true });
        fakeOrderRepo.Products.Add(new Product { Id = prodId, Name = "SP Expired", SellingPrice = 40000m, IsActive = true, Units = new List<ProductUnit>() });
        fakeOrderRepo.BranchProducts.Add(new BranchProduct { BranchId = branchId, ProductId = prodId, Status = "Active" });
        fakeOrderRepo.BranchStocks.Add(new BranchStock
        {
            Id = batchId,
            BranchId = branchId,
            ProductId = prodId,
            BatchCode = "LOT-EXP-01",
            QuantityOnHand = 10m,
            ExpiryDate = DateTime.UtcNow.AddDays(-2) // Expired 2 days ago
        });

        var service = new OrderService(fakeOrderRepo, uow, printMock.Object, tenantContext: tenantContext);

        var req = new OrderCreateRequest(
            BranchId: branchId,
            CustomerId: null,
            PaymentMethod: "CASH",
            Items: new List<OrderItemCreateDto>
            {
                new OrderItemCreateDto(ProductId: prodId, Quantity: 1, UnitPrice: 40000m, BatchId: batchId)
            }
        );

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateOrderAsync(req));
        Assert.Equal("BATCH_EXPIRED", ex.ErrorCode);
    }

    [Fact]
    public async Task OrderService_BatchStock_InsufficientStock_ThrowsBusinessException()
    {
        var tenantContext = new FakeTenantContext();
        var fakeOrderRepo = new FakeOrderRepository();
        var uow = new LocalUnitOfWork();
        var printMock = new Mock<IThermalPrintService>();

        var branchId = tenantContext.CurrentBranchId!.Value;
        var prodId = Guid.NewGuid();
        var batchId = Guid.NewGuid();

        fakeOrderRepo.Branches.Add(new Branch { Id = branchId, TenantId = tenantContext.CurrentTenantId, Name = "Branch 1", IsActive = true });
        fakeOrderRepo.Products.Add(new Product { Id = prodId, Name = "SP Short", SellingPrice = 40000m, IsActive = true, Units = new List<ProductUnit>() });
        fakeOrderRepo.BranchProducts.Add(new BranchProduct { BranchId = branchId, ProductId = prodId, Status = "Active" });
        fakeOrderRepo.BranchStocks.Add(new BranchStock
        {
            Id = batchId,
            BranchId = branchId,
            ProductId = prodId,
            BatchCode = "LOT-SHORT-01",
            QuantityOnHand = 5m,
            QuantityReserved = 3m,
            QuantityQuarantined = 1m, // Available: 5 - 3 - 1 = 1
            ExpiryDate = DateTime.UtcNow.AddDays(30)
        });

        var service = new OrderService(fakeOrderRepo, uow, printMock.Object, tenantContext: tenantContext);

        var req = new OrderCreateRequest(
            BranchId: branchId,
            CustomerId: null,
            PaymentMethod: "CASH",
            Items: new List<OrderItemCreateDto>
            {
                new OrderItemCreateDto(ProductId: prodId, Quantity: 3, UnitPrice: 40000m, BatchId: batchId) // Needs 3 > Available 1
            }
        );

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateOrderAsync(req));
        Assert.Equal("BATCH_INSUFFICIENT_STOCK", ex.ErrorCode);
    }

    [Fact]
    public async Task OrderService_BatchStock_SufficientStock_DeductsOnHandCorrectly()
    {
        var tenantContext = new FakeTenantContext();
        var fakeOrderRepo = new FakeOrderRepository();
        var uow = new LocalUnitOfWork();
        var printMock = new Mock<IThermalPrintService>();

        var branchId = tenantContext.CurrentBranchId!.Value;
        var prodId = Guid.NewGuid();
        var batchId = Guid.NewGuid();

        fakeOrderRepo.Branches.Add(new Branch { Id = branchId, TenantId = tenantContext.CurrentTenantId, Name = "Branch 1", IsActive = true });
        fakeOrderRepo.Products.Add(new Product { Id = prodId, Name = "SP Valid Batch", SellingPrice = 25000m, IsActive = true, Units = new List<ProductUnit>() });
        fakeOrderRepo.BranchProducts.Add(new BranchProduct { BranchId = branchId, ProductId = prodId, Status = "Active" });
        var stock = new BranchStock
        {
            Id = batchId,
            BranchId = branchId,
            ProductId = prodId,
            BatchCode = "LOT-OK-01",
            QuantityOnHand = 20m,
            QuantityReserved = 2m,
            ExpiryDate = DateTime.UtcNow.AddDays(60)
        };
        fakeOrderRepo.BranchStocks.Add(stock);

        var service = new OrderService(fakeOrderRepo, uow, printMock.Object, tenantContext: tenantContext);

        var req = new OrderCreateRequest(
            BranchId: branchId,
            CustomerId: null,
            PaymentMethod: "CASH",
            Items: new List<OrderItemCreateDto>
            {
                new OrderItemCreateDto(ProductId: prodId, Quantity: 5, UnitPrice: 25000m, BatchId: batchId)
            }
        );

        var res = await service.CreateOrderAsync(req);
        Assert.NotNull(res);
        Assert.Equal(15m, stock.QuantityOnHand); // 20 - 5 = 15
        Assert.True(uow.SaveChangesCalled);
    }

    [Fact]
    public async Task OrderService_ProductUnitPricing_FallbackToBasePriceTimesConversionRate()
    {
        var tenantContext = new FakeTenantContext();
        var fakeOrderRepo = new FakeOrderRepository();
        var uow = new LocalUnitOfWork();
        var printMock = new Mock<IThermalPrintService>();

        var branchId = tenantContext.CurrentBranchId!.Value;
        var prodId = Guid.NewGuid();
        var unitId = Guid.NewGuid();

        fakeOrderRepo.Branches.Add(new Branch { Id = branchId, TenantId = tenantContext.CurrentTenantId, Name = "Branch 1", IsActive = true });
        // Product has base SellingPrice = 10,000, and a unit with Price = 0 (no specific unit price) and ConversionRate = 3.0
        fakeOrderRepo.Products.Add(new Product
        {
            Id = prodId,
            Name = "SP Thung",
            SellingPrice = 10000m,
            IsActive = true,
            Units = new List<ProductUnit>
            {
                new ProductUnit { Id = unitId, UnitName = "Thùng", Price = 0m, ConversionRate = 3.0m, IsDeleted = false }
            }
        });
        // BranchProduct has SellingPriceOverride = 12,000, and NO unit price override
        fakeOrderRepo.BranchProducts.Add(new BranchProduct
        {
            BranchId = branchId,
            ProductId = prodId,
            Status = "Active",
            SellingPriceOverride = 12000m,
            UnitPriceOverrides = new List<BranchProductUnitPrice>()
        });
        fakeOrderRepo.BranchStocks.Add(new BranchStock
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            ProductId = prodId,
            QuantityOnHand = 100m
        });

        var service = new OrderService(fakeOrderRepo, uow, printMock.Object, tenantContext: tenantContext);

        var req = new OrderCreateRequest(
            BranchId: branchId,
            CustomerId: null,
            PaymentMethod: "CASH",
            Items: new List<OrderItemCreateDto>
            {
                new OrderItemCreateDto(ProductId: prodId, Quantity: 2, UnitPrice: 0m, UnitId: unitId)
            }
        );

        var res = await service.CreateOrderAsync(req);
        Assert.NotNull(res);
        // Base selling is 12,000 (from branch override) * conversion 3.0 = 36,000 per unit * 2 = 72,000
        Assert.Equal(72000m, res.TotalAmount);
    }

    [Fact]
    public async Task OrderService_GiftItem_InactiveBranchProduct_AddsGiftWarningAndSkipsStockDeduction()
    {
        var tenantContext = new FakeTenantContext();
        var fakeOrderRepo = new FakeOrderRepository();
        var uow = new LocalUnitOfWork();
        var printMock = new Mock<IThermalPrintService>();

        var branchId = tenantContext.CurrentBranchId!.Value;
        var normalProdId = Guid.NewGuid();
        var giftProdId = Guid.NewGuid();

        fakeOrderRepo.Branches.Add(new Branch { Id = branchId, TenantId = tenantContext.CurrentTenantId, Name = "Branch 1", IsActive = true });
        fakeOrderRepo.Products.Add(new Product { Id = normalProdId, Name = "SP Chinh", SellingPrice = 50000m, IsActive = true });
        fakeOrderRepo.Products.Add(new Product { Id = giftProdId, Name = "SP Qua Tang", SellingPrice = 20000m, IsActive = true });
        fakeOrderRepo.BranchProducts.Add(new BranchProduct { BranchId = branchId, ProductId = normalProdId, Status = "Active" });
        fakeOrderRepo.BranchProducts.Add(new BranchProduct { BranchId = branchId, ProductId = giftProdId, Status = "Inactive" }); // Inactive!

        fakeOrderRepo.BranchStocks.Add(new BranchStock { Id = Guid.NewGuid(), BranchId = branchId, ProductId = normalProdId, QuantityOnHand = 50m });
        fakeOrderRepo.BranchStocks.Add(new BranchStock { Id = Guid.NewGuid(), BranchId = branchId, ProductId = giftProdId, QuantityOnHand = 50m });

        var service = new OrderService(fakeOrderRepo, uow, printMock.Object, tenantContext: tenantContext);

        var req = new OrderCreateRequest(
            BranchId: branchId,
            CustomerId: null,
            PaymentMethod: "CASH",
            Items: new List<OrderItemCreateDto>
            {
                new OrderItemCreateDto(ProductId: normalProdId, Quantity: 1, UnitPrice: 50000m),
                new OrderItemCreateDto(ProductId: giftProdId, Quantity: 1, UnitPrice: 20000m, IsGift: true)
            }
        );

        var res = await service.CreateOrderAsync(req);
        Assert.NotNull(res);
        Assert.NotNull(res.GiftStockWarning);
        Assert.Contains("chưa được kích hoạt tại chi nhánh", res.GiftStockWarning);
    }

    [Fact]
    public async Task OrderService_RecordsAuthorizedCashierFromShiftEligibility()
    {
        var tenantContext = new FakeTenantContext { CurrentRole = "STAFF" };
        var fakeOrderRepo = new FakeOrderRepository();
        var uow = new LocalUnitOfWork();
        var printMock = new Mock<IThermalPrintService>();
        var shiftRepoMock = new Mock<IShiftRepository>();
        var shiftServiceMock = new Mock<IShiftService>();

        var branchId = tenantContext.CurrentBranchId!.Value;
        var prodId = Guid.NewGuid();
        var shiftId = Guid.NewGuid();
        var userId = tenantContext.CurrentUserId;

        fakeOrderRepo.Branches.Add(new Branch { Id = branchId, TenantId = tenantContext.CurrentTenantId, Name = "Branch 1", IsActive = true });
        fakeOrderRepo.Products.Add(new Product { Id = prodId, Name = "SP 1", SellingPrice = 50000m, IsActive = true });
        fakeOrderRepo.BranchProducts.Add(new BranchProduct { BranchId = branchId, ProductId = prodId, Status = "Active" });
        fakeOrderRepo.BranchStocks.Add(new BranchStock { Id = Guid.NewGuid(), BranchId = branchId, ProductId = prodId, QuantityOnHand = 50m });

        var activeShift = new ShiftZReport
        {
            Id = shiftId,
            BranchId = branchId,
            Status = ShiftState.Open,
            CashierUserId = userId
        };

        shiftRepoMock.Setup(r => r.GetActiveShiftAsync(branchId, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(activeShift);
        const string employeeName = "Pham Thu Ngan Moi";
        shiftServiceMock.Setup(r => r.CheckCashierShiftEligibilityAsync(branchId, userId, "STAFF", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CashierShiftEligibilityDto(true, false, "STAFF", employeeName, null, null));

        var service = new OrderService(fakeOrderRepo, uow, printMock.Object, shiftRepository: shiftRepoMock.Object,
            tenantContext: tenantContext, shiftService: shiftServiceMock.Object);

        var req = new OrderCreateRequest(
            BranchId: branchId,
            CustomerId: null,
            PaymentMethod: "CASH",
            Items: new List<OrderItemCreateDto>
            {
                new OrderItemCreateDto(ProductId: prodId, Quantity: 1, UnitPrice: 50000m)
            },
            ShiftId: shiftId,
            CashierName: employeeName
        );

        var res = await service.CreateOrderAsync(req);
        Assert.NotNull(res);
        Assert.Equal(employeeName, res.CashierName);
        shiftServiceMock.Verify(r => r.RecordParticipantAsync(shiftId, userId, employeeName, employeeName, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task OrderService_CreatePreOrderAsync_NegativeDeposit_ThrowsInvalidOperationException()
    {
        var tenantContext = new FakeTenantContext();
        var fakeOrderRepo = new FakeOrderRepository();
        var uow = new LocalUnitOfWork();
        var printMock = new Mock<IThermalPrintService>();

        var branchId = tenantContext.CurrentBranchId!.Value;
        var customerId = Guid.NewGuid();
        var prodId = Guid.NewGuid();

        fakeOrderRepo.Branches.Add(new Branch { Id = branchId, TenantId = tenantContext.CurrentTenantId, Name = "Branch 1", IsActive = true });
        fakeOrderRepo.Customers.Add(new Customer { Id = customerId, Name = "Khach Hang A" });
        fakeOrderRepo.Products.Add(new Product { Id = prodId, Name = "SP Pre", SellingPrice = 100000m, IsActive = true });
        fakeOrderRepo.BranchProducts.Add(new BranchProduct { BranchId = branchId, ProductId = prodId, Status = "Active" });

        var service = new OrderService(fakeOrderRepo, uow, printMock.Object, tenantContext: tenantContext);

        var req = new PreOrderCreateRequest(
            BranchId: branchId,
            CustomerId: customerId,
            Items: new List<OrderItemCreateDto> { new OrderItemCreateDto(ProductId: prodId, Quantity: 1, UnitPrice: 100000m) },
            DepositAmount: -5000m, // Negative deposit!
            ExpectedPickupDate: DateTime.UtcNow.AddDays(3)
        );

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreatePreOrderAsync(req));
        Assert.Contains("Tiền đặt cọc không được là số âm", ex.Message);
    }

    [Fact]
    public async Task OrderService_CreatePreOrderAsync_PromoSummaryLongerThan300Chars_Truncated()
    {
        var tenantContext = new FakeTenantContext();
        var fakeOrderRepo = new FakeOrderRepository();
        var uow = new LocalUnitOfWork();
        var printMock = new Mock<IThermalPrintService>();

        var branchId = tenantContext.CurrentBranchId!.Value;
        var customerId = Guid.NewGuid();
        var prodId = Guid.NewGuid();

        fakeOrderRepo.Branches.Add(new Branch { Id = branchId, TenantId = tenantContext.CurrentTenantId, Name = "Branch 1", IsActive = true });
        fakeOrderRepo.Customers.Add(new Customer { Id = customerId, Name = "Khach Hang A" });
        fakeOrderRepo.Products.Add(new Product { Id = prodId, Name = "SP Pre 2", SellingPrice = 100000m, IsActive = true });
        fakeOrderRepo.BranchProducts.Add(new BranchProduct { BranchId = branchId, ProductId = prodId, Status = "Active" });
        fakeOrderRepo.BranchStocks.Add(new BranchStock { Id = Guid.NewGuid(), BranchId = branchId, ProductId = prodId, QuantityOnHand = 10m });

        var service = new OrderService(fakeOrderRepo, uow, printMock.Object, tenantContext: tenantContext);

        var longSummary = new string('A', 350);
        var req = new PreOrderCreateRequest(
            BranchId: branchId,
            CustomerId: customerId,
            Items: new List<OrderItemCreateDto> { new OrderItemCreateDto(ProductId: prodId, Quantity: 1, UnitPrice: 100000m) },
            DepositAmount: 20000m,
            ExpectedPickupDate: DateTime.UtcNow.AddDays(3),
            AppliedPromotionId: Guid.NewGuid(),
            AppliedPromotionSummary: longSummary
        );

        var res = await service.CreatePreOrderAsync(req);
        Assert.NotNull(res);
        var savedOrder = fakeOrderRepo.Orders.Last();
        Assert.NotNull(savedOrder.AppliedPromotionSummary);
        Assert.Equal(300, savedOrder.AppliedPromotionSummary.Length);
    }

    [Fact]
    public async Task OrderService_ProcessReturnExchangeAsync_SettlementMethodDebt_IncreasesCustomerDebtAndSetsDebtStatus()
    {
        var tenantContext = new FakeTenantContext();
        var fakeOrderRepo = new FakeOrderRepository();
        var uow = new LocalUnitOfWork();
        var printMock = new Mock<IThermalPrintService>();

        var branchId = tenantContext.CurrentBranchId!.Value;
        var customerId = Guid.NewGuid();
        var originalOrderId = Guid.NewGuid();
        var oldProdId = Guid.NewGuid();
        var newProdId = Guid.NewGuid();

        var customer = new Customer { Id = customerId, Name = "Khach Co No", TotalDebt = 50000m };
        fakeOrderRepo.Customers.Add(customer);
        fakeOrderRepo.Branches.Add(new Branch { Id = branchId, TenantId = tenantContext.CurrentTenantId, Name = "Branch 1", IsActive = true });

        var oldProd = new Product { Id = oldProdId, Name = "SP Cu", SellingPrice = 100000m, IsActive = true };
        var newProd = new Product { Id = newProdId, Name = "SP Moi", SellingPrice = 180000m, IsActive = true };
        fakeOrderRepo.Products.Add(oldProd);
        fakeOrderRepo.Products.Add(newProd);
        fakeOrderRepo.BranchProducts.Add(new BranchProduct { BranchId = branchId, ProductId = oldProdId, Status = "Active" });
        fakeOrderRepo.BranchProducts.Add(new BranchProduct { BranchId = branchId, ProductId = newProdId, Status = "Active" });
        fakeOrderRepo.BranchStocks.Add(new BranchStock { Id = Guid.NewGuid(), BranchId = branchId, ProductId = oldProdId, QuantityOnHand = 10m });
        fakeOrderRepo.BranchStocks.Add(new BranchStock { Id = Guid.NewGuid(), BranchId = branchId, ProductId = newProdId, QuantityOnHand = 10m });

        var orderDetailId = Guid.NewGuid();
        var originalOrder = new Order
        {
            Id = originalOrderId,
            BranchId = branchId,
            CustomerId = customerId,
            Status = "Completed",
            OrderDate = DateTime.UtcNow.AddDays(-1),
            TotalAmount = 100000m,
            FinalAmount = 100000m,
            Details = new List<OrderDetail>
            {
                new OrderDetail
                {
                    Id = orderDetailId,
                    ProductId = oldProdId,
                    Quantity = 1,
                    UnitPrice = 100000m,
                    ActualPrice = 100000m,
                    TotalLineAmount = 100000m
                }
            }
        };
        fakeOrderRepo.Orders.Add(originalOrder);

        var service = new OrderService(fakeOrderRepo, uow, printMock.Object, tenantContext: tenantContext);

        // Exchange: return old item (100k credit), take new item (180k debit). Net amount = +80k. SettlementMethod = "DEBT"
        var req = new ReturnExchangeRequest(
            ReturnedItems: new List<ReturnItemDto> { new ReturnItemDto(oldProdId, 1, 100000m, "Restock", orderDetailId) },
            NewItems: new List<OrderItemCreateDto> { new OrderItemCreateDto(ProductId: newProdId, Quantity: 1, UnitPrice: 180000m) },
            SettlementMethod: "DEBT"
        );

        var res = await service.ProcessReturnExchangeAsync(originalOrderId, req);
        Assert.NotNull(res);
        Assert.Equal(130000m, customer.TotalDebt); // 50,000 + 80,000 = 130,000!
        var exchangeOrder = fakeOrderRepo.Orders.Last();
        Assert.Equal("DEBT", exchangeOrder.PaymentStatus);
    }

    [Fact]
    public async Task OrderService_ProcessReturnExchangeAsync_SettlementMethodReduceDebt_DecreasesCustomerDebt()
    {
        var tenantContext = new FakeTenantContext();
        var fakeOrderRepo = new FakeOrderRepository();
        var uow = new LocalUnitOfWork();
        var printMock = new Mock<IThermalPrintService>();

        var branchId = tenantContext.CurrentBranchId!.Value;
        var customerId = Guid.NewGuid();
        var originalOrderId = Guid.NewGuid();
        var oldProdId = Guid.NewGuid();
        var newProdId = Guid.NewGuid();

        var customer = new Customer { Id = customerId, Name = "Khach Tra Bot", TotalDebt = 100000m };
        fakeOrderRepo.Customers.Add(customer);
        fakeOrderRepo.Branches.Add(new Branch { Id = branchId, TenantId = tenantContext.CurrentTenantId, Name = "Branch 1", IsActive = true });

        var oldProd = new Product { Id = oldProdId, Name = "SP Gia Cao", SellingPrice = 150000m, IsActive = true };
        var newProd = new Product { Id = newProdId, Name = "SP Gia Thap", SellingPrice = 80000m, IsActive = true };
        fakeOrderRepo.Products.Add(oldProd);
        fakeOrderRepo.Products.Add(newProd);
        fakeOrderRepo.BranchProducts.Add(new BranchProduct { BranchId = branchId, ProductId = oldProdId, Status = "Active" });
        fakeOrderRepo.BranchProducts.Add(new BranchProduct { BranchId = branchId, ProductId = newProdId, Status = "Active" });
        fakeOrderRepo.BranchStocks.Add(new BranchStock { Id = Guid.NewGuid(), BranchId = branchId, ProductId = oldProdId, QuantityOnHand = 10m });
        fakeOrderRepo.BranchStocks.Add(new BranchStock { Id = Guid.NewGuid(), BranchId = branchId, ProductId = newProdId, QuantityOnHand = 10m });

        var orderDetailId = Guid.NewGuid();
        var originalOrder = new Order
        {
            Id = originalOrderId,
            BranchId = branchId,
            CustomerId = customerId,
            Status = "Completed",
            OrderDate = DateTime.UtcNow.AddDays(-1),
            TotalAmount = 150000m,
            FinalAmount = 150000m,
            Details = new List<OrderDetail>
            {
                new OrderDetail
                {
                    Id = orderDetailId,
                    ProductId = oldProdId,
                    Quantity = 1,
                    UnitPrice = 150000m,
                    ActualPrice = 150000m,
                    TotalLineAmount = 150000m
                }
            }
        };
        fakeOrderRepo.Orders.Add(originalOrder);

        var service = new OrderService(fakeOrderRepo, uow, printMock.Object, tenantContext: tenantContext);

        // Exchange: return 150k, buy 80k -> net = -70k. SettlementMethod = "REDUCE_DEBT"
        var req = new ReturnExchangeRequest(
            ReturnedItems: new List<ReturnItemDto> { new ReturnItemDto(oldProdId, 1, 150000m, "Restock", orderDetailId) },
            NewItems: new List<OrderItemCreateDto> { new OrderItemCreateDto(ProductId: newProdId, Quantity: 1, UnitPrice: 80000m) },
            SettlementMethod: "REDUCE_DEBT"
        );

        var res = await service.ProcessReturnExchangeAsync(originalOrderId, req);
        Assert.NotNull(res);
        Assert.Equal(30000m, customer.TotalDebt); // 100,000 - 70,000 = 30,000!
    }
}
