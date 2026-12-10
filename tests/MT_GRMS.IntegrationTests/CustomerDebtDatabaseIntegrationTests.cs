using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using Xunit;

namespace MT_GRMS.IntegrationTests;

public class CustomerDebtDatabaseIntegrationTests
{
    private class FakeTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-test-01";
        public Guid CurrentUserId { get; set; } = Guid.Parse("11111111-1111-1111-1111-111111111111");
        public Guid? CurrentBranchId { get; set; } = null;
        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }
        public string CurrentRole { get; set; } = "STORE_OWNER";
        public void SetRole(string? role) => CurrentRole = role?.Trim() ?? string.Empty;
    }

    private AppDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"MT_GRMS_DebtIntTestDb_{Guid.NewGuid()}")
            .Options;

        return new AppDbContext(options, new FakeTenantContext());
    }

    [Fact]
    public async Task CustomerDebtRepository_GetRecentDebtInvoices_CoversMixedBankCredit_CashCredit_PartialCredit_AndExcludesPendingAndCashOnly()
    {
        using var context = CreateDbContext();
        var repo = new CustomerDebtRepository(context);
        var customerId = Guid.NewGuid();
        var t0 = new DateTime(2026, 12, 7, 8, 0, 0, DateTimeKind.Utc);

        context.Orders.AddRange(
            // 1. MIXED (BANK + CREDIT) -> phải lọc lên đúng phần nợ 180k / tổng 500k
            new Order
            {
                TenantId = "tenant-test-01",
                CustomerId = customerId,
                OrderCode = "HD-MIX-BANK-01",
                PaymentMethod = "MIXED",
                PaymentStatus = "PARTIALLY_PAID",
                Status = "Completed",
                FinalAmount = 500_000m,
                DepositAmount = 320_000m,
                PaymentSplitsJson = """[{"method":"bank","amount":320000},{"method":"credit","amount":180000}]""",
                OrderDate = t0
            },
            // 2. MIXED (CASH + DEBT legacy lowercase) -> phải lọc lên đúng 120k
            new Order
            {
                TenantId = "tenant-test-01",
                CustomerId = customerId,
                OrderCode = "HD-MIX-CASH-02",
                PaymentMethod = "MIXED",
                PaymentStatus = "PARTIALLY_PAID",
                Status = "Completed",
                FinalAmount = 300_000m,
                DepositAmount = 180_000m,
                PaymentSplitsJson = """[{"method":"cash","amount":180000},{"method":"debt","amount":120000}]""",
                OrderDate = t0.AddMinutes(5)
            },
            // 3. MIXED (CASH + BANK không có nợ) -> phải bị loại
            new Order
            {
                TenantId = "tenant-test-01",
                CustomerId = customerId,
                OrderCode = "HD-MIX-PAID-03",
                PaymentMethod = "MIXED",
                PaymentStatus = "PAID",
                Status = "Completed",
                FinalAmount = 200_000m,
                DepositAmount = 200_000m,
                PaymentSplitsJson = OrderPaymentSplitHelper.SerializeSplits(
                [
                    new OrderPaymentSplitEntry("CASH", 100_000m),
                    new OrderPaymentSplitEntry("BANK", 100_000m)
                ]),
                OrderDate = t0.AddMinutes(10)
            },
            // 4. PendingPayment MIXED -> phải bị loại vì chưa chốt nợ
            new Order
            {
                TenantId = "tenant-test-01",
                CustomerId = customerId,
                OrderCode = "HD-MIX-PEND-04",
                PaymentMethod = "MIXED",
                PaymentStatus = "PENDING_PAYMENT",
                Status = "PendingPayment",
                FinalAmount = 400_000m,
                PaymentSplitsJson = OrderPaymentSplitHelper.SerializeSplits(
                [
                    new OrderPaymentSplitEntry("BANK", 200_000m),
                    new OrderPaymentSplitEntry("CREDIT", 200_000m)
                ]),
                OrderDate = t0.AddMinutes(15)
            }
        );
        await context.SaveChangesAsync();

        var invoices = await repo.GetRecentDebtInvoicesAsync("tenant-test-01", customerId, limit: 50);

        Assert.Equal(2, invoices.Count);
        Assert.Contains(invoices, i => i.Id == "HD-MIX-BANK-01" && i.Amount == 180_000m && i.PaymentMethod == "MIXED" && i.OrderTotal == 500_000m);
        Assert.Contains(invoices, i => i.Id == "HD-MIX-CASH-02" && i.Amount == 120_000m && i.PaymentMethod == "MIXED" && i.OrderTotal == 300_000m);
    }

    [Fact]
    public async Task CustomerDebtRepository_GetRecentDebtPayments_ExcludesVoidedReceipts()
    {
        using var context = CreateDbContext();
        var repo = new CustomerDebtRepository(context);
        var customerId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var t0 = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);

        var voidedId = Guid.NewGuid();
        context.CashbookEntries.AddRange(
            new CashbookEntry
            {
                Id = voidedId,
                TenantId = "tenant-test-01",
                SourceType = "DEBT_REPAYMENT",
                SourceId = customerId,
                EntryCode = "PT-VOID",
                Amount = 200_000m,
                AccountId = accountId,
                EntryType = CashbookEntryType.Receipt,
                OccurredAtUtc = t0
            },
            new CashbookEntry
            {
                Id = Guid.NewGuid(),
                TenantId = "tenant-test-01",
                SourceType = "COMPENSATING",
                ReversedEntryId = voidedId,
                EntryCode = "PC-COMP",
                Amount = 200_000m,
                AccountId = accountId,
                EntryType = CashbookEntryType.Payment,
                OccurredAtUtc = t0.AddMinutes(1)
            },
            new CashbookEntry
            {
                Id = Guid.NewGuid(),
                TenantId = "tenant-test-01",
                SourceType = "DEBT_REPAYMENT",
                SourceId = customerId,
                EntryCode = "PT-ACTIVE",
                Amount = 150_000m,
                AccountId = accountId,
                EntryType = CashbookEntryType.Receipt,
                OccurredAtUtc = t0.AddMinutes(2)
            }
        );
        await context.SaveChangesAsync();

        var payments = await repo.GetRecentDebtPaymentsAsync("tenant-test-01", customerId, limit: 50);

        var single = Assert.Single(payments);
        Assert.Equal("PT-ACTIVE", single.Id);
        Assert.Equal(150_000m, single.Amount);
    }

    [Fact]
    public async Task OrderRepository_PaymentMethodFilter_IncludesMixedOrdersWithMatchingSplit()
    {
        using var context = CreateDbContext();
        var repo = new OrderRepository(context);
        var branchId = Guid.NewGuid();
        context.Branches.Add(new Branch
        {
            Id = branchId,
            TenantId = "tenant-test-01",
            BranchCode = "CN-TEST-01",
            Name = "Chi nhánh Test"
        });

        context.Orders.AddRange(
            new Order
            {
                TenantId = "tenant-test-01",
                BranchId = branchId,
                OrderCode = "HD-DEBT-ONLY",
                PaymentMethod = "DEBT",
                PaymentStatus = "DEBT",
                Status = "Completed",
                FinalAmount = 100_000m
            },
            new Order
            {
                TenantId = "tenant-test-01",
                BranchId = branchId,
                OrderCode = "HD-MIX-BANK-CREDIT",
                PaymentMethod = "MIXED",
                PaymentStatus = "PARTIALLY_PAID",
                Status = "Completed",
                FinalAmount = 250_000m,
                PaymentSplitsJson = OrderPaymentSplitHelper.SerializeSplits(
                [
                    new OrderPaymentSplitEntry("BANK", 150_000m),
                    new OrderPaymentSplitEntry("CREDIT", 100_000m)
                ])
            },
            new Order
            {
                TenantId = "tenant-test-01",
                BranchId = branchId,
                OrderCode = "HD-CASH-ONLY",
                PaymentMethod = "CASH",
                PaymentStatus = "PAID",
                Status = "Completed",
                FinalAmount = 50_000m
            }
        );
        await context.SaveChangesAsync();

        var debtOrders = await repo.GetOrdersWithFilterAsync(branchId, null, "DEBT", null, null, null, 1, 20);
        var debtCount = await repo.CountOrdersWithFilterAsync(branchId, null, "DEBT", null, null, null);
        Assert.Equal(2, debtCount);
        Assert.Equal(2, debtOrders.Count);
        Assert.Contains(debtOrders, o => o.OrderCode == "HD-DEBT-ONLY");
        Assert.Contains(debtOrders, o => o.OrderCode == "HD-MIX-BANK-CREDIT");

        var bankOrders = await repo.GetOrdersWithFilterAsync(branchId, null, "VIETQR", null, null, null, 1, 20);
        Assert.Equal("HD-MIX-BANK-CREDIT", Assert.Single(bankOrders).OrderCode);

        var cashOrders = await repo.GetOrdersWithFilterAsync(branchId, null, "CASH", null, null, null, 1, 20);
        Assert.Equal("HD-CASH-ONLY", Assert.Single(cashOrders).OrderCode);
    }

    [Fact]
    public async Task AppDbContext_MultiTenantFilter_ShouldIsolateCustomerDebtData()
    {
        var dbName = $"MT_GRMS_TenantIsolateDb_{Guid.NewGuid()}";
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(dbName).Options;

        var tenant1 = new FakeTenantContext { CurrentTenantId = "tenant-A" };
        var tenant2 = new FakeTenantContext { CurrentTenantId = "tenant-B" };

        var customerId = Guid.NewGuid();

        using (var ctx1 = new AppDbContext(options, tenant1))
        {
            ctx1.Customers.Add(new Customer
            {
                Id = customerId,
                CustomerCode = "KH-TEST-TENANT",
                Name = "Khách Hàng Test Đa Tenant",
                Phone = "0909999999",
                TotalDebt = 1_000_000m
            });
            await ctx1.SaveChangesAsync();
        }

        using (var ctx2 = new AppDbContext(options, tenant2))
        {
            var customerForTenant2 = await ctx2.Customers.FirstOrDefaultAsync(p => p.Id == customerId);
            Assert.Null(customerForTenant2);
        }
    }

    [Fact]
    public async Task CustomerDebtRepository_FormatsVietnamTime_AndUsesCashbookEntryCodeAsReceiptId()
    {
        using var context = CreateDbContext();
        var repo = new CustomerDebtRepository(context);
        var customerId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        // 2026-12-09 17:30:00 UTC == 2026-12-10 00:30 giờ Việt Nam (UTC+7)
        var utcAtMidnightVn = new DateTime(2026, 12, 9, 17, 30, 0, DateTimeKind.Utc);

        context.FinanceAccounts.Add(new FinanceAccount
        {
            Id = accountId,
            TenantId = "tenant-test-01",
            AccountName = "Két sắt",
            AccountType = FinanceAccountType.Safe,
            IsActive = true
        });
        context.Orders.Add(new Order
        {
            TenantId = "tenant-test-01",
            CustomerId = customerId,
            OrderCode = "HD-VN-MIDNIGHT",
            PaymentMethod = "DEBT",
            PaymentStatus = "DEBT",
            Status = "Completed",
            FinalAmount = 300_000m,
            OrderDate = utcAtMidnightVn
        });
        context.CashbookEntries.Add(new CashbookEntry
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-test-01",
            SourceType = "DEBT_REPAYMENT",
            SourceId = customerId,
            EntryCode = "PT-20261210-001",
            ReferenceCode = "REC-019b1234-uuid-fake",
            Amount = 150_000m,
            AccountId = accountId,
            EntryType = CashbookEntryType.Receipt,
            OccurredAtUtc = utcAtMidnightVn,
            Description = "Thu nợ lúc 00:30 ngày 10/12"
        });
        await context.SaveChangesAsync();

        var invoices = await repo.GetRecentDebtInvoicesAsync("tenant-test-01", customerId);
        var payments = await repo.GetRecentDebtPaymentsAsync("tenant-test-01", customerId);

        var inv = Assert.Single(invoices);
        Assert.Equal("2026-12-10", inv.Date);

        var pay = Assert.Single(payments);
        Assert.Equal("PT-20261210-001", pay.Id);
        Assert.Equal("2026-12-10 00:30", pay.Date);
    }
}
