using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using Xunit;

namespace MT_GRMS.IntegrationTests;

public class CashbookDatabaseIntegrationTests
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
            .UseInMemoryDatabase(databaseName: $"MT_GRMS_FinanceIntTestDb_{Guid.NewGuid()}")
            .Options;

        return new AppDbContext(options, new FakeTenantContext());
    }

    [Fact]
    public async Task CashbookRepository_AddAndPersist_ShouldSaveEntriesAndLockAccount()
    {
        using var context = CreateDbContext();
        var repo = new CashbookRepository(context);

        var accountId = Guid.NewGuid();
        var branchId = Guid.NewGuid();

        var account = new FinanceAccount
        {
            Id = accountId,
            BranchId = branchId,
            AccountName = "Két tiền mặt",
            AccountType = FinanceAccountType.Till,
            CurrentBalance = 700_000m
        };
        await context.FinanceAccounts.AddAsync(account);

        var entry1 = new CashbookEntry
        {
            EntryCode = "CB-001",
            AccountId = accountId,
            BranchId = branchId,
            EntryType = CashbookEntryType.Receipt,
            Amount = 500_000m,
            BalanceAfter = 500_000m,
            SourceType = "OPENING_FLOAT",
            CategoryCode = "OTHER",
            ReferenceCode = "CB-001",
            Description = "Tiền lẻ đầu ca",
            OccurredAtUtc = DateTime.UtcNow
        };

        var entry2 = new CashbookEntry
        {
            EntryCode = "CB-002",
            AccountId = accountId,
            BranchId = branchId,
            EntryType = CashbookEntryType.Receipt,
            Amount = 200_000m,
            BalanceAfter = 700_000m,
            SourceType = "POS",
            CategoryCode = "POS_SALE",
            ReferenceCode = "CB-002",
            Description = "Bán hàng tiền mặt",
            OccurredAtUtc = DateTime.UtcNow.AddMinutes(5)
        };

        await repo.AddAsync(entry1);
        await repo.AddAsync(entry2);
        await context.SaveChangesAsync();

        var lockedAccount = await repo.GetAccountWithLockAsync(accountId);
        Assert.NotNull(lockedAccount);
        Assert.Equal(700_000m, lockedAccount!.CurrentBalance);

        var entries = await repo.FindAsync(e => e.AccountId == accountId);
        Assert.Equal(2, entries.Count);
        Assert.Equal(700_000m, entries.OrderBy(e => e.OccurredAtUtc).Last().BalanceAfter);
    }

    [Fact]
    public async Task ShiftZReport_Queries_ShouldFilterActiveAndUnconfirmedShifts()
    {
        using var context = CreateDbContext();
        var repo = new CashbookRepository(context);

        var branchId = Guid.NewGuid();
        var tillId = Guid.NewGuid();

        var confirmedClosedShift = new ShiftZReport
        {
            BranchId = branchId,
            TillId = tillId,
            OpeningFloat = 500_000m,
            Status = ShiftState.Closed,
            HandoverStatus = HandoverStatus.CONFIRMED,
            RetainedFloatAmount = 300_000m,
            ClosedAtUtc = DateTime.UtcNow.AddHours(-8)
        };

        var unconfirmedClosedShift = new ShiftZReport
        {
            BranchId = branchId,
            TillId = tillId,
            OpeningFloat = 300_000m,
            Status = ShiftState.Closed,
            HandoverStatus = HandoverStatus.PENDING,
            RetainedFloatAmount = 300_000m,
            ClosedAtUtc = DateTime.UtcNow.AddHours(-4)
        };

        var openShift = new ShiftZReport
        {
            BranchId = branchId,
            TillId = tillId,
            OpeningFloat = 300_000m,
            Status = ShiftState.Open,
            CreatedAt = DateTime.UtcNow.AddMinutes(-30)
        };

        context.ShiftZReports.AddRange(confirmedClosedShift, unconfirmedClosedShift, openShift);
        await context.SaveChangesAsync();

        var shiftsToCheck = await repo.GetBranchShiftsForDrawerCheckAsync(branchId);
        Assert.Equal(2, shiftsToCheck.Count);
        Assert.DoesNotContain(shiftsToCheck, s => s.Id == confirmedClosedShift.Id);
        Assert.Contains(shiftsToCheck, s => s.Id == unconfirmedClosedShift.Id);
        Assert.Contains(shiftsToCheck, s => s.Id == openShift.Id);
    }
}
