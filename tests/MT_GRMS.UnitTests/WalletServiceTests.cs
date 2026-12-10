using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.SaaS.Dtos;
using MT_GRMS.Application.SaaS.Services;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using Xunit;

namespace MT_GRMS.UnitTests;

public class WalletServiceTests
{
    private class FakeTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-001";
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public Guid? CurrentBranchId { get; set; } = null;
        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }
        public string CurrentRole { get; set; } = "STORE_OWNER";
        public void SetRole(string? role) => CurrentRole = role ?? string.Empty;
    }

    private AppDbContext CreateInMemoryDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"MT_GRMS_WalletTestDb_{Guid.NewGuid()}")
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        return new AppDbContext(options, new FakeTenantContext());
    }

    private SePaySettings CreateDefaultSettings()
    {
        return new SePaySettings
        {
            ApiKey = "TEST_API_KEY",
            BankCode = "MBBank",
            BankName = "MB Bank (Ngân hàng Quân Đội)",
            AccountNumber = "190065228888",
            AccountName = "CONG TY TNHH PHAN MEM MT-GRMS"
        };
    }

    [Fact]
    public async Task CreateTopupOrder_ValidAmount_ReturnsFixedReusableCodeWithoutPendingRow()
    {
        // Arrange
        using var context = CreateInMemoryDbContext();
        var tenant = new Tenant
        {
            Id = "tenant-001",
            Name = "Chuỗi Tạp Hóa Minh Đức",
            Code = "MD-RETAIL-01",
            Subdomain = "minhduc",
            WalletBalance = 500000
        };
        context.Tenants.Add(tenant);
        await context.SaveChangesAsync();

        var service = new WalletService(new WalletRepository(context), CreateDefaultSettings());

        // Act
        var result = await service.CreateTopupOrderAsync("tenant-001", new CreateTopupOrderRequest(1000000));

        // Assert: mã chuyển khoản cố định, không chứa dấu '-' để không bị ngân hàng tách/xóa ký tự
        Assert.NotNull(result);
        Assert.Equal(1000000, result.Amount);
        Assert.Equal("WAL MDRETAIL01", result.TransferContent);
        Assert.StartsWith("FIXED-", result.OrderCode);
        Assert.Contains("https://qr.sepay.vn/img", result.QrUrl);
        Assert.Contains("des=WAL%20MDRETAIL01", result.QrUrl);

        // Không sinh bản ghi PENDING rác trong DB khi mới mở modal QR
        Assert.Empty(await context.WalletTransactions.ToListAsync());
        Assert.Equal("PENDING", (await service.GetTopupOrderStatusAsync("tenant-001", result.OrderCode))!.Status);
        Assert.Null(await service.GetTopupOrderStatusAsync("other-tenant", result.OrderCode));

        // Chuyển khoản lần 1 với mã cố định -> cộng tiền thành công và polling trả COMPLETED
        var firstTransfer = await service.ProcessSepayWebhookAsync(new SepayWebhookPayload
        {
            Id = 5001,
            TransferType = "in",
            TransferAmount = 1000000,
            Content = "NGUYEN VAN A chuyen tien WAL MDRETAIL01",
            ReferenceCode = "FT_FIXED_01"
        });
        Assert.True(firstTransfer.Success);
        Assert.Equal(1500000, (await context.Tenants.FindAsync("tenant-001"))!.WalletBalance);
        Assert.Equal("COMPLETED", (await service.GetTopupOrderStatusAsync("tenant-001", result.OrderCode))!.Status);

        // Chuyển khoản lần 2 dùng lại đúng mã cố định đó -> vẫn cộng tiền bình thường, không rơi vào REVIEW
        var secondTransfer = await service.ProcessSepayWebhookAsync(new SepayWebhookPayload
        {
            Id = 5002,
            TransferType = "in",
            TransferAmount = 200000,
            Content = "WAL MDRETAIL01 nap them",
            ReferenceCode = "FT_FIXED_02"
        });
        Assert.True(secondTransfer.Success);
        Assert.Equal(1700000, (await context.Tenants.FindAsync("tenant-001"))!.WalletBalance);
        Assert.Equal(2, (await service.GetWalletTransactionsAsync("tenant-001")).Count);
    }

    [Fact]
    public async Task CreateTopupOrder_AmountLessThan50k_ThrowsArgumentException()
    {
        // Arrange
        using var context = CreateInMemoryDbContext();
        var service = new WalletService(new WalletRepository(context), CreateDefaultSettings());

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.CreateTopupOrderAsync("tenant-001", new CreateTopupOrderRequest(30000)));
    }

    [Fact]
    public async Task ProcessSepayWebhook_ValidPayload_CreditsWalletBalanceAndSavesTransaction()
    {
        // Arrange
        using var context = CreateInMemoryDbContext();
        var tenant = new Tenant
        {
            Id = "tenant-001",
            Code = "MD-RETAIL-01",
            Subdomain = "minhduc",
            WalletBalance = 200000
        };
        context.Tenants.Add(tenant);

        var order = new WalletTransaction
        {
            TenantId = "tenant-001",
            OrderCode = "839201",
            TransactionCode = "WAL-ORDER-839201",
            Type = "TOPUP",
            Amount = 1000000,
            RequestedAmount = 1000000,
            TransferContent = "WAL 839201",
            Status = "PENDING",
            ExpiresAt = DateTime.UtcNow.AddMinutes(15)
        };
        context.WalletTransactions.Add(order);
        await context.SaveChangesAsync();

        var service = new WalletService(new WalletRepository(context), CreateDefaultSettings());

        var webhookPayload = new SepayWebhookPayload
        {
            Id = 998811,
            Gateway = "MBBank",
            TransferType = "in",
            TransferAmount = 1000000,
            Content = "WAL 839201 chuyen tien",
            ReferenceCode = "FT2401019912",
            AccountNumber = "190065228888"
        };

        // Act
        var result = await service.ProcessSepayWebhookAsync(webhookPayload);

        // Assert
        Assert.True(result.Success);
        Assert.Equal("tenant-001", result.TenantId);

        var updatedTenant = await context.Tenants.FindAsync("tenant-001");
        Assert.Equal(1200000, updatedTenant!.WalletBalance);

        var updatedOrder = await service.GetTopupOrderStatusAsync("tenant-001", "839201");
        Assert.Equal("COMPLETED", updatedOrder!.Status);

        var tx = await context.WalletTransactions.SingleAsync();
        Assert.NotNull(tx);
        Assert.Equal(order.Id, tx.Id);
        Assert.Equal("FT2401019912", tx.ReferenceCode);
        Assert.Equal("SUCCESS", tx.Status);
        Assert.Equal("TOPUP", tx.Type);
        Assert.Equal(1000000, tx.Amount);
        Assert.Equal(200000, tx.BalanceBefore);
        Assert.Equal(1200000, tx.BalanceAfter);

        webhookPayload.Id++;
        webhookPayload.ReferenceCode = "FT_SECOND_TRANSFER";
        Assert.True((await service.ProcessSepayWebhookAsync(webhookPayload)).Success);
        var review = await context.WalletTransactions.SingleAsync(t => t.Status == "REVIEW");
        Assert.Equal(order.OrderCode, review.ReconciliationOrderCode);
        Assert.Equal(1200000, updatedTenant.WalletBalance);
        Assert.Single(await service.GetWalletTransactionsAsync("tenant-001"));
    }

    [Fact]
    public async Task ProcessSepayWebhook_DuplicateReferenceCode_ReturnsSuccessWithoutDoubleCredit()
    {
        // Arrange
        using var context = CreateInMemoryDbContext();
        var tenant = new Tenant
        {
            Id = "tenant-001",
            Code = "MD-RETAIL-01",
            WalletBalance = 1000000
        };
        context.Tenants.Add(tenant);

        var existingTx = new WalletTransaction
        {
            TenantId = "tenant-001",
            TransactionCode = "WAL-20261104-998811",
            Type = "TOPUP",
            Amount = 1000000,
            BalanceBefore = 0,
            BalanceAfter = 1000000,
            Description = "Nạp tiền SePay",
            PaymentMethod = "VietQR",
            Status = "SUCCESS",
            ReferenceCode = "FT_EXISTING_123"
        };
        context.WalletTransactions.Add(existingTx);
        await context.SaveChangesAsync();

        var service = new WalletService(new WalletRepository(context), CreateDefaultSettings());

        var duplicateWebhook = new SepayWebhookPayload
        {
            Id = 998811,
            TransferType = "in",
            TransferAmount = 1000000,
            Content = "WAL 839201",
            ReferenceCode = "FT_EXISTING_123"
        };

        // Act
        var result = await service.ProcessSepayWebhookAsync(duplicateWebhook);

        // Assert
        Assert.True(result.Success);
        Assert.Contains("Idempotent", result.Message);

        var updatedTenant = await context.Tenants.FindAsync("tenant-001");
        Assert.Equal(1000000, updatedTenant!.WalletBalance); // Không bị cộng thành 2.000.000
    }

    [Fact]
    public async Task ProcessSepayWebhook_OutgoingTransfer_IgnoredGracefully()
    {
        // Arrange
        using var context = CreateInMemoryDbContext();
        var service = new WalletService(new WalletRepository(context), CreateDefaultSettings());

        var outgoingPayload = new SepayWebhookPayload
        {
            Id = 112233,
            TransferType = "out",
            TransferAmount = 500000,
            Content = "Chi tiền"
        };

        // Act
        var result = await service.ProcessSepayWebhookAsync(outgoingPayload);

        // Assert
        Assert.True(result.Success);
        Assert.Contains("tiền ra", result.Message);
    }

    [Fact]
    public async Task DeductWallet_SufficientBalance_DeductsBalanceAndSavesPurchaseTransaction()
    {
        // Arrange
        using var context = CreateInMemoryDbContext();
        var tenant = new Tenant
        {
            Id = "tenant-001",
            WalletBalance = 5000000
        };
        context.Tenants.Add(tenant);
        await context.SaveChangesAsync();

        var service = new WalletService(new WalletRepository(context), CreateDefaultSettings());

        // Act
        await service.DeductWalletAsync("tenant-001", 4356000, "Thanh toán gói Chuyên Nghiệp", "SUB-001");

        // Assert
        var updatedTenant = await context.Tenants.FindAsync("tenant-001");
        Assert.Equal(644000, updatedTenant!.WalletBalance);

        var tx = await context.WalletTransactions.FirstOrDefaultAsync(t => t.ReferenceCode == "SUB-001");
        Assert.NotNull(tx);
        Assert.Equal("PURCHASE_PLAN", tx.Type);
        Assert.Equal(4356000, tx.Amount);
        Assert.Equal(5000000, tx.BalanceBefore);
        Assert.Equal(644000, tx.BalanceAfter);
    }

    [Fact]
    public async Task DeductWallet_InsufficientBalance_ThrowsInvalidOperationException()
    {
        // Arrange
        using var context = CreateInMemoryDbContext();
        var tenant = new Tenant
        {
            Id = "tenant-001",
            WalletBalance = 1000000
        };
        context.Tenants.Add(tenant);
        await context.SaveChangesAsync();

        var service = new WalletService(new WalletRepository(context), CreateDefaultSettings());

        // Act & Assert
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DeductWalletAsync("tenant-001", 2000000, "Mua gói", "SUB-002"));

        Assert.Equal("INSUFFICIENT_WALLET_BALANCE", ex.Message);
    }

    [Fact]
    public async Task CreateTopupOrder_TenantNotFound_ThrowsKeyNotFoundException()
    {
        using var context = CreateInMemoryDbContext();
        var service = new WalletService(new WalletRepository(context), CreateDefaultSettings());

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            service.CreateTopupOrderAsync("unknown-tenant", new CreateTopupOrderRequest(100000)));
    }

    [Fact]
    public async Task CreateTopupOrder_EmptySettings_ThrowsSePayConfigMissing()
    {
        using var context = CreateInMemoryDbContext();
        var tenant = new Tenant { Id = "tenant-001", Name = "Store", Code = "ST1" };
        context.Tenants.Add(tenant);
        await context.SaveChangesAsync();

        var defaultSettings = new SePaySettings();
        Assert.Equal(string.Empty, defaultSettings.BankCode);
        Assert.Equal(string.Empty, defaultSettings.AccountNumber);
        Assert.Equal(string.Empty, defaultSettings.AccountName);

        var service = new WalletService(new WalletRepository(context), defaultSettings);
        var ex = await Assert.ThrowsAsync<MT_GRMS.Domain.Exceptions.BusinessException>(() =>
            service.CreateTopupOrderAsync("tenant-001", new CreateTopupOrderRequest(50000)));
        Assert.Equal("SEPAY_CONFIG_MISSING", ex.ErrorCode);
    }

    [Fact]
    public async Task GetTopupOrderStatus_ShouldHandle_NotFound_Expired_AndCompleted()
    {
        using var context = CreateInMemoryDbContext();
        var tenant = new Tenant { Id = "tenant-001", Name = "Store", Code = "ST1", WalletBalance = 50000 };
        context.Tenants.Add(tenant);

        var pendingExpiredOrder = new WalletTransaction
        {
            TenantId = "tenant-001",
            TransactionCode = "WAL-ORDER-111222",
            Type = "TOPUP",
            OrderCode = "111222",
            Amount = 100000,
            RequestedAmount = 100000,
            TransferContent = "WAL 111222",
            Status = "PENDING",
            ExpiresAt = DateTime.UtcNow.AddMinutes(-5)
        };
        var completedAt = DateTime.UtcNow.AddMinutes(-1);
        context.WalletTransactions.AddRange(pendingExpiredOrder, new WalletTransaction
        {
            TenantId = tenant.Id,
            TransactionCode = "WAL-ORDER-333444",
            Type = "TOPUP",
            OrderCode = "333444",
            Amount = 80_000m,
            RequestedAmount = 75_000m,
            Status = "SUCCESS",
            CompletedAt = completedAt
        });
        await context.SaveChangesAsync();

        var service = new WalletService(new WalletRepository(context), CreateDefaultSettings());

        // Not found
        var notFound = await service.GetTopupOrderStatusAsync("tenant-001", "999999");
        Assert.Null(notFound);

        // Expired order
        var expired = await service.GetTopupOrderStatusAsync("tenant-001", "111222");
        Assert.NotNull(expired);
        Assert.Equal("EXPIRED", expired.Status);

        var completed = await service.GetTopupOrderStatusAsync("tenant-001", "333444");
        Assert.NotNull(completed);
        Assert.Equal("COMPLETED", completed.Status);
        Assert.Equal(80_000m, completed.Amount);
        Assert.Equal(completedAt, completed.CompletedAt);
        Assert.Null(await service.GetTopupOrderStatusAsync("unknown", "111222"));
    }

    [Fact]
    public async Task GetWalletBalance_And_Transactions_ShouldHandle_VariousFilters()
    {
        using var context = CreateInMemoryDbContext();
        var service = new WalletService(new WalletRepository(context), CreateDefaultSettings());

        // Unknown tenant
        var emptyBalance = await service.GetWalletBalanceAsync("unknown");
        Assert.Equal(0, emptyBalance.WalletBalance);
        var emptyTx = await service.GetWalletTransactionsAsync("unknown");
        Assert.Empty(emptyTx);

        // Tenant with transactions
        var tenant = new Tenant { Id = "tenant-001", Code = "ST1", WalletBalance = 550000 };
        context.Tenants.Add(tenant);
        context.WalletTransactions.AddRange(
            new WalletTransaction
            {
                TenantId = "tenant-001",
                TransactionCode = "TX1",
                Type = "TOPUP",
                Amount = 1000000,
                Status = "SUCCESS"
            },
            new WalletTransaction
            {
                TenantId = "tenant-001",
                TransactionCode = "TX2",
                Type = "PURCHASE_PLAN",
                Amount = 200000,
                Status = "SUCCESS"
            },
            new WalletTransaction
            {
                TenantId = "tenant-001",
                TransactionCode = "TX3",
                Type = "PURCHASE_ADDON",
                Amount = 100000,
                Status = "SUCCESS"
            },
            new WalletTransaction
            {
                TenantId = "tenant-001",
                TransactionCode = "TX4",
                Type = "UPGRADE_PLAN",
                Amount = 150000,
                Status = "SUCCESS"
            }
        );
        await context.SaveChangesAsync();

        var balance = await service.GetWalletBalanceAsync("tenant-001");
        Assert.Equal(550000, balance.WalletBalance);
        Assert.Equal(1000000, balance.TotalTopup);
        Assert.Equal(450000, balance.TotalSpent);

        // Transactions filtered by type
        var topupTx = await service.GetWalletTransactionsAsync("tenant-001", "TOPUP");
        Assert.Single(topupTx);

        // Transactions with "ALL" filter
        var allTx = await service.GetWalletTransactionsAsync("tenant-001", "ALL");
        Assert.Equal(4, allTx.Count);
    }

    [Fact]
    public async Task ProcessSepayWebhook_CandidateCodeFallback_And_NoTenantFound()
    {
        using var context = CreateInMemoryDbContext();
        var service = new WalletService(new WalletRepository(context), CreateDefaultSettings());

        // No tenant in DB at all
        var payloadNoTenant = new SepayWebhookPayload
        {
            Id = 1,
            TransferType = "in",
            TransferAmount = 100000,
            Content = "Khong co code gi ca"
        };
        var resNoTenant = await service.ProcessSepayWebhookAsync(payloadNoTenant);
        Assert.False(resNoTenant.Success);

        // Tenant found via candidate code matching Tenant.Code
        var tenant = new Tenant { Id = "tenant-code-01", Code = "STORE-99", WalletBalance = 0 };
        var tenantEmptyCode = new Tenant { Id = "tenant-empty-02", Code = "", WalletBalance = 0 };
        context.Tenants.AddRange(tenant, tenantEmptyCode);
        await context.SaveChangesAsync();

        // 1) Ngân hàng gửi mã chuẩn đã loại bỏ dấu gạch (WAL STORE99)
        var payloadStore = new SepayWebhookPayload
        {
            Id = 2,
            TransferType = "in",
            TransferAmount = 250000,
            Content = "WAL STORE99 nap tien",
            ReferenceCode = null // Will fallback to SEPAY-2
        };
        var resStore = await service.ProcessSepayWebhookAsync(payloadStore);
        Assert.True(resStore.Success);
        Assert.Equal("tenant-code-01", resStore.TenantId);

        // 2) Khách tự gõ dấu '-' và ngân hàng biến thành khoảng trắng (WAL STORE 99)
        var payloadSpaceSplit = new SepayWebhookPayload
        {
            Id = 3,
            TransferType = "in",
            TransferAmount = 150000,
            Content = "MBVCB.99812.WAL STORE 99 chuyen khoan",
            ReferenceCode = "FT_SPACE_SPLIT"
        };
        var resSpaceSplit = await service.ProcessSepayWebhookAsync(payloadSpaceSplit);
        Assert.True(resSpaceSplit.Success);
        Assert.Equal("tenant-code-01", resSpaceSplit.TenantId);

        // 3) Dự phòng khi Tenant.Code rỗng -> khớp theo mã chuẩn hóa từ Tenant.Id
        var emptyOrder = await service.CreateTopupOrderAsync("tenant-empty-02", new CreateTopupOrderRequest(100000));
        Assert.Equal("WAL TENANTEMPTY02", emptyOrder.TransferContent);
        var resEmptyCode = await service.ProcessSepayWebhookAsync(new SepayWebhookPayload
        {
            Id = 4,
            TransferType = "in",
            TransferAmount = 100000,
            Content = emptyOrder.TransferContent,
            ReferenceCode = "FT_EMPTY_CODE"
        });
        Assert.True(resEmptyCode.Success);
        Assert.Equal("tenant-empty-02", resEmptyCode.TenantId);
    }

    [Fact]
    public async Task ProcessSepayWebhook_MismatchedAccountNumber_RejectsWithoutCreditingWallet()
    {
        using var context = CreateInMemoryDbContext();
        var tenant = new Tenant { Id = "tenant-001", Code = "MD-RETAIL-01", WalletBalance = 100000 };
        context.Tenants.Add(tenant);
        await context.SaveChangesAsync();

        var service = new WalletService(new WalletRepository(context), CreateDefaultSettings());

        var result = await service.ProcessSepayWebhookAsync(new SepayWebhookPayload
        {
            Id = 778899,
            TransferType = "in",
            TransferAmount = 500000,
            Content = "WAL MDRETAIL01",
            AccountNumber = "999988887777",
            ReferenceCode = "FT_WRONG_ACC"
        });

        Assert.False(result.Success);
        Assert.Contains("Số tài khoản", result.Message);
        Assert.Equal(100000, (await context.Tenants.FindAsync("tenant-001"))!.WalletBalance);
        Assert.Empty(await context.WalletTransactions.ToListAsync());
    }

    [Fact]
    public async Task DeductWallet_TenantNotFound_ThrowsKeyNotFoundException()
    {
        using var context = CreateInMemoryDbContext();
        var service = new WalletService(new WalletRepository(context), CreateDefaultSettings());

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            service.DeductWalletAsync("unknown", 50000, "Desc", "REF01"));
    }
}

