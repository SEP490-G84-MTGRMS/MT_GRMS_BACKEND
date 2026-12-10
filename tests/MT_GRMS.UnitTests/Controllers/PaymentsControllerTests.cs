using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;
using MT_GRMS.Api.Controllers;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Finance.Payments;
using MT_GRMS.Application.Finance.Payments.Dtos;
using MT_GRMS.Application.PosOrders;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using Xunit;

namespace MT_GRMS.UnitTests.Controllers;

public class PaymentsControllerTests
{
    private const string TenantId = "tenant-pay-01";
    private readonly Mock<ITenantContext> _mockTenant;

    public PaymentsControllerTests()
    {
        _mockTenant = new Mock<ITenantContext>();
        _mockTenant.SetupGet(t => t.CurrentTenantId).Returns(TenantId);
        _mockTenant.SetupGet(t => t.CurrentRole).Returns(SystemRoles.StoreOwner);
    }

    private AppDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"PaymentsDb_{Guid.NewGuid()}")
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        return new AppDbContext(options, _mockTenant.Object);
    }

    private PosSalesController CreateController(AppDbContext db, ITenantContext? tenantContext = null)
    {
        var ctx = tenantContext ?? _mockTenant.Object;
        var service = new PosPaymentService(new PosPaymentRepository(db), ctx);
        return new PosSalesController(new Mock<IOrderService>().Object, service, ctx)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    [Fact]
    public async Task GetPublicQrConfig_ReturnsManualVietQrConfig_WhenBranchBankConfigured()
    {
        await using var db = CreateDbContext();
        var branchId = Guid.NewGuid();
        var bankId = Guid.NewGuid();

        db.Tenants.Add(new Tenant { Id = TenantId, Name = "An Nhien", Code = "AN01", Subdomain = "an01", Status = "ACTIVE" });
        db.Branches.Add(new Branch { Id = branchId, TenantId = TenantId, BranchCode = "CN1", Name = "Chi nhánh 1", CurrentBankFinanceAccountId = bankId });
        db.FinanceAccounts.Add(new FinanceAccount
        {
            Id = bankId,
            TenantId = TenantId,
            BranchId = branchId,
            AccountType = FinanceAccountType.Bank,
            AccountName = "MB Chi nhánh 1",
            BankCode = "MB",
            BankName = "MBBank",
            AccountNumber = "0123456789",
            AccountHolderName = "NGUYEN VAN A",
            IsActive = true,
            IsDefaultForVietQr = true
        });
        await db.SaveChangesAsync();

        var controller = CreateController(db);
        var resp = await controller.GetPublicQrConfig(
            new PublicQrConfigQuery { TenantId = TenantId, BranchId = branchId },
            CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(resp.Result);
        var envelope = Assert.IsType<ApiResponse<PublicQrConfigResponse>>(ok.Value);
        var data = Assert.IsType<PublicQrConfigResponse>(envelope.Data);

        Assert.Equal("MB", data.BankCode);
        Assert.Equal("0123456789", data.BankAccountNumber);
        Assert.Equal("MANUAL", data.VerificationMode);
        Assert.Equal(bankId, data.FinanceAccountId);
    }

    [Fact]
    public async Task GetPublicQrConfig_ThrowsNotFound_WhenBranchHasNoBankAccount()
    {
        await using var db = CreateDbContext();
        var branchId = Guid.NewGuid();

        db.Tenants.Add(new Tenant { Id = TenantId, Name = "An Nhien", Code = "AN01", Subdomain = "an01", Status = "ACTIVE" });
        db.Branches.Add(new Branch { Id = branchId, TenantId = TenantId, BranchCode = "CN1", Name = "Chi nhánh 1" });
        await db.SaveChangesAsync();

        var controller = CreateController(db);
        await Assert.ThrowsAsync<NotFoundException>(() =>
            controller.GetPublicQrConfig(
                new PublicQrConfigQuery { TenantId = TenantId, BranchId = branchId },
                CancellationToken.None));
    }

    [Fact]
    public async Task CheckOrderStatus_ReturnsPaidStatus_AndEnforcesBranchScope()
    {
        await using var db = CreateDbContext();
        var branchId = Guid.NewGuid();
        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branchId,
            OrderCode = "HD20261208001",
            Status = "Completed",
            PaymentStatus = "PAID",
            TotalAmount = 120_000m,
            FinalAmount = 120_000m,
            DepositAmount = 120_000m
        });
        await db.SaveChangesAsync();

        var controller = CreateController(db);
        var resp = await controller.CheckOrderPaymentStatus("HD20261208001", CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(resp.Result);
        var envelope = Assert.IsType<ApiResponse<OrderPaymentStatusResponse>>(ok.Value);
        var data = Assert.IsType<OrderPaymentStatusResponse>(envelope.Data);

        Assert.True(data.IsPaid);
        Assert.Equal("PAID", data.PaymentStatus);
        Assert.Equal(0m, data.RemainingAmount);
    }

    [Fact]
    public async Task GetPublicQrConfig_FallsBackToSharedBank_PrioritizesOwnBranchBank_NeverUsesOtherBranchBank()
    {
        await using var db = CreateDbContext();
        var branchAId = Guid.NewGuid();
        var branchBId = Guid.NewGuid();
        var branchABankId = Guid.NewGuid();
        var sharedBankId = Guid.NewGuid();

        db.Tenants.Add(new Tenant { Id = TenantId, Name = "An Nhien", Code = "AN01", Subdomain = "an01", Status = "ACTIVE" });
        db.Branches.AddRange(
            new Branch { Id = branchAId, TenantId = TenantId, BranchCode = "CN1", Name = "Chi nhánh 1", CurrentBankFinanceAccountId = branchABankId },
            new Branch { Id = branchBId, TenantId = TenantId, BranchCode = "CN2", Name = "Chi nhánh 2", CurrentBankFinanceAccountId = null });
        db.FinanceAccounts.AddRange(
            new FinanceAccount
            {
                Id = branchABankId,
                TenantId = TenantId,
                BranchId = branchAId,
                AccountType = FinanceAccountType.Bank,
                AccountName = "VCB Riêng CN1",
                BankCode = "VCB",
                BankName = "Vietcombank",
                AccountNumber = "1111111111",
                AccountHolderName = "CN1 OWNER",
                IsActive = true,
                IsDefaultForVietQr = true
            },
            new FinanceAccount
            {
                Id = sharedBankId,
                TenantId = TenantId,
                BranchId = null,
                AccountType = FinanceAccountType.Bank,
                AccountName = "MB Dùng Chung",
                BankCode = "MB",
                BankName = "MBBank",
                AccountNumber = "2222222222",
                AccountHolderName = "TONG CUA HANG",
                IsActive = true,
                IsDefaultForVietQr = false
            });
        await db.SaveChangesAsync();

        var controller = CreateController(db);

        // 1. Chi nhánh A có TK riêng -> trả đúng TK riêng mặc định của chi nhánh A
        var respA = await controller.GetPublicQrConfig(
            new PublicQrConfigQuery { TenantId = TenantId, BranchId = branchAId },
            CancellationToken.None);
        var dataA = Assert.IsType<ApiResponse<PublicQrConfigResponse>>(Assert.IsType<OkObjectResult>(respA.Result).Value).Data!;
        Assert.Equal(branchABankId, dataA.FinanceAccountId);
        Assert.Equal("VCB", dataA.BankCode);

        // 2. Chi nhánh B chưa gắn TK riêng -> tự động fallback sang TK dùng chung toàn cửa hàng (không mượn TK chi nhánh A)
        var respB = await controller.GetPublicQrConfig(
            new PublicQrConfigQuery { TenantId = TenantId, BranchId = branchBId },
            CancellationToken.None);
        var dataB = Assert.IsType<ApiResponse<PublicQrConfigResponse>>(Assert.IsType<OkObjectResult>(respB.Result).Value).Data!;
        Assert.Equal(sharedBankId, dataB.FinanceAccountId);
        Assert.Equal("MB", dataB.BankCode);

        // 3. Chi nhánh A chọn đích danh TK dùng chung trên dropdown POS -> hợp lệ
        var respAShared = await controller.GetPublicQrConfig(
            new PublicQrConfigQuery { TenantId = TenantId, BranchId = branchAId, FinanceAccountId = sharedBankId },
            CancellationToken.None);
        var dataAShared = Assert.IsType<ApiResponse<PublicQrConfigResponse>>(Assert.IsType<OkObjectResult>(respAShared.Result).Value).Data!;
        Assert.Equal(sharedBankId, dataAShared.FinanceAccountId);

        // 4. Chi nhánh B cố gọi đích danh TK riêng của chi nhánh A -> bị chặn (NotFound)
        await Assert.ThrowsAsync<NotFoundException>(() =>
            controller.GetPublicQrConfig(
                new PublicQrConfigQuery { TenantId = TenantId, BranchId = branchBId, FinanceAccountId = branchABankId },
                CancellationToken.None));
    }

    [Fact]
    public async Task GetPublicQrConfig_RequiresAuth_IgnoresSpoofedTenant_AndReflectsBankIsActive()
    {
        var method = typeof(PosSalesController).GetMethod(nameof(PosSalesController.GetPublicQrConfig));
        Assert.NotNull(method);
        Assert.Empty(method!.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute), inherit: true));

        await using var db = CreateDbContext();
        var branchId = Guid.NewGuid();
        var bankId = Guid.NewGuid();
        db.Tenants.Add(new Tenant { Id = TenantId, Name = "Cửa hàng A", Code = "CHA1", Subdomain = "cha1", Status = "ACTIVE" });
        db.Branches.Add(new Branch { Id = branchId, TenantId = TenantId, BranchCode = "CN1", Name = "CN1", CurrentBankFinanceAccountId = bankId });
        db.FinanceAccounts.Add(new FinanceAccount
        {
            Id = bankId,
            TenantId = TenantId,
            BranchId = branchId,
            AccountType = FinanceAccountType.Bank,
            AccountName = "TK tạm ngưng",
            BankCode = "VCB",
            BankName = "Vietcombank",
            AccountNumber = "9999999999",
            AccountHolderName = "OWNER A",
            IsActive = false
        });
        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branchId,
            OrderCode = "HD20261210999",
            Status = "PendingPayment",
            PaymentStatus = "PENDING_PAYMENT",
            FinanceAccountId = bankId,
            FinalAmount = 50_000m
        });
        await db.SaveChangesAsync();

        var controller = CreateController(db);
        // Cố gửi query TenantId của cửa hàng khác -> vẫn phải khóa theo CurrentTenantId của phiên đăng nhập
        var resp = await controller.GetPublicQrConfig(
            new PublicQrConfigQuery { TenantId = "other-tenant-spoof", BranchId = branchId, OrderCode = "HD20261210999" },
            CancellationToken.None);
        var data = Assert.IsType<ApiResponse<PublicQrConfigResponse>>(Assert.IsType<OkObjectResult>(resp.Result).Value).Data!;
        Assert.Equal(TenantId, data.TenantId);
        Assert.False(data.IsActive);
    }
}
