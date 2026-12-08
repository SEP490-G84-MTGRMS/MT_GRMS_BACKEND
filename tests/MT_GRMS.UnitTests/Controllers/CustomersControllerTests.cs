using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Moq;
using MT_GRMS.Api.Controllers;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Debt;
using MT_GRMS.Application.Debt.Dtos;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using Xunit;

namespace MT_GRMS.UnitTests.Controllers;

public class CustomersControllerTests
{
    private readonly Mock<ITenantContext> _mockTenant;
    private const string TenantId = "tenant-cust-01";

    public CustomersControllerTests()
    {
        _mockTenant = new Mock<ITenantContext>();
        _mockTenant.SetupGet(t => t.CurrentTenantId).Returns(TenantId);
        _mockTenant.SetupGet(t => t.CurrentRole).Returns("STORE_OWNER");
    }

    private AppDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"CustomersDb_{Guid.NewGuid()}")
            .Options;

        return new AppDbContext(options, _mockTenant.Object);
    }

    private CustomersController CreateController(AppDbContext context)
    {
        var repo = new CustomerDebtRepository(context);
        var uow = new UnitOfWork(context);
        var cashbook = new Mock<ICashbookService>();
        var service = new CustomerDebtService(repo, cashbook.Object, _mockTenant.Object, uow);
        return new CustomersController(service);
    }

    [Fact]
    public async Task GetCustomers_ShouldReturnOk_WithFiltering_AndRejectInvalidDebtStatus()
    {
        using var context = CreateDbContext();
        context.Customers.AddRange(
            new Customer
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                CustomerCode = "KH01",
                Name = "Nguyen Van A",
                Phone = "0901234567",
                TotalDebt = 0m
            },
            new Customer
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                CustomerCode = "KH02",
                Name = "Tran Thi B",
                Phone = "0909999999",
                TotalDebt = 500_000m
            }
        );
        await context.SaveChangesAsync();

        var controller = CreateController(context);

        var res1 = await controller.GetCustomers(new CustomerListQuery("Nguyen", null), CancellationToken.None);
        var apiRes1 = Assert.IsType<ApiResponse<List<CustomerResponse>>>(Assert.IsType<OkObjectResult>(res1.Result).Value);
        Assert.Equal("KH01", Assert.Single(apiRes1.Data!).CustomerCode);

        var res2 = await controller.GetCustomers(new CustomerListQuery(null, "NO_DEBT"), CancellationToken.None);
        var apiRes2 = Assert.IsType<ApiResponse<List<CustomerResponse>>>(Assert.IsType<OkObjectResult>(res2.Result).Value);
        Assert.Equal("KH01", Assert.Single(apiRes2.Data!).CustomerCode);

        var res3 = await controller.GetCustomers(new CustomerListQuery(null, "DEBT"), CancellationToken.None);
        var apiRes3 = Assert.IsType<ApiResponse<List<CustomerResponse>>>(Assert.IsType<OkObjectResult>(res3.Result).Value);
        Assert.Equal("KH02", Assert.Single(apiRes3.Data!).CustomerCode);

        // Invalid filter must throw INVALID_FILTER (no silent fallback)
        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            controller.GetCustomers(new CustomerListQuery(null, "INVALID_VAL"), CancellationToken.None));
        Assert.Equal("INVALID_FILTER", ex.ErrorCode);
    }

    [Fact]
    public async Task GetCustomers_AndDetail_CoverMixedAndPartialCreditOrdersAccurately()
    {
        using var context = CreateDbContext();
        var customerId = Guid.NewGuid();
        context.Customers.Add(new Customer
        {
            Id = customerId,
            TenantId = TenantId,
            CustomerCode = "KH-MIX",
            Name = "Khach Ket Hop",
            Phone = "0905551111",
            TotalDebt = 450_000m
        });

        // Đơn MIXED: 500k = 200k CASH + 300k CREDIT
        context.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = Guid.NewGuid(),
            CustomerId = customerId,
            OrderCode = "HD-MIX-01",
            OrderDate = DateTime.UtcNow.AddHours(-2),
            Status = "Completed",
            PaymentMethod = "MIXED",
            PaymentStatus = "PARTIALLY_PAID",
            FinalAmount = 500_000m,
            DepositAmount = 200_000m,
            PaymentSplitsJson = OrderPaymentSplitHelper.SerializeSplits(
            [
                new OrderPaymentSplitEntry("CASH", 200_000m),
                new OrderPaymentSplitEntry("CREDIT", 300_000m)
            ])
        });

        // Đơn CREDIT trả trước 1 phần: 250k = 100k CASH + 150k CREDIT
        context.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = Guid.NewGuid(),
            CustomerId = customerId,
            OrderCode = "HD-PART-02",
            OrderDate = DateTime.UtcNow.AddHours(-1),
            Status = "Completed",
            PaymentMethod = "CREDIT",
            PaymentStatus = "PARTIALLY_PAID",
            FinalAmount = 250_000m,
            DepositAmount = 100_000m,
            PaymentSplitsJson = OrderPaymentSplitHelper.SerializeSplits(
            [
                new OrderPaymentSplitEntry("CASH", 100_000m),
                new OrderPaymentSplitEntry("CREDIT", 150_000m)
            ])
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context);

        // Tìm kiếm theo mã đơn MIXED phải tìm ra khách hàng
        var searchRes = await controller.GetCustomers(new CustomerListQuery("HD-MIX-01"), CancellationToken.None);
        var listed = Assert.Single(Assert.IsType<ApiResponse<List<CustomerResponse>>>(Assert.IsType<OkObjectResult>(searchRes.Result).Value).Data!);
        Assert.Equal(customerId, listed.Id);
        Assert.Equal(450_000m, listed.CurrentDebtAR);

        // Chi tiết khách hàng hiển thị đúng số tiền ghi nợ thực tế + tổng đơn + loại thanh toán của từng đơn (300k & 150k)
        var detailRes = await controller.GetCustomerById(customerId, CancellationToken.None);
        var detail = Assert.IsType<ApiResponse<CustomerResponse>>(Assert.IsType<OkObjectResult>(detailRes.Result).Value).Data!;
        Assert.Equal(2, detail.Invoices!.Count);
        Assert.Contains(detail.Invoices, i => i.Id == "HD-MIX-01" && i.Amount == 300_000m && i.PaymentMethod == "MIXED" && i.OrderTotal == 500_000m);
        Assert.Contains(detail.Invoices, i => i.Id == "HD-PART-02" && i.Amount == 150_000m && i.PaymentMethod == "CREDIT" && i.OrderTotal == 250_000m);
    }

    [Fact]
    public async Task GetCustomerById_ShouldHandleFound_AndNotFound()
    {
        using var context = CreateDbContext();
        var id = Guid.NewGuid();
        context.Customers.Add(new Customer
        {
            Id = id,
            TenantId = TenantId,
            CustomerCode = "KH01",
            Name = "Nguyen Van A",
            Phone = "0901234567"
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context);

        var resFound = await controller.GetCustomerById(id, CancellationToken.None);
        var apiRes = Assert.IsType<ApiResponse<CustomerResponse>>(Assert.IsType<OkObjectResult>(resFound.Result).Value);
        Assert.True(apiRes.Success);
        Assert.Equal(id, apiRes.Data?.Id);

        await Assert.ThrowsAsync<NotFoundException>(() => controller.GetCustomerById(Guid.NewGuid(), CancellationToken.None));

        _mockTenant.SetupGet(t => t.CurrentTenantId).Returns("tenant-cust-02");
        await Assert.ThrowsAsync<NotFoundException>(() => controller.GetCustomerById(id, CancellationToken.None));
    }

    [Fact]
    public async Task CreateCustomer_ShouldHandleValidation_AndSuccess()
    {
        using var context = CreateDbContext();
        var controller = CreateController(context);

        await Assert.ThrowsAsync<ValidationException>(() =>
            controller.CreateCustomer(new CreateCustomerRequest("0901234567", "<b>Customer</b>", null, null), CancellationToken.None));

        await Assert.ThrowsAsync<ValidationException>(() =>
            controller.CreateCustomer(new CreateCustomerRequest("", "Nguyen Van C", null, null), CancellationToken.None));

        await Assert.ThrowsAsync<ValidationException>(() =>
            controller.CreateCustomer(new CreateCustomerRequest("0901234567", "  ", null, null), CancellationToken.None));

        var reqSuccess = new CreateCustomerRequest(" 0901234567 ", " Nguyen Van C ", "c@example.com", "Hanoi");
        var resSuccess = await controller.CreateCustomer(reqSuccess, CancellationToken.None);
        var apiRes = Assert.IsType<ApiResponse<CustomerResponse>>(Assert.IsType<OkObjectResult>(resSuccess.Result).Value);
        Assert.True(apiRes.Success);
        Assert.Equal("Nguyen Van C", apiRes.Data?.FullName);
        Assert.Equal("0901234567", apiRes.Data?.PhoneNumber);
        Assert.Equal(0m, apiRes.Data?.CurrentDebtAR);

        var dupEx = await Assert.ThrowsAsync<BusinessException>(() => controller.CreateCustomer(reqSuccess, CancellationToken.None));
        Assert.Equal("PHONE_EXISTS", dupEx.ErrorCode);
    }

    [Fact]
    public async Task UpdateCustomer_ShouldHandleNotFound_Validation_AndSuccess()
    {
        using var context = CreateDbContext();
        var id = Guid.NewGuid();
        context.Customers.Add(new Customer
        {
            Id = id,
            TenantId = TenantId,
            CustomerCode = "KH-UPD",
            Name = "Old Name",
            Phone = "0911222333",
            TotalDebt = 1_500_000m
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            controller.UpdateCustomer(Guid.NewGuid(), new UpdateCustomerRequest(null, null, null), CancellationToken.None));

        await Assert.ThrowsAsync<ValidationException>(() =>
            controller.UpdateCustomer(id, new UpdateCustomerRequest("Name <script>", null, null), CancellationToken.None));

        await Assert.ThrowsAsync<ValidationException>(() =>
            controller.UpdateCustomer(id, new UpdateCustomerRequest("  ", null, null), CancellationToken.None));

        var reqSuccess = new UpdateCustomerRequest(
            FullName: "New Clean Name",
            Email: " new@test.com ",
            Address: " 123 Le Loi "
        );
        var resSuccess = await controller.UpdateCustomer(id, reqSuccess, CancellationToken.None);
        var apiRes = Assert.IsType<ApiResponse<CustomerResponse>>(Assert.IsType<OkObjectResult>(resSuccess.Result).Value);
        Assert.True(apiRes.Success);
        Assert.Equal("New Clean Name", apiRes.Data?.FullName);
        Assert.Equal("new@test.com", apiRes.Data?.Email);
        Assert.Equal("123 Le Loi", apiRes.Data?.Address);
        Assert.Equal(1_500_000m, apiRes.Data?.CurrentDebtAR);
    }

    [Fact]
    public async Task GetCustomers_AndGetCustomerById_AsStaff_HidesArDebtData()
    {
        using var context = CreateDbContext();
        var customerId = Guid.NewGuid();
        context.Customers.Add(new Customer
        {
            Id = customerId,
            TenantId = TenantId,
            CustomerCode = "KH-DEBT-01",
            Name = "Khach Co No",
            Phone = "0908887776",
            TotalDebt = 750_000m,
            RewardPoints = 120
        });
        context.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = Guid.NewGuid(),
            CustomerId = customerId,
            OrderCode = "DH-NO-01",
            OrderDate = DateTime.UtcNow,
            Status = "Completed",
            PaymentMethod = "DEBT",
            PaymentStatus = "UNPAID",
            TotalAmount = 750_000m,
            FinalAmount = 750_000m
        });
        await context.SaveChangesAsync();

        _mockTenant.SetupGet(t => t.CurrentRole).Returns("STAFF");
        var controller = CreateController(context);

        var listRes = await controller.GetCustomers(new CustomerListQuery(null, "NO_DEBT"), CancellationToken.None);
        var listed = Assert.Single(Assert.IsType<ApiResponse<List<CustomerResponse>>>(Assert.IsType<OkObjectResult>(listRes.Result).Value).Data!);
        Assert.Equal("KH-DEBT-01", listed.CustomerCode);
        Assert.Equal(120, listed.LoyaltyPoints);
        Assert.Equal(0m, listed.CurrentDebtAR);

        var detailRes = await controller.GetCustomerById(customerId, CancellationToken.None);
        var detail = Assert.IsType<ApiResponse<CustomerResponse>>(Assert.IsType<OkObjectResult>(detailRes.Result).Value).Data!;
        Assert.Equal(0m, detail.CurrentDebtAR);
        Assert.Empty(detail.Invoices!);
        Assert.Empty(detail.Payments!);
        Assert.Equal(120, detail.LoyaltyPoints);
    }

    [Fact]
    public async Task GetCustomers_AndDetail_ShouldIncludeMixedOrdersWithCreditSplit_AndExcludeMixedWithoutCredit()
    {
        using var context = CreateDbContext();
        var customerId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        context.Customers.Add(new Customer
        {
            Id = customerId,
            TenantId = TenantId,
            CustomerCode = "KH-MIX-01",
            Name = "Khach Ket Hop",
            Phone = "0903334445",
            TotalDebt = 350_000m
        });
        context.Orders.AddRange(
            // 1. Pure CREDIT order -> counted (200k)
            new Order
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchId = branchId,
                CustomerId = customerId,
                OrderCode = "HD-CREDIT-01",
                OrderDate = DateTime.UtcNow.AddMinutes(-30),
                Status = "Completed",
                PaymentMethod = "CREDIT",
                PaymentStatus = "DEBT",
                TotalAmount = 200_000m,
                FinalAmount = 200_000m
            },
            // 2. MIXED order with CASH + CREDIT -> counted (only 150k CREDIT portion)
            new Order
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchId = branchId,
                CustomerId = customerId,
                OrderCode = "HD-MIXED-DEBT",
                OrderDate = DateTime.UtcNow.AddMinutes(-20),
                Status = "Completed",
                PaymentMethod = "MIXED",
                PaymentStatus = "PARTIALLY_PAID",
                TotalAmount = 400_000m,
                FinalAmount = 400_000m,
                PaymentSplitsJson = "[{\"method\":\"CASH\",\"amount\":250000},{\"method\":\"CREDIT\",\"amount\":150000}]"
            },
            // 3. MIXED order with CASH + BANK only -> NOT counted as debt
            new Order
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchId = branchId,
                CustomerId = customerId,
                OrderCode = "HD-MIXED-NODEBT",
                OrderDate = DateTime.UtcNow.AddMinutes(-10),
                Status = "Completed",
                PaymentMethod = "MIXED",
                PaymentStatus = "PAID",
                TotalAmount = 300_000m,
                FinalAmount = 300_000m,
                PaymentSplitsJson = "[{\"method\":\"CASH\",\"amount\":100000},{\"method\":\"BANK\",\"amount\":200000}]"
            });
        await context.SaveChangesAsync();

        var controller = CreateController(context);

        // List: counts both pure CREDIT and MIXED-with-CREDIT (2 orders, 350k total debt)
        var listRes = await controller.GetCustomers(new CustomerListQuery(null, null), CancellationToken.None);
        var listOk = Assert.IsType<OkObjectResult>(listRes.Result);
        var listData = Assert.IsType<ApiResponse<List<CustomerResponse>>>(listOk.Value).Data!;
        var cust = Assert.Single(listData);
        Assert.Equal(2, cust.DebtOrderCount);
        Assert.Equal(350_000m, cust.TotalDebtPurchased);

        // Search by MIXED debt order code finds the customer
        var searchRes = await controller.GetCustomers(new CustomerListQuery("HD-MIXED-DEBT", null), CancellationToken.None);
        var searchOk = Assert.IsType<OkObjectResult>(searchRes.Result);
        var searchData = Assert.IsType<ApiResponse<List<CustomerResponse>>>(searchOk.Value).Data!;
        Assert.Equal(customerId, Assert.Single(searchData).Id);

        // Detail: returns both debt orders with exact debt amounts
        var detailRes = await controller.GetCustomerById(customerId, CancellationToken.None);
        var detailOk = Assert.IsType<OkObjectResult>(detailRes.Result);
        var detail = Assert.IsType<ApiResponse<CustomerResponse>>(detailOk.Value).Data!;
        Assert.Equal(2, detail.DebtOrderCount);
        Assert.Equal(350_000m, detail.TotalDebtPurchased);
        Assert.Equal(2, detail.Invoices!.Count);
        Assert.Contains(detail.Invoices, i => i.Id == "HD-MIXED-DEBT" && i.Amount == 150_000m);
        Assert.Contains(detail.Invoices, i => i.Id == "HD-CREDIT-01" && i.Amount == 200_000m);
    }
}
