using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation;
using Moq;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.PosOrders;
using MT_GRMS.Application.PosOrders.Dtos;
using MT_GRMS.Application.PosShifts;
using MT_GRMS.Application.PosShifts.Dtos;
using MT_GRMS.Application.Promotions;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using Xunit;

namespace MT_GRMS.UnitTests;

public class PosOrderServiceExtendedTests
{
    private readonly Mock<IOrderRepository> _orderRepoMock = new();
    private readonly Mock<IUnitOfWork> _uowMock = new();
    private readonly Mock<ITenantContext> _tenantContextMock = new();
    private readonly Mock<IShiftRepository> _shiftRepoMock = new();
    private readonly Mock<IShiftService> _shiftServiceMock = new();
    private readonly Mock<IPromotionRepository> _promotionRepoMock = new();

    private readonly Guid _branchId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly Guid _customerId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private readonly Guid _productId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    public PosOrderServiceExtendedTests()
    {
        _tenantContextMock.Setup(t => t.CurrentTenantId).Returns("tenant-01");
        _tenantContextMock.Setup(t => t.CurrentUserId).Returns(Guid.NewGuid());
        _tenantContextMock.Setup(t => t.CurrentRole).Returns("CASHIER");
        _tenantContextMock.Setup(t => t.CurrentBranchId).Returns(_branchId);

        _uowMock.Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<OrderResponse>>>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<System.Data.IsolationLevel>()))
            .Returns((Func<CancellationToken, Task<OrderResponse>> op, CancellationToken ct, System.Data.IsolationLevel _) => op(ct));

        _orderRepoMock.Setup(r => r.GetBranchByIdAsync(_branchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Branch { Id = _branchId, TenantId = "tenant-01", Name = "Branch 1", IsActive = true });

        var testProd = new Product
        {
            Id = _productId,
            TenantId = "tenant-01",
            BranchId = _branchId,
            ProductCode = "P01",
            Name = "Test Product",
            Units = { new ProductUnit { UnitName = "Cái", ConversionRate = 1m, Price = 10000m, IsBaseUnit = true } },
            Status = ProductStatus.Active
        };

        _orderRepoMock.Setup(r => r.GetProductsByIdsAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { { _productId, testProd } });

        _orderRepoMock.Setup(r => r.GetBranchStocksForProductFefoAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock>
            {
                new() { Id = Guid.NewGuid(), BranchId = _branchId, ProductId = _productId, QuantityOnHand = 100m }
            });

        _shiftRepoMock.Setup(s => s.GetActiveShiftAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShiftZReport { Id = Guid.NewGuid(), BranchId = _branchId, Status = ShiftState.Open });

        _shiftServiceMock.Setup(s => s.CheckCashierShiftEligibilityAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CashierShiftEligibilityDto(true, false, "CASHIER", "Cashier 01", null, null));

        _orderRepoMock.Setup(r => r.GetCustomerByIdAsync(_customerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Customer { Id = _customerId, CustomerCode = "CUST01", Name = "Nguyen Van A", TenantId = "tenant-01" });

        _orderRepoMock.Setup(r => r.GetOrderWithDetailsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => new Order
            {
                Id = id,
                BranchId = _branchId,
                TenantId = "tenant-01",
                OrderCode = "ORD001",
                Status = "Completed",
                Details = new List<OrderDetail>
                {
                    new OrderDetail
                    {
                        Id = Guid.NewGuid(),
                        OrderId = id,
                        ProductId = _productId,
                        Quantity = 5,
                        UnitPrice = 10000m,
                        ActualPrice = 10000m,
                        IsGift = false
                    }
                }
            });
    }

    private OrderService CreateService(ICashbookService? cashbookService = null)
    {
        return new OrderService(
            _orderRepoMock.Object,
            _uowMock.Object,
            cashbookService: cashbookService,
            validator: null,
            shiftRepository: _shiftRepoMock.Object,
            tenantContext: _tenantContextMock.Object,
            shiftService: _shiftServiceMock.Object,
            promotionRepository: _promotionRepoMock.Object);
    }

    [Fact]
    public async Task CreateOrderAsync_EmptyCart_ThrowsValidationException()
    {
        var service = CreateService();
        var req = new OrderCreateRequest(
            BranchId: _branchId,
            CustomerId: null,
            PaymentMethod: "CASH",
            Items: new List<OrderItemCreateDto>()
        );

        var ex = await Assert.ThrowsAsync<ValidationException>(() => service.CreateOrderAsync(req));
        Assert.Contains("Giỏ hàng không được để trống", ex.Message);
    }

    [Fact]
    public async Task CreateOrderAsync_CartOnlyGifts_ThrowsValidationException()
    {
        var service = CreateService();
        var req = new OrderCreateRequest(
            BranchId: _branchId,
            CustomerId: null,
            PaymentMethod: "CASH",
            Items: new List<OrderItemCreateDto>
            {
                new(_productId, 1, 0m, IsGift: true)
            }
        );

        var ex = await Assert.ThrowsAsync<ValidationException>(() => service.CreateOrderAsync(req));
        Assert.Contains("bắt buộc phải có ít nhất 1 mặt hàng mua trả tiền", ex.Message);
    }

    [Fact]
    public async Task CreateOrderAsync_ShiftClosing_ThrowsShiftClosingLockdown()
    {
        var shiftId = Guid.NewGuid();
        _shiftRepoMock.Setup(s => s.GetActiveShiftAsync(_branchId, null, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShiftZReport { Id = shiftId, BranchId = _branchId, Status = ShiftState.Closing });

        var service = CreateService();
        var req = new OrderCreateRequest(
            BranchId: _branchId,
            CustomerId: null,
            PaymentMethod: "CASH",
            Items: new List<OrderItemCreateDto> { new(_productId, 1, 10000m) }
        );

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateOrderAsync(req));
        Assert.Equal("SHIFT_CLOSING_LOCKDOWN", ex.ErrorCode);
    }

    [Fact]
    public async Task CreateOrderAsync_ShiftClosedOrInvalid_ThrowsBusinessException()
    {
        var shiftId = Guid.NewGuid();
        _shiftRepoMock.Setup(s => s.GetActiveShiftAsync(_branchId, null, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShiftZReport { Id = shiftId, BranchId = _branchId, Status = ShiftState.Closed });

        var service = CreateService();
        var req = new OrderCreateRequest(
            BranchId: _branchId,
            CustomerId: null,
            PaymentMethod: "CASH",
            Items: new List<OrderItemCreateDto> { new(_productId, 1, 10000m) },
            ShiftId: Guid.NewGuid() // different shift ID
        );

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateOrderAsync(req));
        Assert.Equal("SHIFT_CLOSED_OR_INVALID", ex.ErrorCode);
    }

    [Fact]
    public async Task CreateOrderAsync_DebtWithoutCustomer_ThrowsInvalidOperation()
    {
        _shiftRepoMock.Setup(s => s.GetActiveShiftAsync(_branchId, null, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShiftZReport { Id = Guid.NewGuid(), BranchId = _branchId, Status = ShiftState.Open });

        var service = CreateService();
        var req = new OrderCreateRequest(
            BranchId: _branchId,
            CustomerId: null,
            PaymentMethod: "DEBT",
            Items: new List<OrderItemCreateDto> { new(_productId, 1, 10000m) }
        );

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateOrderAsync(req));
        Assert.Contains("Bán nợ (ghi sổ) bắt buộc phải chọn thông tin khách hàng", ex.Message);
    }

    [Fact]
    public async Task CreateOrderAsync_DebtCustomerNotFound_ThrowsInvalidOperation()
    {
        _tenantContextMock.Setup(t => t.CurrentRole).Returns("STORE_OWNER");
        _shiftRepoMock.Setup(s => s.GetActiveShiftAsync(_branchId, null, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShiftZReport { Id = Guid.NewGuid(), BranchId = _branchId, Status = ShiftState.Open });

        _orderRepoMock.Setup(r => r.GetCustomerByIdAsync(_customerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Customer?)null);

        var service = CreateService();
        var req = new OrderCreateRequest(
            BranchId: _branchId,
            CustomerId: _customerId,
            PaymentMethod: "DEBT",
            Items: new List<OrderItemCreateDto> { new(_productId, 1, 10000m) }
        );

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateOrderAsync(req));
        Assert.Contains("không tồn tại", ex.Message);
    }

    [Fact]
    public async Task CreateOrderAsync_CashierNotAllowedDebt_ThrowsUnauthorizedAccessException()
    {
        _tenantContextMock.Setup(t => t.CurrentRole).Returns("CASHIER");
        _shiftRepoMock.Setup(s => s.GetActiveShiftAsync(_branchId, null, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShiftZReport { Id = Guid.NewGuid(), BranchId = _branchId, Status = ShiftState.Open });

        _orderRepoMock.Setup(r => r.GetCustomerByIdAsync(_customerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Customer { Id = _customerId, Name = "Khách A", TenantId = "tenant-01" });

        var service = CreateService();
        var req = new OrderCreateRequest(
            BranchId: _branchId,
            CustomerId: _customerId,
            PaymentMethod: "DEBT",
            Items: new List<OrderItemCreateDto> { new(_productId, 1, 10000m) }
        );

        var ex = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.CreateOrderAsync(req));
        Assert.Contains("Chỉ Chủ cửa hàng mới có quyền bán nợ", ex.Message);
    }


    [Fact]
    public async Task ProcessReturnExchangeAsync_NegativeDiscountOnNewItem_ThrowsInvalidOperation()
    {
        var service = CreateService();
        var dummyOrderId = Guid.NewGuid();
        var req = new ReturnExchangeRequest(
            ReturnedItems: new List<ReturnItemDto> { new(_productId, 1, 10000m) },
            NewItems: new List<OrderItemCreateDto> { new(_productId, 1, 10000m, DiscountAmount: -500m) },
            SettlementMethod: "CASH",
            Reason: "Test"
        );

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ProcessReturnExchangeAsync(dummyOrderId, req));
        Assert.Contains("Chiết khấu sản phẩm đổi mới không được âm", ex.Message);
    }

    [Fact]
    public async Task ProcessReturnExchangeAsync_InvalidConversionRate_ThrowsInvalidOperation()
    {
        var service = CreateService();
        var dummyOrderId = Guid.NewGuid();
        var req = new ReturnExchangeRequest(
            ReturnedItems: new List<ReturnItemDto> { new(_productId, 1, 10000m) },
            NewItems: new List<OrderItemCreateDto> { new(_productId, 1, 10000m, ConversionRate: -1m) },
            SettlementMethod: "CASH",
            Reason: "Test"
        );

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ProcessReturnExchangeAsync(dummyOrderId, req));
        Assert.Contains("Hệ số quy đổi", ex.Message);
    }

    [Fact]
    public async Task ProcessReturnExchangeAsync_NewProductNotFound_ThrowsInvalidOperation()
    {
        var service = CreateService();
        var dummyOrderId = Guid.NewGuid();
        var unknownProdId = Guid.NewGuid();
        var req = new ReturnExchangeRequest(
            ReturnedItems: new List<ReturnItemDto> { new(_productId, 1, 10000m) },
            NewItems: new List<OrderItemCreateDto> { new(unknownProdId, 1, 10000m) },
            SettlementMethod: "CASH",
            Reason: "Test"
        );

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ProcessReturnExchangeAsync(dummyOrderId, req));
        Assert.Contains("không tồn tại", ex.Message);
    }

    [Fact]
    public async Task CreateOrderAsync_ShiftInClosingState_ThrowsBusinessException()
    {
        var service = CreateService();
        var shiftId = Guid.NewGuid();
        var closingShift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = "tenant-01",
            BranchId = _branchId,
            Status = ShiftState.Closing
        };
        _shiftRepoMock.Setup(s => s.GetActiveShiftAsync(_branchId, It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(closingShift);
        _shiftRepoMock.Setup(s => s.GetByIdAsync(shiftId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(closingShift);

        var req = new OrderCreateRequest(
            BranchId: _branchId,
            ShiftId: shiftId,
            CustomerId: null,
            Items: new List<OrderItemCreateDto> { new(_productId, 1, 10000m) },
            PaymentMethod: "CASH"
        );

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateOrderAsync(req));
        Assert.Equal("SHIFT_CLOSING_LOCKDOWN", ex.ErrorCode);
    }

    [Fact]
    public async Task CreateOrderAsync_CashierNotEligible_ThrowsBusinessException()
    {
        var service = CreateService();
        var shiftId = Guid.NewGuid();
        var openShift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = "tenant-01",
            BranchId = _branchId,
            Status = ShiftState.Open
        };
        _shiftRepoMock.Setup(s => s.GetActiveShiftAsync(_branchId, It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(openShift);
        _shiftRepoMock.Setup(s => s.GetByIdAsync(shiftId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(openShift);

        _shiftServiceMock.Setup(s => s.CheckCashierShiftEligibilityAsync(
                _branchId, It.IsAny<Guid>(), "CASHIER", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CashierShiftEligibilityDto(
                false, false, "CASHIER", "Staff A", "Không có lịch làm việc", null, false, false, null));

        var req = new OrderCreateRequest(
            BranchId: _branchId,
            ShiftId: shiftId,
            CustomerId: null,
            Items: new List<OrderItemCreateDto> { new(_productId, 1, 10000m) },
            PaymentMethod: "CASH"
        );

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateOrderAsync(req));
        Assert.Equal("EMPLOYEE_NOT_SCHEDULED", ex.ErrorCode);
    }

    [Fact]
    public async Task ProcessReturnExchangeAsync_DiscountExceedsLineAmount_ThrowsInvalidOperation()
    {
        var service = CreateService();
        var dummyOrderId = Guid.NewGuid();
        var req = new ReturnExchangeRequest(
            ReturnedItems: new List<ReturnItemDto> { new(_productId, 1, 10000m) },
            NewItems: new List<OrderItemCreateDto> { new(_productId, 1, 10000m, DiscountAmount: 15000m) },
            SettlementMethod: "CASH",
            Reason: "Test"
        );

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ProcessReturnExchangeAsync(dummyOrderId, req));
        Assert.Contains("không được vượt quá thành tiền", ex.Message);
    }

    [Fact]
    public async Task ProcessReturnExchangeAsync_NegativeReturnUnitPrice_ThrowsInvalidOperation()
    {
        var service = CreateService();
        var dummyOrderId = Guid.NewGuid();
        var req = new ReturnExchangeRequest(
            ReturnedItems: new List<ReturnItemDto> { new(_productId, 1, -5000m) },
            NewItems: new List<OrderItemCreateDto> { new(_productId, 1, 10000m) },
            SettlementMethod: "CASH",
            Reason: "Test"
        );

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ProcessReturnExchangeAsync(dummyOrderId, req));
        Assert.Contains("Đơn giá hàng trả không được âm", ex.Message);
    }




    [Fact]
    public async Task ProcessReturnExchangeAsync_RecordsReturnedAmountOnlyOnDtOrder()
    {
        _tenantContextMock.Setup(t => t.CurrentRole).Returns("STORE_OWNER");
        _uowMock.Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<OrderResponse>>>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<System.Data.IsolationLevel>()))
            .Returns((Func<CancellationToken, Task<OrderResponse>> op, CancellationToken ct, System.Data.IsolationLevel _) => op(ct));
        _shiftRepoMock.Setup(s => s.GetActiveShiftAsync(_branchId, It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ShiftZReport?)null);

        var originalOrderId = Guid.NewGuid();
        var detailId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var originalOrder = new Order
        {
            Id = originalOrderId,
            BranchId = _branchId,
            TenantId = "tenant-01",
            OrderCode = "HD261125999",
            Status = "Completed",
            PaymentMethod = "CASH",
            FinalAmount = 20000m,
            ReturnedAmount = 0m,
            Details = new List<OrderDetail>
            {
                new()
                {
                    Id = detailId,
                    OrderId = originalOrderId,
                    ProductId = _productId,
                    ProductName = "Test Product",
                    BatchId = batchId,
                    BatchCode = "LOT-TEST-01",
                    Quantity = 2,
                    UnitPrice = 10000m,
                    ActualPrice = 10000m,
                    UnitName = "Cái",
                    ConversionRate = 1m
                }
            }
        };

        _orderRepoMock.Setup(r => r.GetOrderWithDetailsAsync(originalOrderId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(originalOrder);
        _orderRepoMock.Setup(r => r.GetBranchStockByIdAsync(_branchId, _productId, batchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BranchStock
            {
                Id = batchId,
                BranchId = _branchId,
                ProductId = _productId,
                BatchCode = "LOT-TEST-01",
                QuantityOnHand = 10m
            });

        Order? capturedExchangeOrder = null;
        _orderRepoMock.Setup(r => r.AddAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()))
            .Callback<Order, CancellationToken>((o, _) => capturedExchangeOrder = o)
            .Returns(Task.CompletedTask);

        var service = CreateService();
        var req = new ReturnExchangeRequest(
            ReturnedItems: new List<ReturnItemDto> { new(_productId, 1, 10000m, OrderDetailId: detailId) },
            NewItems: new List<OrderItemCreateDto>(),
            SettlementMethod: "CASH",
            Reason: "Khách đổi ý",
            CashFundSource: "SAFE"
        );

        await service.ProcessReturnExchangeAsync(originalOrderId, req);

        Assert.NotNull(capturedExchangeOrder);
        Assert.Equal(10000m, capturedExchangeOrder!.ReturnedAmount);
        Assert.Equal(0m, originalOrder.ReturnedAmount);
        Assert.Contains("[HÀNG TRẢ:", capturedExchangeOrder.Note);
        Assert.Contains("[LÝ DO: Khách đổi ý]", capturedExchangeOrder.Note);
    }

    [Theory]
    [InlineData(true, 0, 48000)]
    [InlineData(true, 1, 40000)]
    [InlineData(false, 0, 0)]
    public async Task ProcessReturnExchangeAsync_ReturnEntireSplitBatch_UsesExactBaseQuantity(bool returnEntireBatch, int previouslyReturned, int expectedRefund)
    {
        _tenantContextMock.Setup(t => t.CurrentRole).Returns("STORE_OWNER");
        _uowMock.Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<OrderResponse>>>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<System.Data.IsolationLevel>()))
            .Returns((Func<CancellationToken, Task<OrderResponse>> op, CancellationToken ct, System.Data.IsolationLevel _) => op(ct));
        _shiftRepoMock.Setup(s => s.GetActiveShiftAsync(_branchId, It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ShiftZReport?)null);

        var originalOrderId = Guid.NewGuid();
        var detailId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var secondBatchId = Guid.NewGuid();
        var originalOrder = new Order
        {
            Id = originalOrderId,
            BranchId = _branchId,
            TenantId = "tenant-01",
            OrderCode = "HD261125999",
            Status = "Completed",
            PaymentMethod = "CASH",
            FinalAmount = 20000m,
            ReturnedAmount = 0m,
            Details = new List<OrderDetail>
            {
                new()
                {
                    Id = detailId,
                    OrderId = originalOrderId,
                    ProductId = _productId,
                    ProductName = "Test Product",
                    BatchId = batchId,
                    BatchCode = "LOT-TEST-01",
                    Quantity = 1,
                    UnitPrice = 48000m,
                    ActualPrice = 48000m,
                    UnitName = "Cái",
                    ConversionRate = 6m,
                    StockAllocationsJson = System.Text.Json.JsonSerializer.Serialize(new[]
                    {
                        new { BranchStockId = batchId, QuantityBase = 2m, ReturnedBase = (decimal)previouslyReturned, CostPerBase = 100m },
                        new { BranchStockId = secondBatchId, QuantityBase = 4m, ReturnedBase = 0m, CostPerBase = 100m }
                    })
                }
            }
        };

        _orderRepoMock.Setup(r => r.GetOrderWithDetailsAsync(originalOrderId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(originalOrder);
        _orderRepoMock.Setup(r => r.GetBranchStockByIdAsync(_branchId, _productId, batchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BranchStock
            {
                Id = batchId,
                BranchId = _branchId,
                ProductId = _productId,
                BatchCode = "LOT-TEST-01",
                QuantityOnHand = 10m
            });

        var secondStock = new BranchStock { Id = secondBatchId, BranchId = _branchId, ProductId = _productId, QuantityOnHand = 0m };
        _orderRepoMock.Setup(r => r.GetBranchStockByIdAsync(_branchId, _productId, secondBatchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(secondStock);
        Order? capturedExchangeOrder = null;
        _orderRepoMock.Setup(r => r.AddAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()))
            .Callback<Order, CancellationToken>((o, _) => capturedExchangeOrder = o)
            .Returns(Task.CompletedTask);

        var service = CreateService();
        var req = new ReturnExchangeRequest(
            ReturnedItems: new List<ReturnItemDto> { new(_productId, 0.333m, 48000m, OrderDetailId: detailId, BatchId: batchId, ReturnEntireBatch: returnEntireBatch), new(_productId, 0.667m, 48000m, OrderDetailId: detailId, BatchId: secondBatchId, ReturnEntireBatch: returnEntireBatch) },
            NewItems: new List<OrderItemCreateDto>(),
            SettlementMethod: "CASH",
            Reason: "Khách đổi ý",
            CashFundSource: "SAFE"
        );

        if (!returnEntireBatch)
        {
            var error = await Assert.ThrowsAsync<BusinessException>(() => service.ProcessReturnExchangeAsync(originalOrderId, req));
            Assert.Equal("RETURN_BATCH_QUANTITY", error.ErrorCode);
            return;
        }
        await service.ProcessReturnExchangeAsync(originalOrderId, req);

        Assert.Equal(4m, secondStock.QuantityOnHand);
        Assert.Equal((6m - previouslyReturned) * 100m, capturedExchangeOrder!.ReturnedCogs);
        Assert.NotNull(capturedExchangeOrder);
        Assert.Equal((decimal)expectedRefund, capturedExchangeOrder!.ReturnedAmount);
        Assert.Equal(0m, originalOrder.ReturnedAmount);
        Assert.Contains("[HÀNG TRẢ:", capturedExchangeOrder.Note);
        Assert.Contains("[LÝ DO: Khách đổi ý]", capturedExchangeOrder.Note);
    }

    [Fact]
    public async Task ProcessReturnExchangeAsync_WhenParentIsDtOrder_DoesNotOverwriteParentReturnedAmount_AndFallsBackProductName()
    {
        _tenantContextMock.Setup(t => t.CurrentRole).Returns("STORE_OWNER");
        _uowMock.Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<OrderResponse>>>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<System.Data.IsolationLevel>()))
            .Returns((Func<CancellationToken, Task<OrderResponse>> op, CancellationToken ct, System.Data.IsolationLevel _) => op(ct));
        _shiftRepoMock.Setup(s => s.GetActiveShiftAsync(_branchId, It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ShiftZReport?)null);

        var parentDtId = Guid.NewGuid();
        var detailId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var parentDtOrder = new Order
        {
            Id = parentDtId,
            BranchId = _branchId,
            TenantId = "tenant-01",
            OrderCode = "DT261125194055482",
            Status = "Completed",
            PaymentMethod = "CASH",
            TotalAmount = 116000m,
            FinalAmount = 51000m,
            ReturnedAmount = 65000m,
            Details = new List<OrderDetail>
            {
                new()
                {
                    Id = detailId,
                    OrderId = parentDtId,
                    ProductId = _productId,
                    ProductName = null!,
                    Product = new Product { Id = _productId, Name = "Nước ngọt Coca-Cola Sleek 320ml", BaseUnit = "Lon" },
                    BatchId = batchId,
                    BatchCode = "LOT-COCA-01",
                    Quantity = 2,
                    UnitPrice = 58000m,
                    ActualPrice = 58000m,
                    UnitName = "Lốc 6 lon",
                    ConversionRate = 6m
                }
            }
        };

        _orderRepoMock.Setup(r => r.GetOrderWithDetailsAsync(parentDtId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(parentDtOrder);
        _orderRepoMock.Setup(r => r.GetBranchStockByIdAsync(_branchId, _productId, batchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BranchStock
            {
                Id = batchId,
                BranchId = _branchId,
                ProductId = _productId,
                BatchCode = "LOT-COCA-01",
                QuantityOnHand = 20m
            });

        Order? capturedChildDt = null;
        _orderRepoMock.Setup(r => r.AddAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()))
            .Callback<Order, CancellationToken>((o, _) => capturedChildDt = o)
            .Returns(Task.CompletedTask);

        var service = CreateService();
        var req = new ReturnExchangeRequest(
            ReturnedItems: new List<ReturnItemDto> { new(_productId, 1, 58000m, OrderDetailId: detailId) },
            NewItems: new List<OrderItemCreateDto>(),
            SettlementMethod: "CASH",
            Reason: "CHANGE_MIND",
            CashFundSource: "SAFE"
        );

        await service.ProcessReturnExchangeAsync(parentDtId, req);

        // R5-BUG-02: Không cộng dồn ReturnedAmount lên phiếu DT cha (giữ nguyên 65.000 đ)
        Assert.Equal(65000m, parentDtOrder.ReturnedAmount);
        // R5-BUG-04: Fallback sang origDetail.Product.Name thay vì "Sản phẩm"
        Assert.NotNull(capturedChildDt);
        Assert.Contains("Nước ngọt Coca-Cola Sleek 320ml", capturedChildDt!.Note);
        Assert.DoesNotContain("[HÀNG TRẢ: Sản phẩm x", capturedChildDt.Note);
    }




    [Fact]
    public async Task CreatePosOrder_GiftItem_UsesProductCostPrice()
    {
        var giftProductId = Guid.NewGuid();
        var prod = new Product { Id = _productId, TenantId = "tenant-01", BranchId = _branchId, ProductCode = "P01", Name = "Main Item", Units = { new ProductUnit { UnitName = "Cái", ConversionRate = 1m, Price = 20000m, IsBaseUnit = true } }, CostPrice = 15000m, BaseUnit = "Lon", Status = ProductStatus.Active };
        var giftProd = new Product { Id = giftProductId, TenantId = "tenant-01", BranchId = _branchId, ProductCode = "G01", Name = "Gift Item", Units = { new ProductUnit { UnitName = "Cái", ConversionRate = 1m, Price = 10000m, IsBaseUnit = true } }, CostPrice = 7500m, BaseUnit = "Lon", Status = ProductStatus.Active };

        _orderRepoMock.Setup(r => r.GetProductsByIdsAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { { _productId, prod }, { giftProductId, giftProd } });
        _orderRepoMock.Setup(r => r.GetBranchStocksForProductFefoAsync(_branchId, _productId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { new() { Id = Guid.NewGuid(), BranchId = _branchId, ProductId = _productId, BatchCode = "LOT-M1", QuantityOnHand = 10m } });
        _orderRepoMock.Setup(r => r.GetBranchStocksForProductFefoAsync(_branchId, giftProductId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { new() { Id = Guid.NewGuid(), BranchId = _branchId, ProductId = giftProductId, BatchCode = "LOT-G1", QuantityOnHand = 10m } });

        Order? capturedOrder = null;
        _orderRepoMock.Setup(r => r.AddAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()))
            .Callback<Order, CancellationToken>((o, _) => capturedOrder = o)
            .Returns(Task.CompletedTask);

        var service = CreateService();
        await service.CreateOrderAsync(new OrderCreateRequest(
            BranchId: _branchId,
            CustomerId: null,
            PaymentMethod: "CASH",
            Items: new List<OrderItemCreateDto>
            {
                new(_productId, 1, 20000m),
                new(giftProductId, 1, 0m, IsGift: true)
            },
            CashTendered: 20000m
        ));

        Assert.NotNull(capturedOrder);
        var giftDetail = capturedOrder!.Details.Single(d => d.IsGift);
        Assert.Equal(7500m, giftDetail.CostPriceAtSale);
    }


    [Fact]
    public async Task ProcessReturnExchangeAsync_NewExchangeItem_UsesProductCostPrice()
    {
        _tenantContextMock.Setup(t => t.CurrentRole).Returns("STORE_OWNER");
        _uowMock.Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<OrderResponse>>>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<System.Data.IsolationLevel>()))
            .Returns((Func<CancellationToken, Task<OrderResponse>> op, CancellationToken ct, System.Data.IsolationLevel _) => op(ct));
        _shiftRepoMock.Setup(s => s.GetActiveShiftAsync(_branchId, It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ShiftZReport?)null);

        var originalOrderId = Guid.NewGuid();
        var detailId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var newProductId = Guid.NewGuid();
        var newProd = new Product { Id = newProductId, TenantId = "tenant-01", BranchId = _branchId, ProductCode = "N01", Name = "New Exchange Item", Units = { new ProductUnit { UnitName = "Cái", ConversionRate = 1m, Price = 15000m, IsBaseUnit = true } }, CostPrice = 11200m, BaseUnit = "Chai", Status = ProductStatus.Active };

        var originalOrder = new Order
        {
            Id = originalOrderId,
            BranchId = _branchId,
            TenantId = "tenant-01",
            OrderCode = "HD261125888",
            Status = "Completed",
            PaymentMethod = "CASH",
            FinalAmount = 10000m,
            ReturnedAmount = 0m,
            Details = new List<OrderDetail>
            {
                new()
                {
                    Id = detailId,
                    OrderId = originalOrderId,
                    ProductId = _productId,
                    ProductName = "Old Item",
                    BatchId = batchId,
                    BatchCode = "LOT-OLD",
                    Quantity = 1,
                    UnitPrice = 10000m,
                    ActualPrice = 10000m,
                    UnitName = "Chai",
                    ConversionRate = 1m
                }
            }
        };

        _orderRepoMock.Setup(r => r.GetOrderWithDetailsAsync(originalOrderId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(originalOrder);
        _orderRepoMock.Setup(r => r.GetBranchStockByIdAsync(_branchId, _productId, batchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BranchStock { Id = batchId, BranchId = _branchId, ProductId = _productId, BatchCode = "LOT-OLD", QuantityOnHand = 5m });
        _orderRepoMock.Setup(r => r.GetProductsByIdsAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { { newProductId, newProd } });
        _orderRepoMock.Setup(r => r.GetBranchStocksForProductFefoAsync(_branchId, newProductId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { new() { Id = Guid.NewGuid(), BranchId = _branchId, ProductId = newProductId, BatchCode = "LOT-NEW", QuantityOnHand = 10m } });

        Order? capturedExchangeOrder = null;
        _orderRepoMock.Setup(r => r.AddAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()))
            .Callback<Order, CancellationToken>((o, _) => capturedExchangeOrder = o)
            .Returns(Task.CompletedTask);

        var service = CreateService();
        await service.ProcessReturnExchangeAsync(originalOrderId, new ReturnExchangeRequest(
            ReturnedItems: new List<ReturnItemDto> { new(_productId, 1, 10000m, OrderDetailId: detailId) },
            NewItems: new List<OrderItemCreateDto> { new(newProductId, 1, 15000m) },
            SettlementMethod: "CASH",
            CashFundSource: "SAFE"
        ));

        Assert.NotNull(capturedExchangeOrder);
        Assert.Equal(10000m, capturedExchangeOrder!.ReturnedAmount);
        Assert.Equal(0m, originalOrder.ReturnedAmount);
        var exchangedDetail = Assert.Single(capturedExchangeOrder.Details);
        Assert.Equal(11200m, exchangedDetail.CostPriceAtSale);
    }

    [Fact]
    public async Task ProcessReturnExchangeAsync_ExtraVietQr_UsesSelectedActiveBankAndRejectsInvalidBank()
    {
        _tenantContextMock.Setup(t => t.CurrentRole).Returns("STORE_OWNER");
        var originalOrderId = Guid.NewGuid();
        var detailId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var newProductId = Guid.NewGuid();
        var sharedBankId = Guid.NewGuid();
        var otherBranchBankId = Guid.NewGuid();

        var newProd = new Product
        {
            Id = newProductId,
            TenantId = "tenant-01",
            BranchId = _branchId,
            ProductCode = "N02",
            Name = "Món đổi mới",
            Units = { new ProductUnit { UnitName = "Cái", ConversionRate = 1m, Price = 15000m, IsBaseUnit = true } },
            CostPrice = 10000m,
            BaseUnit = "Cái",
            Status = ProductStatus.Active
        };

        var originalOrder = new Order
        {
            Id = originalOrderId,
            BranchId = _branchId,
            TenantId = "tenant-01",
            OrderCode = "HD261209001",
            Status = "Completed",
            PaymentMethod = "CASH",
            FinalAmount = 10000m,
            Details = new List<OrderDetail>
            {
                new()
                {
                    Id = detailId,
                    OrderId = originalOrderId,
                    ProductId = _productId,
                    ProductName = "Món cũ",
                    BatchId = batchId,
                    BatchCode = "LOT-OLD",
                    Quantity = 1,
                    UnitPrice = 10000m,
                    ActualPrice = 10000m,
                    UnitName = "Cái",
                    ConversionRate = 1m
                }
            }
        };

        _orderRepoMock.Setup(r => r.GetOrderWithDetailsAsync(originalOrderId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(originalOrder);
        _orderRepoMock.Setup(r => r.GetBranchStockByIdAsync(_branchId, _productId, batchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BranchStock { Id = batchId, BranchId = _branchId, ProductId = _productId, BatchCode = "LOT-OLD", QuantityOnHand = 5m });
        _orderRepoMock.Setup(r => r.GetProductsByIdsAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { { newProductId, newProd } });
        _orderRepoMock.Setup(r => r.GetBranchStocksForProductFefoAsync(_branchId, newProductId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { new() { Id = Guid.NewGuid(), BranchId = _branchId, ProductId = newProductId, BatchCode = "LOT-NEW", QuantityOnHand = 10m } });
        _orderRepoMock.Setup(r => r.ResolveActiveBankAccountIdForBranchAsync("tenant-01", _branchId, sharedBankId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sharedBankId);
        _orderRepoMock.Setup(r => r.ResolveActiveBankAccountIdForBranchAsync("tenant-01", _branchId, otherBranchBankId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid?)null);

        Order? capturedExchangeOrder = null;
        _orderRepoMock.Setup(r => r.AddAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()))
            .Callback<Order, CancellationToken>((o, _) => capturedExchangeOrder = o)
            .Returns(Task.CompletedTask);

        var cashbookMock = new Mock<ICashbookService>();
        var service = CreateService(cashbookMock.Object);

        // 1. Tài khoản không thuộc chi nhánh / tạm ngưng phải bị chặn trước khi ghi nhận
        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.ProcessReturnExchangeAsync(
            originalOrderId,
            new ReturnExchangeRequest(
                ReturnedItems: new List<ReturnItemDto> { new(_productId, 1, 10000m, OrderDetailId: detailId) },
                NewItems: new List<OrderItemCreateDto> { new(newProductId, 1, 15000m) },
                SettlementMethod: "VIETQR",
                CashFundSource: "SAFE",
                FinanceAccountId: otherBranchBankId)));
        Assert.Equal("INVALID_FINANCE_ACCOUNT", ex.ErrorCode);
        cashbookMock.Verify(c => c.ReceiveCashAsync(It.IsAny<Guid>(), It.IsAny<FinanceAccountType>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

        // 2. Tài khoản hợp lệ (kể cả TK dùng chung) được cộng đúng tài khoản đã chọn
        await service.ProcessReturnExchangeAsync(
            originalOrderId,
            new ReturnExchangeRequest(
                ReturnedItems: new List<ReturnItemDto> { new(_productId, 1, 10000m, OrderDetailId: detailId) },
                NewItems: new List<OrderItemCreateDto> { new(newProductId, 1, 15000m) },
                SettlementMethod: "VIETQR",
                CashFundSource: "SAFE",
                FinanceAccountId: sharedBankId));

        Assert.NotNull(capturedExchangeOrder);
        Assert.Equal(sharedBankId, capturedExchangeOrder!.FinanceAccountId);
        cashbookMock.Verify(c => c.ReceiveCashAsync(
            sharedBankId,
            FinanceAccountType.Bank,
            5000m,
            "EXCHANGE_EXTRA",
            capturedExchangeOrder.Id,
            capturedExchangeOrder.OrderCode,
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ProcessReturnExchangeAsync_LocksNewExchangeItemPriceToCatalog_IgnoringTamperedClientPrice()
    {
        _tenantContextMock.Setup(t => t.CurrentRole).Returns("STORE_OWNER");
        var originalOrderId = Guid.NewGuid();
        var detailId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var newProductId = Guid.NewGuid();

        var newProd = new Product
        {
            Id = newProductId,
            TenantId = "tenant-01",
            BranchId = _branchId,
            ProductCode = "HEINEKEN-330",
            Name = "Bia Heineken Silver lon 330ml",
            Units = { new ProductUnit { UnitName = "Lon", ConversionRate = 1m, Price = 21000m, IsBaseUnit = true } },
            CostPrice = 17500m,
            BaseUnit = "Lon",
            Status = ProductStatus.Active
        };

        var originalOrder = new Order
        {
            Id = originalOrderId,
            BranchId = _branchId,
            TenantId = "tenant-01",
            OrderCode = "HD261209002",
            Status = "Completed",
            PaymentMethod = "CASH",
            FinalAmount = 20000m,
            Details = new List<OrderDetail>
            {
                new()
                {
                    Id = detailId,
                    OrderId = originalOrderId,
                    ProductId = _productId,
                    ProductName = "Coca-Cola 320ml",
                    BatchId = batchId,
                    BatchCode = "LOT-COCA",
                    Quantity = 2,
                    UnitPrice = 10000m,
                    ActualPrice = 10000m,
                    UnitName = "Lon",
                    ConversionRate = 1m
                }
            }
        };

        _orderRepoMock.Setup(r => r.GetOrderWithDetailsAsync(originalOrderId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(originalOrder);
        _orderRepoMock.Setup(r => r.GetBranchStockByIdAsync(_branchId, _productId, batchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BranchStock { Id = batchId, BranchId = _branchId, ProductId = _productId, BatchCode = "LOT-COCA", QuantityOnHand = 5m });
        _orderRepoMock.Setup(r => r.GetProductsByIdsAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { { newProductId, newProd } });
        _orderRepoMock.Setup(r => r.GetBranchStocksForProductFefoAsync(_branchId, newProductId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { new() { Id = Guid.NewGuid(), BranchId = _branchId, ProductId = newProductId, BatchCode = "LOT-HEI", QuantityOnHand = 10m } });

        Order? capturedExchangeOrder = null;
        _orderRepoMock.Setup(r => r.AddAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()))
            .Callback<Order, CancellationToken>((o, _) => capturedExchangeOrder = o)
            .Returns(Task.CompletedTask);

        var safeId = Guid.NewGuid();
        var cashbookMock = new Mock<ICashbookService>();
        cashbookMock.Setup(c => c.GetOrCreateSafeAsync(_branchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FinanceAccount { Id = safeId, BranchId = _branchId, AccountType = FinanceAccountType.Safe, CurrentBalance = 1_000_000m });
        var service = CreateService(cashbookMock.Object);

        // Client cố tình gửi unitPrice = 1 đ cho sản phẩm niêm yết 21.000 đ
        var response = await service.ProcessReturnExchangeAsync(
            originalOrderId,
            new ReturnExchangeRequest(
                ReturnedItems: new List<ReturnItemDto> { new(_productId, 1, 10000m, OrderDetailId: detailId) },
                NewItems: new List<OrderItemCreateDto> { new(newProductId, 1, 1m, UnitName: "Lon") },
                SettlementMethod: "CASH",
                CashFundSource: "SAFE"));

        Assert.NotNull(capturedExchangeOrder);
        var exchangedDetail = Assert.Single(capturedExchangeOrder!.Details);
        Assert.Equal(21000m, exchangedDetail.UnitPrice);
        Assert.Equal(21000m, exchangedDetail.ActualPrice);
        Assert.Equal(21000m, capturedExchangeOrder.TotalAmount);
        Assert.Equal(11000m, capturedExchangeOrder.FinalAmount);
        Assert.Equal(0m, response.ChangeAmount);
        // Phải thu thêm +11.000 đ vào Két sắt, tuyệt đối không chi hoàn 9.999 đ
        cashbookMock.Verify(c => c.ReceiveCashAsync(
            safeId,
            FinanceAccountType.Safe,
            11000m,
            "EXCHANGE_EXTRA",
            capturedExchangeOrder.Id,
            capturedExchangeOrder.OrderCode,
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Once);
        cashbookMock.Verify(c => c.DisburseCashAsync(
            It.IsAny<Guid>(), It.IsAny<FinanceAccountType>(), It.IsAny<decimal>(),
            It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessReturnExchangeAsync_RejectsReduceDebtOnCashOrder_WalkInDebtOffset_AndBankRefund()
    {
        _tenantContextMock.Setup(t => t.CurrentRole).Returns("STAFF");
        var originalOrderId = Guid.NewGuid();
        var detailId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var customerId = Guid.NewGuid();

        var originalOrder = new Order
        {
            Id = originalOrderId,
            BranchId = _branchId,
            TenantId = "tenant-01",
            OrderCode = "HD261210001",
            CustomerId = customerId,
            Status = "Completed",
            PaymentMethod = "CASH",
            FinalAmount = 20000m,
            Details = new List<OrderDetail>
            {
                new()
                {
                    Id = detailId,
                    OrderId = originalOrderId,
                    ProductId = _productId,
                    ProductName = "Coca-Cola 320ml",
                    BatchId = batchId,
                    BatchCode = "LOT-COCA",
                    Quantity = 2,
                    UnitPrice = 10000m,
                    ActualPrice = 10000m,
                    UnitName = "Lon",
                    ConversionRate = 1m
                }
            }
        };

        var customer = new Customer { Id = customerId, TenantId = "tenant-01", Name = "Khách có nợ cũ", TotalDebt = 500000m };
        _orderRepoMock.Setup(r => r.GetOrderWithDetailsAsync(originalOrderId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(originalOrder);
        _orderRepoMock.Setup(r => r.GetCustomerByIdAsync(customerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(customer);
        _orderRepoMock.Setup(r => r.GetBranchStockByIdAsync(_branchId, _productId, batchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BranchStock { Id = batchId, BranchId = _branchId, ProductId = _productId, BatchCode = "LOT-COCA", QuantityOnHand = 5m });

        var shiftRepoMock = new Mock<IShiftRepository>();
        shiftRepoMock.Setup(r => r.GetActiveShiftAsync(_branchId, null, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShiftZReport
            {
                Id = Guid.NewGuid(),
                TenantId = "tenant-01",
                BranchId = _branchId,
                Status = ShiftState.Open,
                OpeningFloat = 500000m,
                ExpectedCash = 500000m
            });

        var service = new OrderService(
            _orderRepoMock.Object,
            _uowMock.Object,
            tenantContext: _tenantContextMock.Object,
            shiftRepository: shiftRepoMock.Object);

        // 1. STAFF trả đơn 100% tiền mặt nhưng gửi REDUCE_DEBT -> bị chặn DEBT_OFFSET_NOT_ALLOWED, không trừ nợ cũ
        var cashReduceDebtEx = await Assert.ThrowsAsync<BusinessException>(() => service.ProcessReturnExchangeAsync(
            originalOrderId,
            new ReturnExchangeRequest(
                ReturnedItems: new List<ReturnItemDto> { new(_productId, 1, 10000m, OrderDetailId: detailId) },
                NewItems: new List<OrderItemCreateDto>(),
                SettlementMethod: "REDUCE_DEBT",
                CashFundSource: "SHIFT")));
        Assert.Equal("DEBT_OFFSET_NOT_ALLOWED", cashReduceDebtEx.ErrorCode);
        Assert.Equal(500000m, customer.TotalDebt);

        // 2. Hoàn tiền đổi/trả gửi settlementMethod = BANK/VIETQR -> bị chặn BANK_REFUND_NOT_SUPPORTED
        var bankRefundEx = await Assert.ThrowsAsync<BusinessException>(() => service.ProcessReturnExchangeAsync(
            originalOrderId,
            new ReturnExchangeRequest(
                ReturnedItems: new List<ReturnItemDto> { new(_productId, 1, 10000m, OrderDetailId: detailId) },
                NewItems: new List<OrderItemCreateDto>(),
                SettlementMethod: "BANK",
                CashFundSource: "SHIFT")));
        Assert.Equal("BANK_REFUND_NOT_SUPPORTED", bankRefundEx.ErrorCode);

        // 3. Khách lẻ (KHACHLE) gửi REDUCE_DEBT -> bị chặn WALKIN_DEBT_NOT_ALLOWED
        originalOrder.PaymentMethod = "CREDIT";
        customer.CustomerCode = "KHACHLE";
        var walkInEx = await Assert.ThrowsAsync<BusinessException>(() => service.ProcessReturnExchangeAsync(
            originalOrderId,
            new ReturnExchangeRequest(
                ReturnedItems: new List<ReturnItemDto> { new(_productId, 1, 10000m, OrderDetailId: detailId) },
                NewItems: new List<OrderItemCreateDto>(),
                SettlementMethod: "REDUCE_DEBT",
                CashFundSource: "SHIFT")));
        Assert.Equal("WALKIN_DEBT_NOT_ALLOWED", walkInEx.ErrorCode);
    }

    [Fact]
    public async Task CreateOrderAsync_ProductDiscountPlusOrderVoucher_AllocatesTwoStagesAccurately()
    {
        var prodAId = Guid.NewGuid();
        var prodBId = Guid.NewGuid();
        var promoId = Guid.NewGuid();

        var prodA = new Product
        {
            Id = prodAId,
            TenantId = "tenant-01",
            BranchId = _branchId,
            ProductCode = "SP-A",
            Name = "Sản phẩm A",
            BaseUnit = "Cái",
            Units = { new ProductUnit { UnitName = "Cái", ConversionRate = 1m, Price = 100000m, IsBaseUnit = true } },
            Status = ProductStatus.Active
        };
        var prodB = new Product
        {
            Id = prodBId,
            TenantId = "tenant-01",
            BranchId = _branchId,
            ProductCode = "SP-B",
            Name = "Sản phẩm B",
            BaseUnit = "Cái",
            Units = { new ProductUnit { UnitName = "Cái", ConversionRate = 1m, Price = 50000m, IsBaseUnit = true } },
            Status = ProductStatus.Active
        };

        _orderRepoMock.Setup(r => r.GetProductsByIdsAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { { prodAId, prodA }, { prodBId, prodB } });
        _orderRepoMock.Setup(r => r.GetBranchStocksForProductFefoAsync(_branchId, prodAId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { new() { Id = Guid.NewGuid(), BranchId = _branchId, ProductId = prodAId, BatchCode = "LOT-A", QuantityOnHand = 10m } });
        _orderRepoMock.Setup(r => r.GetBranchStocksForProductFefoAsync(_branchId, prodBId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { new() { Id = Guid.NewGuid(), BranchId = _branchId, ProductId = prodBId, BatchCode = "LOT-B", QuantityOnHand = 10m } });

        var productPromo = new Promotion
        {
            Id = promoId,
            TenantId = "tenant-01",
            PromotionCode = "KM-SP-A",
            PromotionName = "Giảm 10% SP A",
            Type = "PRODUCT_DISCOUNT",
            DiscountValue = 10m,
            Conditions = new List<PromotionCondition>
            {
                new() { Id = Guid.NewGuid(), PromotionId = promoId, ProductId = prodAId, ProductRole = "DISCOUNT", MinQty = 1m, DiscountValue = 10m, Note = "PERCENT" }
            }
        };
        _promotionRepoMock.Setup(r => r.GetByIdWithConditionsAsync(promoId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(productPromo);
        _promotionRepoMock.Setup(r => r.RedeemVoucherCodeAtomicAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _tenantContextMock.Setup(t => t.CurrentRole).Returns("STORE_OWNER");

        var service = new OrderService(
            _orderRepoMock.Object,
            _uowMock.Object,
            tenantContext: _tenantContextMock.Object,
            promotionRepository: _promotionRepoMock.Object);

        // Case 1: SP A 100k (KM riêng -10k) + SP B 50k + Voucher toàn đơn -14k => A = 81k, B = 45k, tổng = 126k
        var comboOrder = await service.CreateOrderAsync(new OrderCreateRequest(
            BranchId: _branchId,
            CustomerId: null,
            PaymentMethod: "CASH",
            Items: new List<OrderItemCreateDto>
            {
                new(prodAId, 1m, 100000m),
                new(prodBId, 1m, 50000m)
            },
            CashTendered: 126000m,
            DiscountAmount: 24000m,
            AppliedPromotionId: promoId,
            PromotionDiscountAmount: 10000m,
            VoucherCode: "VOUCHER14K",
            VoucherDiscountAmount: 14000m));

        Assert.Equal(126000m, comboOrder.FinalAmount);
        var comboA = comboOrder.Items.Single(i => i.ProductId == prodAId);
        var comboB = comboOrder.Items.Single(i => i.ProductId == prodBId);
        Assert.Equal(81000m, comboA.ActualPrice);
        Assert.Equal(45000m, comboB.ActualPrice);
        Assert.Equal(comboOrder.FinalAmount, comboOrder.Items.Sum(i => i.TotalLineAmount));

        // Case 2: Chỉ có KM riêng SP A (-5k) không có voucher => A = 95k, B giữ nguyên 50k
        var productOnlyOrder = await service.CreateOrderAsync(new OrderCreateRequest(
            BranchId: _branchId,
            CustomerId: null,
            PaymentMethod: "CASH",
            Items: new List<OrderItemCreateDto>
            {
                new(prodAId, 1m, 100000m),
                new(prodBId, 1m, 50000m)
            },
            CashTendered: 145000m,
            DiscountAmount: 5000m,
            AppliedPromotionId: promoId,
            PromotionDiscountAmount: 5000m));

        Assert.Equal(145000m, productOnlyOrder.FinalAmount);
        Assert.Equal(95000m, productOnlyOrder.Items.Single(i => i.ProductId == prodAId).ActualPrice);
        Assert.Equal(50000m, productOnlyOrder.Items.Single(i => i.ProductId == prodBId).ActualPrice);
    }
}
