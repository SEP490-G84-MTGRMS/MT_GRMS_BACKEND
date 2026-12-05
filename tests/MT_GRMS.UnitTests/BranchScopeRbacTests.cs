using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Inventory;
using MT_GRMS.Application.Inventory.Dtos;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Exceptions;
using Xunit;

namespace MT_GRMS.UnitTests;

public class BranchScopeRbacTests
{
    private static readonly Guid BranchA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid BranchB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private sealed class StubTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-01";
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public Guid? CurrentBranchId { get; set; }
        public string CurrentRole { get; set; } = "STORE_OWNER";

        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }

        public void SetRole(string? role) => CurrentRole = role ?? string.Empty;
    }

    [Fact]
    public void BranchScopeGuard_StoreOwner_CanViewAllOrSpecificBranch()
    {
        var ctx = new StubTenantContext { CurrentRole = "STORE_OWNER", CurrentBranchId = null };
        Assert.Null(BranchScopeGuard.ResolveEffectiveBranchId(ctx, null));
        Assert.Equal(BranchA, BranchScopeGuard.ResolveEffectiveBranchId(ctx, BranchA));
        Assert.Equal(BranchB, BranchScopeGuard.ResolveEffectiveBranchId(ctx, BranchB));
    }

    [Fact]
    public void BranchScopeGuard_Employee_ForcesOwnBranchAndBlocksOtherBranch()
    {
        var ctx = new StubTenantContext { CurrentRole = "EMPLOYEE", CurrentBranchId = BranchA };
        Assert.Equal(BranchA, BranchScopeGuard.ResolveEffectiveBranchId(ctx, null));
        Assert.Equal(BranchA, BranchScopeGuard.ResolveEffectiveBranchId(ctx, BranchA));

        var ex = Assert.Throws<BusinessException>(() =>
            BranchScopeGuard.ResolveEffectiveBranchId(ctx, BranchB));
        Assert.Equal("FORBIDDEN", ex.ErrorCode);
    }

    [Fact]
    public async Task InventoryService_EmployeeScopedToOwnBranch_BlocksForeignBranch()
    {
        var repo = new Mock<IInventoryRepository>();
        InventoryFilterQuery? captured = null;
        repo.Setup(r => r.GetPagedStockSummaryAsync("tenant-01", It.IsAny<InventoryFilterQuery>(), It.IsAny<CancellationToken>()))
            .Callback<string, InventoryFilterQuery, CancellationToken>((_, q, _) => captured = q)
            .ReturnsAsync(new InventoryPagedResultDto(
                Array.Empty<InventoryStockItemDto>(), 0, 1, 10, new InventoryKpiSummaryDto(0, 0m, 0, 0, 0, 0m)));

        var ctx = new StubTenantContext { CurrentRole = "EMPLOYEE", CurrentBranchId = BranchA };
        var svc = new InventoryService(repo.Object, ctx);

        await svc.GetPagedStockSummaryAsync(new InventoryFilterQuery { BranchId = null });
        Assert.NotNull(captured);
        Assert.Equal(BranchA, captured!.BranchId);

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            svc.GetPagedStockSummaryAsync(new InventoryFilterQuery { BranchId = BranchB }));
        Assert.Equal("FORBIDDEN", ex.ErrorCode);
    }
}
