using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Stocktakes.Dtos;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Identity;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using Xunit;

namespace MT_GRMS.IntegrationTests;

public class InventoryAndStockRepositoriesIntegrationTests
{
    private const string TenantId = "tenant-inv-repo-01";

    private class TestTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = TenantId;
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public Guid? CurrentBranchId { get; set; } = null;
        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }
        public string CurrentRole { get; set; } = "ADMIN";
        public void SetRole(string? role) => CurrentRole = role ?? string.Empty;
    }

    private (AppDbContext Context, TestTenantContext Tenant) CreateDbContext()
    {
        var tenant = new TestTenantContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"InvRepoDb_{Guid.NewGuid()}")
            .Options;

        return (new AppDbContext(options, tenant), tenant);
    }

    [Fact]
    public async Task GenericRepository_AllMethods_ShouldWork()
    {
        var (context, _) = CreateDbContext();
        using (context)
        {
            var repo = new GenericRepository<Category>(context);

            var cat = new Category
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                CategoryCode = "GEN01",
                Name = "Generic Cat",
                CreatedAt = DateTime.UtcNow
            };

            await repo.AddAsync(cat);
            await context.SaveChangesAsync();

            var found = await repo.GetByIdAsync(cat.Id);
            Assert.NotNull(found);

            var all = await repo.GetAllAsync();
            Assert.NotEmpty(all);

            var foundList = await repo.FindAsync(c => c.CategoryCode == "GEN01");
            Assert.Single(foundList);

            cat.Name = "Updated Cat";
            repo.Update(cat);
            await context.SaveChangesAsync();

            repo.Delete(cat);
            await context.SaveChangesAsync();
            Assert.True(cat.IsDeleted);
        }
    }

    [Fact]
    public async Task StocktakeRepository_AllMethods_ShouldWork()
    {
        var (context, _) = CreateDbContext();
        using (context)
        {
            var repo = new StocktakeRepository(context);

            var branch = new Branch
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchCode = "BR-ST",
                Name = "Chi nhánh ST",
                CreatedAt = DateTime.UtcNow
            };
            var st = new Stocktake
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                Code = "KK001",
                BranchId = branch.Id,
                Branch = branch,
                Status = MT_GRMS.Domain.Enums.StocktakeStatus.Draft,
                Scope = "ALL",
                ReasonType = MT_GRMS.Domain.Enums.StocktakeReasonType.Periodic,
                Lines = new List<StocktakeDetail>(),
                CreatedAt = DateTime.UtcNow
            };
            await context.Branches.AddAsync(branch);
            await repo.AddAsync(st);
            await context.SaveChangesAsync();

            // 1. GetPagedAsync
            var paged = await repo.GetPagedAsync(TenantId, new StocktakeFilterQuery
            {
                Keyword = "KK001",
                PageIndex = 1,
                PageSize = 10
            });
            Assert.Equal(1, paged.TotalItems);

            // 2. GetByIdAsync
            var foundSt = await repo.GetByIdAsync(TenantId, st.Id);
            Assert.NotNull(foundSt);

            // 3. GenerateCodeAsync
            var generatedCode = await repo.GenerateCodeAsync(TenantId);
            Assert.NotEmpty(generatedCode);

            // 4. UpdateAsync
            st.Status = MT_GRMS.Domain.Enums.StocktakeStatus.Completed;
            await repo.UpdateAsync(st);
            var updatedSt = await repo.GetByIdAsync(TenantId, st.Id);
            Assert.Equal(MT_GRMS.Domain.Enums.StocktakeStatus.Completed, updatedSt!.Status);

            // 5. Product & BranchStock for detail and scopes
            var prod = new Product
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                ProductCode = "SP-ST-01",
                Name = "Hang Hoa ST",
                BaseUnit = "Chai",
                CreatedAt = DateTime.UtcNow
            };
            var bStock = new BranchStock
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchId = branch.Id,
                ProductId = prod.Id,
                QuantityOnHand = 15,
                BatchCode = "LOT-ST-01",
                CreatedAt = DateTime.UtcNow
            };
            var stLine = new StocktakeDetail
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                StocktakeId = st.Id,
                ProductId = prod.Id,
                BranchStockId = bStock.Id,
                SystemQty = 15,
                ActualQty = 14,
                VarianceQty = -1,
                UnitCost = 10_000m,
                CreatedAt = DateTime.UtcNow
            };
            await context.Products.AddAsync(prod);
            await context.BranchStocks.AddAsync(bStock);
            await context.StocktakeDetails.AddAsync(stLine);
            await context.SaveChangesAsync();

            // 6. GetDetailDtoByIdAsync
            var detailDto = await repo.GetDetailDtoByIdAsync(TenantId, st.Id);
            Assert.NotNull(detailDto);
            Assert.Equal("COMPLETED", detailDto!.Status);

            // 7. GetBranchStocksForScopeAsync
            var scopeStocks = await repo.GetBranchStocksForScopeAsync(TenantId, branch.Id, "ALL", null, null);
            Assert.NotEmpty(scopeStocks);

            // 8. GetBranchStockByIdAsync
            var fetchedBStock = await repo.GetBranchStockByIdAsync(TenantId, bStock.Id);
            Assert.NotNull(fetchedBStock);
        }
    }

    [Fact]
    public async Task StocktakeRepository_ResolvesLiveUserNameByCreatedBy_WhenUserRenames()
    {
        var (context, _) = CreateDbContext();
        using (context)
        {
            var repo = new StocktakeRepository(context);
            var branch = new Branch
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchCode = "BR-LIVE",
                Name = "Chi nhánh Live",
                CreatedAt = DateTime.UtcNow
            };
            var user = new User
            {
                Id = "demo-owner-pro",
                UserName = "owner.pro",
                FullName = "Tên Cũ Chủ Quán",
                Email = "owner@demo.vn",
                NormalizedEmail = "OWNER@DEMO.VN",
                PasswordHash = "hash"
            };
            var tenantUser = new TenantUser
            {
                TenantId = TenantId,
                UserId = user.Id,
                Role = "STORE_OWNER"
            };
            var createdByGuid = TenantContext.ResolveDeterministicGuid(user.Id);
            var stocktake = new Stocktake
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                Code = "KK-LIVE-001",
                BranchId = branch.Id,
                Status = MT_GRMS.Domain.Enums.StocktakeStatus.Completed,
                Scope = "LOT",
                ReasonType = MT_GRMS.Domain.Enums.StocktakeReasonType.Periodic,
                CreatedBy = createdByGuid,
                CreatedByName = "Tên Cũ Đóng Băng",
                CreatedAt = DateTime.UtcNow
            };

            await context.Branches.AddAsync(branch);
            await context.Users.AddAsync(user);
            await context.TenantUsers.AddAsync(tenantUser);
            await repo.AddAsync(stocktake);
            await context.SaveChangesAsync();

            // Đổi tên người dùng trong bảng Users
            user.FullName = "Nguyễn Long Nhật";
            await context.SaveChangesAsync();

            var detail = await repo.GetDetailDtoByIdAsync(TenantId, stocktake.Id);
            Assert.NotNull(detail);
            Assert.Equal("Nguyễn Long Nhật", detail!.CreatedByName);

            var paged = await repo.GetPagedAsync(TenantId, new StocktakeFilterQuery
            {
                Keyword = "Long Nhật",
                PageIndex = 1,
                PageSize = 10
            });
            Assert.Single(paged.Items);
            Assert.Equal("Nguyễn Long Nhật", paged.Items[0].CreatedByName);
        }
    }
}
