using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MT_GRMS.Api.Common;
using MT_GRMS.Api.Controllers;
using MT_GRMS.Application.AuditLogs;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Domain.Entities.Identity;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.System;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using Xunit;

namespace MT_GRMS.UnitTests;

public class AuditLogServiceAndStoreActivityControllerTests
{
    private static AppDbContext CreateDb(string dbName, ITenantContext tenantContext)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;
        return new AppDbContext(options, tenantContext);
    }

    [Fact]
    public async Task TryLogAsync_WritesAuditLogWithBranchModuleDescriptionAndIp()
    {
        var tenantId = "tenant-audit-01";
        var branchId = Guid.NewGuid();
        var userId = "usr-staff-01";

        var tenantCtx = new TenantContext();
        tenantCtx.SetContext(tenantId, TenantContext.ResolveDeterministicGuid(userId), branchId);
        tenantCtx.SetRawUserId(userId);
        tenantCtx.SetRole("STAFF");

        await using var db = CreateDb($"audit-svc-{Guid.NewGuid():N}", tenantCtx);
        db.Tenants.Add(new Tenant { Id = tenantId, Name = "Tạp hóa Test", Subdomain = "test-audit" });
        db.Branches.Add(new Branch { Id = branchId, TenantId = tenantId, BranchCode = "BR-1", Name = "Chi nhánh 1" });
        db.Users.Add(new User
        {
            Id = userId,
            UserName = "nhanvien1",
            FullName = "Nguyễn Thu Ngân",
            Email = "nv1@test.vn",
            NormalizedEmail = "NV1@TEST.VN",
            PasswordHash = "hash"
        });
        await db.SaveChangesAsync();

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-Forwarded-For"] = "203.0.113.10";
        httpContext.Request.Headers.UserAgent = "UnitTestAgent/1.0";
        var accessor = new HttpContextAccessor { HttpContext = httpContext };

        var repository = new AuditLogRepository(db, NullLogger<AuditLogRepository>.Instance);
        var requestContext = new HttpAuditLogRequestContext(accessor);
        var service = new AuditLogService(repository, tenantCtx, requestContext);
        await service.TryLogAsync(new AuditLogEntry(
            Module: AuditModules.Order,
            ActionType: "ORDER_CREATED",
            TargetEntity: "Order",
            TargetId: "HD-001",
            Description: "Tạo hóa đơn HD-001 trị giá 150.000 đ",
            BranchId: branchId,
            NewValues: new { total = 150000 }));

        var saved = await db.AuditLogs.SingleAsync();
        Assert.Equal(tenantId, saved.TenantId);
        Assert.Equal(branchId, saved.BranchId);
        Assert.Equal(userId, saved.ActorId);
        Assert.Equal("Nguyễn Thu Ngân", saved.ActorName);
        Assert.Equal("ORDER", saved.Module);
        Assert.Equal("TENANT", saved.Scope);
        Assert.Equal("ORDER_CREATED", saved.ActionType);
        Assert.Equal("203.0.113.10", saved.IpAddress);
        Assert.Contains("HD-001", saved.Description);
    }

    [Fact]
    public async Task StoreActivityLogsController_IsolatesTenantScope_FiltersByBranchAndResolvesLiveRenamedUser()
    {
        var tenantA = "tenant-store-a";
        var tenantB = "tenant-store-b";
        var branch1 = Guid.NewGuid();
        var branch2 = Guid.NewGuid();
        var staffId = "usr-staff-a1";

        var tenantCtx = new TenantContext();
        tenantCtx.SetContext(tenantA, Guid.NewGuid(), null);
        tenantCtx.SetRole("STORE_OWNER");

        await using var db = CreateDb($"store-activity-{Guid.NewGuid():N}", tenantCtx);
        db.Tenants.AddRange(
            new Tenant { Id = tenantA, Name = "Cửa hàng A", Subdomain = "store-a" },
            new Tenant { Id = tenantB, Name = "Cửa hàng B", Subdomain = "store-b" });
        db.Branches.AddRange(
            new Branch { Id = branch1, TenantId = tenantA, BranchCode = "CN1", Name = "Chi nhánh 1" },
            new Branch { Id = branch2, TenantId = tenantA, BranchCode = "CN2", Name = "Chi nhánh 2" });
        var staffUser = new User
        {
            Id = staffId,
            UserName = "staff.a1",
            FullName = "Tên Cũ Nhân Viên",
            Email = "staff@a.vn",
            NormalizedEmail = "STAFF@A.VN",
            PasswordHash = "hash"
        };
        db.Users.Add(staffUser);
        db.TenantUsers.Add(new TenantUser { TenantId = tenantA, UserId = staffId, Role = "STAFF" });

        db.AuditLogs.AddRange(
            new AuditLog
            {
                TenantId = tenantA,
                BranchId = branch1,
                ActorId = staffId,
                ActorName = "Tên Cũ Nhân Viên",
                ActorRole = "STAFF",
                Module = AuditModules.Order,
                Scope = AuditScopes.Tenant,
                ActionType = "ORDER_CREATED",
                TargetEntity = "Order",
                TargetId = "HD-A1",
                Description = "Tạo hóa đơn HD-A1"
            },
            new AuditLog
            {
                TenantId = tenantA,
                BranchId = branch2,
                ActorId = staffId,
                ActorName = "Tên Cũ Nhân Viên",
                ActorRole = "STAFF",
                Module = AuditModules.Stocktake,
                Scope = AuditScopes.Tenant,
                ActionType = "STOCKTAKE_COMPLETED",
                TargetEntity = "Stocktake",
                TargetId = "KK-A2",
                Description = "Hoàn thành kiểm kê KK-A2"
            },
            // Platform log của chính tenant A -> chủ cửa hàng KHÔNG được xem
            new AuditLog
            {
                TenantId = tenantA,
                ActorRole = "ADMIN",
                Module = AuditModules.Tenant,
                Scope = AuditScopes.Platform,
                ActionType = "TENANT_LOCKED",
                TargetEntity = "Tenant",
                TargetId = tenantA,
                Description = "Admin khóa nội bộ"
            },
            // Log của tenant B -> tuyệt đối không lộ sang tenant A
            new AuditLog
            {
                TenantId = tenantB,
                ActorRole = "STAFF",
                Module = AuditModules.Order,
                Scope = AuditScopes.Tenant,
                ActionType = "ORDER_CREATED",
                TargetEntity = "Order",
                TargetId = "HD-B1",
                Description = "Đơn của cửa hàng khác"
            });
        await db.SaveChangesAsync();

        // Nhân viên đổi tên sau khi log đã được ghi
        staffUser.FullName = "Trần Thị Đổi Tên";
        await db.SaveChangesAsync();

        var auditService = new AuditLogService(new AuditLogRepository(db, NullLogger<AuditLogRepository>.Instance), tenantCtx);
        var controller = new StoreActivityLogsController(auditService, tenantCtx)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim("tenant_id", tenantA),
                        new Claim(ClaimTypes.Role, "STORE_OWNER")
                    }, "Test"))
                }
            }
        };

        var allResult = Assert.IsType<OkObjectResult>(await controller.Get(null, null, null, null, null, "all", 1, 20));
        using var allDoc = JsonDocument.Parse(JsonSerializer.Serialize(allResult.Value));
        var allItems = allDoc.RootElement.GetProperty("data").GetProperty("items");
        Assert.Equal(2, allItems.GetArrayLength());
        Assert.All(allItems.EnumerateArray(), item =>
        {
            Assert.Equal("Trần Thị Đổi Tên", item.GetProperty("actorName").GetString());
            Assert.NotEqual("HD-B1", item.GetProperty("targetId").GetString());
            Assert.NotEqual("TENANT_LOCKED", item.GetProperty("actionType").GetString());
        });

        var branch1Result = Assert.IsType<OkObjectResult>(await controller.Get(null, branch1, null, null, null, "all", 1, 20));
        using var b1Doc = JsonDocument.Parse(JsonSerializer.Serialize(branch1Result.Value));
        var b1Items = b1Doc.RootElement.GetProperty("data").GetProperty("items");
        Assert.Equal(1, b1Items.GetArrayLength());
        Assert.Equal("HD-A1", b1Items[0].GetProperty("targetId").GetString());
        Assert.Equal("Chi nhánh 1", b1Items[0].GetProperty("branchName").GetString());
    }

    [Fact]
    public async Task StoreActivityLogsController_ReturnsBothOwnerAndStaffLogs_AndListsOwnerFirstInActors()
    {
        var tenantId = "tenant-owner-staff";
        var ownerId = "usr-owner-01";
        var staffId = "usr-staff-01";

        var tenantCtx = new TenantContext();
        tenantCtx.SetContext(tenantId, TenantContext.ResolveDeterministicGuid(ownerId), null);
        tenantCtx.SetRawUserId(ownerId);
        tenantCtx.SetRole("STORE_OWNER");

        await using var db = CreateDb($"store-owner-staff-{Guid.NewGuid():N}", tenantCtx);
        db.Tenants.Add(new Tenant { Id = tenantId, Name = "Cửa hàng Chủ & NV", Subdomain = "owner-staff" });
        db.Users.AddRange(
            new User
            {
                Id = ownerId,
                UserName = "owner.shop",
                FullName = "Nguyễn Chủ Shop",
                Email = "owner@shop.vn",
                NormalizedEmail = "OWNER@SHOP.VN",
                PasswordHash = "hash"
            },
            new User
            {
                Id = staffId,
                UserName = "staff.shop",
                FullName = "Trần Nhân Viên",
                Email = "staff@shop.vn",
                NormalizedEmail = "STAFF@SHOP.VN",
                PasswordHash = "hash"
            });
        db.TenantUsers.AddRange(
            new TenantUser { TenantId = tenantId, UserId = ownerId, Role = "STORE_OWNER" },
            new TenantUser { TenantId = tenantId, UserId = staffId, Role = "STAFF" });

        db.AuditLogs.AddRange(
            new AuditLog
            {
                TenantId = tenantId,
                BranchId = null,
                ActorId = ownerId,
                ActorName = "Nguyễn Chủ Shop",
                ActorRole = "STORE_OWNER",
                Module = AuditModules.Tenant,
                Scope = AuditScopes.Tenant,
                ActionType = "TENANT_UPDATED",
                TargetEntity = "Tenant",
                TargetId = tenantId,
                Description = "Cập nhật thông tin cửa hàng"
            },
            new AuditLog
            {
                TenantId = tenantId,
                BranchId = null,
                ActorId = staffId,
                ActorName = "Trần Nhân Viên",
                ActorRole = "STAFF",
                Module = AuditModules.Order,
                Scope = AuditScopes.Tenant,
                ActionType = "ORDER_CREATED",
                TargetEntity = "Order",
                TargetId = "HD-099",
                Description = "Tạo hóa đơn HD-099"
            });
        await db.SaveChangesAsync();

        var auditService = new AuditLogService(new AuditLogRepository(db, NullLogger<AuditLogRepository>.Instance), tenantCtx);
        var controller = new StoreActivityLogsController(auditService, tenantCtx)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim(ClaimTypes.NameIdentifier, ownerId),
                        new Claim("tenant_id", tenantId),
                        new Claim(ClaimTypes.Role, "STORE_OWNER")
                    }, "Test"))
                }
            }
        };

        var result = Assert.IsType<OkObjectResult>(await controller.Get(null, null, null, null, null, "all", 1, 20));
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(result.Value));
        var data = doc.RootElement.GetProperty("data");

        var items = data.GetProperty("items");
        Assert.Equal(2, items.GetArrayLength());

        var actors = data.GetProperty("filters").GetProperty("actors");
        Assert.Equal(2, actors.GetArrayLength());
        Assert.Equal(ownerId, actors[0].GetProperty("id").GetString());
        Assert.True(actors[0].GetProperty("isCurrentUser").GetBoolean());
        Assert.Equal("Chủ cửa hàng", actors[0].GetProperty("roleLabel").GetString());
        Assert.Equal(staffId, actors[1].GetProperty("id").GetString());
        Assert.False(actors[1].GetProperty("isCurrentUser").GetBoolean());

        var ownerOnly = Assert.IsType<OkObjectResult>(await controller.Get(null, null, ownerId, null, null, "all", 1, 20));
        using var ownerDoc = JsonDocument.Parse(JsonSerializer.Serialize(ownerOnly.Value));
        var ownerItems = ownerDoc.RootElement.GetProperty("data").GetProperty("items");
        Assert.Equal(1, ownerItems.GetArrayLength());
        Assert.Equal("TENANT_UPDATED", ownerItems[0].GetProperty("actionType").GetString());
    }

    [Fact]
    public async Task AdminAuditLogsController_QueriesViaServiceAndRepository_FiltersScopeAndRedactsSecrets()
    {
        var tenantId = "tenant-admin-audit";
        var branchId = Guid.NewGuid();
        var adminId = "usr-admin-01";

        var tenantCtx = new TenantContext();
        tenantCtx.SetContext(string.Empty, TenantContext.ResolveDeterministicGuid(adminId), null);
        tenantCtx.SetRawUserId(adminId);
        tenantCtx.SetRole("ADMIN");

        await using var db = CreateDb($"admin-audit-{Guid.NewGuid():N}", tenantCtx);
        db.Tenants.Add(new Tenant { Id = tenantId, Name = "Tạp hóa Admin Test", Subdomain = "admin-audit" });
        db.Branches.Add(new Branch { Id = branchId, TenantId = tenantId, BranchCode = "CN-ADM", Name = "Chi nhánh Trung tâm" });
        db.Users.Add(new User
        {
            Id = adminId,
            UserName = "superadmin",
            FullName = "Quản trị viên Hệ thống",
            Email = "admin@test.vn",
            NormalizedEmail = "ADMIN@TEST.VN",
            PasswordHash = "hash"
        });
        db.AuditLogs.AddRange(
            new AuditLog
            {
                TenantId = tenantId,
                BranchId = branchId,
                ActorId = adminId,
                ActorRole = "ADMIN",
                Module = AuditModules.Tenant,
                Scope = AuditScopes.Platform,
                ActionType = "TENANT_LOCKED",
                TargetEntity = "Tenant",
                TargetId = tenantId,
                Description = "Khóa gian hàng vi phạm",
                NewValuesJson = "{\"status\":\"Locked\",\"apiToken\":\"secret-123\"}"
            },
            new AuditLog
            {
                TenantId = tenantId,
                BranchId = branchId,
                ActorId = adminId,
                ActorRole = "STORE_OWNER",
                Module = AuditModules.Order,
                Scope = AuditScopes.Tenant,
                ActionType = "ORDER_CREATED",
                TargetEntity = "Order",
                TargetId = "HD-900",
                Description = "Tạo đơn HD-900"
            });
        await db.SaveChangesAsync();

        var auditService = new AuditLogService(new AuditLogRepository(db, NullLogger<AuditLogRepository>.Instance), tenantCtx);
        var controller = new AdminAuditLogsController(auditService);

        var result = Assert.IsType<OkObjectResult>(await controller.Get(null, null, null, AuditScopes.Platform, "all", 1, 20));
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(result.Value));
        var data = doc.RootElement.GetProperty("data");
        var items = data.GetProperty("items");

        Assert.Equal(1, items.GetArrayLength());
        Assert.Equal("TENANT_LOCKED", items[0].GetProperty("actionType").GetString());
        Assert.Equal("Quản trị viên Hệ thống", items[0].GetProperty("actorName").GetString());
        Assert.Equal("Chi nhánh Trung tâm", items[0].GetProperty("branchName").GetString());
        Assert.Equal("[Đã ẩn]", items[0].GetProperty("details").GetProperty("newValue").GetProperty("apiToken").GetString());
        Assert.Equal(2, data.GetProperty("actionTypes").GetArrayLength());
        Assert.Equal(2, data.GetProperty("modules").GetArrayLength());
    }
}
