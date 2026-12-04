using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Moq;
using MT_GRMS.Api.Controllers;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using Xunit;

namespace MT_GRMS.UnitTests.Controllers;

public class FinanceAccountsControllerTests
{
    private const string TenantId = "tenant-fa-01";
    private readonly Mock<ITenantContext> _mockTenant;

    public FinanceAccountsControllerTests()
    {
        _mockTenant = new Mock<ITenantContext>();
        _mockTenant.SetupGet(t => t.CurrentTenantId).Returns(TenantId);
        _mockTenant.SetupGet(t => t.CurrentRole).Returns(SystemRoles.StoreOwner);
    }

    private AppDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"FinanceAccountsDb_{Guid.NewGuid()}")
            .Options;
        return new AppDbContext(options, _mockTenant.Object);
    }

    private FinanceAccountsController CreateController(AppDbContext db)
    {
        var httpClientFactory = new Mock<IHttpClientFactory>();
        var dataProtection = DataProtectionProvider.Create("MT_GRMS.UnitTests");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();

        return new FinanceAccountsController(db, httpClientFactory.Object, dataProtection, config, _mockTenant.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    [Theory]
    [InlineData("NotConfigured")]
    [InlineData("Error")]
    [InlineData("")]
    public async Task SetStatus_ActivatingBankAccountWithoutSepayConnected_ActivatesManualModeAndBindsBranch(string sepayStatus)
    {
        using var db = CreateDbContext();
        var branchId = Guid.NewGuid();
        db.Branches.Add(new Branch
        {
            Id = branchId,
            TenantId = TenantId,
            BranchCode = "B1",
            Name = "Chi nhánh 1"
        });
        var account = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branchId,
            AccountName = "MB Manual",
            AccountType = FinanceAccountType.Bank,
            BankCode = "MB",
            AccountNumber = "0123456789",
            AccountHolderName = "NGUYEN VAN A",
            SepayConnectionStatus = sepayStatus,
            IsActive = false
        };
        db.FinanceAccounts.Add(account);
        await db.SaveChangesAsync();

        var controller = CreateController(db);
        var result = await controller.SetStatus(account.Id, new SetFinanceAccountStatusRequest(true), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var body = Assert.IsType<ApiResponse<bool>>(ok.Value);
        Assert.True(body.Success);
        Assert.True((await db.FinanceAccounts.FindAsync(account.Id))!.IsActive);
        Assert.Equal(account.Id, (await db.Branches.FindAsync(branchId))!.CurrentBankFinanceAccountId);
    }

    [Fact]
    public async Task SetStatus_ActivatingBankAccountWithSepayConnected_Returns200()
    {
        using var db = CreateDbContext();
        var account = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            AccountName = "MB Connected",
            AccountType = FinanceAccountType.Bank,
            BankCode = "MB",
            AccountNumber = "0123456789",
            AccountHolderName = "NGUYEN VAN A",
            SepayConnectionStatus = "Connected",
            IsActive = false
        };
        db.FinanceAccounts.Add(account);
        await db.SaveChangesAsync();

        var controller = CreateController(db);
        var result = await controller.SetStatus(account.Id, new SetFinanceAccountStatusRequest(true), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var body = Assert.IsType<ApiResponse<bool>>(ok.Value);
        Assert.True(body.Success);
        Assert.True((await db.FinanceAccounts.FindAsync(account.Id))!.IsActive);
    }

    [Fact]
    public async Task SetStatus_ActivatingAnotherSafeInSameBranch_DeactivatesExistingSafe()
    {
        using var db = CreateDbContext();
        var branchId = Guid.NewGuid();
        var safe1 = new FinanceAccount { Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branchId, AccountName = "Safe 1", AccountType = FinanceAccountType.Safe, IsActive = true };
        var safe2 = new FinanceAccount { Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branchId, AccountName = "Safe 2", AccountType = FinanceAccountType.Safe, IsActive = false };
        db.FinanceAccounts.AddRange(safe1, safe2);
        await db.SaveChangesAsync();

        var controller = CreateController(db);
        var result = await controller.SetStatus(safe2.Id, new SetFinanceAccountStatusRequest(true), CancellationToken.None);

        Assert.IsType<OkObjectResult>(result.Result);
        Assert.False((await db.FinanceAccounts.FindAsync(safe1.Id))!.IsActive);
        Assert.True((await db.FinanceAccounts.FindAsync(safe2.Id))!.IsActive);
    }

    [Fact]
    public async Task SetStatus_DeactivatingTillWithOpenShift_Returns409()
    {
        using var db = CreateDbContext();
        var branchId = Guid.NewGuid();
        var till = new FinanceAccount { Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branchId, AccountName = "Till 1", AccountType = FinanceAccountType.Till, IsActive = true };
        db.FinanceAccounts.Add(till);
        db.ShiftZReports.Add(new ShiftZReport { Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branchId, TillId = till.Id, Status = ShiftState.Open });
        await db.SaveChangesAsync();

        var controller = CreateController(db);
        var result = await controller.SetStatus(till.Id, new SetFinanceAccountStatusRequest(false), CancellationToken.None);

        var conflict = Assert.IsType<ConflictObjectResult>(result.Result);
        var body = Assert.IsType<ApiResponse<bool>>(conflict.Value);
        Assert.Equal("FINANCE_ACCOUNT_SHIFT_OPEN", body.ErrorCode);
    }

    [Fact]
    public async Task BusinessDayClosingRepository_GetPostedPosSaleOrderIdsAsync_IncludesPreOrderDepositAndPickup()
    {
        using var db = CreateDbContext();
        var branchId = Guid.NewGuid();
        var posOrderId = Guid.NewGuid();
        var preOrderId = Guid.NewGuid();
        var unpostedOrderId = Guid.NewGuid();

        var safeAcc = new FinanceAccount { Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branchId, AccountType = FinanceAccountType.Safe, AccountName = "Safe", IsActive = true };
        db.FinanceAccounts.Add(safeAcc);
        db.CashbookEntries.AddRange(
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branchId, AccountId = safeAcc.Id, Account = safeAcc, EntryType = CashbookEntryType.Receipt, SourceType = "POS_SALE", SourceId = posOrderId, Amount = 50_000m, EntryCode = "CB-1", Description = "POS" },
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branchId, AccountId = safeAcc.Id, Account = safeAcc, EntryType = CashbookEntryType.Receipt, SourceType = "PREORDER_DEPOSIT", SourceId = preOrderId, Amount = 5_990m, EntryCode = "CB-2", Description = "Deposit" },
            new CashbookEntry { Id = Guid.NewGuid(), TenantId = TenantId, BranchId = branchId, AccountId = safeAcc.Id, Account = safeAcc, EntryType = CashbookEntryType.Receipt, SourceType = "PREORDER_PICKUP", SourceId = preOrderId, Amount = 23_960m, EntryCode = "CB-3", Description = "Pickup" }
        );
        await db.SaveChangesAsync();

        var repo = new BusinessDayClosingRepository(db);
        var postedIds = await repo.GetPostedPosSaleOrderIdsAsync(TenantId, branchId, [posOrderId, preOrderId, unpostedOrderId]);

        Assert.Contains(posOrderId, postedIds);
        Assert.Contains(preOrderId, postedIds);
        Assert.DoesNotContain(unpostedOrderId, postedIds);
    }

    private static (AppDbContext Db, TenantContext Tenant, Guid BranchId) CreateSeededContext()
    {
        var tenant = new TenantContext();
        var branchId = Guid.NewGuid();
        tenant.SetContext("qa-tenant", Guid.NewGuid(), branchId);
        tenant.SetRole(SystemRoles.StoreOwner);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = new AppDbContext(options, tenant);
        db.Tenants.Add(new Tenant
        {
            Id = tenant.CurrentTenantId,
            Name = "QA Store",
            Code = "QAS",
            Subdomain = "qa",
            IsSepayEnabled = true
        });
        db.Branches.Add(new Branch
        {
            Id = branchId,
            TenantId = tenant.CurrentTenantId,
            BranchCode = "QA",
            Name = "Chi nhánh QA"
        });
        db.SaveChanges();
        return (db, tenant, branchId);
    }

    [Fact]
    public async Task CreateBank_SupportsManualImmediateActivationAndSepayPendingMode()
    {
        var (db, tenant, branchId) = CreateSeededContext();
        await using var _ = db;
        var controller = new FinanceAccountsController(db, Mock.Of<IHttpClientFactory>(),
            new EphemeralDataProtectionProvider(), new ConfigurationBuilder().Build(), tenant);

        // 1. Tạo TK ngân hàng ở chế độ VietQR thủ công -> kích hoạt ngay & gắn cho chi nhánh
        var manualRequest = new SaveFinanceAccountRequest("Ngân hàng VietQR thủ công", "Bank", branchId,
            "VCB", "Vietcombank", "0123456789", "CHU CUA HANG", true, true);
        var manualResponse = await controller.Create(manualRequest, CancellationToken.None);
        var manualCreated = Assert.IsType<ApiResponse<FinanceAccountDto>>(Assert.IsType<OkObjectResult>(manualResponse.Result).Value).Data!;
        Assert.True(manualCreated.IsActive);
        Assert.Equal("NotConfigured", manualCreated.SepayConnectionStatus);
        Assert.Equal(manualCreated.Id, (await db.Branches.FindAsync(branchId))!.CurrentBankFinanceAccountId);

        // 2. Tạo TK ngân hàng thứ 2 chờ kết nối SePay (IsActive = false) -> không ghi đè TK thủ công đang hoạt động
        var sepayPendingRequest = new SaveFinanceAccountRequest("Ngân hàng chờ SePay", "Bank", branchId,
            "MB", "MBBank", "9876543210", "CHU CUA HANG", false, false);
        var pendingResponse = await controller.Create(sepayPendingRequest, CancellationToken.None);
        var pendingCreated = Assert.IsType<ApiResponse<FinanceAccountDto>>(Assert.IsType<OkObjectResult>(pendingResponse.Result).Value).Data!;
        Assert.False(pendingCreated.IsActive);
        Assert.Equal(manualCreated.Id, (await db.Branches.FindAsync(branchId))!.CurrentBankFinanceAccountId);

        // 3. Chuyển sang kích hoạt TK thứ 2 -> TK thứ 1 tự động tắt để giữ đúng luật 1 chi nhánh = 1 TK nhận QR
        var activateResult = await controller.SetStatus(pendingCreated.Id, new(true), CancellationToken.None);
        Assert.IsType<OkObjectResult>(activateResult.Result);
        Assert.False((await db.FinanceAccounts.FindAsync(manualCreated.Id))!.IsActive);
        Assert.True((await db.FinanceAccounts.FindAsync(pendingCreated.Id))!.IsActive);
        Assert.Equal(pendingCreated.Id, (await db.Branches.FindAsync(branchId))!.CurrentBankFinanceAccountId);
    }

    [Fact]
    public async Task DisconnectSepay_PausesSepayKeepsManualVietQr_AndResumeRestoresConnected()
    {
        var (db, tenant, branchId) = CreateSeededContext();
        await using var _ = db;
        var verifiedAt = DateTime.UtcNow.AddDays(-1);
        var dataProtection = new EphemeralDataProtectionProvider();
        var protector = dataProtection.CreateProtector("MT_GRMS.SePay.ApiToken.v1");
        var seededTenant = await db.Tenants.FindAsync(tenant.CurrentTenantId);
        seededTenant!.SepayApiKeyEncrypted = "DP:" + protector.Protect("valid-sepay-token-123");
        var bank = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            AccountName = "MB SePay",
            AccountType = FinanceAccountType.Bank,
            BankCode = "MB",
            AccountNumber = "0999888777",
            AccountHolderName = "NGUYEN VAN A",
            SepayConnectionStatus = "Connected",
            SepayLastVerifiedAtUtc = verifiedAt,
            IsActive = true,
            IsDefaultForVietQr = true
        };
        db.FinanceAccounts.Add(bank);
        var branch = await db.Branches.FindAsync(branchId);
        branch!.CurrentBankFinanceAccountId = bank.Id;
        await db.SaveChangesAsync();

        var httpFactory = CreateMockHttpClientFactory(System.Net.HttpStatusCode.OK, "{\"bankaccounts\":[{\"account_number\":\"0999888777\"}]}");
        var controller = new FinanceAccountsController(db, httpFactory,
            dataProtection, new ConfigurationBuilder().Build(), tenant);
        var result = await controller.DisconnectSepay(bank.Id, CancellationToken.None);

        Assert.IsType<OkObjectResult>(result.Result);
        var refreshedBank = await db.FinanceAccounts.FindAsync(bank.Id);
        var refreshedBranch = await db.Branches.FindAsync(branchId);
        var refreshedTenant = await db.Tenants.FindAsync(tenant.CurrentTenantId);
        Assert.Equal("Paused", refreshedBank!.SepayConnectionStatus);
        Assert.Equal(verifiedAt, refreshedBank.SepayLastVerifiedAtUtc);
        Assert.True(refreshedBank.IsActive);
        Assert.Equal(bank.Id, refreshedBranch!.CurrentBankFinanceAccountId);
        Assert.False(refreshedTenant!.IsSepayEnabled);
        Assert.StartsWith("DP:", refreshedTenant.SepayApiKeyEncrypted);

        // 1-click bật lại SePay xác minh live với SePay trước khi cho Connected
        var resumeResult = await controller.ResumeSepay(bank.Id, CancellationToken.None);
        Assert.IsType<OkObjectResult>(resumeResult.Result);
        Assert.Equal("Connected", (await db.FinanceAccounts.FindAsync(bank.Id))!.SepayConnectionStatus);
        Assert.True((await db.Tenants.FindAsync(tenant.CurrentTenantId))!.IsSepayEnabled);
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("ABC123456")]
    [InlineData("01234567890123456789")]
    public async Task CreateBank_InvalidAccountNumberFormat_Returns400(string invalidAccountNumber)
    {
        var (db, tenant, branchId) = CreateSeededContext();
        await using var _ = db;
        var controller = new FinanceAccountsController(db, Mock.Of<IHttpClientFactory>(),
            new EphemeralDataProtectionProvider(), new ConfigurationBuilder().Build(), tenant);

        var request = new SaveFinanceAccountRequest("TK Sai", "Bank", branchId,
            "VCB", "Vietcombank", invalidAccountNumber, "NGUYEN VAN A", true, true);
        var result = await controller.Create(request, CancellationToken.None);

        var badReq = Assert.IsType<BadRequestObjectResult>(result.Result);
        var body = Assert.IsType<ApiResponse<FinanceAccountDto>>(badReq.Value);
        Assert.Equal("FINANCE_ACCOUNT_INVALID", body.ErrorCode);
    }

    [Fact]
    public async Task CreateBank_DuplicateAccountAcrossBranches_RejectsEvenWithWhitespaceOrCase()
    {
        var (db, tenant, branchAId) = CreateSeededContext();
        await using var _ = db;
        var branchBId = Guid.NewGuid();
        db.Branches.Add(new Branch
        {
            Id = branchBId,
            TenantId = tenant.CurrentTenantId,
            BranchCode = "QB",
            Name = "Chi nhánh B"
        });
        await db.SaveChangesAsync();

        var controller = new FinanceAccountsController(db, Mock.Of<IHttpClientFactory>(),
            new EphemeralDataProtectionProvider(), new ConfigurationBuilder().Build(), tenant);

        var firstResp = await controller.Create(
            new SaveFinanceAccountRequest("TK CN A", "Bank", branchAId, "VCB", "Vietcombank", "0123 456 789", "NGUYEN VAN A", true, true),
            CancellationToken.None);
        Assert.IsType<OkObjectResult>(firstResp.Result);

        var dupResp = await controller.Create(
            new SaveFinanceAccountRequest("TK CN B", "Bank", branchBId, "vcb", "Vietcombank", "0123456789", "NGUYEN VAN A", true, true),
            CancellationToken.None);
        var badReq = Assert.IsType<BadRequestObjectResult>(dupResp.Result);
        var body = Assert.IsType<ApiResponse<FinanceAccountDto>>(badReq.Value);
        Assert.Equal("FINANCE_ACCOUNT_INVALID", body.ErrorCode);
        Assert.Contains("Chi nhánh QA", body.Message);
    }

    [Fact]
    public async Task CreateTill_ClearsBankMetadataAndRejectsWhenActiveShiftOpen()
    {
        var (db, tenant, branchId) = CreateSeededContext();
        await using var _ = db;
        var controller = new FinanceAccountsController(db, Mock.Of<IHttpClientFactory>(),
            new EphemeralDataProtectionProvider(), new ConfigurationBuilder().Build(), tenant);

        var tillRequest = new SaveFinanceAccountRequest("Két quầy 1", "Till", branchId,
            "VCB", "Vietcombank", "999999", "OWNER", true, true);
        var createResp = await controller.Create(tillRequest, CancellationToken.None);
        var created = Assert.IsType<ApiResponse<FinanceAccountDto>>(Assert.IsType<OkObjectResult>(createResp.Result).Value).Data!;
        Assert.Null(created.BankCode);
        Assert.Null(created.BankName);
        Assert.Null(created.MaskedAccountNumber);
        Assert.Null(created.AccountHolderName);
        Assert.False(created.IsDefaultForVietQr);

        db.ShiftZReports.Add(new ShiftZReport
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            TillId = created.Id,
            CashierUserId = Guid.NewGuid(),
            ShiftCode = "CA-OPEN-TEST",
            Status = ShiftState.Open
        });
        await db.SaveChangesAsync();

        var secondTillResp = await controller.Create(
            new SaveFinanceAccountRequest("Két quầy 2", "Till", branchId, null, null, null, null, false, true),
            CancellationToken.None);
        var conflict = Assert.IsType<ConflictObjectResult>(secondTillResp.Result);
        var conflictBody = Assert.IsType<ApiResponse<FinanceAccountDto>>(conflict.Value);
        Assert.Equal("FINANCE_ACCOUNT_SHIFT_OPEN", conflictBody.ErrorCode);
    }

    [Fact]
    public async Task GetVietQrDefault_AllowsStaffForAssignedBranch_AndForbidsOtherBranch()
    {
        var (db, tenant, branchId) = CreateSeededContext();
        await using var _ = db;
        var otherBranchId = Guid.NewGuid();
        var bankAccount = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            AccountType = FinanceAccountType.Bank,
            AccountName = "VCB Chi nhánh QA",
            BankCode = "VCB",
            BankName = "Vietcombank",
            AccountNumber = "0123456789",
            AccountHolderName = "CHU CUA HANG",
            IsActive = true,
            SepayConnectionStatus = "Connected"
        };
        db.FinanceAccounts.Add(bankAccount);
        var branch = await db.Branches.FirstAsync(b => b.Id == branchId);
        branch.CurrentBankFinanceAccountId = bankAccount.Id;
        await db.SaveChangesAsync();

        tenant.SetRole(SystemRoles.Staff);
        var controller = new FinanceAccountsController(db, Mock.Of<IHttpClientFactory>(),
            new EphemeralDataProtectionProvider(), new ConfigurationBuilder().Build(), tenant)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim(ClaimTypes.Role, SystemRoles.Staff),
                        new Claim("branchId", branchId.ToString())
                    }, "Test"))
                }
            }
        };

        var allowed = await controller.GetVietQrDefault(branchId, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(allowed.Result);
        var dto = Assert.IsType<ApiResponse<VietQrAccountDto>>(ok.Value).Data!;
        Assert.Equal("VCB", dto.BankCode);

        var forbidden = await controller.GetVietQrDefault(otherBranchId, CancellationToken.None);
        Assert.IsType<ForbidResult>(forbidden.Result);
    }

    [Fact]
    public async Task CreateBank_AllowsSameAccountNumberAcrossDifferentBanks()
    {
        var (db, tenant, branchId) = CreateSeededContext();
        await using var _ = db;
        var controller = new FinanceAccountsController(db, Mock.Of<IHttpClientFactory>(),
            new EphemeralDataProtectionProvider(), new ConfigurationBuilder().Build(), tenant);

        var tpbResp = await controller.Create(
            new SaveFinanceAccountRequest("TK TPBank", "Bank", branchId, "TPB", "TPBank", "0912345678", "NGUYEN VAN A", true, true),
            CancellationToken.None);
        Assert.IsType<OkObjectResult>(tpbResp.Result);

        var mbResp = await controller.Create(
            new SaveFinanceAccountRequest("TK MBBank", "Bank", branchId, "MB", "MBBank", "0912345678", "NGUYEN VAN A", false, false),
            CancellationToken.None);
        var mbOk = Assert.IsType<OkObjectResult>(mbResp.Result);
        var mbDto = Assert.IsType<ApiResponse<FinanceAccountDto>>(mbOk.Value).Data!;
        Assert.Equal("MB", mbDto.BankCode);
        Assert.Equal("MBBank", mbDto.BankName);
    }

    [Fact]
    public async Task UpdateAndDelete_AllowsWhenNoTransactions_AndBlocksWhenTransactionsExist()
    {
        var (db, tenant, branchId) = CreateSeededContext();
        await using var _ = db;
        var controller = new FinanceAccountsController(db, Mock.Of<IHttpClientFactory>(),
            new EphemeralDataProtectionProvider(), new ConfigurationBuilder().Build(), tenant);

        var createdResp = await controller.Create(
            new SaveFinanceAccountRequest("TK Nhầm", "Bank", branchId, "TPB", "TPBank", "00000809637", "NGUYEN LONG NHAT", true, true),
            CancellationToken.None);
        var created = Assert.IsType<ApiResponse<FinanceAccountDto>>(Assert.IsType<OkObjectResult>(createdResp.Result).Value).Data!;
        Assert.True(created.CanEditIdentity);
        Assert.True(created.CanDelete);

        // Chưa có giao dịch -> cho sửa ngân hàng từ TPB sang MB
        var updateResp = await controller.Update(
            created.Id,
            new SaveFinanceAccountRequest("TK MBBank", "Bank", branchId, "MB", "MBBank", "00000809637", "NGUYEN LONG NHAT", true, true),
            CancellationToken.None);
        var updated = Assert.IsType<ApiResponse<FinanceAccountDto>>(Assert.IsType<OkObjectResult>(updateResp.Result).Value).Data!;
        Assert.Equal("MB", updated.BankCode);
        Assert.Equal("MBBank", updated.BankName);
        Assert.Equal("NotConfigured", updated.SepayConnectionStatus);

        // Thêm 1 bút toán sổ quỹ -> bị khóa sửa định danh và khóa xóa
        db.CashbookEntries.Add(new CashbookEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            AccountId = created.Id,
            BranchId = branchId,
            EntryCode = "CB-001",
            EntryType = CashbookEntryType.Receipt,
            Amount = 50000m,
            BalanceAfter = 50000m,
            SourceType = "POS",
            Description = "Test"
        });
        await db.SaveChangesAsync();

        var blockedEdit = await controller.Update(
            created.Id,
            new SaveFinanceAccountRequest("TK Đổi Lại", "Bank", branchId, "VCB", "Vietcombank", "00000809637", "NGUYEN LONG NHAT", true, true),
            CancellationToken.None);
        Assert.IsType<ConflictObjectResult>(blockedEdit.Result);

        var blockedDelete = await controller.Delete(created.Id, CancellationToken.None);
        Assert.IsType<ConflictObjectResult>(blockedDelete.Result);

        // Tạo 1 tài khoản khác chưa có giao dịch -> xóa thành công và gỡ khỏi chi nhánh
        var unusedResp = await controller.Create(
            new SaveFinanceAccountRequest("TK Xóa", "Bank", branchId, "ACB", "ACB", "11223344", "NGUYEN VAN B", false, false),
            CancellationToken.None);
        var unused = Assert.IsType<ApiResponse<FinanceAccountDto>>(Assert.IsType<OkObjectResult>(unusedResp.Result).Value).Data!;
        var deleteResp = await controller.Delete(unused.Id, CancellationToken.None);
        Assert.IsType<OkObjectResult>(deleteResp.Result);
        Assert.True((await db.FinanceAccounts.IgnoreQueryFilters().SingleAsync(x => x.Id == unused.Id)).IsDeleted);
    }

    [Fact]
    public async Task ResumeAndVerifySepay_WhenTokenRejectedBySepay_SetsErrorAndDoesNotEnableConnected()
    {
        var (db, tenant, branchId) = CreateSeededContext();
        await using var _ = db;
        var dataProtection = new EphemeralDataProtectionProvider();
        var protector = dataProtection.CreateProtector("MT_GRMS.SePay.ApiToken.v1");
        var seededTenant = await db.Tenants.FindAsync(tenant.CurrentTenantId);
        seededTenant!.SepayApiKeyEncrypted = "DP:" + protector.Protect("revoked-token");
        seededTenant.IsSepayEnabled = false;
        var bank = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            AccountName = "MB SePay Revoked",
            AccountType = FinanceAccountType.Bank,
            BankCode = "MB",
            BankName = "MBBank",
            AccountNumber = "0999888777",
            AccountHolderName = "NGUYEN VAN A",
            SepayConnectionStatus = "Paused",
            IsActive = true
        };
        db.FinanceAccounts.Add(bank);
        await db.SaveChangesAsync();

        var httpFactory = CreateMockHttpClientFactory(System.Net.HttpStatusCode.Unauthorized, "{\"error\":\"invalid_token\"}");
        var controller = new FinanceAccountsController(db, httpFactory,
            dataProtection, new ConfigurationBuilder().Build(), tenant);

        var resumeResp = await controller.ResumeSepay(bank.Id, CancellationToken.None);
        var badReq = Assert.IsType<BadRequestObjectResult>(resumeResp.Result);
        var body = Assert.IsType<ApiResponse<bool>>(badReq.Value);
        Assert.Equal("SEPAY_VERIFICATION_FAILED", body.ErrorCode);
        Assert.Equal("Error", (await db.FinanceAccounts.FindAsync(bank.Id))!.SepayConnectionStatus);
        Assert.False((await db.Tenants.FindAsync(tenant.CurrentTenantId))!.IsSepayEnabled);
    }

    private static IHttpClientFactory CreateMockHttpClientFactory(System.Net.HttpStatusCode statusCode, string jsonBody)
    {
        var handler = new StubHttpMessageHandler(statusCode, jsonBody);
        var mock = new Mock<IHttpClientFactory>();
        mock.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler, disposeHandler: false));
        return mock.Object;
    }

    private sealed class StubHttpMessageHandler(System.Net.HttpStatusCode statusCode, string jsonBody) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(jsonBody, System.Text.Encoding.UTF8, "application/json")
            });
    }
}
