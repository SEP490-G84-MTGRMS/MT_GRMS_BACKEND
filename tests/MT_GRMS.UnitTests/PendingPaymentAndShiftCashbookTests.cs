using MT_GRMS.Domain.Exceptions;
using System.Linq.Expressions;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MT_GRMS.Api.Controllers;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.PosOrders;
using MT_GRMS.Application.PosOrders.Dtos;
using MT_GRMS.Application.PosShifts;
using MT_GRMS.Application.PosShifts.Dtos;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Workers;
using Xunit;

namespace MT_GRMS.UnitTests;

public class PendingPaymentAndShiftCashbookTests
{
    private sealed class TestTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-01";
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public Guid? CurrentBranchId { get; set; }
        public string CurrentRole { get; set; } = "STORE_OWNER";

        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }

        public void SetRole(string? role) => CurrentRole = role?.Trim() ?? string.Empty;
    }

    private sealed class TestUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(1);
    }

    private class TestGenericRepo<T> : IRepository<T> where T : class, ITenantEntity
    {
        public List<T> Items { get; } = new();

        public Task<T?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Items.FirstOrDefault(x => x.Id == id));

        public Task<IReadOnlyList<T>> GetAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult((IReadOnlyList<T>)Items.ToList());

        public Task<IReadOnlyList<T>> FindAsync(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) =>
            Task.FromResult((IReadOnlyList<T>)Items.AsQueryable().Where(predicate).ToList());

        public Task AddAsync(T entity, CancellationToken cancellationToken = default)
        {
            if (entity.Id == Guid.Empty) entity.Id = Guid.NewGuid();
            Items.Add(entity);
            return Task.CompletedTask;
        }

        public void Update(T entity) { }
        public void Delete(T entity) => Items.Remove(entity);
    }

    private sealed class TestCashbookRepo : TestGenericRepo<CashbookEntry>, ICashbookRepository
    {
        public TestGenericRepo<FinanceAccount> AccountRepo { get; } = new();
        public List<ShiftZReport> Shifts { get; } = new();

        public Task<FinanceAccount?> GetAccountWithLockAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult(AccountRepo.Items.FirstOrDefault(a => a.Id == accountId));
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static OrdersController BuildOrdersController(Mock<IOrderService> orderService, string role)
    {
        var tenant = new Mock<ITenantContext>();
        tenant.SetupGet(t => t.CurrentTenantId).Returns("tenant-01");
        tenant.SetupGet(t => t.CurrentRole).Returns(role);

        var auth = new Mock<IAuthorizationService>();
        auth.Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), "TenantOwnerOrAssignedBranchStaff"))
            .ReturnsAsync(AuthorizationResult.Success());

        return new OrdersController(orderService.Object, tenant.Object, auth.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim(ClaimTypes.Role, role),
                        new Claim(ClaimTypes.Name, "Cashier1")
                    }, "TestAuth"))
                }
            }
        };
    }

    private static OrderResponse BuildOrderDto(Guid id, string status, string paymentStatus, decimal depositAmount) =>
        new(
            Id: id,
            OrderCode: "ORD-TEST-01",
            BranchId: Guid.NewGuid(),
            BranchName: "Chi nhánh 1",
            CustomerId: null,
            CustomerName: "Khách lẻ",
            OrderDate: DateTime.UtcNow,
            TotalAmount: 100_000m,
            DiscountAmount: 0m,
            FinalAmount: 100_000m,
            CashTendered: 0m,
            ChangeAmount: 0m,
            PaymentMethod: "VIETQR",
            PaymentStatus: paymentStatus,
            Status: status,
            Items: new List<OrderItemResponse>(),
            DepositAmount: depositAmount);

    [Fact]
    public async Task CancelOrderController_Employee_AllowedForUnpaidPendingPayment_ForbiddenForPartiallyPaidAndCompleted()
    {
        var orderId = Guid.NewGuid();
        var mockOrderService = new Mock<IOrderService>();
        var controller = BuildOrdersController(mockOrderService, "EMPLOYEE");

        // 1. Unpaid PendingPayment -> Allowed
        var unpaidPending = BuildOrderDto(orderId, "PendingPayment", "PENDING_PAYMENT", 0m);
        mockOrderService.Setup(s => s.GetOrderByIdAsync(orderId, It.IsAny<CancellationToken>())).ReturnsAsync(unpaidPending);
        mockOrderService.Setup(s => s.CancelOrderAsync(orderId, It.IsAny<CancelOrderRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuildOrderDto(orderId, "Cancelled", "CANCELLED", 0m));

        var okResult = await controller.CancelOrder(orderId, new CancelOrderRequest("Khách đổi sang tiền mặt"), CancellationToken.None);
        Assert.IsType<OkObjectResult>(okResult);

        // 2. Partially paid PendingPayment -> Forbid
        var partiallyPaid = BuildOrderDto(orderId, "PendingPayment", "PARTIALLY_PAID", 20_000m);
        mockOrderService.Setup(s => s.GetOrderByIdAsync(orderId, It.IsAny<CancellationToken>())).ReturnsAsync(partiallyPaid);

        var partialResult = await controller.CancelOrder(orderId, new CancelOrderRequest("Thử hủy đơn thiếu tiền"), CancellationToken.None);
        Assert.IsType<ForbidResult>(partialResult);

        // 3. Completed -> Forbid
        var completed = BuildOrderDto(orderId, "Completed", "PAID", 100_000m);
        mockOrderService.Setup(s => s.GetOrderByIdAsync(orderId, It.IsAny<CancellationToken>())).ReturnsAsync(completed);

        var completedResult = await controller.CancelOrder(orderId, new CancelOrderRequest("Thử hủy đơn đã bán"), CancellationToken.None);
        Assert.IsType<ForbidResult>(completedResult);
    }

    [Fact]
    public async Task CancelOrderService_Employee_CanCancelUnpaidPendingPaymentAndRestoreStock_CannotCancelPartiallyPaid()
    {
        var branchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var stockId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var stock = new BranchStock
        {
            Id = stockId,
            BranchId = branchId,
            ProductId = productId,
            BatchCode = "LOT-01",
            QuantityOnHand = 8m
        };

        var order = new Order
        {
            Id = orderId,
            TenantId = "tenant-01",
            BranchId = branchId,
            OrderCode = "ORD-PENDING-01",
            Status = "PendingPayment",
            PaymentMethod = "VIETQR",
            PaymentStatus = "PENDING_PAYMENT",
            DepositAmount = 0m,
            TotalAmount = 50_000m,
            FinalAmount = 50_000m,
            Details = new List<OrderDetail>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    OrderId = orderId,
                    ProductId = productId,
                    Qty = 2m,
                    ConversionRate = 1m,
                    BatchId = stockId,
                    BatchCode = "LOT-01",
                    StockAllocationsJson = JsonSerializer.Serialize(new[]
                    {
                        new OrderStockAllocationDto(stockId, "LOT-01", 2m)
                    })
                }
            }
        };

        var orderRepo = new Mock<IOrderRepository>();
        orderRepo.Setup(r => r.GetOrderWithDetailsAsync(orderId, It.IsAny<CancellationToken>())).ReturnsAsync(order);
        orderRepo.Setup(r => r.GetBranchStockByIdAsync(branchId, productId, stockId, It.IsAny<CancellationToken>())).ReturnsAsync(stock);

        var tenant = new TestTenantContext { CurrentRole = "EMPLOYEE", CurrentBranchId = branchId };
        var service = new OrderService(orderRepo.Object, new TestUnitOfWork(), tenantContext: tenant);

        var result = await service.CancelOrderAsync(orderId, new CancelOrderRequest("Khách hủy chuyển khoản", UserRole: "EMPLOYEE"));
        Assert.Equal("Cancelled", result.Status);
        Assert.Equal("CANCELLED", result.PaymentStatus);
        Assert.Equal(10m, stock.QuantityOnHand);

        // Partially paid PendingPayment still blocked for EMPLOYEE
        var partialOrderId = Guid.NewGuid();
        var partialOrder = new Order
        {
            Id = partialOrderId,
            TenantId = "tenant-01",
            BranchId = branchId,
            OrderCode = "ORD-PARTIAL-01",
            Status = "PendingPayment",
            PaymentMethod = "VIETQR",
            PaymentStatus = "PARTIALLY_PAID",
            DepositAmount = 10_000m,
            FinalAmount = 50_000m
        };
        orderRepo.Setup(r => r.GetOrderWithDetailsAsync(partialOrderId, It.IsAny<CancellationToken>())).ReturnsAsync(partialOrder);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.CancelOrderAsync(partialOrderId, new CancelOrderRequest("Thử hủy", UserRole: "EMPLOYEE")));
    }

    [Fact]
    public async Task PendingPaymentExpirationWorker_CancelsOnlyUnpaidExpiredOrdersOlderThan5Minutes()
    {
        var now = new DateTimeOffset(2026, 11, 29, 15, 0, 0, TimeSpan.Zero);
        var dbName = $"pending-expire-{Guid.NewGuid():N}";
        var tenantCtx = new TestTenantContext();

        var expiredOrderId = Guid.NewGuid();
        var freshOrderId = Guid.NewGuid();
        var partialOrderId = Guid.NewGuid();
        var paidTxOrderId = Guid.NewGuid();
        var branchId = Guid.NewGuid();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;

        await using (var seedDb = new AppDbContext(options, tenantCtx))
        {
            seedDb.Orders.AddRange(
                new Order
                {
                    Id = expiredOrderId, TenantId = "tenant-01", BranchId = branchId, OrderCode = "ORD-EXP-1",
                    Status = "PendingPayment", PaymentStatus = "PENDING_PAYMENT", PaymentMethod = "VIETQR",
                    DepositAmount = 0m, FinalAmount = 100_000m, CreatedAt = now.UtcDateTime.AddMinutes(-6)
                },
                new Order
                {
                    Id = freshOrderId, TenantId = "tenant-01", BranchId = branchId, OrderCode = "ORD-FRESH-1",
                    Status = "PendingPayment", PaymentStatus = "PENDING_PAYMENT", PaymentMethod = "VIETQR",
                    DepositAmount = 0m, FinalAmount = 100_000m, CreatedAt = now.UtcDateTime.AddMinutes(-3)
                },
                new Order
                {
                    Id = partialOrderId, TenantId = "tenant-01", BranchId = branchId, OrderCode = "ORD-PARTIAL-1",
                    Status = "PendingPayment", PaymentStatus = "PARTIALLY_PAID", PaymentMethod = "VIETQR",
                    DepositAmount = 20_000m, FinalAmount = 100_000m, CreatedAt = now.UtcDateTime.AddMinutes(-10)
                },
                new Order
                {
                    Id = paidTxOrderId, TenantId = "tenant-01", BranchId = branchId, OrderCode = "ORD-TX-1",
                    Status = "Completed", PaymentStatus = "PAID", PaymentMethod = "VIETQR",
                    DepositAmount = 100_000m, FinalAmount = 100_000m, CreatedAt = now.UtcDateTime.AddMinutes(-10)
                });
            await seedDb.SaveChangesAsync();
        }

        var cancelledIds = new List<Guid>();
        var mockOrderService = new Mock<IOrderService>();
        mockOrderService
            .Setup(s => s.CancelOrderAsync(It.IsAny<Guid>(), It.IsAny<CancelOrderRequest>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, CancelOrderRequest, CancellationToken>((id, _, _) => cancelledIds.Add(id))
            .ReturnsAsync((Guid id, CancelOrderRequest _, CancellationToken _) => BuildOrderDto(id, "Cancelled", "CANCELLED", 0m));

        var services = new ServiceCollection();
        services.AddScoped<ITenantContext>(_ => new TestTenantContext());
        services.AddScoped(sp => new AppDbContext(options, sp.GetRequiredService<ITenantContext>()));
        services.AddScoped<IUnitOfWork, TestUnitOfWork>();
        services.AddScoped<IOrderService>(_ => mockOrderService.Object);
        await using var provider = services.BuildServiceProvider();

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Payments:PendingOrderTimeoutMinutes"] = "5" })
            .Build();

        var worker = new PendingPaymentExpirationWorker(
            provider.GetRequiredService<IServiceScopeFactory>(),
            config,
            NullLogger<PendingPaymentExpirationWorker>.Instance,
            new FixedTimeProvider(now));

        var count = await worker.CancelExpiredPendingOrdersAsync(CancellationToken.None);

        Assert.Equal(1, count);
        Assert.Equal(new[] { expiredOrderId }, cancelledIds);
    }

    [Fact]
    public async Task ConfirmHandover_AutoCreatesTillAndSafe_PostsShiftCashFlows_AndKeepsTillAtRetainedFloatAcrossShifts()
    {
        var branchId = Guid.NewGuid();
        var tenant = new TestTenantContext { CurrentRole = "STORE_OWNER", CurrentBranchId = branchId };
        var uow = new TestUnitOfWork();
        var cashbookRepo = new TestCashbookRepo();
        var cashbookService = new CashbookService(
            cashbookRepo,
            cashbookRepo.AccountRepo,
            tenant,
            uow);

        var shift1Id = Guid.NewGuid();
        var shift1 = new ShiftZReport
        {
            Id = shift1Id,
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            ShiftCode = "CA-20261129-001",
            ShiftName = "Ca sáng",
            Status = ShiftState.Closed,
            HandoverStatus = HandoverStatus.PENDING,
            CashbookPostingStatus = CashbookPostingStatus.NotPosted,
            OpeningFloat = 500_000m,
            TotalCashSales = 1_000_000m,
            TotalOrdersCount = 12,
            TotalCashIn = 100_000m,
            TotalCashOut = 180_000m,
            ExpectedCash = 1_420_000m,
            ActualCashCounted = 1_410_000m,
            Discrepancy = -10_000m,
            RetainedFloatAmount = 500_000m,
            DroppedToSafeAmount = 910_000m,
            CashMovements = new List<ShiftCashMovement>
            {
                new() { Id = Guid.NewGuid(), ShiftId = shift1Id, MovementType = CashMovementType.IN, Category = CashMovementCategory.CASH_DEPOSIT, Amount = 100_000m, Reason = "Đổi tiền lẻ", Status = CashMovementStatus.Recorded },
                new() { Id = Guid.NewGuid(), ShiftId = shift1Id, MovementType = CashMovementType.OUT, Category = CashMovementCategory.EXPENSE, Amount = 50_000m, Reason = "Mua túi bóng", Status = CashMovementStatus.Recorded },
                new() { Id = Guid.NewGuid(), ShiftId = shift1Id, MovementType = CashMovementType.OUT, Category = CashMovementCategory.RETURN_REFUND, Amount = 30_000m, Reason = "Trả hàng lỗi", Status = CashMovementStatus.Recorded },
                new() { Id = Guid.NewGuid(), ShiftId = shift1Id, MovementType = CashMovementType.OUT, Category = CashMovementCategory.CASH_DRAW, Amount = 100_000m, Reason = "Rút két giữa ca", Status = CashMovementStatus.Recorded, IsConfirmedByOwner = true }
            }
        };

        var shiftRepo = new Mock<IShiftRepository>();
        shiftRepo.Setup(r => r.GetByIdAsync(shift1Id, It.IsAny<CancellationToken>())).ReturnsAsync(shift1);
        var shiftService = new ShiftService(shiftRepo.Object, uow, tenant, cashbookService);

        await shiftService.ConfirmHandoverAsync(shift1Id, new ConfirmHandoverRequest(HandoverStatus.CONFIRMED), "owner-1");

        var till = Assert.Single(cashbookRepo.AccountRepo.Items, a => a.AccountType == FinanceAccountType.Till);
        var safe = Assert.Single(cashbookRepo.AccountRepo.Items, a => a.AccountType == FinanceAccountType.Safe);
        Assert.Equal("Két quầy chính", till.AccountName);
        Assert.Equal("Két Sắt Chi Nhánh", safe.AccountName);
        Assert.Equal(500_000m, till.CurrentBalance);
        Assert.Equal(910_000m, safe.CurrentBalance);
        Assert.Equal(CashbookPostingStatus.Posted, shift1.CashbookPostingStatus);

        // Verify all expected entries posted with valid categories (none fell into fallback OTHER)
        Assert.DoesNotContain(cashbookRepo.Items, e => e.CategoryCode == "OTHER");
        Assert.Contains(cashbookRepo.Items, e => e.AccountId == till.Id && e.SourceType == "SHIFT_OPENING_FLOAT" && e.Amount == 500_000m);
        Assert.Contains(cashbookRepo.Items, e => e.AccountId == till.Id && e.SourceType == "POS_SALE" && e.Amount == 1_000_000m);
        Assert.Contains(cashbookRepo.Items, e => e.AccountId == till.Id && e.SourceType == "SHIFT_CASH_IN" && e.Amount == 100_000m);
        Assert.Contains(cashbookRepo.Items, e => e.AccountId == till.Id && e.SourceType == "SHIFT_EXPENSE" && e.Amount == 50_000m);
        Assert.Contains(cashbookRepo.Items, e => e.AccountId == till.Id && e.SourceType == "RETURN_REFUND" && e.Amount == 30_000m);
        Assert.Contains(cashbookRepo.Items, e => e.AccountId == till.Id && e.SourceType == "CASH_DROP" && e.Amount == 100_000m);
        Assert.Contains(cashbookRepo.Items, e => e.AccountId == till.Id && e.SourceType == "ADJUSTMENT" && e.EntryType == CashbookEntryType.Payment && e.Amount == 10_000m);
        Assert.Contains(cashbookRepo.Items, e => e.AccountId == till.Id && e.SourceType == "CASH_DROP" && e.EntryType == CashbookEntryType.Payment && e.Amount == 910_000m);
        Assert.Contains(cashbookRepo.Items, e => e.AccountId == safe.Id && e.SourceType == "CASH_DROP" && e.EntryType == CashbookEntryType.Receipt && e.Amount == 910_000m);

        // Shift #2 starts with RetainedFloatAmount (500k) -> must NOT post duplicate SHIFT_OPENING_FLOAT
        var shift2Id = Guid.NewGuid();
        var shift2 = new ShiftZReport
        {
            Id = shift2Id,
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            ShiftCode = "CA-20261129-002",
            ShiftName = "Ca chiều",
            Status = ShiftState.Closed,
            HandoverStatus = HandoverStatus.PENDING,
            CashbookPostingStatus = CashbookPostingStatus.NotPosted,
            OpeningFloat = 500_000m,
            TotalCashSales = 600_000m,
            TotalOrdersCount = 7,
            ExpectedCash = 1_100_000m,
            ActualCashCounted = 1_120_000m,
            Discrepancy = 20_000m,
            RetainedFloatAmount = 400_000m,
            DroppedToSafeAmount = 720_000m,
            CashMovements = new List<ShiftCashMovement>()
        };
        shiftRepo.Setup(r => r.GetByIdAsync(shift2Id, It.IsAny<CancellationToken>())).ReturnsAsync(shift2);

        await shiftService.ConfirmHandoverAsync(shift2Id, new ConfirmHandoverRequest(HandoverStatus.CONFIRMED), "owner-1");

        Assert.Single(cashbookRepo.Items, e => e.SourceType == "SHIFT_OPENING_FLOAT");
        Assert.Equal(400_000m, till.CurrentBalance);
        Assert.Equal(1_630_000m, safe.CurrentBalance);

        // Repeated approval must not create a second set of ledger entries.
        var entryCount = cashbookRepo.Items.Count;
        var error = await Assert.ThrowsAsync<BusinessException>(() => shiftService.ConfirmHandoverAsync(
            shift2Id, new ConfirmHandoverRequest(HandoverStatus.CONFIRMED), "owner-1"));
        Assert.Equal("HANDOVER_ALREADY_CONFIRMED", error.ErrorCode);
        Assert.Equal(entryCount, cashbookRepo.Items.Count);
        Assert.Equal(1_630_000m, safe.CurrentBalance);

    }

    [Fact]
    public async Task ForceCloseShift_AutoPostsTillAndSafeImmediately_AndMarksCashbookPosted()
    {
        var branchId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var cashierId = Guid.NewGuid();
        var tenant = new TestTenantContext { CurrentRole = "STORE_OWNER", CurrentUserId = ownerId, CurrentBranchId = branchId };
        var uow = new TestUnitOfWork();
        var cashbookRepo = new TestCashbookRepo();
        var cashbookService = new CashbookService(
            cashbookRepo,
            cashbookRepo.AccountRepo,
            tenant,
            uow);

        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            ShiftCode = "CA-20261130-001",
            ShiftName = "Ca sáng",
            CashierUserId = cashierId,
            Status = ShiftState.Open,
            HandoverStatus = HandoverStatus.PENDING,
            CashbookPostingStatus = CashbookPostingStatus.NotPosted,
            OpeningFloat = 300_000m,
            TotalCashIn = 0m,
            TotalCashOut = 50_000m,
            CashMovements = new List<ShiftCashMovement>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    ShiftId = shiftId,
                    MovementType = CashMovementType.OUT,
                    Category = CashMovementCategory.EXPENSE,
                    Amount = 50_000m,
                    Reason = "Mua đá lạnh",
                    Status = CashMovementStatus.Recorded
                }
            }
        };

        var shiftRepo = new Mock<IShiftRepository>();
        shiftRepo.Setup(r => r.GetByIdAsync(shiftId, It.IsAny<CancellationToken>())).ReturnsAsync(shift);
        shiftRepo.Setup(r => r.GetShiftSalesMetricsAsync(shiftId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((700_000m, 200_000m, 5));

        var shiftService = new ShiftService(shiftRepo.Object, uow, tenant, cashbookService);
        var result = await shiftService.ForceCloseShiftAsync(
            shiftId,
            ownerId,
            new ForceCloseShiftRequest(
                ActualCashCounted: 950_000m,
                RetainedFloatAmount: 300_000m,
                DroppedToSafeAmount: 650_000m,
                Reason: "Nhân viên về đột xuất"));

        Assert.Equal(ShiftState.ForceClosed, shift.Status);
        Assert.Equal(HandoverStatus.CONFIRMED, shift.HandoverStatus);
        Assert.Equal(CashbookPostingStatus.Posted, shift.CashbookPostingStatus);

        var till = Assert.Single(cashbookRepo.AccountRepo.Items, a => a.AccountType == FinanceAccountType.Till);
        var safe = Assert.Single(cashbookRepo.AccountRepo.Items, a => a.AccountType == FinanceAccountType.Safe);
        Assert.Equal(300_000m, till.CurrentBalance);
        Assert.Equal(650_000m, safe.CurrentBalance);
        Assert.Contains(cashbookRepo.Items, e => e.AccountId == till.Id && e.SourceType == "POS_SALE" && e.Description == "Doanh thu tiền mặt ca 'CA-20261130-001'");
        Assert.Contains(cashbookRepo.Items, e => e.AccountId == till.Id && e.SourceType == "SHIFT_EXPENSE" && e.Amount == 50_000m);
        Assert.Contains(cashbookRepo.Items, e => e.AccountId == safe.Id && e.SourceType == "CASH_DROP" && e.Amount == 650_000m);
        Assert.NotNull(result);
    }

    [Fact]
    public async Task ConfirmHandover_ShiftOnSecondTill_PostsToExactShiftTillId_NotFirstTill()
    {
        var branchId = Guid.NewGuid();
        var tenant = new TestTenantContext { CurrentRole = "STORE_OWNER", CurrentBranchId = branchId };
        var uow = new TestUnitOfWork();
        var cashbookRepo = new TestCashbookRepo();
        var cashbookService = new CashbookService(
            cashbookRepo,
            cashbookRepo.AccountRepo,
            tenant,
            uow);

        var till1 = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            AccountType = FinanceAccountType.Till,
            AccountName = "Két quầy 1",
            CurrentBalance = 1_000_000m,
            IsActive = true,
            CreatedAt = DateTime.UtcNow.AddDays(-2)
        };
        var till2 = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            AccountType = FinanceAccountType.Till,
            AccountName = "Két quầy 2",
            CurrentBalance = 200_000m,
            IsActive = true,
            CreatedAt = DateTime.UtcNow.AddDays(-1)
        };
        cashbookRepo.AccountRepo.Items.Add(till1);
        cashbookRepo.AccountRepo.Items.Add(till2);

        var shiftOnTill2Id = Guid.NewGuid();
        var shiftOnTill2 = new ShiftZReport
        {
            Id = shiftOnTill2Id,
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            TillId = till2.Id,
            ShiftCode = "CA-20261209-02",
            ShiftName = "Ca sáng Quầy 2",
            Status = ShiftState.Closed,
            HandoverStatus = HandoverStatus.PENDING,
            CashbookPostingStatus = CashbookPostingStatus.NotPosted,
            OpeningFloat = 200_000m,
            TotalCashSales = 500_000m,
            TotalOrdersCount = 4,
            ExpectedCash = 700_000m,
            ActualCashCounted = 700_000m,
            Discrepancy = 0m,
            RetainedFloatAmount = 200_000m,
            DroppedToSafeAmount = 500_000m,
            CashMovements = new List<ShiftCashMovement>()
        };

        var shiftRepo = new Mock<IShiftRepository>();
        shiftRepo.Setup(r => r.GetByIdAsync(shiftOnTill2Id, It.IsAny<CancellationToken>())).ReturnsAsync(shiftOnTill2);
        var shiftService = new ShiftService(shiftRepo.Object, uow, tenant, cashbookService);

        await shiftService.ConfirmHandoverAsync(shiftOnTill2Id, new ConfirmHandoverRequest(HandoverStatus.CONFIRMED), "owner-1");

        // Két quầy 1 giữ nguyên số dư, không bị hạch toán nhầm
        Assert.Equal(1_000_000m, till1.CurrentBalance);
        Assert.DoesNotContain(cashbookRepo.Items, e => e.AccountId == till1.Id);

        // Két quầy 2 nhận đúng toàn bộ hạch toán ca và giữ đúng RetainedFloatAmount = 200.000đ
        Assert.Equal(200_000m, till2.CurrentBalance);
        Assert.Contains(cashbookRepo.Items, e => e.AccountId == till2.Id && e.SourceType == "POS_SALE" && e.Amount == 500_000m);
        Assert.Contains(cashbookRepo.Items, e => e.AccountId == till2.Id && e.SourceType == "CASH_DROP" && e.Amount == 500_000m);

        var safe = Assert.Single(cashbookRepo.AccountRepo.Items, a => a.AccountType == FinanceAccountType.Safe);
        Assert.Equal(500_000m, safe.CurrentBalance);
    }

    [Fact]
    public async Task ConfirmHandover_Disputed_KeepsCashbookNotPosted_ThenOwnerVerifiesCorrectedCash_PostsExactWithoutFakeAdjustment()
    {
        var branchId = Guid.NewGuid();
        var tenant = new TestTenantContext { CurrentRole = "STORE_OWNER", CurrentBranchId = branchId };
        var uow = new TestUnitOfWork();
        var cashbookRepo = new TestCashbookRepo();
        var cashbookService = new CashbookService(cashbookRepo, cashbookRepo.AccountRepo, tenant, uow);

        var till = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            AccountType = FinanceAccountType.Till,
            AccountName = "Két quầy 1",
            CurrentBalance = 500_000m,
            IsActive = true
        };
        cashbookRepo.AccountRepo.Items.Add(till);

        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            TillId = till.Id,
            ShiftCode = "CA-20261209-10",
            ShiftName = "Ca chiều",
            Status = ShiftState.Closed,
            HandoverStatus = HandoverStatus.PENDING,
            CashbookPostingStatus = CashbookPostingStatus.NotPosted,
            OpeningFloat = 500_000m,
            TotalCashSales = 1_000_000m,
            TotalOrdersCount = 5,
            ExpectedCash = 1_500_000m,
            ActualCashCounted = 1_050_000m,
            Discrepancy = -450_000m,
            RetainedFloatAmount = 500_000m,
            DroppedToSafeAmount = 550_000m,
            CashMovements = new List<ShiftCashMovement>()
        };

        var shiftRepo = new Mock<IShiftRepository>();
        shiftRepo.Setup(r => r.GetByIdAsync(shiftId, It.IsAny<CancellationToken>())).ReturnsAsync(shift);
        var shiftService = new ShiftService(shiftRepo.Object, uow, tenant, cashbookService);

        // 1. Khiếu nại tạm giữ -> KHÔNG ghi Sổ quỹ
        await shiftService.ConfirmHandoverAsync(
            shiftId,
            new ConfirmHandoverRequest(HandoverStatus.DISPUTED, DisputeReason: "Nghi NV gõ nhầm 1.050.000đ"),
            "owner-1");

        Assert.Equal(HandoverStatus.DISPUTED, shift.HandoverStatus);
        Assert.Equal(CashbookPostingStatus.NotPosted, shift.CashbookPostingStatus);
        Assert.Equal(500_000m, till.CurrentBalance);
        Assert.Empty(cashbookRepo.Items);
        Assert.Contains("[KHIẾU NẠI BÀN GIAO]", shift.Notes);

        // 2. Sau đối soát, Chủ chốt lại đúng 1.500.000đ -> ghi sổ khớp 0đ lệch, không sinh ADJ thừa
        await shiftService.ConfirmHandoverAsync(
            shiftId,
            new ConfirmHandoverRequest(
                Status: HandoverStatus.CONFIRMED,
                VerifiedActualCashCounted: 1_500_000m,
                VerifiedRetainedFloatAmount: 500_000m,
                VerifiedDroppedToSafeAmount: 1_000_000m,
                ResolutionNote: "Đếm lại két đủ 1.500.000đ, thu ngân gõ nhầm"),
            "owner-1");

        Assert.Equal(HandoverStatus.CONFIRMED, shift.HandoverStatus);
        Assert.Equal(CashbookPostingStatus.Posted, shift.CashbookPostingStatus);
        Assert.Equal(1_500_000m, shift.ActualCashCounted);
        Assert.Equal(0m, shift.Discrepancy);
        Assert.Equal(500_000m, till.CurrentBalance);
        var safe = Assert.Single(cashbookRepo.AccountRepo.Items, a => a.AccountType == FinanceAccountType.Safe);
        Assert.Equal(1_000_000m, safe.CurrentBalance);
        Assert.DoesNotContain(cashbookRepo.Items, e => e.SourceType == "ADJUSTMENT");
        Assert.Contains("[CHỦ XÁC MINH LẠI SỐ TIỀN (owner-1)]", shift.Notes);

        // 3. Gọi duyệt lại lần 2 bị chặn
        var dupEx = await Assert.ThrowsAsync<BusinessException>(() =>
            shiftService.ConfirmHandoverAsync(shiftId, new ConfirmHandoverRequest(HandoverStatus.CONFIRMED), "owner-1"));
        Assert.Equal("HANDOVER_ALREADY_CONFIRMED", dupEx.ErrorCode);
    }

    [Fact]
    public async Task ConfirmHandover_OpeningDiscrepancy_RequiresAck_AndIncludesReasonOnAdjustmentEntries()
    {
        var branchId = Guid.NewGuid();
        var tenant = new TestTenantContext { CurrentRole = "STORE_OWNER", CurrentBranchId = branchId };
        var uow = new TestUnitOfWork();
        var cashbookRepo = new TestCashbookRepo();
        var cashbookService = new CashbookService(cashbookRepo, cashbookRepo.AccountRepo, tenant, uow);

        var till = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            AccountType = FinanceAccountType.Till,
            AccountName = "Két quầy 1",
            CurrentBalance = 1_500_000m,
            IsActive = true
        };
        cashbookRepo.AccountRepo.Items.Add(till);

        var prevShift = new ShiftZReport
        {
            Id = Guid.NewGuid(),
            TillId = till.Id,
            HandoverStatus = HandoverStatus.CONFIRMED,
            CashbookPostingStatus = CashbookPostingStatus.Posted,
            RetainedFloatAmount = 1_500_000m
        };
        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            TillId = till.Id,
            PrevShiftId = prevShift.Id,
            PrevShift = prevShift,
            ShiftCode = "CA-20261209-11",
            ShiftName = "Ca tối",
            Status = ShiftState.Closed,
            HandoverStatus = HandoverStatus.PENDING,
            CashbookPostingStatus = CashbookPostingStatus.NotPosted,
            OpeningFloat = 0m,
            TotalCashSales = 500_000m,
            ExpectedCash = 500_000m,
            ActualCashCounted = 450_000m,
            Discrepancy = -50_000m,
            RetainedFloatAmount = 200_000m,
            DroppedToSafeAmount = 250_000m,
            Notes = "Rút tiền mặt quên lập phiếu và thiếu 50k tiền thối",
            CashMovements = new List<ShiftCashMovement>()
        };

        var shiftRepo = new Mock<IShiftRepository>();
        shiftRepo.Setup(r => r.GetByIdAsync(shiftId, It.IsAny<CancellationToken>())).ReturnsAsync(shift);
        var shiftService = new ShiftService(shiftRepo.Object, uow, tenant, cashbookService);

        // Chưa tick xác nhận lệch đầu ca -> bị chặn
        var ackEx = await Assert.ThrowsAsync<BusinessException>(() =>
            shiftService.ConfirmHandoverAsync(shiftId, new ConfirmHandoverRequest(HandoverStatus.CONFIRMED), "owner-1"));
        Assert.Equal("OPENING_DISCREPANCY_ACK_REQUIRED", ackEx.ErrorCode);
        Assert.Equal(CashbookPostingStatus.NotPosted, shift.CashbookPostingStatus);

        // Đã tick xác nhận -> hạch toán thành công và phiếu ADJ / OPEN-ADJ có kèm lý do
        await shiftService.ConfirmHandoverAsync(
            shiftId,
            new ConfirmHandoverRequest(HandoverStatus.CONFIRMED, AcknowledgeOpeningDiscrepancy: true),
            "owner-1");

        Assert.Equal(HandoverStatus.CONFIRMED, shift.HandoverStatus);
        Assert.Equal(CashbookPostingStatus.Posted, shift.CashbookPostingStatus);
        Assert.Equal(200_000m, till.CurrentBalance);
        Assert.Contains(cashbookRepo.Items, e =>
            e.ReferenceCode == "OPEN-ADJ-CA-20261209-11"
            && e.Description.Contains("Rút tiền mặt quên lập phiếu"));
        Assert.Contains(cashbookRepo.Items, e =>
            e.ReferenceCode == "ADJ-CA-20261209-11"
            && e.Amount == 50_000m
            && e.Description.Contains("Rút tiền mặt quên lập phiếu"));
    }

    [Fact]
    public async Task ConfirmHandover_VerifiedOverrideValidation_RejectsMissingNoteOrMismatch()
    {
        var branchId = Guid.NewGuid();
        var tenant = new TestTenantContext { CurrentRole = "STORE_OWNER", CurrentBranchId = branchId };
        var uow = new TestUnitOfWork();
        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            ShiftCode = "CA-20261209-12",
            Status = ShiftState.Closed,
            HandoverStatus = HandoverStatus.PENDING,
            ExpectedCash = 1_000_000m,
            ActualCashCounted = 900_000m,
            CashMovements = new List<ShiftCashMovement>()
        };

        var shiftRepo = new Mock<IShiftRepository>();
        shiftRepo.Setup(r => r.GetByIdAsync(shiftId, It.IsAny<CancellationToken>())).ReturnsAsync(shift);
        var shiftService = new ShiftService(shiftRepo.Object, uow, tenant, cashbookService: null);

        var mismatchEx = await Assert.ThrowsAsync<BusinessException>(() =>
            shiftService.ConfirmHandoverAsync(
                shiftId,
                new ConfirmHandoverRequest(
                    HandoverStatus.CONFIRMED,
                    VerifiedActualCashCounted: 1_000_000m,
                    VerifiedRetainedFloatAmount: 400_000m,
                    VerifiedDroppedToSafeAmount: 500_000m,
                    ResolutionNote: "Đếm lại"),
                "owner-1"));
        Assert.Equal("VERIFIED_CASH_MISMATCH", mismatchEx.ErrorCode);

        var missingNoteEx = await Assert.ThrowsAsync<BusinessException>(() =>
            shiftService.ConfirmHandoverAsync(
                shiftId,
                new ConfirmHandoverRequest(
                    HandoverStatus.CONFIRMED,
                    VerifiedActualCashCounted: 1_000_000m,
                    VerifiedRetainedFloatAmount: 400_000m,
                    VerifiedDroppedToSafeAmount: 600_000m,
                    ResolutionNote: "   "),
                "owner-1"));
        Assert.Equal("RESOLUTION_NOTE_REQUIRED", missingNoteEx.ErrorCode);
    }

    [Fact]
    public async Task ConfirmHandover_WhenPreviousShiftOnSameTillIsPending_BlocksReverseConfirmUntilPreviousConfirmed()
    {
        var branchId = Guid.NewGuid();
        var tenant = new TestTenantContext { CurrentRole = "STORE_OWNER", CurrentBranchId = branchId };
        var uow = new TestUnitOfWork();
        var cashbookRepo = new TestCashbookRepo();
        var cashbookService = new CashbookService(cashbookRepo, cashbookRepo.AccountRepo, tenant, uow);

        var till = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            AccountType = FinanceAccountType.Till,
            AccountName = "Két quầy chính",
            CurrentBalance = 1_000_000m,
            IsActive = true
        };
        cashbookRepo.AccountRepo.Items.Add(till);

        var shift1 = new ShiftZReport
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            TillId = till.Id,
            ShiftCode = "CA-20261210-01",
            ShiftName = "Ca sáng",
            Status = ShiftState.Closed,
            HandoverStatus = HandoverStatus.PENDING,
            CashbookPostingStatus = CashbookPostingStatus.NotPosted,
            OpeningFloat = 1_000_000m,
            TotalCashSales = 500_000m,
            ExpectedCash = 1_500_000m,
            ActualCashCounted = 1_500_000m,
            RetainedFloatAmount = 900_000m,
            DroppedToSafeAmount = 600_000m,
            CashMovements = new List<ShiftCashMovement>()
        };

        var shift2 = new ShiftZReport
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            TillId = till.Id,
            PrevShiftId = shift1.Id,
            PrevShift = shift1,
            ShiftCode = "CA-20261210-02",
            ShiftName = "Ca chiều",
            Status = ShiftState.Closed,
            HandoverStatus = HandoverStatus.PENDING,
            CashbookPostingStatus = CashbookPostingStatus.NotPosted,
            OpeningFloat = 900_000m,
            TotalCashSales = 200_000m,
            ExpectedCash = 1_100_000m,
            ActualCashCounted = 1_100_000m,
            RetainedFloatAmount = 500_000m,
            DroppedToSafeAmount = 600_000m,
            CashMovements = new List<ShiftCashMovement>()
        };

        var shiftRepo = new Mock<IShiftRepository>();
        shiftRepo.Setup(r => r.GetByIdAsync(shift1.Id, It.IsAny<CancellationToken>())).ReturnsAsync(shift1);
        shiftRepo.Setup(r => r.GetByIdAsync(shift2.Id, It.IsAny<CancellationToken>())).ReturnsAsync(shift2);
        var shiftService = new ShiftService(shiftRepo.Object, uow, tenant, cashbookService);

        // Duyệt ngược Ca 2 trước Ca 1 trên cùng két quầy -> bị chặn
        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            shiftService.ConfirmHandoverAsync(shift2.Id, new ConfirmHandoverRequest(HandoverStatus.CONFIRMED), "owner-1"));
        Assert.Equal("PREVIOUS_SHIFT_NOT_POSTED", ex.ErrorCode);
        Assert.Equal(CashbookPostingStatus.NotPosted, shift2.CashbookPostingStatus);
        Assert.Empty(cashbookRepo.Items);

        // Vẫn cho phép đánh dấu Tạm giữ đối soát (DISPUTED) Ca 2 khi Ca 1 chưa duyệt
        await shiftService.ConfirmHandoverAsync(shift2.Id, new ConfirmHandoverRequest(HandoverStatus.DISPUTED, "Chờ kiểm tra lại"), "owner-1");
        Assert.Equal(HandoverStatus.DISPUTED, shift2.HandoverStatus);

        // Duyệt đúng thứ tự Ca 1 -> Ca 2: số dư két quầy khớp chính xác 500.000đ của Ca 2
        await shiftService.ConfirmHandoverAsync(shift1.Id, new ConfirmHandoverRequest(HandoverStatus.CONFIRMED), "owner-1");
        Assert.Equal(900_000m, till.CurrentBalance);

        await shiftService.ConfirmHandoverAsync(shift2.Id, new ConfirmHandoverRequest(HandoverStatus.CONFIRMED), "owner-1");
        Assert.Equal(HandoverStatus.CONFIRMED, shift2.HandoverStatus);
        Assert.Equal(CashbookPostingStatus.Posted, shift2.CashbookPostingStatus);
        Assert.Equal(500_000m, till.CurrentBalance);
    }

    [Fact]
    public async Task ConfirmHandover_WithLongNotesAndOwnerOverride_PreservesResolutionNoteAndHidesRawGuidInCashbook()
    {
        var branchId = Guid.NewGuid();
        var tenant = new TestTenantContext { CurrentRole = "STORE_OWNER", CurrentBranchId = branchId };
        var uow = new TestUnitOfWork();
        var cashbookRepo = new TestCashbookRepo();
        var cashbookService = new CashbookService(cashbookRepo, cashbookRepo.AccountRepo, tenant, uow);

        var till = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            AccountType = FinanceAccountType.Till,
            AccountName = "Két quầy chính",
            CurrentBalance = 300_000m,
            IsActive = true
        };
        cashbookRepo.AccountRepo.Items.Add(till);

        var prevShift = new ShiftZReport
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            TillId = till.Id,
            ShiftCode = "CA-20261210-04",
            ShiftName = "Ca 1",
            Status = ShiftState.Closed,
            HandoverStatus = HandoverStatus.CONFIRMED,
            CashbookPostingStatus = CashbookPostingStatus.Posted,
            RetainedFloatAmount = 300_000m
        };

        var shiftId = Guid.NewGuid();
        var shift = new ShiftZReport
        {
            Id = shiftId,
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            TillId = till.Id,
            PrevShiftId = prevShift.Id,
            PrevShift = prevShift,
            ShiftCode = "CA-20261210-05",
            ShiftName = "Ca 2",
            Status = ShiftState.Closed,
            HandoverStatus = HandoverStatus.DISPUTED,
            CashbookPostingStatus = CashbookPostingStatus.NotPosted,
            OpeningFloat = 295_000m,
            TotalCashSales = 50_000m,
            ExpectedCash = 345_000m,
            ActualCashCounted = 330_000m,
            Discrepancy = -15_000m,
            RetainedFloatAmount = 300_000m,
            DroppedToSafeAmount = 30_000m,
            Notes = "[Lệch đầu ca -5,000đ | Kỳ vọng: 300,000đ] Ghi chú đầu ca rất dài " + new string('A', 220)
                + " | Thiếu 15k cuối ca | [KHIẾU NẠI BÀN GIAO]: Tạm giữ đối soát Ca 2",
            CashMovements = new List<ShiftCashMovement>()
        };

        var shiftRepo = new Mock<IShiftRepository>();
        shiftRepo.Setup(r => r.GetByIdAsync(shiftId, It.IsAny<CancellationToken>())).ReturnsAsync(shift);
        var shiftService = new ShiftService(shiftRepo.Object, uow, tenant, cashbookService);

        string rawOwnerGuid = Guid.NewGuid().ToString();
        string resolutionNote = "QA R29 tim thay to 10k kep trong ket";
        await shiftService.ConfirmHandoverAsync(
            shiftId,
            new ConfirmHandoverRequest(
                HandoverStatus.CONFIRMED,
                AcknowledgeOpeningDiscrepancy: true,
                VerifiedActualCashCounted: 340_000m,
                VerifiedRetainedFloatAmount: 300_000m,
                VerifiedDroppedToSafeAmount: 40_000m,
                ResolutionNote: resolutionNote),
            rawOwnerGuid);

        var adjustmentEntries = cashbookRepo.Items
            .Where(e => e.ReferenceCode is "OPEN-ADJ-CA-20261210-05" or "ADJ-CA-20261210-05")
            .ToList();
        Assert.Equal(2, adjustmentEntries.Count);
        foreach (var entry in adjustmentEntries)
        {
            Assert.True(entry.Description.Length <= 500);
            Assert.Contains(resolutionNote, entry.Description);
            Assert.Contains("Chủ cửa hàng", entry.Description);
            Assert.DoesNotContain(rawOwnerGuid, entry.Description);
        }
    }
}
