using System;
using System.Collections.Generic;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MT_GRMS.Application;
using MT_GRMS.Application.Admin.Dtos;
using MT_GRMS.Application.AiPipeline.Dtos;
using MT_GRMS.Application.Branches.Dtos;
using MT_GRMS.Application.Debt.Dtos;
using MT_GRMS.Application.GoodsReceipts.Dtos;
using MT_GRMS.Application.HR.Payslips.Dtos;
using MT_GRMS.Application.Inventory.Dtos;
using MT_GRMS.Application.PosOrders.Dtos;
using MT_GRMS.Application.PosShifts.Dtos;
using MT_GRMS.Application.Reports.Dtos;
using MT_GRMS.Application.Stocktakes.Dtos;
using MT_GRMS.Application.Suppliers.Dtos;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.Identity;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Entities.System;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure;
using Xunit;

namespace MT_GRMS.UnitTests;

public class DomainAndDependencyInjectionTests
{
    [Fact]
    public void DependencyInjection_ApplicationServices_ShouldRegister()
    {
        var services = new ServiceCollection();
        services.AddApplicationServices();

        Assert.NotEmpty(services);
        // Verify core feature interfaces registered
        Assert.Contains(services, s => s.ServiceType == typeof(MT_GRMS.Application.Batches.IBatchService));
        Assert.Contains(services, s => s.ServiceType == typeof(MT_GRMS.Application.Inventory.IInventoryService));
    }

    [Fact]
    public void DependencyInjection_InfrastructureServices_InMemory_ShouldRegister()
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder().Build();

        services.AddInfrastructureServices(config);

        Assert.NotEmpty(services);
        Assert.Contains(services, s => s.ServiceType == typeof(MT_GRMS.Application.Common.IUnitOfWork));
    }

    [Fact]
    public void DependencyInjection_InfrastructureServices_PostgreSqlUri_ShouldParse()
    {
        var services = new ServiceCollection();
        var inMemorySettings = new Dictionary<string, string?>
        {
            { "DATABASE_URL", "postgres://user:pass@ep-neon-123.neon.tech:5432/neondb" }
        };
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(inMemorySettings)
            .Build();

        services.AddInfrastructureServices(config);

        Assert.NotEmpty(services);
    }

    [Fact]
    public void DomainEntities_PropertiesAndCalculations_ShouldWork()
    {
        var paymentAccountId = Guid.NewGuid();
        var account = new FinanceAccount
        {
            BranchId = Guid.NewGuid(),
            PaymentAccountId = paymentAccountId,
            AccountType = FinanceAccountType.Bank,
            IsDefaultForVietQr = true,
            IsActive = true
        };
        Assert.Equal(paymentAccountId, account.PaymentAccountId);
        Assert.True(account.IsDefaultForVietQr);
        Assert.True(account.IsActive);

        var tx = new PaymentTransaction
        {
            OrderId = Guid.NewGuid(),
            BranchId = Guid.NewGuid(),
            BankTransactionId = "BANK-01",
            Gateway = "VietQR",
            AmountIn = 50000m,
            Accumulated = 50000m,
            TransactionContent = "Order 1",
            ReferenceNumber = "REF-123",
            TransactionDate = DateTime.UtcNow,
            VerifiedBySepayApi = true,
            RawPayloadJson = "{}"
        };
        Assert.Equal("VietQR", tx.Gateway);
        Assert.True(tx.VerifiedBySepayApi);

        var outbox = new OutboxMessage
        {
            Type = "OrderCreated",
            PayloadJson = "{}"
        };
        Assert.Equal("OrderCreated", outbox.Type);

        var audit = new AuditLog
        {
            ActionType = "Create",
            TargetEntity = "Product",
            TargetId = "prod-01"
        };
        Assert.Equal("Product", audit.TargetEntity);

        var ex = new InsufficientStockException("SP01", 10, 5);
        Assert.Contains("SP01", ex.Message);
        Assert.Equal(ErrorCodes.InsufficientStock, ex.ErrorCode);
    }


}
