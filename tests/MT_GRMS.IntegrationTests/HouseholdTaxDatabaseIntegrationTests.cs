using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.IntegrationTests;

public class HouseholdTaxDatabaseIntegrationTests
{
    private sealed class TestTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-db-tax";
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public Guid? CurrentBranchId { get; set; }
        public string CurrentRole { get; set; } = SystemRoles.StoreOwner;
        public void SetContext(string tenantId, Guid userId, Guid? branchId) { CurrentTenantId = tenantId; CurrentUserId = userId; CurrentBranchId = branchId; }
        public void SetRole(string? role) => CurrentRole = role ?? string.Empty;
    }

    [Fact]
    public async Task EInvoice_ImmutableAfterSubmitted_AndRowVersionPopulated()
    {
        var tenantCtx = new TestTenantContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"TaxDbInt_{Guid.NewGuid()}")
            .Options;

        await using var db = new AppDbContext(options, tenantCtx);
        var branch = new Branch { Id = Guid.NewGuid(), TenantId = tenantCtx.CurrentTenantId, BranchCode = "CN-01", Name = "CN1", IsActive = true };
        var invoice = new EInvoice
        {
            Id = Guid.NewGuid(),
            TenantId = tenantCtx.CurrentTenantId,
            BranchId = branch.Id,
            ReferenceCode = "HD-260101-001",
            InvoiceSymbol = "2C26MMT",
            InvoiceDate = new DateOnly(2026, 1, 1),
            Nature = EInvoiceNature.Original,
            Amount = 150_000m,
            PaymentMethod = "TM",
            BuyerType = EInvoiceBuyerType.Personal,
            SubmissionStatus = EInvoiceSubmissionStatus.Submitted,
            SubmittedAtUtc = DateTime.UtcNow
        };
        var filing = new TaxPeriodFiling
        {
            Id = Guid.NewGuid(),
            TenantId = tenantCtx.CurrentTenantId,
            Year = 2026,
            Quarter = 1,
            Status = TaxFilingStatus.Submitted,
            FiledAtUtc = DateTime.UtcNow
        };

        db.Branches.Add(branch);
        db.EInvoices.Add(invoice);
        db.TaxPeriodFilings.Add(filing);
        await db.SaveChangesAsync();

        Assert.NotNull(invoice.RowVersion);
        Assert.NotNull(filing.RowVersion);

        invoice.BuyerName = "Cố tình sửa sau khi nộp";
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task AdjustmentInvoice_OnlySubmittedCountsIntoSummaryAndRevenueBook_PA1()
    {
        var tenantCtx = new TestTenantContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"TaxDbAdjPA1_{Guid.NewGuid()}")
            .Options;

        await using var db = new AppDbContext(options, tenantCtx);
        var branch = new Branch { Id = Guid.NewGuid(), TenantId = tenantCtx.CurrentTenantId, BranchCode = "CN-01", Name = "CN1", IsActive = true };
        var origin = new EInvoice
        {
            Id = Guid.NewGuid(),
            TenantId = tenantCtx.CurrentTenantId,
            BranchId = branch.Id,
            ReferenceCode = "HD-GOC-01",
            InvoiceSymbol = "2C26MMT",
            InvoiceDate = new DateOnly(2026, 2, 10),
            Nature = EInvoiceNature.Original,
            Amount = 500_000m,
            PaymentMethod = "TM",
            BuyerType = EInvoiceBuyerType.Personal,
            SubmissionStatus = EInvoiceSubmissionStatus.Submitted,
            SubmittedAtUtc = DateTime.UtcNow
        };
        var adjDraft = new EInvoice
        {
            Id = Guid.NewGuid(),
            TenantId = tenantCtx.CurrentTenantId,
            BranchId = branch.Id,
            OriginalInvoiceId = origin.Id,
            ReferenceCode = "HD-GOC-01-DC1",
            InvoiceSymbol = "2C26MMT",
            InvoiceDate = new DateOnly(2026, 2, 15),
            Nature = EInvoiceNature.Adjusted,
            AdjustmentType = EInvoiceAdjustmentType.Increase,
            Amount = 200_000m,
            VatTaxable = true,
            AdjustmentReason = "Nháp chưa nộp",
            SubmissionStatus = EInvoiceSubmissionStatus.Unsubmitted
        };
        var adjSubmitted = new EInvoice
        {
            Id = Guid.NewGuid(),
            TenantId = tenantCtx.CurrentTenantId,
            BranchId = branch.Id,
            OriginalInvoiceId = origin.Id,
            ReferenceCode = "HD-GOC-01-DC2",
            InvoiceSymbol = "2C26MMT",
            InvoiceDate = new DateOnly(2026, 2, 16),
            Nature = EInvoiceNature.Adjusted,
            AdjustmentType = EInvoiceAdjustmentType.Increase,
            Amount = 100_000m,
            VatTaxable = true,
            AdjustmentReason = "Đã nộp chính thức",
            SubmissionStatus = EInvoiceSubmissionStatus.Submitted,
            SubmittedAtUtc = DateTime.UtcNow
        };

        db.Branches.Add(branch);
        db.EInvoices.AddRange(origin, adjDraft, adjSubmitted);
        await db.SaveChangesAsync();

        var repo = new MT_GRMS.Infrastructure.Repositories.HouseholdTaxRepository(db, tenantCtx);
        var sourceData = await repo.GetAnnualTaxSourceDataAsync(2026);
        var bookPage = await repo.GetRevenueBookPageAsync(new MT_GRMS.Application.Tax.Dtos.TaxRevenueBookQuery(2026, Quarter: 1));

        Assert.Single(sourceData.Adjustments);
        Assert.Equal(adjSubmitted.Id, sourceData.Adjustments[0].Id);
        Assert.Single(bookPage.Items);
        Assert.Equal("HD-GOC-01-DC2", bookPage.Items[0].DocumentCode);
    }
}
