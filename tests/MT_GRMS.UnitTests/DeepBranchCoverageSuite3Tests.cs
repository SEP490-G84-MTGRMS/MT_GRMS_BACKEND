using MT_GRMS.Infrastructure.Repositories;
using MT_GRMS.Infrastructure.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.Protected;
using MT_GRMS.Api.Controllers;
using MT_GRMS.Api.Hubs;
using MT_GRMS.Application.Admin.Dtos;
using MT_GRMS.Application.Admin.Services;
using MT_GRMS.Application.Auth;
using MT_GRMS.Application.Auth.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Application.HR.Employees;
using MT_GRMS.Application.Transfers;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Entities.Identity;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;
using Xunit;

namespace MT_GRMS.UnitTests;

public class DeepBranchCoverageSuite3Tests
{
    #region Fakes & Helpers

    private class FakeTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-suite3";
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public string CurrentRole { get; set; } = "STORE_OWNER";
        public Guid? CurrentBranchId { get; set; } = Guid.NewGuid();
        public string? CustomRawUserId { get; set; } = null;
        public string CurrentRawUserId => CustomRawUserId ?? (CurrentUserId != Guid.Empty ? CurrentUserId.ToString() : string.Empty);

        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }

        public void SetRole(string? role) => CurrentRole = role ?? string.Empty;
    }

    private class FakeUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(1);
        public Task BeginTransactionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CommitTransactionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RollbackTransactionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private class FakeUserRepository : IUserRepository
    {
        public List<User> Users { get; } = new();

        public Task AddAsync(User user, CancellationToken cancellationToken = default)
        {
            Users.Add(user);
            return Task.CompletedTask;
        }

        public void Delete(User user) => Users.Remove(user);

        public Task<IReadOnlyList<User>> FindAsync(Expression<Func<User, bool>> predicate, CancellationToken cancellationToken = default)
        {
            var compiled = predicate.Compile();
            IReadOnlyList<User> list = Users.Where(compiled).ToList();
            return Task.FromResult(list);
        }

        public Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            IReadOnlyList<User> list = Users.ToList();
            return Task.FromResult(list);
        }

        public Task<User?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Users.FirstOrDefault(u => u.Id == id));
        }

        public Task<User?> GetByUsernameAsync(string username, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Users.FirstOrDefault(u =>
                u.Username.Equals(username, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(u.Email) && u.Email.Equals(username, StringComparison.OrdinalIgnoreCase))));
        }

        public void Update(User user)
        {
            var idx = Users.FindIndex(u => u.Id == user.Id);
            if (idx >= 0) Users[idx] = user;
        }

        public Task SaveChangesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<bool> ExistsByPhoneOrEmailAsync(string phone, string? email, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Users.Any(u => u.Phone == phone || (!string.IsNullOrEmpty(email) && u.Email == email)));
        }

        public Task<User> RegisterStoreOwnerAsync(User user, Tenant tenant, Branch branch, CancellationToken cancellationToken = default)
        {
            Users.Add(user);
            return Task.FromResult(user);
        }

        public Task<Guid?> GetEmployeeBranchIdAsync(string userId, string tenantId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<Guid?>(Guid.NewGuid());
        }
    }

    private class FakeRepository<T> : IRepository<T> where T : class, ITenantEntity
    {
        public List<T> Items { get; } = new();

        public Task<T?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult(Items.FirstOrDefault(x => x.Id == id && !x.IsDeleted));

        public Task<IReadOnlyList<T>> GetAllAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<T>>(Items.Where(x => !x.IsDeleted).ToList());

        public Task<IReadOnlyList<T>> FindAsync(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<T>>(Items.AsQueryable().Where(predicate).Where(x => !x.IsDeleted).ToList());

        public Task AddAsync(T entity, CancellationToken cancellationToken = default)
        {
            if (entity.Id == Guid.Empty) entity.Id = Guid.NewGuid();
            if (!Items.Any(i => i.Id == entity.Id)) Items.Add(entity);
            return Task.CompletedTask;
        }

        public void Update(T entity)
        {
            var index = Items.FindIndex(x => x.Id == entity.Id);
            if (index >= 0) Items[index] = entity;
            else Items.Add(entity);
        }

        public void Delete(T entity)
        {
            entity.IsDeleted = true;
        }
    }

    private static IConfiguration CreateAuthConfig() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Jwt:Key"] = "unit-test-signing-key-not-used-in-production" })
        .Build();

    private static TenantUser ActiveOwnerMembership(string userId, string tenantId = "tenant1") =>
        new() { TenantId = tenantId, UserId = userId, Role = SystemRoles.StoreOwner, IsActive = true };

    #endregion

    // =========================================================================
    // SECTION 1: AuthService - Password Verification, Fallbacks & Demo Accounts
    // =========================================================================

    [Fact]
    public async Task AuthService_PasswordVerification_Fallbacks_And_DemoBranches()
    {
        var repo = new FakeUserRepository();
        var mockHasher = new PasswordHasher();
        var service = new AuthService(repo, configuration: CreateAuthConfig(), passwordHasher: mockHasher);

        // 1. Null / empty PasswordHash -> UnauthorizedAccessException
        var userEmptyHash = new User { Id = "u_empty", Username = "user_empty", PasswordHash = "", IsActive = true };
        repo.Users.Add(userEmptyHash);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.SendLoginOtpAsync(new LoginRequest("user_empty", "pass123", "tenant1")));

        // 2. Fallback 1: SHA256 hashed password with auto-rehash to PBKDF2
        var rawPasswordSha = "SecretSha123!";
        var shaHex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawPasswordSha))).ToLowerInvariant();
        var userSha = new User { Id = "u_sha", Username = "user_sha", PasswordHash = shaHex, IsActive = true, TenantUsers = [ActiveOwnerMembership("u_sha")] };
        repo.Users.Add(userSha);

        var loginShaRes = (await service.SendLoginOtpAsync(new LoginRequest("user_sha", rawPasswordSha, "tenant1"))).Session;
        Assert.NotNull(loginShaRes);
        Assert.NotEqual(shaHex, userSha.PasswordHash); // rehashed to PBKDF2

        // 3. Fallback 2: Plaintext password match with auto-rehash
        var rawPlain = "PlaintextSecret999";
        var userPlain = new User { Id = "u_plain", Username = "user_plain", PasswordHash = rawPlain, IsActive = true, TenantUsers = [ActiveOwnerMembership("u_plain")] };
        repo.Users.Add(userPlain);

        var loginPlainRes = (await service.SendLoginOtpAsync(new LoginRequest("user_plain", rawPlain, "tenant1"))).Session;
        Assert.NotNull(loginPlainRes);
        Assert.NotEqual(rawPlain, userPlain.PasswordHash);

        // Legacy seeded credentials still require the stored password to match.
        var adminUser = new User { Id = "u_admin", Username = "admin", PasswordHash = "legacy_demo_hash", IsAdmin = true, IsActive = true };
        var managerUser = new User { Id = "u_mgr", Username = "manager01", PasswordHash = "legacy_demo_hash", IsActive = true, TenantUsers = [ActiveOwnerMembership("u_mgr")] };
        var cashierUser = new User { Id = "u_csh", Username = "cashier01", PasswordHash = "legacy_demo_hash", IsActive = true, TenantUsers = [ActiveOwnerMembership("u_csh")] };
        repo.Users.AddRange(new[] { adminUser, managerUser, cashierUser });

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SendLoginOtpAsync(new LoginRequest("admin", "password123", "tenant1")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SendLoginOtpAsync(new LoginRequest("manager01", "123456", "tenant1")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SendLoginOtpAsync(new LoginRequest("cashier01", "123456", "tenant1")));

        // 5. Wrong password -> UnauthorizedAccessException
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.SendLoginOtpAsync(new LoginRequest("admin", "wrong_pass", "tenant1")));
    }

    [Fact]
    public async Task AuthService_AccountActive_And_TenantResolution_Branches()
    {
        var repo = new FakeUserRepository();
        var mockHasher = new PasswordHasher();
        var empRepoMock = new Mock<IEmployeeRepository>();
        var service = new AuthService(repo, configuration: CreateAuthConfig(), passwordHasher: mockHasher, employeeRepository: empRepoMock.Object);

        // 1. Inactive user -> UnauthorizedAccessException
        var inactiveUser = new User
        {
            Id = "u_inact",
            Username = "user_inact",
            PasswordHash = mockHasher.HashPassword("Pass123!"),
            IsActive = false
        };
        repo.Users.Add(inactiveUser);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.SendLoginOtpAsync(new LoginRequest("user_inact", "Pass123!", "tenant1")));

        // 2. Inactive tenantUser -> UnauthorizedAccessException
        var userWithInactiveTenant = new User
        {
            Id = "u_tenant_inact",
            Username = "user_tenant_inact",
            PasswordHash = mockHasher.HashPassword("Pass123!"),
            IsActive = true,
            TenantUsers = new List<TenantUser>
            {
                new() { TenantId = "t_inact", UserId = "u_tenant_inact", IsActive = false }
            }
        };
        repo.Users.Add(userWithInactiveTenant);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.SendLoginOtpAsync(new LoginRequest("user_tenant_inact", "Pass123!", "t_inact")));

        // 3. Linked employee inactive -> UnauthorizedAccessException
        var userInactiveEmp = new User
        {
            Id = "u_emp_inact",
            Username = "user_emp_inact",
            TenantUsers = [ActiveOwnerMembership("u_emp_inact")],
            PasswordHash = mockHasher.HashPassword("Pass123!"),
            IsActive = true
        };
        repo.Users.Add(userInactiveEmp);
        empRepoMock.Setup(e => e.GetByUserIdAsync("u_emp_inact", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Employee { Id = Guid.NewGuid(), Status = EmployeeStatus.Inactive });

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.SendLoginOtpAsync(new LoginRequest("user_emp_inact", "Pass123!", "tenant1")));

        // Only the tenant ID associated with the active membership can establish a session.
        var activeUser = new User
        {
            Id = "u_norm",
            Username = "user_norm",
            TenantUsers = [ActiveOwnerMembership("u_norm", "tenant_mt_mart_01")],
            PasswordHash = mockHasher.HashPassword("Pass123!"),
            IsActive = true
        };
        repo.Users.Add(activeUser);

        foreach (var alias in new[] { "default-tenant", "TENANT-HCM-01", "TENANT-DEFAULT", "DEFAULT" })
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                service.SendLoginOtpAsync(new LoginRequest("user_norm", "Pass123!", alias)));
        }
        var session = (await service.SendLoginOtpAsync(new LoginRequest("user_norm", "Pass123!", "tenant_mt_mart_01"))).Session!;
        Assert.Equal("tenant_mt_mart_01", session.User.TenantId);
    }

    [Fact]
    public async Task AuthService_RefreshToken_And_GetCurrentUser_Branches()
    {
        var repo = new FakeUserRepository();
        var mockHasher = new PasswordHasher();
        var service = new AuthService(repo, configuration: CreateAuthConfig(), passwordHasher: mockHasher);

        // 1. RefreshToken whitespace -> ArgumentException
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.RefreshTokenAsync(new RefreshTokenRequest("   ")));

        // 2. RefreshToken > 256 chars -> UnauthorizedAccessException
        var hugeToken = new string('A', 257);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.RefreshTokenAsync(new RefreshTokenRequest(hugeToken)));

        // 3. Legacy unhashed token match (!StartsWith("sha256:"))
        var legacyRawToken = "legacy_token_123456";
        var userLegacy = new User
        {
            Id = "u_legacy_tok",
            Username = "user_legacy",
            TenantUsers = [ActiveOwnerMembership("u_legacy_tok")],
            RefreshToken = legacyRawToken,
            RefreshTokenExpiryTime = DateTime.UtcNow.AddHours(2),
            IsActive = true
        };
        repo.Users.Add(userLegacy);

        var refreshRes = await service.RefreshTokenAsync(new RefreshTokenRequest(legacyRawToken));
        Assert.NotNull(refreshRes);
        Assert.Equal("user_legacy", refreshRes.User.Username);

        // 4. Expired refresh token -> UnauthorizedAccessException
        userLegacy.RefreshToken = legacyRawToken;
        userLegacy.RefreshTokenExpiryTime = DateTime.UtcNow.AddHours(-1);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.RefreshTokenAsync(new RefreshTokenRequest(legacyRawToken)));

        // 5. GetCurrentUserAsync: empty userId -> returns null
        Assert.Null(await service.GetCurrentUserAsync(""));
        Assert.Null(await service.GetCurrentUserAsync("non_existent"));

        // Inactive users and inactive memberships cannot resolve a session.
        userLegacy.IsActive = false;
        Assert.Null(await service.GetCurrentUserAsync("u_legacy_tok"));

        userLegacy.IsActive = true;
        userLegacy.TenantUsers = new List<TenantUser> { new() { TenantId = "t1", UserId = "u_legacy_tok", IsActive = false } };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetCurrentUserAsync("u_legacy_tok"));

        // 7. RevokeRefreshTokenAsync: by raw refreshToken or by userId
        userLegacy.TenantUsers = new List<TenantUser>();
        userLegacy.RefreshToken = "valid_tok";
        userLegacy.RefreshTokenExpiryTime = DateTime.UtcNow.AddDays(1);
        await service.RevokeRefreshTokenAsync("u_legacy_tok");
        Assert.Null(userLegacy.RefreshToken);
        Assert.Null(userLegacy.RefreshTokenExpiryTime);
    }

    [Fact]
    public async Task AuthService_RegistrationAndResetOtp_Branches()
    {
        var repo = new FakeUserRepository();
        var mockHasher = new PasswordHasher();
        var emailMock = new Mock<IEmailService>();
        var service = new AuthService(repo, passwordHasher: mockHasher, emailService: emailMock.Object);

        // 1. ResetPasswordAsync: user not found -> KeyNotFoundException
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            service.ResetPasswordAsync(new ResetPasswordRequest("unknown@mtgrms.vn", "123456", "NewPass@123")));

        // 2. SendRegistrationOtpAsync: invalid email format -> ArgumentException
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.SendRegistrationOtpAsync(new SendRegistrationOtpRequest(Phone: "0901234567", StoreName: "Tiem Moi", Email: "invalid-email")));

        // 3. SendRegistrationOtpAsync: duplicate phone or email -> ArgumentException
        repo.Users.Add(new User { Id = "u_dup", Username = "dup_owner", Phone = "0901234567", Email = "dup@mtgrms.vn", IsActive = true });
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.SendRegistrationOtpAsync(new SendRegistrationOtpRequest(Phone: "0901234567", StoreName: "Tiem Dup", Email: "dup@mtgrms.vn")));

        // 4. RegisterTenantAsync: invalid phone -> ArgumentException
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.RegisterTenantAsync(new RegisterTenantRequest(
                FullName: "Owner", StoreName: "Store", Phone: "abc", Email: "new@mtgrms.vn", Password: "Pass123!", AgreeTerms: true, OtpCode: "123456", ChallengeId: "ChallengeId")));

        // 5. RegisterTenantAsync: duplicate phone/email -> ArgumentException
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.RegisterTenantAsync(new RegisterTenantRequest(
                FullName: "Owner", StoreName: "Store", Phone: "0901234567", Email: "dup@mtgrms.vn", Password: "Pass123!", AgreeTerms: true, OtpCode: "123456", ChallengeId: "ChallengeId")));

        // 6. RegisterTenantAsync: OTP challenge missing/expired -> ArgumentException
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.RegisterTenantAsync(new RegisterTenantRequest(
                FullName: "Owner", StoreName: "Store", Phone: "0911222333", Email: "fresh@mtgrms.vn", Password: "Pass123!", AgreeTerms: true, OtpCode: "123456", ChallengeId: "regotp_missing")));
    }

    // =========================================================================
    // SECTION 2: PaymentsController - Account Matching, Webhooks & Security
    // =========================================================================

    [Fact]
    public async Task PaymentsController_SavePaymentConfig_PreservesAccountHistoryAndEncryptsKey()
    {
        var tenantId = "tenant-pay-conf";
        var tenantContext = new FakeTenantContext { CurrentTenantId = tenantId };

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"PayConfDb_{Guid.NewGuid()}")
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        using var dbContext = new AppDbContext(options, tenantContext);

        var mockFactory = new Mock<IHttpClientFactory>();
        var mockConfig = new Mock<IConfiguration>();
        var mockLogger = new Mock<ILogger<PaymentsController>>();

        var controller = new PaymentsController(dbContext, mockFactory.Object, mockConfig.Object, mockLogger.Object, tenantContext,
            new EphemeralDataProtectionProvider(), Mock.Of<IWebHostEnvironment>(),
            Mock.Of<INotificationService>(), Mock.Of<IHubContext<NotificationHub>>());
        var claims = new List<Claim> { new(ClaimTypes.Role, SystemRoles.StoreOwner), new("tenant_id", tenantId) };
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth")) }
        };

        var tenant = new Tenant { Id = tenantId, Name = "Test store" };
        var branch = new Branch { Id = Guid.NewGuid(), TenantId = tenantId, Name = "Branch A" };
        dbContext.Tenants.Add(tenant);
        dbContext.Branches.Add(branch);

        var oldAcc = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BranchId = branch.Id,
            AccountType = FinanceAccountType.Bank,
            BankCode = "VCB",
            AccountNumber = "0011002233",
            AccountHolderName = "OLD OWNER",
            IsActive = true
        };
        var existingNewAcc = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BranchId = branch.Id,
            AccountType = FinanceAccountType.Bank,
            BankCode = "TCB",
            AccountNumber = "9988776655",
            AccountHolderName = "NEW OWNER",
            IsActive = true
        };
        branch.CurrentBankFinanceAccountId = oldAcc.Id;
        dbContext.FinanceAccounts.AddRange(oldAcc, existingNewAcc);
        await dbContext.SaveChangesAsync();

        var request = new SavePaymentConfigRequest
        {
            BankCode = "TCB",
            BankName = "Techcombank",
            BankAccountNumber = "9988776655",
            BankAccountName = "NEW OWNER",
            SepayApiKey = "sepay_key_123456789012345",
            BranchIds = [branch.Id],
            PaymentAccountId = oldAcc.Id,
            IsActive = true
        };
        Assert.IsType<ConflictObjectResult>(await controller.SavePaymentConfig(request, CancellationToken.None));
        Assert.Equal(oldAcc.Id, branch.CurrentBankFinanceAccountId);
        Assert.Equal("0011002233", oldAcc.AccountNumber);

        request.PaymentAccountId = null;
        Assert.IsType<OkObjectResult>(await controller.SavePaymentConfig(request, CancellationToken.None));
        Assert.Equal(existingNewAcc.Id, branch.CurrentBankFinanceAccountId);
        Assert.Equal(2, await dbContext.FinanceAccounts.CountAsync());
        Assert.StartsWith("AES256:", tenant.SepayApiKeyEncrypted);

        var encryptedKey = tenant.SepayApiKeyEncrypted;
        request.SepayApiKey = null;
        Assert.IsType<OkObjectResult>(await controller.SavePaymentConfig(request, CancellationToken.None));
        Assert.Equal(encryptedKey, tenant.SepayApiKeyEncrypted);
    }

    [Fact]
    public async Task PaymentsController_Webhook_RejectsAccountMismatchAndAcknowledgesExistingPayment()
    {
        var tenantId = "tenant_cau_giay_01";
        var tenantContext = new FakeTenantContext { CurrentTenantId = tenantId };

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"PayHookDb_{Guid.NewGuid()}")
            .Options;
        using var dbContext = new AppDbContext(options, tenantContext);

        // Seed order under tenant_cau_giay_01 (expected prefix CG01)
        var order = new Order
        {
            Id = Guid.NewGuid(),
            OrderCode = "HD8801",
            TenantId = tenantId,
            FinalAmount = 300000m,
            PaymentStatus = "UNPAID",
            Status = "PendingPayment",
            CreatedAt = DateTime.UtcNow
        };
        dbContext.Orders.Add(order);

        var tenant = new Tenant
        {
            Id = tenantId,
            Name = "Test store",
            SepayApiKeyEncrypted = "raw_test_key_for_mock",
            SepayWebhookSecret = "whsec_secret123",
            IsSepayEnabled = true
        };
        var bankAccount = new FinanceAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            AccountType = FinanceAccountType.Bank,
            BankCode = "MB",
            AccountNumber = "1234567890",
            AccountHolderName = "CHU CUA HANG"
        };
        order.FinanceAccountId = bankAccount.Id;
        dbContext.Tenants.Add(tenant);
        dbContext.FinanceAccounts.Add(bankAccount);
        await dbContext.SaveChangesAsync();

        // Mock HttpClientFactory for 2-way verification
        var mockHttpHandler = new Mock<HttpMessageHandler>();
        var mockFactory = new Mock<IHttpClientFactory>();
        mockFactory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(mockHttpHandler.Object));

        var mockConfig = new Mock<IConfiguration>();
        var mockLogger = new Mock<ILogger<PaymentsController>>();
        var controller = new PaymentsController(dbContext, mockFactory.Object, mockConfig.Object, mockLogger.Object, tenantContext,
            new EphemeralDataProtectionProvider(), Mock.Of<IWebHostEnvironment>(),
            Mock.Of<INotificationService>(), Mock.Of<IHubContext<NotificationHub>>());

        var httpContext = new DefaultHttpContext();
        httpContext.Connection.RemoteIpAddress = IPAddress.Parse("10.77.66.55");
        httpContext.Request.Headers["Authorization"] = "Apikey whsec_secret123";
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        // 1. Transaction content contains mismatched prefix: "AN02 HD8801" for tenant "tenant_cau_giay_01" (expected "CG01")
        // Triggers lines 747-754 (Prefix mismatch warning)
        // Also simulate SePay API returning transaction on mismatched bank account -> triggers lines 868-874 (Fraud detection)
        var sepayFraudJson = JsonSerializer.Serialize(new
        {
            transaction = new
            {
                amount_in = 300000m,
                transaction_content = "AN02 HD8801",
                account_number = "9999999999" // Mismatched account!
            }
        });

        mockHttpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.OK,
                Content = new StringContent(sepayFraudJson, Encoding.UTF8, "application/json")
            });

        var payloadFraud = new SePayWebhookPayload
        {
            Id = 555001,
            AmountIn = 300000m,
            AccountNumber = "1234567890",
            TransactionContent = "AN02 HD8801 chuyen khoan",
            TransactionDate = DateTime.UtcNow.ToString("O")
        };

        var resFraud = await controller.HandleSePayWebhook(payloadFraud, CancellationToken.None);
        var badReqFraud = Assert.IsType<BadRequestObjectResult>(resFraud);
        Assert.NotNull(badReqFraud.Value);

        Assert.Empty(await dbContext.PaymentTransactions.ToListAsync());
        Assert.Equal("UNPAID", order.PaymentStatus);

        // An already reconciled transaction returns success without applying the same payment again.
        dbContext.PaymentTransactions.Add(new PaymentTransaction
        {
            TenantId = tenantId,
            OrderId = order.Id,
            FinanceAccountId = bankAccount.Id,
            BankTransactionId = "555002",
            AmountIn = 300_000m,
            TransactionDate = DateTime.UtcNow,
            VerifiedBySepayApi = true
        });
        await dbContext.SaveChangesAsync();

        var replay = new SePayWebhookPayload
        {
            Id = 555002,
            AmountIn = 300_000m,
            AccountNumber = bankAccount.AccountNumber,
            TransactionContent = "AN02 HD8801 chuyen khoan",
            TransactionDate = DateTime.UtcNow.ToString("O")
        };

        var result = Assert.IsType<OkObjectResult>(await controller.HandleSePayWebhook(replay, CancellationToken.None));
        using var response = JsonDocument.Parse(JsonSerializer.Serialize(result.Value));
        Assert.True(response.RootElement.GetProperty("isIdempotentReplay").GetBoolean());
        Assert.Single(await dbContext.PaymentTransactions.ToListAsync());

        // 3. Test Private Static / Helper Methods via Reflection
        var getTenantPrefixMethod = typeof(PaymentsController).GetMethod("GetTenantPrefix", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(getTenantPrefixMethod);
        Assert.Equal("MT01", getTenantPrefixMethod.Invoke(null, new object?[] { null }));
        Assert.Equal("MT01", getTenantPrefixMethod.Invoke(null, new object?[] { "   " }));
        Assert.Equal("AN02", getTenantPrefixMethod.Invoke(null, new object?[] { "tenant_an_nhien_02" }));
        Assert.Equal("AN01", getTenantPrefixMethod.Invoke(null, new object?[] { "tenant_an_nhien_01" }));
        Assert.Equal("CG01", getTenantPrefixMethod.Invoke(null, new object?[] { "tenant_cau_giay_store" }));
        Assert.Equal("MART", getTenantPrefixMethod.Invoke(null, new object?[] { "mt_mart" }));
        Assert.Equal("MT01", getTenantPrefixMethod.Invoke(null, new object?[] { "xy" }));

        var maskSecretMethod = typeof(PaymentsController).GetMethod("MaskSecret", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(maskSecretMethod);
        Assert.Equal(string.Empty, maskSecretMethod.Invoke(null, new object?[] { "", "whsec_" }));
        Assert.Equal("whsec_••••••••••••", maskSecretMethod.Invoke(null, new object?[] { "short", "whsec_" }));
        Assert.Contains("••••••••••••", (string)maskSecretMethod.Invoke(null, new object?[] { "sepay_apikey_1234567890", "whsec_" })!);

        var fixedTimeEqualsMethod = typeof(PaymentsController).GetMethod("FixedTimeEquals", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(fixedTimeEqualsMethod);
        Assert.False((bool)fixedTimeEqualsMethod.Invoke(null, new object?[] { "", "abc" })!);
        Assert.False((bool)fixedTimeEqualsMethod.Invoke(null, new object?[] { "abc", "" })!);
        Assert.True((bool)fixedTimeEqualsMethod.Invoke(null, new object?[] { "identical", "identical" })!);
        Assert.False((bool)fixedTimeEqualsMethod.Invoke(null, new object?[] { "identical", "different" })!);
    }

    // =========================================================================
    // SECTION 3: TenantStoreController - Subscription Access Status & Trial
    // =========================================================================

    [Fact]
    public async Task TenantStoreController_SubscriptionAccessStatus_And_TrialBranches()
    {
        var tenantId = "tenant-store-stat";
        var userId = "user-store-stat";
        var tenantContext = new FakeTenantContext { CurrentTenantId = tenantId, CurrentUserId = Guid.NewGuid() };

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"TenantStoreDb_{Guid.NewGuid()}")
            .Options;
        using var dbContext = new AppDbContext(options, tenantContext);

        var tenantServiceMock = new Mock<ITenantService>();
        var planServiceMock = new Mock<ISubscriptionPlanService>();
        var controller = new TenantStoreController(tenantServiceMock.Object, planServiceMock.Object, dbContext, new TenantSubscriptionService(dbContext));

        // 1. Unauthenticated or missing tenant -> 403 Forbidden
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext()
        };
        var resNoAuth = await controller.GetSubscriptionAccessStatus(CancellationToken.None);
        var forbiddenNoAuth = Assert.IsType<ObjectResult>(resNoAuth);
        Assert.Equal(StatusCodes.Status403Forbidden, forbiddenNoAuth.StatusCode);

        // Set authenticated user claims
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId),
            new("tenant_id", tenantId)
        };
        controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));

        // 2. User exists in claims but not in DB -> 403 Forbidden
        var tenant = new Tenant
        {
            Id = tenantId,
            Name = "Cua Hang Mau",
            SubscriptionStatus = "ACTIVE",
            CreatedAt = DateTime.UtcNow
        };
        dbContext.Tenants.Add(tenant);
        dbContext.TenantUsers.Add(new TenantUser { TenantId = tenantId, UserId = userId, IsActive = true });
        await dbContext.SaveChangesAsync();

        var resUserNotFound = await controller.GetSubscriptionAccessStatus(CancellationToken.None);
        var forbiddenUserNotFound = Assert.IsType<ObjectResult>(resUserNotFound);
        Assert.Equal(StatusCodes.Status403Forbidden, forbiddenUserNotFound.StatusCode);

        // Add user to DB
        var user = new User
        {
            Id = userId,
            Username = "store_owner",
            IsActive = true,
            IsEmailVerified = true
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        // 3. Status: EXPIRED via explicit status
        tenant.SubscriptionStatus = "EXPIRED";
        await dbContext.SaveChangesAsync();
        var resExpired = await controller.GetSubscriptionAccessStatus(CancellationToken.None);
        var okExpired = Assert.IsType<OkObjectResult>(resExpired);
        Assert.NotNull(okExpired.Value);

        // 4. Status: EXPIRED via paid expiry
        tenant.SubscriptionStatus = "ACTIVE";
        tenant.FirstPaidAt = DateTime.UtcNow.AddMonths(-1);
        tenant.SubscriptionExpiresAt = DateTime.UtcNow.AddDays(-1);
        await dbContext.SaveChangesAsync();
        var resPaidExpired = await controller.GetSubscriptionAccessStatus(CancellationToken.None);
        Assert.IsType<OkObjectResult>(resPaidExpired);

        // 5. Status: PAID (active paid)
        tenant.SubscriptionExpiresAt = DateTime.UtcNow.AddMonths(1);
        await dbContext.SaveChangesAsync();
        var resPaid = await controller.GetSubscriptionAccessStatus(CancellationToken.None);
        Assert.IsType<OkObjectResult>(resPaid);

        // 6. Status: ACTIVE (trial active)
        tenant.FirstPaidAt = null;
        tenant.SubscriptionStatus = "TRIAL";
        tenant.TrialStartedAt = DateTime.UtcNow.AddHours(-12);
        tenant.TrialExpiresAt = DateTime.UtcNow.AddHours(60);
        tenant.SubscriptionExpiresAt = null;
        await dbContext.SaveChangesAsync();
        var resTrialActive = await controller.GetSubscriptionAccessStatus(CancellationToken.None);
        Assert.IsType<OkObjectResult>(resTrialActive);

        // 7. Status: ELIGIBLE (no trial started, NO_PLAN, user has not consumed trial)
        tenant.TrialStartedAt = null;
        tenant.TrialExpiresAt = null;
        tenant.SubscriptionStatus = "NO_PLAN";
        user.TrialConsumedAt = null;
        await dbContext.SaveChangesAsync();
        var resEligible = await controller.GetSubscriptionAccessStatus(CancellationToken.None);
        Assert.IsType<OkObjectResult>(resEligible);

        // 8. Status: REVIEW_REQUIRED (user consumed trial but still NO_PLAN)
        user.TrialConsumedAt = DateTime.UtcNow.AddDays(-10);
        await dbContext.SaveChangesAsync();
        var resReview = await controller.GetSubscriptionAccessStatus(CancellationToken.None);
        Assert.IsType<OkObjectResult>(resReview);

        // 9. PurchaseSubscription with TRIAL plan code -> 400 BadRequest (TRIAL_ENDPOINT_REQUIRED)
        var purchaseReqTrial = new PurchaseSubscriptionRequest(
            PlanCode: "TRIAL",
            Months: 0,
            ExtraBranches: 0,
            ExtraStorageGb: 0,
            HasStaffManagementAddon: false,
            PaymentMethod: "NONE");

        var purchaseTrialRes = await controller.PurchaseSubscription(purchaseReqTrial, CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(purchaseTrialRes);

        // 10. PurchaseSubscription with STANDARD plan and staff management addon -> sets HasStaffManagementAddon = true
        tenant.WalletBalance = 100_000_000m;
        await dbContext.SaveChangesAsync();

        var purchaseReqStandard = new PurchaseSubscriptionRequest(
            PlanCode: "STANDARD",
            Months: 12,
            ExtraBranches: 0,
            ExtraStorageGb: 0,
            HasStaffManagementAddon: true,
            PaymentMethod: "WALLET");

        var purchaseStandardRes = await controller.PurchaseSubscription(purchaseReqStandard, CancellationToken.None);
        var okPurchase = Assert.IsType<OkObjectResult>(purchaseStandardRes);
        Assert.NotNull(okPurchase.Value);
        Assert.Equal("STANDARD", tenant.CurrentPlan);
        Assert.True(tenant.HasStaffManagementAddon);
    }

    // =========================================================================
    // SECTION 4: TransferService - Filtering, Stock Resolution & Partial Receipt
    // =========================================================================

    private static (TransferService Service, AppDbContext Db, FakeTenantContext Tenant, Branch From, Branch To)
        CreateTransferCoverageHarness()
    {
        var tenantContext = new FakeTenantContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"deep-cov3-trf-{Guid.NewGuid():N}")
            .Options;
        var db = new AppDbContext(options, tenantContext);

        var bFrom = new Branch { TenantId = tenantContext.CurrentTenantId, BranchCode = "BF-C3", Name = "Branch From", IsActive = true };
        var bTo = new Branch { TenantId = tenantContext.CurrentTenantId, BranchCode = "BT-C3", Name = "Branch To", IsActive = true };
        db.Branches.AddRange(bFrom, bTo);
        db.SaveChanges();

        var service = new TransferService(
            new GenericRepository<Transfer>(db),
            new GenericRepository<TransferDetail>(db),
            new GenericRepository<BranchStock>(db),
            new GenericRepository<Branch>(db),
            new TransferRepository(db),
            tenantContext,
            new UnitOfWork(db),
            new NotificationOutbox(new GenericRepository<MT_GRMS.Domain.Entities.System.OutboxMessage>(db)),
            new UserRepository(db));

        return (service, db, tenantContext, bFrom, bTo);
    }

    [Fact]
    public async Task TransferService_GetTransfers_FilterCombinations_Branches()
    {
        var (service, db, tenantContext, bFrom, bTo) = CreateTransferCoverageHarness();

        var category = new Category { TenantId = tenantContext.CurrentTenantId, CategoryCode = "C-TRF3", Name = "Cat" };
        var product = new Product
        {
            TenantId = tenantContext.CurrentTenantId,
            BranchId = bFrom.Id,
            CategoryId = category.Id,
            ProductCode = "SP-C3",
            Name = "SP C3",
            BaseUnit = "Cái",
            CostPrice = 10000m,
            HasBatches = false,
            Status = ProductStatus.Active
        };
        var stock = new BranchStock
        {
            TenantId = tenantContext.CurrentTenantId,
            BranchId = bFrom.Id,
            ProductId = product.Id,
            BatchCode = "DEFAULT",
            QuantityOnHand = 50m
        };
        db.Categories.Add(category);
        db.Products.Add(product);
        db.BranchStocks.Add(stock);

        var tr1 = new Transfer
        {
            TenantId = tenantContext.CurrentTenantId,
            TransferCode = "TRF-001",
            FromBranchId = bFrom.Id,
            ToBranchId = bTo.Id,
            Status = TransferStatus.Completed,
            CompletedAt = DateTime.UtcNow.AddDays(-2),
            CreatedAt = DateTime.UtcNow.AddDays(-5),
            DispatchedAt = DateTime.UtcNow.AddDays(-3)
        };
        var tr2 = new Transfer
        {
            TenantId = tenantContext.CurrentTenantId,
            TransferCode = "TRF-002",
            FromBranchId = bFrom.Id,
            ToBranchId = bTo.Id,
            Status = TransferStatus.InTransit,
            CreatedAt = DateTime.UtcNow.AddDays(-1),
            DispatchedAt = DateTime.UtcNow
        };
        db.Transfers.AddRange(tr1, tr2);
        db.TransferDetails.Add(new TransferDetail
        {
            TenantId = tenantContext.CurrentTenantId,
            TransferId = tr1.Id,
            SourceBranchStockId = stock.Id,
            SentQuantity = 10m,
            ReceivedQuantity = 10m,
            UnitCost = 10000m
        });
        await db.SaveChangesAsync();

        // 1. Filter by FromBranchId and ToBranchId
        var paged1 = await service.GetTransfersAsync(new TransferFilterParams(
            Search: null,
            FromBranchId: bFrom.Id,
            ToBranchId: bTo.Id,
            Status: null,
            FromDate: null,
            ToDate: null
        ), CancellationToken.None);
        Assert.Equal(2, paged1.TotalItems);

        // 2. Filter by DateField = "receive"
        var pagedReceiveDate = await service.GetTransfersAsync(new TransferFilterParams(
            Search: null,
            FromBranchId: null,
            ToBranchId: null,
            Status: null,
            FromDate: DateTime.UtcNow.AddDays(-3),
            ToDate: DateTime.UtcNow,
            DateField: "receive"
        ), CancellationToken.None);
        Assert.Single(pagedReceiveDate.Items);

        // 3. Filter by DateField = "dispatch"
        var pagedDispatchDate = await service.GetTransfersAsync(new TransferFilterParams(
            Search: null,
            FromBranchId: null,
            ToBranchId: null,
            Status: null,
            FromDate: DateTime.UtcNow.AddDays(-4),
            ToDate: DateTime.UtcNow,
            DateField: "dispatch"
        ), CancellationToken.None);
        Assert.Equal(2, pagedDispatchDate.Items.Count);

        // 4. Filter by Search keyword
        var pagedSearch = await service.GetTransfersAsync(new TransferFilterParams(
            Search: "TRF-002",
            FromBranchId: null,
            ToBranchId: null,
            Status: null,
            FromDate: null,
            ToDate: null
        ), CancellationToken.None);
        Assert.Single(pagedSearch.Items);
        Assert.Equal("TRF-002", pagedSearch.Items[0].TransferCode);

        // 5. Filter by ReceiveStatus = "match"
        var pagedMatch = await service.GetTransfersAsync(new TransferFilterParams(
            Search: null,
            FromBranchId: null,
            ToBranchId: null,
            Status: null,
            FromDate: null,
            ToDate: null,
            ReceiveStatus: "match"
        ), CancellationToken.None);
        Assert.Single(pagedMatch.Items);

        // 6. Filter by ReceiveStatus = "mismatch"
        var pagedMismatch = await service.GetTransfersAsync(new TransferFilterParams(
            Search: null,
            FromBranchId: null,
            ToBranchId: null,
            Status: null,
            FromDate: null,
            ToDate: null,
            ReceiveStatus: "mismatch"
        ), CancellationToken.None);
        Assert.Empty(pagedMismatch.Items);

        // 7. GetTransferAsync(id) retrieves transfer by id
        var singleDto = await service.GetTransferAsync(tr1.Id, CancellationToken.None);
        Assert.Equal("TRF-001", singleDto.TransferCode);
    }

    [Fact]
    public async Task TransferService_StockResolution_And_PartialReceipt_Branches()
    {
        var (service, db, tenantContext, bFrom, bTo) = CreateTransferCoverageHarness();

        var category = new Category { TenantId = tenantContext.CurrentTenantId, CategoryCode = "C-MULTI", Name = "Multi" };
        var product = new Product
        {
            TenantId = tenantContext.CurrentTenantId,
            BranchId = bFrom.Id,
            CategoryId = category.Id,
            ProductCode = "SP-MULTI-BATCH",
            Barcode = "8939999888877",
            Name = "Sản phẩm Nhiều Lô",
            BaseUnit = "Hộp",
            CostPrice = 35000m,
            HasBatches = true,
            Status = ProductStatus.Active
        };
        product.Units.Add(new ProductUnit
        {
            TenantId = tenantContext.CurrentTenantId,
            ProductId = product.Id,
            UnitName = "Hộp",
            ConversionRate = 1m,
            Price = 45000m,
            IsBaseUnit = true
        });
        db.Categories.Add(category);
        db.Products.Add(product);

        var exp1 = DateTime.UtcNow.Date.AddDays(10);
        var exp2 = DateTime.UtcNow.Date.AddDays(20);
        var stock1 = new BranchStock
        {
            TenantId = tenantContext.CurrentTenantId,
            BranchId = bFrom.Id,
            ProductId = product.Id,
            BatchCode = "BATCH-A1",
            ExpiryDate = exp1,
            QuantityOnHand = 100m
        };
        var stock2 = new BranchStock
        {
            TenantId = tenantContext.CurrentTenantId,
            BranchId = bFrom.Id,
            ProductId = product.Id,
            BatchCode = "BATCH-A2",
            ExpiryDate = exp2,
            QuantityOnHand = 80m
        };
        var stock3 = new BranchStock
        {
            TenantId = tenantContext.CurrentTenantId,
            BranchId = bFrom.Id,
            ProductId = product.Id,
            BatchCode = "BATCH-B",
            ExpiryDate = exp1,
            QuantityOnHand = 50m
        };
        db.BranchStocks.AddRange(stock1, stock2, stock3);
        await db.SaveChangesAsync();

        // 1. CreateTransferAsync explicitly references stock2.Id -> starts in Pending
        var createReq = new CreateTransferRequest(
            bFrom.Id,
            bTo.Id,
            Note: "Chuyen hang nhieu lo",
            Items: [new TransferLineRequest(stock2.Id, 10m, "Hộp")]);

        var createdDto = await service.CreateTransferAsync(createReq, CancellationToken.None);
        Assert.Equal("Pending", createdDto.Status);

        // Dispatch deducts ONLY stock2
        var dispatched = await service.DispatchTransferAsync(
            createdDto.Id,
            new DispatchTransferRequest(createdDto.RowVersion),
            CancellationToken.None);
        Assert.Equal("InTransit", dispatched.Status);
        Assert.Equal(100m, stock1.QuantityOnHand);
        Assert.Equal(70m, stock2.QuantityOnHand);
        Assert.Equal(50m, stock3.QuantityOnHand);

        // 2. ReceiveTransferAsync: missing reason for shortage (8 < 10) -> BusinessException
        var lineId = dispatched.Items[0].Id;
        var badReceiveReq = new ReceiveTransferRequest(
            Note: null,
            Items: [new ReceiveTransferLineRequest(lineId, 8m, null)],
            ExpectedRowVersion: dispatched.RowVersion);

        var exMissingNote = await Assert.ThrowsAsync<BusinessException>(() =>
            service.ReceiveTransferAsync(createdDto.Id, badReceiveReq, CancellationToken.None));
        Assert.Equal("DISCREPANCY_REASON_REQUIRED", exMissingNote.ErrorCode);

        // 3. ReceiveTransferAsync: valid partial receipt -> destination stock receives 8, HasDiscrepancy = true
        var goodReceiveReq = new ReceiveTransferRequest(
            Note: "Đã nhận thiếu 2 hộp",
            Items: [new ReceiveTransferLineRequest(lineId, 8m, "Bị móp méo khi vận chuyển")],
            ExpectedRowVersion: dispatched.RowVersion);

        var receivedDto = await service.ReceiveTransferAsync(createdDto.Id, goodReceiveReq, CancellationToken.None);
        Assert.Equal(nameof(TransferStatus.Completed), receivedDto.Status);
        Assert.True(receivedDto.HasDiscrepancy);

        var destProd = await db.Products.SingleAsync(p => p.BranchId == bTo.Id && p.Barcode == product.Barcode);
        var destStock = await db.BranchStocks.SingleAsync(s => s.BranchId == bTo.Id && s.ProductId == destProd.Id);
        Assert.Equal(8m, destStock.QuantityOnHand);
    }
}
