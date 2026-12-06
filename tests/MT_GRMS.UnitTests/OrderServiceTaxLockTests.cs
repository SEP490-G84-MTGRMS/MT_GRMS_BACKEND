using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.PosOrders;
using MT_GRMS.Application.PosOrders.Dtos;
using MT_GRMS.Application.Tax;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Exceptions;
using Xunit;

namespace MT_GRMS.UnitTests;

public class OrderServiceTaxLockTests
{
    private class FakeTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-01";
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public Guid? CurrentBranchId { get; set; } = Guid.NewGuid();
        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }
        public string CurrentRole { get; set; } = "STORE_OWNER";
        public void SetRole(string? role) => CurrentRole = role?.Trim() ?? string.Empty;
    }

    private class FakeUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(1);
    }

    private readonly FakeOrderRepository _orderRepo = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly Mock<IThermalPrintService> _printServiceMock = new();
    private readonly FakeTenantContext _tenantContext = new();
    private readonly Mock<ITaxPeriodLockGuard> _taxLockGuardMock = new();

    private readonly OrderService _orderService;

    public OrderServiceTaxLockTests()
    {
        _orderService = new OrderService(
            _orderRepo,
            _uow,
            _printServiceMock.Object,
            cashbookService: null,
            validator: null,
            shiftRepository: null,
            promotionRepository: null,
            tenantContext: _tenantContext,
            shiftService: null,
            taxPeriodLockGuard: _taxLockGuardMock.Object
        );
    }

    [Fact]
    public async Task CancelOrderAsync_WhenOrderInSubmittedTaxPeriod_ThrowsTaxPeriodLocked()
    {
        var orderDate = new DateTime(2026, 3, 15, 8, 30, 0, DateTimeKind.Utc);
        var orderId = Guid.NewGuid();
        var branchId = Guid.NewGuid();

        var order = new Order
        {
            Id = orderId,
            TenantId = "tenant-01",
            BranchId = branchId,
            OrderCode = "HD-20260315-001",
            OrderDate = orderDate,
            Status = "PendingPayment",
            PaymentStatus = "PENDING",
            FinalAmount = 250_000m,
            CreatedAt = orderDate,
            Details = new List<OrderDetail>()
        };
        _orderRepo.Orders.Add(order);

        _taxLockGuardMock.Setup(g => g.ValidateTaxPeriodUnlockedAsync(
                orderDate, "hủy đơn hàng", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BusinessException("TAX_PERIOD_LOCKED", "Kỳ tính thuế Quý 1/2026 đã nộp."));

        var cancelRequest = new CancelOrderRequest("Khách hủy đơn chưa thanh toán", "STORE_OWNER");

        var ex = await Assert.ThrowsAsync<BusinessException>(() => _orderService.CancelOrderAsync(orderId, cancelRequest));
        Assert.Equal("TAX_PERIOD_LOCKED", ex.ErrorCode);
        Assert.Equal("PendingPayment", order.Status);
    }

    [Fact]
    public async Task CancelOrderAsync_WhenCompletedOrderInUnlockedPeriod_AppliesNormalPosReturnRule()
    {
        var orderDate = new DateTime(2026, 3, 20, 10, 0, 0, DateTimeKind.Utc);
        var orderId = Guid.NewGuid();
        var branchId = Guid.NewGuid();

        var order = new Order
        {
            Id = orderId,
            TenantId = "tenant-01",
            BranchId = branchId,
            OrderCode = "HD-20260320-001",
            OrderDate = orderDate,
            Status = "Completed",
            FinalAmount = 100_000m,
            CreatedAt = orderDate,
            Details = new List<OrderDetail>()
        };
        _orderRepo.Orders.Add(order);

        _taxLockGuardMock.Setup(g => g.ValidateTaxPeriodUnlockedAsync(
                It.IsAny<DateTime>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var cancelRequest = new CancelOrderRequest("Khách nhập sai thông tin", "STORE_OWNER");

        var ex = await Assert.ThrowsAsync<BusinessException>(() => _orderService.CancelOrderAsync(orderId, cancelRequest));
        Assert.Equal("PAID_ORDER_RETURN_REQUIRED", ex.ErrorCode);
        Assert.Equal("Completed", order.Status);
    }

    [Fact]
    public async Task CancelOrderAsync_BranchScope_UnlockedTaxPeriodCancelsBothBranches()
    {
        var finalizedDate = new DateTime(2026, 3, 25, 11, 0, 0, DateTimeKind.Utc);
        var branchA = Guid.NewGuid();
        var branchB = Guid.NewGuid();

        var orderA = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-01",
            BranchId = branchA,
            OrderCode = "HD-BRANCH-A-001",
            OrderDate = finalizedDate,
            Status = "PendingPayment",
            PaymentStatus = "PENDING",
            CreatedAt = finalizedDate,
            Details = new List<OrderDetail>()
        };
        var orderB = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-01",
            BranchId = branchB,
            OrderCode = "HD-BRANCH-B-001",
            OrderDate = finalizedDate,
            Status = "PendingPayment",
            PaymentStatus = "PENDING",
            CreatedAt = finalizedDate,
            Details = new List<OrderDetail>()
        };
        _orderRepo.Orders.Add(orderA);
        _orderRepo.Orders.Add(orderB);

        _taxLockGuardMock.Setup(g => g.ValidateTaxPeriodUnlockedAsync(
                It.IsAny<DateTime>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var cancelReq = new CancelOrderRequest("Yêu cầu hủy đơn chưa thanh toán", "STORE_OWNER");

        await _orderService.CancelOrderAsync(orderA.Id, cancelReq);
        await _orderService.CancelOrderAsync(orderB.Id, cancelReq);

        Assert.Equal("Cancelled", orderA.Status);
        Assert.Equal("Cancelled", orderB.Status);
    }
}
