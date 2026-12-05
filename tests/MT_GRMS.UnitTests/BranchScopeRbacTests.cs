using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using MT_GRMS.Application.Batches;
using MT_GRMS.Application.Batches.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.GoodsReceipts;
using MT_GRMS.Application.GoodsReceipts.Dtos;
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
    public async Task BatchService_EmployeeScopedToOwnBranch_BlocksForeignBranch()
    {
        var repo = new Mock<IBatchRepository>();
        BatchFilterQuery? captured = null;
        repo.Setup(r => r.GetPagedBatchesAsync("tenant-01", It.IsAny<BatchFilterQuery>(), It.IsAny<CancellationToken>()))
            .Callback<string, BatchFilterQuery, CancellationToken>((_, q, _) => captured = q)
            .ReturnsAsync(new BatchPagedResultDto(
                Array.Empty<BatchListItemDto>(), 0, 1, 20, new BatchKpiSummaryDto(0, 0, 0, 0, 0, 0m)));

        var uow = new Mock<IUnitOfWork>();
        var ctx = new StubTenantContext { CurrentRole = "STAFF", CurrentBranchId = BranchA };
        var svc = new BatchService(repo.Object, ctx, uow.Object);

        await svc.GetPagedBatchesAsync(new BatchFilterQuery { BranchId = null });
        Assert.NotNull(captured);
        Assert.Equal(BranchA, captured!.BranchId);

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            svc.GetPagedBatchesAsync(new BatchFilterQuery { BranchId = BranchB }));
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

    [Fact]
    public async Task GoodsReceipt_EmployeeScopedToOwnBranch()
    {
        var grnRepo = new Mock<IGoodsReceiptRepository>();
        GoodsReceiptFilterQuery? capturedGrn = null;
        grnRepo.Setup(r => r.GetPagedAsync("tenant-01", It.IsAny<GoodsReceiptFilterQuery>(), It.IsAny<CancellationToken>()))
            .Callback<string, GoodsReceiptFilterQuery, CancellationToken>((_, q, _) => capturedGrn = q)
            .ReturnsAsync(new PagedResult<GoodsReceiptDto>());

        var ctx = new StubTenantContext { CurrentRole = "CASHIER", CurrentBranchId = BranchA };
        var grnSvc = new GoodsReceiptService(grnRepo.Object, ctx);
        await grnSvc.GetGoodsReceiptsAsync(new GoodsReceiptFilterQuery { BranchId = null });
        Assert.Equal(BranchA, capturedGrn!.BranchId);
        await Assert.ThrowsAsync<BusinessException>(() =>
            grnSvc.GetGoodsReceiptsAsync(new GoodsReceiptFilterQuery { BranchId = BranchB }));
    }
}
