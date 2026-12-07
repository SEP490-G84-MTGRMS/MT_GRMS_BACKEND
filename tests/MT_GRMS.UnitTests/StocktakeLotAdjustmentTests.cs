using Moq;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Stocktakes;
using MT_GRMS.Application.Stocktakes.Dtos;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.UnitTests;

/// <summary>
/// Kiểm kê theo lô (2 trạng thái DRAFT / COMPLETED):
/// lưu nháp không đổi tồn; hoàn thành cân bằng đúng BranchStockId.
/// </summary>
public class StocktakeLotAdjustmentTests
{
    private sealed class FakeTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-test";
        public Guid CurrentUserId { get; set; } = Guid.Parse("11111111-1111-1111-1111-111111111111");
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

    private static StocktakeDetailDto EmptyDetail(
        Guid id,
        Guid branchId,
        string code,
        string status) =>
        new(
            id,
            code,
            branchId,
            "BR",
            "Branch",
            "LOT",
            "PERIODIC",
            status,
            "Actor",
            DateTime.UtcNow,
            status == "COMPLETED" ? DateTime.UtcNow : null,
            null,
            Array.Empty<StocktakeLineDto>());

    private static (StocktakeService svc, Mock<IStocktakeRepository> repo, BranchStock lotA, BranchStock lotB, Guid stocktakeId)
        BuildServiceWithTwoLots(string role = "STORE_OWNER")
    {
        var branchId = Guid.NewGuid();
        var tenant = new FakeTenantContext
        {
            CurrentRole = role,
            CurrentBranchId = branchId,
        };
        var repo = new Mock<IStocktakeRepository>(MockBehavior.Strict);
        var uow = new Mock<IUnitOfWork>();
        uow.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var productId = Guid.NewGuid();
        var lotAId = Guid.NewGuid();
        var lotBId = Guid.NewGuid();
        var stocktakeId = Guid.NewGuid();

        var lotA = new BranchStock
        {
            Id = lotAId,
            TenantId = "tenant-test",
            BranchId = branchId,
            ProductId = productId,
            BatchCode = "LOT-A",
            QuantityOnHand = 100m,
        };
        var lotB = new BranchStock
        {
            Id = lotBId,
            TenantId = "tenant-test",
            BranchId = branchId,
            ProductId = productId,
            BatchCode = "LOT-B",
            QuantityOnHand = 50m,
        };

        var stocktake = new Stocktake
        {
            Id = stocktakeId,
            TenantId = "tenant-test",
            Code = "KK-TEST-001",
            BranchId = branchId,
            Status = "DRAFT",
            Lines = new List<StocktakeDetail>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    TenantId = "tenant-test",
                    StocktakeId = stocktakeId,
                    ProductId = productId,
                    BranchStockId = lotAId,
                    BatchCode = "LOT-A",
                    SystemQty = 100m,
                    ActualQty = 90m,
                    VarianceQty = -10m,
                },
                new()
                {
                    Id = Guid.NewGuid(),
                    TenantId = "tenant-test",
                    StocktakeId = stocktakeId,
                    ProductId = productId,
                    BranchStockId = lotBId,
                    BatchCode = "LOT-B",
                    SystemQty = 50m,
                    ActualQty = 50m,
                    VarianceQty = 0m,
                },
            },
        };

        repo.Setup(r => r.GetByIdAsync("tenant-test", stocktakeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(stocktake);
        repo.Setup(r => r.GetBranchStockByIdAsync("tenant-test", lotAId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(lotA);
        repo.Setup(r => r.GetBranchStockByIdAsync("tenant-test", lotBId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(lotB);
        repo.Setup(r => r.UpdateAsync(It.IsAny<Stocktake>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        repo.Setup(r => r.GetDetailDtoByIdAsync("tenant-test", stocktakeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(EmptyDetail(stocktakeId, branchId, "KK-TEST-001", "COMPLETED"));

        var svc = new StocktakeService(repo.Object, tenant, uow.Object);
        return (svc, repo, lotA, lotB, stocktakeId);
    }

    [Fact]
    public async Task Complete_ShouldAdjustOnlyMatchingBranchStock_NotOtherLot()
    {
        var (svc, _, lotA, lotB, stocktakeId) = BuildServiceWithTwoLots();

        var result = await svc.CompleteAsync(stocktakeId, CancellationToken.None);

        Assert.Equal("COMPLETED", result.Status);
        Assert.Equal(90m, lotA.QuantityOnHand);
        Assert.Equal(50m, lotB.QuantityOnHand);
    }

    [Fact]
    public async Task Complete_ByAssignedEmployee_ShouldBalanceStock()
    {
        var (svc, _, lotA, lotB, stocktakeId) = BuildServiceWithTwoLots("EMPLOYEE");

        var result = await svc.CompleteAsync(stocktakeId, CancellationToken.None);

        Assert.Equal("COMPLETED", result.Status);
        Assert.Equal(90m, lotA.QuantityOnHand);
        Assert.Equal(50m, lotB.QuantityOnHand);
    }

    [Fact]
    public async Task Complete_WithSurplus_ShouldIncreaseStockDirectly()
    {
        var (svc, repo, lotA, _, stocktakeId) = BuildServiceWithTwoLots();
        var entity = await repo.Object.GetByIdAsync("tenant-test", stocktakeId, CancellationToken.None);
        entity!.Lines.First().ActualQty = 110m;
        entity.Lines.First().VarianceQty = 10m;

        await svc.CompleteAsync(stocktakeId, CancellationToken.None);

        Assert.Equal("COMPLETED", entity.Status);
        Assert.Equal(110m, lotA.QuantityOnHand);
    }

    [Fact]
    public async Task Complete_WhenStockChangedSinceSnapshot_ShouldThrowStaleSnapshot()
    {
        var (svc, _, lotA, _, stocktakeId) = BuildServiceWithTwoLots();
        lotA.QuantityOnHand = 98m; // Changed concurrently after snapshot 100

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            svc.CompleteAsync(stocktakeId, CancellationToken.None));

        Assert.Equal("STOCKTAKE_STALE_SNAPSHOT", ex.ErrorCode);
        Assert.Equal(98m, lotA.QuantityOnHand);
    }

    [Fact]
    public async Task CreateDraft_ShouldNotChangeBranchStockOnHand()
    {
        var branchId = Guid.NewGuid();
        var tenant = new FakeTenantContext { CurrentRole = "STAFF", CurrentBranchId = branchId };
        var repo = new Mock<IStocktakeRepository>(MockBehavior.Strict);
        var uow = new Mock<IUnitOfWork>();
        uow.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var stock = new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-test",
            BranchId = branchId,
            ProductId = Guid.NewGuid(),
            BatchCode = "LOT-DRAFT",
            QuantityOnHand = 40m,
        };

        repo.Setup(r => r.GetBranchStocksForScopeAsync("tenant-test", branchId, "LOT", It.IsAny<List<Guid>?>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync([stock]);
        repo.Setup(r => r.GenerateCodeAsync("tenant-test", It.IsAny<CancellationToken>()))
            .ReturnsAsync("KK-DRAFT-001");
        repo.Setup(r => r.AddAsync(It.IsAny<Stocktake>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stocktake s, CancellationToken _) => s);
        repo.Setup(r => r.GetDetailDtoByIdAsync("tenant-test", It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid id, CancellationToken _) => EmptyDetail(id, branchId, "KK-DRAFT-001", "DRAFT"));

        var svc = new StocktakeService(repo.Object, tenant, uow.Object);
        var result = await svc.CreateAsync(new CreateStocktakeCommand(
            BranchId: branchId,
            Scope: "LOT",
            ReasonType: "PERIODIC",
            Note: "Lưu tạm",
            BranchStockIds: [stock.Id],
            CategoryId: null,
            Lines: [new StocktakeLineInputDto(null, stock.ProductId, stock.Id, 32m, "Lệch 8")],
            CompleteImmediately: false));

        Assert.Equal("DRAFT", result.Status);
        Assert.Equal(40m, stock.QuantityOnHand);
    }

    [Fact]
    public async Task GetPagedAsync_CallsRepository_ReturnsPagedResult()
    {
        var (svc, repo, _, _, _) = BuildServiceWithTwoLots();
        var query = new StocktakeFilterQuery { PageIndex = 1, PageSize = 10, Status = "ALL" };
        var expected = new PagedResult<StocktakeListItemDto>
        {
            Items = new List<StocktakeListItemDto>(),
            Page = 1,
            PageSize = 10,
            TotalItems = 0
        };
        repo.Setup(r => r.GetPagedAsync("tenant-test", query, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var result = await svc.GetPagedAsync(query, CancellationToken.None);
        Assert.NotNull(result);
        Assert.Equal(0, result.TotalItems);
    }

    [Fact]
    public async Task GetByIdAsync_ExistsAndNotFound()
    {
        var (svc, repo, _, _, stocktakeId) = BuildServiceWithTwoLots();

        var result = await svc.GetByIdAsync(stocktakeId, CancellationToken.None);
        Assert.NotNull(result);
        Assert.Equal(stocktakeId, result.Id);

        var nonExistentId = Guid.NewGuid();
        repo.Setup(r => r.GetDetailDtoByIdAsync("tenant-test", nonExistentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((StocktakeDetailDto?)null);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            svc.GetByIdAsync(nonExistentId, CancellationToken.None));
    }

    [Fact]
    public async Task CreateAsync_EmployeeAssignedDifferentBranch_ThrowsUnauthorized()
    {
        var tenant = new FakeTenantContext
        {
            CurrentRole = "STAFF",
            CurrentBranchId = Guid.NewGuid()
        };
        var repo = new Mock<IStocktakeRepository>();
        var svc = new StocktakeService(repo.Object, tenant, new Mock<IUnitOfWork>().Object);

        var cmd = new CreateStocktakeCommand(
            BranchId: Guid.NewGuid(),
            Scope: "ALL",
            ReasonType: "PERIODIC",
            Note: "Test",
            BranchStockIds: null,
            CategoryId: null,
            Lines: null);

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            svc.CreateAsync(cmd, CancellationToken.None));
        Assert.Contains("Nhân viên chỉ được lập phiếu kiểm kê", ex.Message);
    }

    [Fact]
    public async Task UpdateAndComplete_NotDraft_ThrowsBusinessException()
    {
        var (svc, repo, _, _, stocktakeId) = BuildServiceWithTwoLots();
        var entity = await repo.Object.GetByIdAsync("tenant-test", stocktakeId, CancellationToken.None);
        entity!.Status = "COMPLETED";

        var nonExistentId = Guid.NewGuid();
        repo.Setup(r => r.GetByIdAsync("tenant-test", nonExistentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stocktake?)null);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            svc.UpdateAsync(nonExistentId, new UpdateStocktakeCommand(null, null, new List<StocktakeLineInputDto>())));

        var exUpdate = await Assert.ThrowsAsync<BusinessException>(() =>
            svc.UpdateAsync(stocktakeId, new UpdateStocktakeCommand(null, null, new List<StocktakeLineInputDto>())));
        Assert.Contains("Chỉ được sửa phiếu kiểm kê ở trạng thái DRAFT", exUpdate.Message);

        var exComplete = await Assert.ThrowsAsync<BusinessException>(() =>
            svc.CompleteAsync(stocktakeId, CancellationToken.None));
        Assert.Contains("Chỉ có thể hoàn thành phiếu kiểm kê từ trạng thái DRAFT", exComplete.Message);
    }

    [Fact]
    public async Task CreateAsync_CompleteImmediately_WhenPosSoldDuringCount_ShouldThrowStaleSnapshot()
    {
        // Kịch bản thực tế: tồn ban đầu 6, đếm thấy 4, trong lúc đó POS bán 5 (DB còn 1)
        var branchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var stockId = Guid.NewGuid();
        var tenant = new FakeTenantContext { CurrentBranchId = branchId };
        var repo = new Mock<IStocktakeRepository>(MockBehavior.Strict);
        var uow = new Mock<IUnitOfWork>(MockBehavior.Strict);

        var stock = new BranchStock
        {
            Id = stockId,
            TenantId = "tenant-test",
            BranchId = branchId,
            ProductId = productId,
            BatchCode = "20261228",
            QuantityOnHand = 1m, // POS vừa bán 5 cái từ 6 -> 1
        };

        repo.Setup(r => r.GetBranchStocksForScopeAsync("tenant-test", branchId, "LOT", It.IsAny<List<Guid>?>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync([stock]);

        var svc = new StocktakeService(repo.Object, tenant, uow.Object);
        var cmd = new CreateStocktakeCommand(
            BranchId: branchId,
            Scope: "LOT",
            ReasonType: "PERIODIC",
            Note: null,
            BranchStockIds: [stockId],
            CategoryId: null,
            Lines: [new StocktakeLineInputDto(null, productId, stockId, ActualQty: 4m, Note: null, ExpectedSystemQty: 6m)],
            CompleteImmediately: true);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => svc.CreateAsync(cmd, CancellationToken.None));
        Assert.Equal("STOCKTAKE_STALE_SNAPSHOT", ex.ErrorCode);
        Assert.Contains("6", ex.Message);
        Assert.Contains("1", ex.Message);
        Assert.Equal(1m, stock.QuantityOnHand); // Không bị ghi đè thành 4
    }

    [Fact]
    public async Task CreateAsync_WhenPosSoldOutToZero_ShouldThrowStaleSnapshot()
    {
        var branchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var stockId = Guid.NewGuid();
        var tenant = new FakeTenantContext { CurrentBranchId = branchId };
        var repo = new Mock<IStocktakeRepository>(MockBehavior.Strict);
        var uow = new Mock<IUnitOfWork>(MockBehavior.Strict);

        var stock = new BranchStock
        {
            Id = stockId,
            TenantId = "tenant-test",
            BranchId = branchId,
            ProductId = productId,
            BatchCode = "20261228",
            QuantityOnHand = 0m, // POS bán hết 6 -> 0
        };

        repo.Setup(r => r.GetBranchStocksForScopeAsync("tenant-test", branchId, "LOT", It.IsAny<List<Guid>?>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync([stock]);

        var svc = new StocktakeService(repo.Object, tenant, uow.Object);
        var cmd = new CreateStocktakeCommand(
            BranchId: branchId,
            Scope: "LOT",
            ReasonType: "PERIODIC",
            Note: null,
            BranchStockIds: [stockId],
            CategoryId: null,
            Lines: [new StocktakeLineInputDto(null, productId, stockId, ActualQty: 4m, Note: null, ExpectedSystemQty: 6m)],
            CompleteImmediately: true);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => svc.CreateAsync(cmd, CancellationToken.None));
        Assert.Equal("STOCKTAKE_STALE_SNAPSHOT", ex.ErrorCode);
        Assert.Equal(0m, stock.QuantityOnHand);
    }

    [Fact]
    public async Task UpdateAsync_AfterUserRefreshesSystemQty_MatchingCurrentDb_ShouldSyncAndComplete()
    {
        var (svc, repo, lotA, lotB, stocktakeId) = BuildServiceWithTwoLots();
        var entity = (await repo.Object.GetByIdAsync("tenant-test", stocktakeId, CancellationToken.None))!;
        var lineA = entity.Lines.First(l => l.BranchStockId == lotA.Id);
        var lineB = entity.Lines.First(l => l.BranchStockId == lotB.Id);

        // POS bán 5 cái từ 100 -> 95; người dùng đã bấm "Cập nhật tồn mới nhất" (ExpectedSystemQty = 95) và nhập thực tế 93
        lotA.QuantityOnHand = 95m;

        var cmd = new UpdateStocktakeCommand(
            ReasonType: "PERIODIC",
            Note: "Đã cập nhật tồn mới nhất",
            Lines:
            [
                new StocktakeLineInputDto(lineA.Id, lineA.ProductId, lotA.Id, ActualQty: 93m, Note: null, ExpectedSystemQty: 95m),
                new StocktakeLineInputDto(lineB.Id, lineB.ProductId, lotB.Id, ActualQty: 50m, Note: null, ExpectedSystemQty: 50m),
            ],
            CompleteImmediately: true);

        var result = await svc.UpdateAsync(stocktakeId, cmd, CancellationToken.None);

        Assert.Equal("COMPLETED", result.Status);
        Assert.Equal(95m, lineA.SystemQty);
        Assert.Equal(-2m, lineA.VarianceQty);
        Assert.Equal(93m, lotA.QuantityOnHand);
        Assert.Equal(50m, lotB.QuantityOnHand);
    }

    [Fact]
    public async Task Complete_WhenSecondLotStale_ShouldNotMutateFirstLot()
    {
        var (svc, _, lotA, lotB, stocktakeId) = BuildServiceWithTwoLots();
        lotB.QuantityOnHand = 48m; // Chỉ lô thứ 2 bị thay đổi

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            svc.CompleteAsync(stocktakeId, CancellationToken.None));

        Assert.Equal("STOCKTAKE_STALE_SNAPSHOT", ex.ErrorCode);
        Assert.Equal(100m, lotA.QuantityOnHand); // Lô 1 giữ nguyên, không bị cập nhật dở dang
        Assert.Equal(48m, lotB.QuantityOnHand);
    }
}
