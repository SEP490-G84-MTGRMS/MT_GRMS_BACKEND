using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Moq;
using MT_GRMS.Api.Controllers;
using MT_GRMS.Infrastructure.Services.SePay;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Finance.FinanceAccounts;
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

    private static FinanceAccountsController BuildController(
        AppDbContext db,
        IHttpClientFactory? httpClientFactory = null,
        IDataProtectionProvider? dataProtectionProvider = null,
        IConfiguration? configuration = null,
        ITenantContext? tenantContext = null)
    {
        var gateway = new SepayGatewayAdapter(
            httpClientFactory ?? Mock.Of<IHttpClientFactory>(),
            dataProtectionProvider ?? DataProtectionProvider.Create("MT_GRMS.UnitTests"),
            configuration ?? new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build());

        var repo = new FinanceAccountRepository(db);
        var uow = new UnitOfWork(db);
        var service = new FinanceAccountService(repo, uow, gateway, tenantContext);
        return new FinanceAccountsController(service, tenantContext)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    private FinanceAccountsController CreateController(AppDbContext db) =>
        BuildController(db, tenantContext: _mockTenant.Object);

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

    // --- BR-FA-01: Phân quyền 2 lớp (Owner trên mọi hàm quản lý, Staff chỉ đọc VietQR chi nhánh mình) ---

    [Fact]
    public async Task AllManagementOperations_RejectNonOwnerAtServiceLayer()
    {
        var (db, tenant, branchId) = CreateSeededContext();
        await using var _ = db;
        tenant.SetRole(SystemRoles.Staff);
        var controller = BuildController(db, tenantContext: tenant);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => controller.GetAll(null, CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => controller.GetSepayTransactions(new SepayTransactionQuery(), CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => controller.EnsureBranchFunds(branchId, CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => controller.Rename(Guid.NewGuid(), new RenameFinanceAccountRequest("A"), CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => controller.ConnectSepay(Guid.NewGuid(), new ConnectSepayRequest("tok"), CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => controller.DisconnectSepay(Guid.NewGuid(), CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => controller.ResumeSepay(Guid.NewGuid(), CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => controller.VerifySepay(Guid.NewGuid(), CancellationToken.None));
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
            SepayConnectionStatus = SepayConnectionStatus.Connected
        };
        db.FinanceAccounts.Add(bankAccount);
        var branch = await db.Branches.FirstAsync(b => b.Id == branchId);
        branch.CurrentBankFinanceAccountId = bankAccount.Id;
        await db.SaveChangesAsync();

        tenant.SetRole(SystemRoles.Staff);
        var controller = BuildController(db, tenantContext: tenant);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.Role, SystemRoles.Staff),
                    new Claim("branchId", branchId.ToString())
                }, "Test"))
            }
        };

        var allowed = await controller.GetVietQrDefault(branchId, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(allowed.Result);
        var dto = Assert.IsType<ApiResponse<VietQrAccountDto>>(ok.Value).Data!;
        Assert.Equal("VCB", dto.BankCode);

        var forbidden = await controller.GetVietQrDefault(otherBranchId, CancellationToken.None);
        Assert.IsType<ForbidResult>(forbidden.Result);
    }

    // --- BR-FA-02 & BR-FA-03: Két vật lý cố định 1-1 theo chi nhánh ---

    [Fact]
    public async Task EnsureBranchFunds_CreatesMissingTillAndSafe_AndIsIdempotent()
    {
        var (db, tenant, branchId) = CreateSeededContext();
        await using var _ = db;
        var controller = BuildController(db, tenantContext: tenant);

        var firstResp = await controller.EnsureBranchFunds(branchId, CancellationToken.None);
        var firstData = Assert.IsType<ApiResponse<EnsureBranchFundsResultDto>>(Assert.IsType<OkObjectResult>(firstResp.Result).Value).Data!;
        Assert.Equal(2, firstData.CreatedCount);
        Assert.Equal(2, firstData.Funds.Count);
        Assert.Contains(firstData.Funds, f => f.AccountType == "Till" && f.IsActive && !f.CanToggleStatus && !f.CanDelete && f.CanRename);
        Assert.Contains(firstData.Funds, f => f.AccountType == "Safe" && f.IsActive && !f.CanToggleStatus && !f.CanDelete && f.CanRename);

        var secondResp = await controller.EnsureBranchFunds(branchId, CancellationToken.None);
        var secondData = Assert.IsType<ApiResponse<EnsureBranchFundsResultDto>>(Assert.IsType<OkObjectResult>(secondResp.Result).Value).Data!;
        Assert.Equal(0, secondData.CreatedCount);
        Assert.Equal(2, secondData.Funds.Count);
    }

    [Fact]
    public async Task CashFund_SafeRemainsSinglePerBranch_AndTillAllowsMultipleWithMinOneActive()
    {
        var (db, tenant, branchId) = CreateSeededContext();
        await using var _ = db;
        var controller = BuildController(db, tenantContext: tenant);

        // 1. Safe cố định 1:1 — cấm tạo Két sắt thứ 2, cấm tắt/xóa Két sắt đang hoạt động
        var safeResp = await controller.Create(
            new SaveFinanceAccountRequest("Két sắt 1", "Safe", branchId, "VCB", "Vietcombank", "999999", "OWNER", true, true),
            CancellationToken.None);
        var safe1 = Assert.IsType<ApiResponse<FinanceAccountDto>>(Assert.IsType<OkObjectResult>(safeResp.Result).Value).Data!;
        Assert.Null(safe1.BankCode);
        Assert.False(safe1.IsDefaultForVietQr);

        var dupSafeEx = await Assert.ThrowsAsync<BusinessException>(() => controller.Create(
            new SaveFinanceAccountRequest("Két sắt 2", "Safe", branchId, null, null, null, null, false, true),
            CancellationToken.None));
        Assert.Equal("CASH_FUND_ALREADY_EXISTS", dupSafeEx.ErrorCode);

        var deactivateSafeEx = await Assert.ThrowsAsync<BusinessException>(() =>
            controller.SetStatus(safe1.Id, new SetFinanceAccountStatusRequest(false), CancellationToken.None));
        Assert.Equal("CASH_FUND_CANNOT_DEACTIVATE", deactivateSafeEx.ErrorCode);

        var deleteSafeEx = await Assert.ThrowsAsync<BusinessException>(() =>
            controller.Delete(safe1.Id, CancellationToken.None));
        Assert.Equal("CASH_FUND_CANNOT_DEACTIVATE", deleteSafeEx.ErrorCode);

        // 2. Till cho phép 1..N két hoạt động song song; chỉ chặn tắt/xóa khi chỉ còn 1 két quầy hoạt động
        var till1Resp = await controller.Create(
            new SaveFinanceAccountRequest("Két quầy 1", "Till", branchId, null, null, null, null, false, true),
            CancellationToken.None);
        var till1 = Assert.IsType<ApiResponse<FinanceAccountDto>>(Assert.IsType<OkObjectResult>(till1Resp.Result).Value).Data!;

        var deactivateLastTillEx = await Assert.ThrowsAsync<BusinessException>(() =>
            controller.SetStatus(till1.Id, new SetFinanceAccountStatusRequest(false), CancellationToken.None));
        Assert.Equal("CASH_FUND_CANNOT_DEACTIVATE", deactivateLastTillEx.ErrorCode);

        var till2Resp = await controller.Create(
            new SaveFinanceAccountRequest("Két quầy 2", "Till", branchId, null, null, null, null, false, true),
            CancellationToken.None);
        var till2 = Assert.IsType<ApiResponse<FinanceAccountDto>>(Assert.IsType<OkObjectResult>(till2Resp.Result).Value).Data!;
        Assert.True(till2.IsActive);
        Assert.True(till2.CanToggleStatus);
        Assert.True(till2.CanDelete);

        // Ca mở trên Két quầy 1 không được chặn tạm ngưng Két quầy 2 (số dư = 0, vẫn còn Két quầy 1 active)
        db.ShiftZReports.Add(new ShiftZReport
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            TillId = till1.Id,
            CashierUserId = Guid.NewGuid(),
            ShiftCode = "CA-TILL1-OPEN",
            Status = ShiftState.Open,
            HandoverStatus = HandoverStatus.PENDING
        });
        await db.SaveChangesAsync();

        var pauseTill2Resp = await controller.SetStatus(till2.Id, new SetFinanceAccountStatusRequest(false), CancellationToken.None);
        Assert.IsType<OkObjectResult>(pauseTill2Resp.Result);
        Assert.False((await db.FinanceAccounts.FindAsync(till2.Id))!.IsActive);
        Assert.True((await db.FinanceAccounts.FindAsync(till1.Id))!.IsActive);

        // Kích hoạt lại Két quầy 2 không tắt Két quầy 1
        var resumeTill2Resp = await controller.SetStatus(till2.Id, new SetFinanceAccountStatusRequest(true), CancellationToken.None);
        Assert.IsType<OkObjectResult>(resumeTill2Resp.Result);
        Assert.True((await db.FinanceAccounts.FindAsync(till2.Id))!.IsActive);
        Assert.True((await db.FinanceAccounts.FindAsync(till1.Id))!.IsActive);
    }

    [Fact]
    public async Task SetStatus_ActivatingLegacySafe_BlocksWhenActiveSafeHasNonZeroBalance_AndAllowsWhenZero()
    {
        using var db = CreateDbContext();
        var branchId = Guid.NewGuid();
        var safe1 = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branchId,
            AccountName = "Safe 1",
            AccountType = FinanceAccountType.Safe,
            CurrentBalance = 2_500_000m,
            IsActive = true
        };
        var safe2 = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branchId,
            AccountName = "Safe Legacy",
            AccountType = FinanceAccountType.Safe,
            CurrentBalance = 0m,
            IsActive = false
        };
        db.FinanceAccounts.AddRange(safe1, safe2);
        await db.SaveChangesAsync();

        var controller = CreateController(db);
        var blocked = await Assert.ThrowsAsync<BusinessException>(() =>
            controller.SetStatus(safe2.Id, new SetFinanceAccountStatusRequest(true), CancellationToken.None));
        Assert.Equal("ACCOUNT_HAS_NONZERO_BALANCE", blocked.ErrorCode);

        // Khi két hiện tại đã chuyển hết số dư về 0 -> cho phép đổi sang két legacy
        safe1.CurrentBalance = 0m;
        await db.SaveChangesAsync();

        var result = await controller.SetStatus(safe2.Id, new SetFinanceAccountStatusRequest(true), CancellationToken.None);
        Assert.IsType<OkObjectResult>(result.Result);
        Assert.False((await db.FinanceAccounts.FindAsync(safe1.Id))!.IsActive);
        Assert.True((await db.FinanceAccounts.FindAsync(safe2.Id))!.IsActive);
    }

    // --- BR-FA-04: Tách đổi tên (luôn cho phép) khỏi đổi định danh (khóa khi có giao dịch) ---

    [Fact]
    public async Task RenameAndUpdate_AllowsRenameEvenWithTransactions_AndLocksIdentityChanges()
    {
        var (db, tenant, branchId) = CreateSeededContext();
        await using var _ = db;
        var controller = BuildController(db, tenantContext: tenant);

        var createdResp = await controller.Create(
            new SaveFinanceAccountRequest("TK Ban Đầu", "Bank", branchId, "TPB", "TPBank", "00000809637", "NGUYEN LONG NHAT", true, true),
            CancellationToken.None);
        var created = Assert.IsType<ApiResponse<FinanceAccountDto>>(Assert.IsType<OkObjectResult>(createdResp.Result).Value).Data!;
        Assert.True(created.CanEditIdentity);
        Assert.True(created.CanDelete);

        // Chưa có giao dịch -> cho sửa toàn bộ định danh
        var updateResp = await controller.Update(
            created.Id,
            new SaveFinanceAccountRequest("TK MBBank", "Bank", branchId, "MB", "MBBank", "00000809637", "NGUYEN LONG NHAT", true, true),
            CancellationToken.None);
        var updated = Assert.IsType<ApiResponse<FinanceAccountDto>>(Assert.IsType<OkObjectResult>(updateResp.Result).Value).Data!;
        Assert.Equal("MB", updated.BankCode);

        // Phát sinh giao dịch sổ quỹ
        db.CashbookEntries.Add(new CashbookEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            AccountId = created.Id,
            BranchId = branchId,
            EntryCode = "CB-001",
            EntryType = CashbookEntryType.Receipt,
            Amount = 50_000m,
            BalanceAfter = 50_000m,
            SourceType = "POS",
            Description = "Test"
        });
        await db.SaveChangesAsync();

        // BR-FA-04: Vẫn cho phép đổi tên hiển thị qua Rename
        var renamedResp = await controller.Rename(created.Id, new RenameFinanceAccountRequest("TK MBBank Quầy 1"), CancellationToken.None);
        var renamed = Assert.IsType<ApiResponse<FinanceAccountDto>>(Assert.IsType<OkObjectResult>(renamedResp.Result).Value).Data!;
        Assert.Equal("TK MBBank Quầy 1", renamed.AccountName);
        Assert.True(renamed.HasTransactions);
        Assert.False(renamed.CanEditIdentity);
        Assert.True(renamed.CanRename);

        // Nhưng cố sửa ngân hàng/STK -> bị chặn FINANCE_ACCOUNT_IDENTITY_LOCKED
        var identityEx = await Assert.ThrowsAsync<BusinessException>(() => controller.Update(
            created.Id,
            new SaveFinanceAccountRequest("TK Đổi Lại", "Bank", branchId, "VCB", "Vietcombank", "00000809637", "NGUYEN LONG NHAT", true, true),
            CancellationToken.None));
        Assert.Equal("FINANCE_ACCOUNT_IDENTITY_LOCKED", identityEx.ErrorCode);

        // Cấm xóa khi đã có giao dịch
        var deleteEx = await Assert.ThrowsAsync<BusinessException>(() => controller.Delete(created.Id, CancellationToken.None));
        Assert.Equal("FINANCE_ACCOUNT_HAS_TRANSACTIONS", deleteEx.ErrorCode);
    }

    // --- BR-FA-05 & BR-FA-06: Bank 2 phạm vi (Chi nhánh vs Toàn cửa hàng) + Chống tắt khi còn số dư + Chống trùng ---

    [Fact]
    public async Task CreateBank_SupportsSharedStoreScope_AndBranchVietQrScope()
    {
        var (db, tenant, branchId) = CreateSeededContext();
        await using var _ = db;
        var controller = BuildController(db, tenantContext: tenant);

        // 1. Tạo TK ngân hàng gắn chi nhánh (VietQR thủ công)
        var branchBankResp = await controller.Create(
            new SaveFinanceAccountRequest("TK CN QA", "Bank", branchId, "VCB", "Vietcombank", "0123456789", "CHU CUA HANG", true, true),
            CancellationToken.None);
        var branchBank = Assert.IsType<ApiResponse<FinanceAccountDto>>(Assert.IsType<OkObjectResult>(branchBankResp.Result).Value).Data!;
        Assert.Equal("Branch", branchBank.Scope);
        Assert.True(branchBank.IsActive);
        Assert.True(branchBank.IsDefaultForVietQr);
        Assert.Equal(branchBank.Id, (await db.Branches.FindAsync(branchId))!.CurrentBankFinanceAccountId);

        // 2. Tạo TK ngân hàng dùng chung toàn cửa hàng (BranchId == null) -> không ảnh hưởng CurrentBankFinanceAccountId của chi nhánh
        var sharedBankResp = await controller.Create(
            new SaveFinanceAccountRequest("TK Tổng Cửa Hàng", "Bank", null, "TCB", "Techcombank", "19038889999", "CHU CUA HANG", false, true),
            CancellationToken.None);
        var sharedBank = Assert.IsType<ApiResponse<FinanceAccountDto>>(Assert.IsType<OkObjectResult>(sharedBankResp.Result).Value).Data!;
        Assert.Equal("Shared", sharedBank.Scope);
        Assert.Null(sharedBank.BranchId);
        Assert.Equal("Toàn cửa hàng", sharedBank.BranchName);
        Assert.True(sharedBank.IsActive);
        Assert.False(sharedBank.IsDefaultForVietQr);
        Assert.Equal(branchBank.Id, (await db.Branches.FindAsync(branchId))!.CurrentBankFinanceAccountId);
    }

    [Fact]
    public async Task BankAccount_BlocksDeactivationOrReplacementWhenBalanceNonZero()
    {
        var (db, tenant, branchId) = CreateSeededContext();
        await using var _ = db;
        var controller = BuildController(db, tenantContext: tenant);

        var bank1Resp = await controller.Create(
            new SaveFinanceAccountRequest("VCB Chính", "Bank", branchId, "VCB", "Vietcombank", "0123456789", "CHU CUA HANG", true, true),
            CancellationToken.None);
        var bank1 = Assert.IsType<ApiResponse<FinanceAccountDto>>(Assert.IsType<OkObjectResult>(bank1Resp.Result).Value).Data!;

        var entity = await db.FinanceAccounts.FindAsync(bank1.Id);
        entity!.CurrentBalance = 10_000_000m;
        await db.SaveChangesAsync();

        // BR-FA-06: Chặn tạm ngưng Bank còn số dư
        var deactivateEx = await Assert.ThrowsAsync<BusinessException>(() =>
            controller.SetStatus(bank1.Id, new SetFinanceAccountStatusRequest(false), CancellationToken.None));
        Assert.Equal("ACCOUNT_HAS_NONZERO_BALANCE", deactivateEx.ErrorCode);

        // BR-FA-06: Chặn tạo Bank mới kích hoạt ngay đè lên Bank cũ còn số dư
        var replaceEx = await Assert.ThrowsAsync<BusinessException>(() => controller.Create(
            new SaveFinanceAccountRequest("MB Mới", "Bank", branchId, "MB", "MBBank", "9876543210", "CHU CUA HANG", true, true),
            CancellationToken.None));
        Assert.Equal("ACCOUNT_HAS_NONZERO_BALANCE", replaceEx.ErrorCode);
    }

    [Fact]
    public async Task CreateBank_DuplicateDetectionNormalizesCtgToIcbAndWhitespace_AndAllowsDifferentBanks()
    {
        var (db, tenant, branchAId) = CreateSeededContext();
        await using var _ = db;
        var branchBId = Guid.NewGuid();
        db.Branches.Add(new Branch { Id = branchBId, TenantId = tenant.CurrentTenantId, BranchCode = "QB", Name = "Chi nhánh B" });
        await db.SaveChangesAsync();

        var controller = BuildController(db, tenantContext: tenant);
        await controller.Create(
            new SaveFinanceAccountRequest("TK Vietin", "Bank", branchAId, "CTG", "VietinBank", "0123 456 789", "NGUYEN VAN A", true, true),
            CancellationToken.None);

        // CTG và ICB là cùng ngân hàng VietinBank -> phải báo trùng
        var dupEx = await Assert.ThrowsAsync<BusinessException>(() => controller.Create(
            new SaveFinanceAccountRequest("TK Vietin B", "Bank", branchBId, "icb", "VietinBank", "0123456789", "NGUYEN VAN A", true, true),
            CancellationToken.None));
        Assert.Equal("DUPLICATE_BANK_ACCOUNT", dupEx.ErrorCode);
        Assert.Contains("Chi nhánh QA", dupEx.Message);

        // Khác ngân hàng cùng STK -> hợp lệ
        var diffBankResp = await controller.Create(
            new SaveFinanceAccountRequest("TK MB", "Bank", branchBId, "MB", "MBBank", "0123456789", "NGUYEN VAN A", true, true),
            CancellationToken.None);
        Assert.IsType<OkObjectResult>(diffBankResp.Result);
    }

    // --- BR-FA-07: Bảo vệ ca POS đủ 3 trạng thái (Open, Closing, và Closed nhưng HandoverStatus != CONFIRMED) ---

    [Theory]
    [InlineData(ShiftState.Open, HandoverStatus.PENDING, "FINANCE_ACCOUNT_SHIFT_OPEN")]
    [InlineData(ShiftState.Closing, HandoverStatus.PENDING, "FINANCE_ACCOUNT_SHIFT_OPEN")]
    [InlineData(ShiftState.Closed, HandoverStatus.PENDING, "FINANCE_ACCOUNT_UNCONFIRMED_SHIFT")]
    [InlineData(ShiftState.ForceClosed, HandoverStatus.DISPUTED, "FINANCE_ACCOUNT_UNCONFIRMED_SHIFT")]
    public async Task CreateCashFund_BlocksWhenBranchHasOpenClosingOrUnconfirmedShift(
        ShiftState shiftState,
        HandoverStatus handoverStatus,
        string expectedErrorCode)
    {
        var (db, tenant, branchId) = CreateSeededContext();
        await using var _ = db;
        db.ShiftZReports.Add(new ShiftZReport
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            TillId = Guid.NewGuid(),
            CashierUserId = Guid.NewGuid(),
            ShiftCode = "CA-BLOCK-01",
            Status = shiftState,
            HandoverStatus = handoverStatus
        });
        await db.SaveChangesAsync();

        var controller = BuildController(db, tenantContext: tenant);
        var ex = await Assert.ThrowsAsync<BusinessException>(() => controller.Create(
            new SaveFinanceAccountRequest("Két sắt mới", "Safe", branchId, null, null, null, null, false, true),
            CancellationToken.None));
        Assert.Equal(expectedErrorCode, ex.ErrorCode);
    }

    // --- BR-FA-08: FluentValidation chạy thật + Tiếng Việt 100%, không lọt enum/lỗi thô ---

    [Theory]
    [InlineData("12345")]
    [InlineData("ABC123456")]
    [InlineData("01234567890123456789")]
    public async Task CreateBank_InvalidAccountNumberFormat_ThrowsValidationException(string invalidAccountNumber)
    {
        var (db, tenant, branchId) = CreateSeededContext();
        await using var _ = db;
        var controller = BuildController(db, tenantContext: tenant);

        await Assert.ThrowsAsync<ValidationException>(() => controller.Create(
            new SaveFinanceAccountRequest("TK Sai", "Bank", branchId, "VCB", "Vietcombank", invalidAccountNumber, "NGUYEN VAN A", true, true),
            CancellationToken.None));
    }

    [Fact]
    public async Task Validators_RejectOverlongNamesAndInvalidAccountTypeWithVietnameseMessageOnly()
    {
        var (db, tenant, branchId) = CreateSeededContext();
        await using var _ = db;
        var controller = BuildController(db, tenantContext: tenant);

        var longNameEx = await Assert.ThrowsAsync<ValidationException>(() => controller.Create(
            new SaveFinanceAccountRequest(new string('A', 151), "Bank", branchId, "VCB", "Vietcombank", "0123456789", "NGUYEN VAN A", true, true),
            CancellationToken.None));
        Assert.Contains("150", longNameEx.Message);

        var badTypeEx = await Assert.ThrowsAsync<ValidationException>(() => controller.Create(
            new SaveFinanceAccountRequest("Quỹ lạ", "Transit", branchId, null, null, null, null, false, true),
            CancellationToken.None));
        Assert.DoesNotContain("Till", badTypeEx.Message);
        Assert.DoesNotContain("Safe", badTypeEx.Message);
        Assert.DoesNotContain("Bank", badTypeEx.Message);
    }

    // --- SePay Connect / Disconnect / Resume / Verify ---

    [Fact]
    public async Task DisconnectAndResumeSepay_PreservesToken_AndReturnsFriendlyErrorOnFailure()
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
            SepayConnectionStatus = SepayConnectionStatus.Connected,
            SepayLastVerifiedAtUtc = verifiedAt,
            IsActive = true,
            IsDefaultForVietQr = true
        };
        db.FinanceAccounts.Add(bank);
        (await db.Branches.FindAsync(branchId))!.CurrentBankFinanceAccountId = bank.Id;
        await db.SaveChangesAsync();

        var okHttp = CreateMockHttpClientFactory(System.Net.HttpStatusCode.OK, "{\"bankaccounts\":[{\"account_number\":\"0999888777\"}]}");
        var controller = BuildController(db, okHttp, dataProtection, tenantContext: tenant);

        var disconnectResp = await controller.DisconnectSepay(bank.Id, CancellationToken.None);
        Assert.IsType<OkObjectResult>(disconnectResp.Result);
        Assert.Equal(SepayConnectionStatus.Paused, (await db.FinanceAccounts.FindAsync(bank.Id))!.SepayConnectionStatus);

        var resumeResp = await controller.ResumeSepay(bank.Id, CancellationToken.None);
        Assert.IsType<OkObjectResult>(resumeResp.Result);
        Assert.Equal(SepayConnectionStatus.Connected, (await db.FinanceAccounts.FindAsync(bank.Id))!.SepayConnectionStatus);

        // Khi token bị SePay từ chối -> lỗi tiếng Việt thân thiện, không lộ JSON thô
        var failHttp = CreateMockHttpClientFactory(System.Net.HttpStatusCode.Unauthorized, "{\"error\":\"invalid_token\"}");
        var failController = BuildController(db, failHttp, dataProtection, tenantContext: tenant);
        var failEx = await Assert.ThrowsAsync<BusinessException>(() => failController.VerifySepay(bank.Id, CancellationToken.None));
        Assert.Equal("SEPAY_VERIFICATION_FAILED", failEx.ErrorCode);
        Assert.DoesNotContain("invalid_token", failEx.Message);
        Assert.Equal(SepayConnectionStatus.Error, (await db.FinanceAccounts.FindAsync(bank.Id))!.SepayConnectionStatus);
    }

    // --- BR-FA-09: Lọc lịch sử SePay bằng keyword trực tiếp tại tầng truy vấn DB ---

    [Fact]
    public async Task GetSepayTransactions_FiltersByKeywordAcrossOrderCodeAndBankTxId()
    {
        var (db, tenant, branchId) = CreateSeededContext();
        await using var _ = db;

        var bank = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.CurrentTenantId,
            BranchId = branchId,
            AccountType = FinanceAccountType.Bank,
            AccountName = "MBBank Chính",
            BankCode = "MB",
            BankName = "MBBank",
            AccountNumber = "0123456789",
            IsActive = true
        };
        var order1 = new Order { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, OrderCode = "HD20260001" };
        var order2 = new Order { Id = Guid.NewGuid(), TenantId = tenant.CurrentTenantId, BranchId = branchId, OrderCode = "HD20269999" };
        db.FinanceAccounts.Add(bank);
        db.Orders.AddRange(order1, order2);
        db.PaymentTransactions.AddRange(
            new PaymentTransaction
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.CurrentTenantId,
                BranchId = branchId,
                OrderId = order1.Id,
                FinanceAccountId = bank.Id,
                BankTransactionId = "FT26001",
                TransactionDate = DateTime.UtcNow.AddMinutes(-10),
                AmountIn = 150_000m,
                TransactionContent = "THANH TOAN HD20260001",
                Gateway = "MBBank",
                VerifiedBySepayApi = true
            },
            new PaymentTransaction
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.CurrentTenantId,
                BranchId = branchId,
                OrderId = order2.Id,
                FinanceAccountId = bank.Id,
                BankTransactionId = "FT26999",
                TransactionDate = DateTime.UtcNow,
                AmountIn = 250_000m,
                TransactionContent = "CHUYEN KHOAN KHAC",
                Gateway = "MBBank",
                VerifiedBySepayApi = true
            });
        await db.SaveChangesAsync();

        var controller = BuildController(db, tenantContext: tenant);
        var resp = await controller.GetSepayTransactions(
            new SepayTransactionQuery(BranchId: branchId, Keyword: "HD20260001", Page: 1, PageSize: 9),
            CancellationToken.None);
        var page = Assert.IsType<ApiResponse<SepayTransactionPageDto>>(Assert.IsType<OkObjectResult>(resp.Result).Value).Data!;

        Assert.Equal(1, page.TotalCount);
        Assert.Single(page.Items);
        Assert.Equal("FT26001", page.Items[0].BankTransactionId);
        Assert.Equal("HD20260001", page.Items[0].OrderCode);
    }

    [Fact]
    public async Task Mapper_PreservesFullBankIdentityAndBlockedReason_AndMasksOnlyMaskedAccountNumber()
    {
        var (db, tenant, branchId) = CreateSeededContext();
        await using var _ = db;
        var controller = BuildController(db, tenantContext: tenant);

        await controller.EnsureBranchFunds(branchId, CancellationToken.None);
        var createResp = await controller.Create(new SaveFinanceAccountRequest(
            "TK Vietcombank Tổng",
            "Bank",
            null,
            "VCB",
            "Vietcombank",
            "998877665544",
            "CHU CUA HANG DEMO",
            false,
            true), CancellationToken.None);
        var created = Assert.IsType<ApiResponse<FinanceAccountDto>>(Assert.IsType<OkObjectResult>(createResp.Result).Value).Data!;

        Assert.Equal("Vietcombank", created.BankName);
        Assert.Equal("998877665544", created.AccountNumber);
        Assert.Equal("CHU CUA HANG DEMO", created.AccountHolderName);
        Assert.Equal("**** 5544", created.MaskedAccountNumber);
        Assert.Null(created.ToggleStatusBlockedReason);

        var listResp = await controller.GetAll(null, CancellationToken.None);
        var list = Assert.IsType<ApiResponse<List<FinanceAccountDto>>>(Assert.IsType<OkObjectResult>(listResp.Result).Value).Data!;
        var safe = Assert.Single(list, x => x.AccountType == "Safe");
        Assert.False(safe.CanToggleStatus);
        Assert.Equal("Két sắt của chi nhánh luôn duy trì hoạt động để phục vụ sổ quỹ.", safe.ToggleStatusBlockedReason);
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
