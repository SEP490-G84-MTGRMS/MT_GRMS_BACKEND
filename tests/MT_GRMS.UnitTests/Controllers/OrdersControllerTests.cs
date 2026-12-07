using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using MT_GRMS.Api.Controllers;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.PosOrders;
using MT_GRMS.Application.PosOrders.Dtos;
using MT_GRMS.Domain.Exceptions;
using Xunit;

namespace MT_GRMS.UnitTests.Controllers;

public class OrdersControllerTests
{
    private readonly Mock<IOrderService> _mockOrderService;
    private readonly OrdersController _controller;

    public OrdersControllerTests()
    {
        _mockOrderService = new Mock<IOrderService>();
        var tenant = new Mock<ITenantContext>();
        tenant.SetupGet(value => value.CurrentTenantId).Returns("test-tenant");
        var authorization = new Mock<IAuthorizationService>();
        authorization.Setup(service => service.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), "TenantOwnerOrAssignedBranchStaff"))
            .ReturnsAsync(AuthorizationResult.Success());
        _controller = new OrdersController(_mockOrderService.Object, tenant.Object, authorization.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim(ClaimTypes.Role, "ADMIN"),
                        new Claim(ClaimTypes.Name, "TestAdmin")
                    }, "TestAuth"))
                }
            }
        };
    }

    [Fact]
    public void RemovedPreOrderEndpoints_AreNotExposed()
    {
        Assert.Null(typeof(OrdersController).GetMethod("CreatePreOrder"));
        Assert.Null(typeof(OrdersController).GetMethod("FulfillPreOrder"));
        Assert.Null(typeof(IOrderService).GetMethod("CreatePreOrderAsync"));
        Assert.Null(typeof(IOrderService).GetMethod("FulfillPreOrderAsync"));
    }

    [Fact]
    public void DailySettlementEndpoints_AreRemoved()
    {
        Assert.Null(typeof(OrdersController).GetMethod("GetOwnerUnsettledSummary"));
        Assert.Null(typeof(OrdersController).GetMethod("SettleOwnerDailyOrders"));
        Assert.Null(typeof(IOrderService).GetMethod("SettleOwnerDailyOrdersAsync"));
    }

    private static OrderResponse CreateTestOrder(Guid id, string orderCode = "ORD-001")
    {
        return new OrderResponse(
            Id: id,
            OrderCode: orderCode,
            BranchId: Guid.NewGuid(),
            BranchName: "Branch 1",
            CustomerId: null,
            CustomerName: "Khach le",
            OrderDate: DateTime.UtcNow,
            TotalAmount: 100_000m,
            DiscountAmount: 0m,
            FinalAmount: 100_000m,
            CashTendered: 100_000m,
            ChangeAmount: 0m,
            PaymentMethod: "Cash",
            PaymentStatus: "PAID",
            Status: "COMPLETED",
            Items: new List<OrderItemResponse>());
    }

    [Fact]
    public async Task CreateOrder_ShouldReturnOk()
    {
        var request = new OrderCreateRequest(
            Guid.NewGuid(), null, "Cash", new List<OrderItemCreateDto>(), 100_000m);
        var order = CreateTestOrder(Guid.NewGuid());

        _mockOrderService
            .Setup(s => s.CreateOrderAsync(request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(order);

        var result = await _controller.CreateOrder(request, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var apiRes = Assert.IsType<ApiResponse<OrderResponse>>(okResult.Value);
        Assert.True(apiRes.Success);
        Assert.Equal("ORD-001", apiRes.Data?.OrderCode);
    }

    [Fact]
    public async Task GetOrderById_ShouldHandleFound_AndNotFound()
    {
        var id = Guid.NewGuid();
        var order = CreateTestOrder(id);

        _mockOrderService
            .Setup(s => s.GetOrderByIdAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(order);

        var resFound = await _controller.GetOrderById(id, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(resFound.Result);
        var apiRes = Assert.IsType<ApiResponse<OrderResponse>>(ok.Value);
        Assert.True(apiRes.Success);

        _mockOrderService
            .Setup(s => s.GetOrderByIdAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync((OrderResponse?)null);

        var resNotFound = await _controller.GetOrderById(id, CancellationToken.None);
        Assert.IsType<NotFoundObjectResult>(resNotFound.Result);
    }

    [Fact]
    public async Task GetOrders_ShouldReturnOk()
    {
        var filter = new OrderFilterRequest { PageNumber = 1, PageSize = 20 };
        var items = new List<OrderResponse> { CreateTestOrder(Guid.NewGuid()) };

        _mockOrderService
            .Setup(s => s.GetOrdersAsync(filter, It.IsAny<CancellationToken>()))
            .ReturnsAsync((items, 1));

        var result = await _controller.GetOrders(filter, CancellationToken.None);
        Assert.IsType<OkObjectResult>(result);
    }

    [Fact]
    public async Task CancelOrder_ShouldReturnOk_AndPropagateBusinessExceptionToMiddleware()
    {
        var id = Guid.NewGuid();
        _mockOrderService.Setup(service => service.GetOrderByIdAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateTestOrder(id));
        var request = new CancelOrderRequest("Khach doi y");
        var order = CreateTestOrder(id);

        _mockOrderService
            .Setup(s => s.CancelOrderAsync(id, It.IsAny<CancelOrderRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(order);

        var res = await _controller.CancelOrder(id, request, CancellationToken.None);
        Assert.IsType<OkObjectResult>(res);

        // BusinessException được chuyển ra ExceptionHandlingMiddleware xử lý tập trung
        _mockOrderService
            .Setup(s => s.CancelOrderAsync(id, It.IsAny<CancelOrderRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BusinessException("ERR", "Cannot cancel"));
        await Assert.ThrowsAsync<BusinessException>(() => _controller.CancelOrder(id, request, CancellationToken.None));
    }

    [Fact]
    public async Task ReturnExchange_ShouldReturnOk_AndPropagateBusinessExceptionToMiddleware()
    {
        var id = Guid.NewGuid();
        _mockOrderService.Setup(service => service.GetOrderByIdAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateTestOrder(id));
        var request = new ReturnExchangeRequest(new List<ReturnItemDto>(), new List<OrderItemCreateDto>(), "Cash", "Reason", "Notes");
        var order = CreateTestOrder(id);

        _mockOrderService
            .Setup(s => s.ProcessReturnExchangeAsync(id, request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(order);

        var res = await _controller.ReturnExchange(id, request, CancellationToken.None);
        Assert.IsType<OkObjectResult>(res);

        // BusinessException được chuyển ra ExceptionHandlingMiddleware xử lý tập trung
        _mockOrderService
            .Setup(s => s.ProcessReturnExchangeAsync(id, request, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BusinessException("ERR", "Return error"));
        await Assert.ThrowsAsync<BusinessException>(() => _controller.ReturnExchange(id, request, CancellationToken.None));
    }

    [Fact]
    public async Task GetSummary_ShouldReturnOk_AndPropagateExceptionToMiddleware()
    {
        var summary = new OrderSummaryResponse(10, 1_000_000m, 600_000m, 400_000m, 1, 9, 0);
        _mockOrderService
            .Setup(s => s.GetOrderSummaryAsync(It.IsAny<Guid?>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(summary);

        var res = await _controller.GetSummary(null, null, null, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(res);
        Assert.Equal(summary, ok.Value);

        // Exception không bị nuốt tại Controller để ExceptionHandlingMiddleware ẩn chi tiết nội bộ
        _mockOrderService
            .Setup(s => s.GetOrderSummaryAsync(It.IsAny<Guid?>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Database error"));
        await Assert.ThrowsAsync<Exception>(() => _controller.GetSummary(null, null, null, CancellationToken.None));
    }

    [Fact]
    public async Task PrintOrder_ShouldHandleSuccess_NotPrinted_AndPropagateExceptions()
    {
        var id = Guid.NewGuid();
        _mockOrderService.Setup(service => service.GetOrderByIdAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateTestOrder(id));
        var printReq = new PrintOrderRequest("POS-58");

        _mockOrderService
            .Setup(s => s.PrintOrderInvoiceAsync(id, printReq, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var resOk = await _controller.PrintOrder(id, printReq, CancellationToken.None);
        Assert.IsType<OkObjectResult>(resOk);

        _mockOrderService
            .Setup(s => s.PrintOrderInvoiceAsync(id, printReq, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        var resOffline = await _controller.PrintOrder(id, printReq, CancellationToken.None);
        Assert.IsType<OkObjectResult>(resOffline);

        _mockOrderService
            .Setup(s => s.PrintOrderInvoiceAsync(id, printReq, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new UnauthorizedAccessException("No access"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _controller.PrintOrder(id, printReq, CancellationToken.None));

        _mockOrderService
            .Setup(s => s.PrintOrderInvoiceAsync(id, printReq, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BusinessException("ERR", "Business error"));
        await Assert.ThrowsAsync<BusinessException>(() => _controller.PrintOrder(id, printReq, CancellationToken.None));
    }

    [Fact]
    public async Task ConfirmOrderPayment_ShouldReturnOk_AndPropagateExceptions()
    {
        var id = Guid.NewGuid();
        var order = CreateTestOrder(id);

        _mockOrderService
            .Setup(s => s.GetOrderByIdAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(order);

        _mockOrderService
            .Setup(s => s.ConfirmOrderPaymentAsync(id, It.IsAny<ConfirmOrderPaymentRequest?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(order);
        var resOk = await _controller.ConfirmOrderPayment(id, CancellationToken.None);
        Assert.IsType<OkObjectResult>(resOk);

        _mockOrderService
            .Setup(s => s.ConfirmOrderPaymentAsync(id, It.IsAny<ConfirmOrderPaymentRequest?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Already paid"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _controller.ConfirmOrderPayment(id, CancellationToken.None));
    }

    [Fact]
    public async Task GetReceiptBytes_ShouldReturnFile_AndPropagateExceptions()
    {
        var id = Guid.NewGuid();
        _mockOrderService.Setup(service => service.GetOrderByIdAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateTestOrder(id));
        var bytes = new byte[] { 0x1B, 0x40, 0x0A };

        _mockOrderService
            .Setup(s => s.GetOrderReceiptEscPosBytesAsync(id, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(bytes);
        var resOk = await _controller.GetReceiptBytes(id, null, null, CancellationToken.None);
        Assert.IsType<FileContentResult>(resOk);

        _mockOrderService
            .Setup(s => s.GetOrderReceiptEscPosBytesAsync(id, null, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BusinessException("ERR", "Biz error"));
        await Assert.ThrowsAsync<BusinessException>(() => _controller.GetReceiptBytes(id, null, null, CancellationToken.None));
    }
}
