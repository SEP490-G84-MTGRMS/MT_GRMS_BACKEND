using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Tax;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using MT_GRMS.Infrastructure.Services;

namespace MT_GRMS.UnitTests;

public class HouseholdTaxServiceTests
{
    private const string TenantId = "tenant-tax-2026";

    private sealed class TestTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = TenantId;
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public Guid? CurrentBranchId { get; set; }
        public string CurrentRole { get; set; } = SystemRoles.StoreOwner;
        public void SetContext(string tenantId, Guid userId, Guid? branchId) { CurrentTenantId = tenantId; CurrentUserId = userId; CurrentBranchId = branchId; }
        public void SetRole(string? role) => CurrentRole = role ?? string.Empty;
    }

    private static (AppDbContext Db, HouseholdTaxService Service, TaxExportService ExportService, TestTenantContext TenantCtx, Branch Branch) CreateSut()
    {
        var tenantCtx = new TestTenantContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"TaxTests_{Guid.NewGuid()}")
            .Options;
        var db = new AppDbContext(options, tenantCtx);
        var branch = new Branch { Id = Guid.NewGuid(), TenantId = TenantId, BranchCode = "CN-01", Name = "Chi nhánh 1", IsHeadquarter = true, IsActive = true };

        db.Tenants.Add(new Tenant
        {
            Id = TenantId,
            Name = "Hộ kinh doanh Minh Anh",
            Subdomain = "minhanh",
            Code = "MINHANH",
            TaxCode = "0312345678",
            Address = "12 Nguyễn Trãi, Q1, TP.HCM",
            Hotline = "0901234567",
            TaxAuthorityName = "Chi cục Thuế Quận 1",
            TaxSignerName = "Nguyễn Minh Anh",
            DefaultInvoiceSymbol = "2C26MMT",
            TaxApprovedDate = new DateOnly(2026, 1, 1)
        });
        db.Branches.Add(branch);
        db.SaveChanges();

        var taxRepo = new HouseholdTaxRepository(db, tenantCtx);
        var uow = new UnitOfWork(db);
        var lockGuard = new TaxPeriodLockGuard(taxRepo);
        var service = new HouseholdTaxService(taxRepo, lockGuard, tenantCtx, uow);
        var exportService = new TaxExportService(service);
        return (db, service, exportService, tenantCtx, branch);
    }

    [Fact]
    public async Task GetTaxSummaryAsync_Group1UnderOrEqual1B_IsTaxExemptAndUsesS1a()
    {
        var (db, service, _, _, branch) = CreateSut();
        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "HD-260110-001",
            OrderDate = new DateTime(2026, 1, 10, 8, 0, 0, DateTimeKind.Utc),
            TotalAmount = 800_000_000m,
            FinalAmount = 800_000_000m,
            PaymentStatus = "PAID",
            Status = "Completed"
        });
        await db.SaveChangesAsync();

        var summary = await service.GetTaxSummaryAsync(2026);

        Assert.Equal(HouseholdTaxGroup.Group1_Exempt, summary.HouseholdGroup);
        Assert.Equal("01/TKN-CNKD", summary.DeclarationFormCode);
        Assert.Equal("S1a-HKD", summary.AccountingBookCode);
        Assert.Equal(800_000_000m, summary.ConsolidatedAnnualRevenue);
        Assert.Equal(0m, summary.TotalVatAmount);
        Assert.Equal(0m, summary.TotalPitAmount);
        Assert.Equal(0m, summary.TotalTaxAmount);
    }

    [Fact]
    public async Task GetTaxSummaryAsync_Group2Over1B_Computes1PctVatAllTaxable_AndFifo05PctPit_PlusCashbookPaid2A()
    {
        var (db, service, exportService, _, branch) = CreateSut();
        var prodTaxable = new Product { Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, ProductCode = "SP-VAT", Name = "Sữa hộp", CategoryId = Guid.NewGuid() };
        var prodNonTaxable = new Product { Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, ProductCode = "SP-KCT", Name = "Gạo thô", CategoryId = Guid.NewGuid() };
        db.Products.AddRange(prodTaxable, prodNonTaxable);

        // Q1: 600M chịu GTGT 1% + 100M KCT 0% = 700M (còn lại định mức FIFO 300M cho Q2)
        db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "HD-Q1-001",
            OrderDate = new DateTime(2026, 2, 10, 5, 0, 0, DateTimeKind.Utc),
            TotalAmount = 700_000_000m,
            FinalAmount = 700_000_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            Details =
            [
                new OrderDetail { Id = Guid.NewGuid(), ProductId = prodTaxable.Id, Qty = 1, UnitPrice = 600_000_000m, ActualPrice = 600_000_000m, AppliedVatRate = 0.01m },
                new OrderDetail { Id = Guid.NewGuid(), ProductId = prodNonTaxable.Id, Qty = 1, UnitPrice = 100_000_000m, ActualPrice = 100_000_000m, AppliedVatRate = 0m }
            ]
        });

        // Q2: 500M thu bán hàng ngoài POS (Sổ quỹ) + 1 cặp phiếu thu đã bị đảo 200M (phải bị loại đối xứng)
        var bank = new FinanceAccount { Id = Guid.NewGuid(), TenantId = TenantId, AccountType = FinanceAccountType.Bank, AccountName = "VCB", IsActive = true };
        db.FinanceAccounts.Add(bank);
        var validReceipt = new CashbookEntry
        {
            Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, AccountId = bank.Id, EntryCode = "PT-001",
            EntryType = CashbookEntryType.Receipt, Amount = 500_000_000m, SourceType = CashbookSourceTypes.Manual,
            CategoryCode = "OFF_POS_SALE", IsTaxApplicable = true, ReferenceCode = "PT-001", Description = "Bán sỉ ngoài POS",
            OccurredAtUtc = new DateTime(2026, 5, 10, 5, 0, 0, DateTimeKind.Utc)
        };
        var voidedOrig = new CashbookEntry
        {
            Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, AccountId = bank.Id, EntryCode = "PT-VOID",
            EntryType = CashbookEntryType.Receipt, Amount = 200_000_000m, SourceType = CashbookSourceTypes.Manual,
            CategoryCode = "OFF_POS_SALE", IsTaxApplicable = true, ReferenceCode = "PT-VOID", Description = "Thu nhập nhầm",
            OccurredAtUtc = new DateTime(2026, 5, 11, 5, 0, 0, DateTimeKind.Utc)
        };
        var reversal = new CashbookEntry
        {
            Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, AccountId = bank.Id, EntryCode = "PC-REV",
            EntryType = CashbookEntryType.Payment, Amount = 200_000_000m, SourceType = CashbookSourceTypes.Compensating,
            ReversedEntryId = voidedOrig.Id, SourceId = voidedOrig.Id,
            CategoryCode = "OFF_POS_SALE", IsTaxApplicable = true, ReferenceCode = "PC-REV", Description = "Đảo phiếu",
            OccurredAtUtc = new DateTime(2026, 5, 12, 5, 0, 0, DateTimeKind.Utc)
        };
        // Phương án 2A: Đã chi nộp thuế Q1 = 6.000.000đ + 1 phiếu nộp thuế 1.000.000đ đã đảo (bị loại)
        var taxPaidValid = new CashbookEntry
        {
            Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, AccountId = bank.Id, EntryCode = "PC-THUE-1",
            EntryType = CashbookEntryType.Payment, Amount = 6_000_000m, SourceType = CashbookSourceTypes.Manual,
            CategoryCode = CashbookSourceTypes.TaxPayment, IsTaxApplicable = false, ReferenceCode = "GNT-01", Description = "Nộp thuế Q1",
            OccurredAtUtc = new DateTime(2026, 4, 25, 5, 0, 0, DateTimeKind.Utc)
        };
        var taxPaidVoided = new CashbookEntry
        {
            Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, AccountId = bank.Id, EntryCode = "PC-THUE-ERR",
            EntryType = CashbookEntryType.Payment, Amount = 1_000_000m, SourceType = CashbookSourceTypes.Manual,
            CategoryCode = CashbookSourceTypes.TaxPayment, IsTaxApplicable = false, ReferenceCode = "GNT-ERR", Description = "Nộp thuế nhầm",
            OccurredAtUtc = new DateTime(2026, 4, 26, 5, 0, 0, DateTimeKind.Utc)
        };
        var taxPaidRev = new CashbookEntry
        {
            Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, AccountId = bank.Id, EntryCode = "PT-THUE-REV",
            EntryType = CashbookEntryType.Receipt, Amount = 1_000_000m, SourceType = CashbookSourceTypes.Compensating,
            ReversedEntryId = taxPaidVoided.Id, SourceId = taxPaidVoided.Id,
            CategoryCode = CashbookSourceTypes.TaxPayment, IsTaxApplicable = false, ReferenceCode = "REV-01", Description = "Đảo nộp thuế",
            OccurredAtUtc = new DateTime(2026, 4, 26, 6, 0, 0, DateTimeKind.Utc)
        };
        db.CashbookEntries.AddRange(validReceipt, voidedOrig, reversal, taxPaidValid, taxPaidVoided, taxPaidRev);

        // Hóa đơn gốc Q1 + Hóa đơn điều chỉnh giảm -50M trong Q3 nhưng định tuyến về Q1 (gốc)
        var origInv = new EInvoice
        {
            Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, ReferenceCode = "HD-Q1-001",
            InvoiceDate = new DateOnly(2026, 2, 10), Nature = EInvoiceNature.Original, Amount = 700_000_000m,
            VatTaxable = true, SubmissionStatus = EInvoiceSubmissionStatus.Submitted
        };
        var adjDecrease = new EInvoice
        {
            Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, OriginalInvoiceId = origInv.Id,
            ReferenceCode = "HD-Q1-001-DC1", InvoiceDate = new DateOnly(2026, 7, 15),
            Nature = EInvoiceNature.Adjusted, AdjustmentType = EInvoiceAdjustmentType.Decrease,
            Amount = 50_000_000m, VatTaxable = true, AdjustmentReason = "Giảm giá hàng bán Q1",
            SubmissionStatus = EInvoiceSubmissionStatus.Submitted
        };
        db.EInvoices.AddRange(origInv, adjDecrease);
        await db.SaveChangesAsync();

        var summary = await service.GetTaxSummaryAsync(2026);

        Assert.Equal(HouseholdTaxGroup.Group2_RevenuePercent, summary.HouseholdGroup);
        Assert.Equal("01/CNKD", summary.DeclarationFormCode);
        Assert.Equal("S2a-HKD", summary.AccountingBookCode);

        // Q1: 700M - 50M điều chỉnh = 650M (550M chịu 1% GTGT -> 5.5M; 100M KCT -> 0đ; FIFO dùng 650M định mức TNCN -> 0đ TNCN)
        var q1 = summary.Quarters[0];
        Assert.Equal(650_000_000m, q1.TotalRevenue);
        Assert.Equal(5_500_000m, q1.VatAmount);
        Assert.Equal(650_000_000m, q1.PitExemptQuotaUsed);
        Assert.Equal(0m, q1.PitAmount);

        // Q2: 500M chịu 1% GTGT -> 5.0M; FIFO còn lại 350M miễn -> 150M vượt 1 tỷ -> 0.5% * 150M = 750.000đ TNCN
        var q2 = summary.Quarters[1];
        Assert.Equal(500_000_000m, q2.TotalRevenue);
        Assert.Equal(5_000_000m, q2.VatAmount);
        Assert.Equal(350_000_000m, q2.PitExemptQuotaUsed);
        Assert.Equal(150_000_000m, q2.PitTaxableRevenue);
        Assert.Equal(750_000m, q2.PitAmount);

        // Cả năm
        Assert.Equal(1_150_000_000m, summary.ConsolidatedAnnualRevenue);
        Assert.Equal(10_500_000m, summary.TotalVatAmount);
        Assert.Equal(750_000m, summary.TotalPitAmount);
        Assert.Equal(11_250_000m, summary.TotalTaxAmount);

        var excel = await exportService.ExportTaxReportExcelAsync(2026);
        Assert.True(excel.Length > 0);
    }

    [Fact]
    public async Task ExcludeAndRestoreOrder_UpdatesRevenueAndRespectsSubmittedFilingLock()
    {
        var (db, service, _, _, branch) = CreateSut();
        var order = new Order
        {
            Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, OrderCode = "HD-INTERNAL",
            OrderDate = new DateTime(2026, 2, 5, 5, 0, 0, DateTimeKind.Utc),
            TotalAmount = 2_000_000m, FinalAmount = 2_000_000m, PaymentStatus = "PAID", Status = "Completed"
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync();

        await service.ExcludeOrderFromTaxAsync(order.Id, new ExcludeOrderFromTaxRequest("Xuất dùng nội bộ"));
        var summaryAfterExclude = await service.GetTaxSummaryAsync(2026);
        Assert.Equal(0m, summaryAfterExclude.ConsolidatedAnnualRevenue);

        var bookExcluded = await service.GetRevenueBookPageAsync(new TaxRevenueBookQuery(2026, Quarter: 1, IncludeExcluded: true));
        Assert.Single(bookExcluded.Items);
        Assert.True(bookExcluded.Items[0].IsExcluded);

        await service.RestoreOrderToTaxAsync(order.Id);
        var summaryRestored = await service.GetTaxSummaryAsync(2026);
        Assert.Equal(2_000_000m, summaryRestored.ConsolidatedAnnualRevenue);

        // Đánh dấu Q1 đã nộp -> không thể loại bỏ đơn thuộc Q1 nữa (T1)
        await service.UpdatePeriodFilingStatusAsync(new UpdatePeriodFilingStatusRequest(2026, 1, TaxFilingStatus.Submitted));
        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.ExcludeOrderFromTaxAsync(order.Id, new ExcludeOrderFromTaxRequest("Thử sửa sau khi nộp")));
        Assert.Equal("TAX_PERIOD_LOCKED", ex.ErrorCode);
    }

    [Fact]
    public async Task UpdateTaxProfile_InvalidInvoiceSymbol_BlockedByValidator()
    {
        var (_, service, _, _, _) = CreateSut();
        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.UpdateTaxProfileAsync(new UpdateTaxProfileRequest(
                TaxAuthorityName: "CCT Quận 1",
                TaxSignerName: "Chủ hộ",
                DefaultInvoiceSymbol: "INVALID_SYMBOL",
                TaxApprovedDate: new DateOnly(2026, 1, 1))));
        Assert.Equal("VALIDATION_ERROR", ex.ErrorCode);
    }

    [Fact]
    public async Task UpdateTaxProfile_ValidTaxCode_PersistsAndClearsMissingField()
    {
        var (db, service, _, _, _) = CreateSut();
        var tenant = await db.Tenants.FirstAsync(t => t.Id == TenantId);
        tenant.TaxCode = null;
        await db.SaveChangesAsync();

        var before = await service.GetTaxProfileAsync();
        Assert.Contains("Mã số thuế", before.MissingFields);

        var updated = await service.UpdateTaxProfileAsync(new UpdateTaxProfileRequest(
            TaxAuthorityName: "Chi cục Thuế Quận 1",
            TaxSignerName: "Nguyễn Minh Anh",
            DefaultInvoiceSymbol: "2C26MMT",
            TaxApprovedDate: new DateOnly(2026, 1, 1),
            TaxCode: "0109887766"));

        Assert.Equal("0109887766", updated.TaxCode);
        Assert.DoesNotContain("Mã số thuế", updated.MissingFields);
        Assert.True(updated.IsProfileComplete);
    }

    [Fact]
    public async Task UpdateTaxProfile_InvalidTaxCode_BlockedByValidator()
    {
        var (_, service, _, _, _) = CreateSut();
        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.UpdateTaxProfileAsync(new UpdateTaxProfileRequest(
                TaxAuthorityName: "CCT Quận 1",
                TaxSignerName: "Chủ hộ",
                DefaultInvoiceSymbol: "2C26MMT",
                TaxApprovedDate: new DateOnly(2026, 1, 1),
                TaxCode: "ABC123")));
        Assert.Equal("VALIDATION_ERROR", ex.ErrorCode);
    }

    [Fact]
    public async Task ExcludeOrderFromTax_WhenOrderHasActiveEInvoice_ThrowsOrderHasEInvoice()
    {
        var (db, service, _, _, branch) = CreateSut();
        var order = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderCode = "POS-INV-01",
            OrderDate = new DateTime(2026, 2, 10, 5, 0, 0, DateTimeKind.Utc),
            TotalAmount = 500_000m,
            FinalAmount = 500_000m,
            Status = "Completed"
        };
        db.Orders.Add(order);
        db.EInvoices.Add(new EInvoice
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            OrderId = order.Id,
            ReferenceCode = order.OrderCode,
            InvoiceSymbol = "2C26MMT",
            InvoiceDate = new DateOnly(2026, 2, 10),
            Nature = EInvoiceNature.Original,
            Amount = 500_000m,
            PaymentMethod = "TM",
            BuyerType = EInvoiceBuyerType.Personal,
            BuyerName = "Khách A"
        });
        await db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.ExcludeOrderFromTaxAsync(order.Id, new ExcludeOrderFromTaxRequest("Thử loại đơn đã xuất HĐĐT")));
        Assert.Equal("ORDER_HAS_EINVOICE", ex.ErrorCode);
    }

    [Fact]
    public async Task GetTaxSummaryAsync_SharedOffPosReceiptWithoutBranch_AppearsInToanHeThongBreakdownOnce()
    {
        var (db, service, _, _, branch) = CreateSut();
        var sharedBank = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = null,
            AccountType = FinanceAccountType.Bank,
            AccountName = "VCB Dùng chung",
            IsActive = true
        };
        db.FinanceAccounts.Add(sharedBank);
        db.CashbookEntries.AddRange(
            new CashbookEntry
            {
                Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, AccountId = sharedBank.Id,
                EntryCode = "PT-BR-01", EntryType = CashbookEntryType.Receipt, Amount = 120_000_000m,
                SourceType = CashbookSourceTypes.Manual, CategoryCode = "OFF_POS_SALE", IsTaxApplicable = true,
                ReferenceCode = "PT-BR-01", Description = "Thu chịu thuế chi nhánh 1",
                OccurredAtUtc = new DateTime(2026, 2, 10, 5, 0, 0, DateTimeKind.Utc)
            },
            new CashbookEntry
            {
                Id = Guid.NewGuid(), TenantId = TenantId, BranchId = null, AccountId = sharedBank.Id,
                EntryCode = "PT-ALL-01", EntryType = CashbookEntryType.Receipt, Amount = 80_000_000m,
                SourceType = CashbookSourceTypes.Manual, CategoryCode = "OFF_POS_SALE", IsTaxApplicable = true,
                ReferenceCode = "PT-ALL-01", Description = "Thu chịu thuế dùng chung toàn hệ thống",
                OccurredAtUtc = new DateTime(2026, 2, 11, 5, 0, 0, DateTimeKind.Utc)
            });
        await db.SaveChangesAsync();

        var summary = await service.GetTaxSummaryAsync(2026);

        Assert.Equal(200_000_000m, summary.ConsolidatedAnnualRevenue);
        Assert.Equal(200_000_000m, summary.Quarters[0].TotalRevenue);
        Assert.Equal(2, summary.BranchBreakdowns.Count);
        Assert.Single(summary.BranchBreakdowns, b => b.BranchId == branch.Id && b.TotalRevenue == 120_000_000m);
        Assert.Single(summary.BranchBreakdowns, b => b.BranchId == Guid.Empty && b.BranchCode == "ALL" && b.BranchName == "Toàn hệ thống" && b.TotalRevenue == 80_000_000m);
        Assert.Equal(summary.ConsolidatedAnnualRevenue, summary.BranchBreakdowns.Sum(b => b.TotalRevenue));
    }

    [Fact]
    public async Task GetTaxSummaryAsync_LargeNegativeReturnQuarter_ReconcilesAnnualQuartersBranchesAndReminder()
    {
        var (db, service, _, _, branch) = CreateSut();
        var prodVat = new Product { Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, ProductCode = "SP-V1", Name = "Hàng 1%", CategoryId = Guid.NewGuid() };
        db.Products.Add(prodVat);

        // Ca tái hiện: Q1 = 600tr, Q2 = 600tr, Q3 = -100tr (trả hàng lớn), Q4 = 0 -> Tổng năm = 1,1 tỷ (không bị đội thành 1,2 tỷ)
        db.Orders.AddRange(
            new Order
            {
                Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, OrderCode = "HD-Q1",
                OrderDate = new DateTime(2026, 2, 10, 5, 0, 0, DateTimeKind.Utc),
                TotalAmount = 600_000_000m, FinalAmount = 600_000_000m, PaymentStatus = "PAID", Status = "Completed",
                Details = [new OrderDetail { Id = Guid.NewGuid(), ProductId = prodVat.Id, Qty = 1, UnitPrice = 600_000_000m, ActualPrice = 600_000_000m, AppliedVatRate = 0.01m }]
            },
            new Order
            {
                Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, OrderCode = "HD-Q2",
                OrderDate = new DateTime(2026, 5, 10, 5, 0, 0, DateTimeKind.Utc),
                TotalAmount = 600_000_000m, FinalAmount = 600_000_000m, PaymentStatus = "PAID", Status = "Completed",
                Details = [new OrderDetail { Id = Guid.NewGuid(), ProductId = prodVat.Id, Qty = 1, UnitPrice = 600_000_000m, ActualPrice = 600_000_000m, AppliedVatRate = 0.01m }]
            },
            new Order
            {
                Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branch.Id, OrderCode = "DT-Q3",
                OrderDate = new DateTime(2026, 8, 10, 5, 0, 0, DateTimeKind.Utc),
                TotalAmount = 0m, ReturnedAmount = 100_000_000m, FinalAmount = 0m, PaymentStatus = "PAID", Status = "Completed",
                Note = "Đổi/Trả từ đơn 'HD-Q2'. Tiền hàng trả: 100,000,000 đ."
            });
        await db.SaveChangesAsync();

        var summary = await service.GetTaxSummaryAsync(2026);
        var workerIsGroup2 = await MT_GRMS.Infrastructure.Workers.OperationalReminderWorker.IsGroup2TaxpayerAsync(db, TenantId, 2026, CancellationToken.None);

        Assert.True(workerIsGroup2);
        Assert.Equal(HouseholdTaxGroup.Group2_RevenuePercent, summary.HouseholdGroup);
        Assert.Equal(1_100_000_000m, summary.ConsolidatedAnnualRevenue);
        Assert.Equal(1_100_000_000m, summary.Quarters.Sum(q => q.TotalRevenue));
        Assert.Equal(1_100_000_000m, summary.VatTaxableRevenue);
        Assert.Equal(11_000_000m, summary.TotalVatAmount);
        Assert.Equal(1_000_000_000m, summary.PitExemptQuotaUsed);
        Assert.Equal(100_000_000m, summary.PitTaxableRevenue);
        Assert.Equal(500_000m, summary.TotalPitAmount);
        Assert.Equal(11_500_000m, summary.TotalTaxAmount);
        Assert.Equal(1_100_000_000m, summary.BranchBreakdowns.Sum(b => b.TotalRevenue));
        Assert.Equal(-100_000_000m, summary.Quarters[2].TotalRevenue);
        Assert.Equal(-100_000_000m, summary.Quarters[2].PitTaxableRevenue);
        Assert.Equal(-500_000m, summary.Quarters[2].PitAmount);
    }
}
