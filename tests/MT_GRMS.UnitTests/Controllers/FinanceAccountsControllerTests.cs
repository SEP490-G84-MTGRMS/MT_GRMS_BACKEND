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
        ITenantContext? tenantContext = null)
    {
        var repo = new FinanceAccountRepository(db);
        var uow = new UnitOfWork(db);
        var service = new FinanceAccountService(repo, uow, tenantContext);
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
            Subdomain = "qa"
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
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => controller.EnsureBranchFunds(branchId, CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => controller.Rename(Guid.NewGuid(), new RenameFinanceAccountRequest("A"), CancellationToken.None));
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
            IsActive = true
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

        // Cho phép tạo Bank mới nhận VietQR cho cùng chi nhánh ngay cả khi Bank cũ còn số dư (Bank cũ vẫn giữ IsActive = true trên Sổ quỹ)
        var bank2Resp = await controller.Create(
            new SaveFinanceAccountRequest("MB Mới", "Bank", branchId, "MB", "MBBank", "9876543210", "CHU CUA HANG", true, true),
            CancellationToken.None);
        var bank2 = Assert.IsType<ApiResponse<FinanceAccountDto>>(Assert.IsType<OkObjectResult>(bank2Resp.Result).Value).Data!;
        Assert.True(bank2.IsActive);
        Assert.True(bank2.IsDefaultForVietQr);

        var refreshedBank1 = await db.FinanceAccounts.FindAsync(bank1.Id);
        Assert.True(refreshedBank1!.IsActive);
        Assert.False(refreshedBank1.IsDefaultForVietQr);
        Assert.Equal(bank2.Id, (await db.Branches.FindAsync(branchId))!.CurrentBankFinanceAccountId);

        // Đổi nhanh mặc định VietQR ngược lại sang Bank 1 bằng SetDefaultVietQr mà không tạm ngưng Bank 2
        var switchResp = await controller.SetDefaultVietQr(bank1.Id, CancellationToken.None);
        Assert.IsType<OkObjectResult>(switchResp.Result);
        Assert.True((await db.FinanceAccounts.FindAsync(bank1.Id))!.IsDefaultForVietQr);
        Assert.True((await db.FinanceAccounts.FindAsync(bank2.Id))!.IsActive);
        Assert.False((await db.FinanceAccounts.FindAsync(bank2.Id))!.IsDefaultForVietQr);
        Assert.Equal(bank1.Id, (await db.Branches.FindAsync(branchId))!.CurrentBankFinanceAccountId);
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

    [Fact]
    public async Task GetVietQrOptions_ReturnsOwnBranchAndSharedActiveBanks_ExcludesOtherBranchAndInactive()
    {
        var (db, tenant, branchAId) = CreateSeededContext();
        await using var _ = db;
        var branchBId = Guid.NewGuid();
        db.Branches.Add(new Branch { Id = branchBId, TenantId = tenant.CurrentTenantId, BranchCode = "CNB", Name = "Chi nhánh B" });
        await db.SaveChangesAsync();

        var ownerCtrl = BuildController(db, tenantContext: tenant);
        var branchADefault = Assert.IsType<ApiResponse<FinanceAccountDto>>(
            Assert.IsType<OkObjectResult>((await ownerCtrl.Create(
                new SaveFinanceAccountRequest("VCB CN A", "Bank", branchAId, "VCB", "Vietcombank", "1111222233", "OWNER", true, true),
                CancellationToken.None)).Result).Value).Data!;
        var branchAInactive = Assert.IsType<ApiResponse<FinanceAccountDto>>(
            Assert.IsType<OkObjectResult>((await ownerCtrl.Create(
                new SaveFinanceAccountRequest("ACB CN A Tắt", "Bank", branchAId, "ACB", "ACB", "1111222244", "OWNER", false, false),
                CancellationToken.None)).Result).Value).Data!;
        var branchBBank = Assert.IsType<ApiResponse<FinanceAccountDto>>(
            Assert.IsType<OkObjectResult>((await ownerCtrl.Create(
                new SaveFinanceAccountRequest("TCB CN B", "Bank", branchBId, "TCB", "Techcombank", "2222333344", "OWNER", true, true),
                CancellationToken.None)).Result).Value).Data!;
        var sharedBank = Assert.IsType<ApiResponse<FinanceAccountDto>>(
            Assert.IsType<OkObjectResult>((await ownerCtrl.Create(
                new SaveFinanceAccountRequest("MB Dùng Chung", "Bank", null, "MB", "MBBank", "3333444455", "OWNER", false, true),
                CancellationToken.None)).Result).Value).Data!;

        // Nhân viên Chi nhánh A gọi vietqr-options -> thấy TK riêng CN A (mặc định đầu tiên) + TK dùng chung; không thấy TK tắt & không thấy TK CN B
        var staffTenantMock = new Mock<ITenantContext>();
        staffTenantMock.SetupGet(t => t.CurrentTenantId).Returns(tenant.CurrentTenantId);
        staffTenantMock.SetupGet(t => t.CurrentRole).Returns(SystemRoles.Staff);
        staffTenantMock.SetupGet(t => t.CurrentBranchId).Returns(branchAId);
        var staffCtrl = BuildController(db, tenantContext: staffTenantMock.Object);
        staffCtrl.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Role, SystemRoles.Staff),
                new Claim("branch_id", branchAId.ToString())
            ],
            "TestAuth"));

        var okResp = await staffCtrl.GetVietQrOptions(branchAId, CancellationToken.None);
        var options = Assert.IsType<ApiResponse<List<VietQrOptionDto>>>(Assert.IsType<OkObjectResult>(okResp.Result).Value).Data!;
        Assert.Equal(2, options.Count);
        Assert.Equal(branchADefault.Id, options[0].Id);
        Assert.True(options[0].IsDefaultForVietQr);
        Assert.Equal("Branch", options[0].Scope);
        Assert.Equal(sharedBank.Id, options[1].Id);
        Assert.Equal("Shared", options[1].Scope);
        Assert.DoesNotContain(options, x => x.Id == branchAInactive.Id || x.Id == branchBBank.Id);

        // Nhân viên CN A hỏi chéo sang CN B -> 403 Forbid
        var forbidResp = await staffCtrl.GetVietQrOptions(branchBId, CancellationToken.None);
        Assert.IsType<ForbidResult>(forbidResp.Result);
    }

    [Fact]
    public async Task Update_MovingLastActiveTillOrSafeToAnotherBranch_IsBlocked_WhileSpareTillCanMove()
    {
        var (db, tenant, branchAId) = CreateSeededContext();
        await using var _ = db;
        var branchBId = Guid.NewGuid();
        db.Branches.Add(new Branch { Id = branchBId, TenantId = tenant.CurrentTenantId, BranchCode = "CNB", Name = "Chi nhánh B" });
        await db.SaveChangesAsync();

        var ctrl = BuildController(db, tenantContext: tenant);
        var ensuredA = Assert.IsType<ApiResponse<EnsureBranchFundsResultDto>>(
            Assert.IsType<OkObjectResult>((await ctrl.EnsureBranchFunds(branchAId, CancellationToken.None)).Result).Value).Data!;
        var safeA = ensuredA.Funds.Single(x => x.AccountType == "Safe");
        var tillA1 = ensuredA.Funds.Single(x => x.AccountType == "Till");

        // Chuyển Két sắt duy nhất của CN A sang CN B -> bị chặn
        var moveSafeEx = await Assert.ThrowsAsync<BusinessException>(() => ctrl.Update(
            safeA.Id,
            new SaveFinanceAccountRequest(safeA.AccountName, "Safe", branchBId, null, null, null, null, false, true),
            CancellationToken.None));
        Assert.Equal("CASH_FUND_CANNOT_DEACTIVATE", moveSafeEx.ErrorCode);

        // Chuyển Két quầy duy nhất của CN A sang CN B -> bị chặn
        var moveLastTillEx = await Assert.ThrowsAsync<BusinessException>(() => ctrl.Update(
            tillA1.Id,
            new SaveFinanceAccountRequest(tillA1.AccountName, "Till", branchBId, null, null, null, null, false, true),
            CancellationToken.None));
        Assert.Equal("CASH_FUND_CANNOT_DEACTIVATE", moveLastTillEx.ErrorCode);

        // Tạo thêm Két quầy 2 cho CN A -> giờ CN A có 2 Két quầy nên chuyển Két quầy 2 sang CN B được phép
        var tillA2 = Assert.IsType<ApiResponse<FinanceAccountDto>>(
            Assert.IsType<OkObjectResult>((await ctrl.Create(
                new SaveFinanceAccountRequest("Két quầy 2", "Till", branchAId, null, null, null, null, false, true),
                CancellationToken.None)).Result).Value).Data!;

        var movedResp = await ctrl.Update(
            tillA2.Id,
            new SaveFinanceAccountRequest("Két quầy 2", "Till", branchBId, null, null, null, null, false, true),
            CancellationToken.None);
        var movedDto = Assert.IsType<ApiResponse<FinanceAccountDto>>(Assert.IsType<OkObjectResult>(movedResp.Result).Value).Data!;
        Assert.Equal(branchBId, movedDto.BranchId);
    }
}
