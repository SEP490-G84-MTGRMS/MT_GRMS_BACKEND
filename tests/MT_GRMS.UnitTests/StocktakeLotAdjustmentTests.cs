using Moq;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Stocktakes;
using MT_GRMS.Application.Stocktakes.Dtos;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Enums;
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
            Status = StocktakeStatus.Draft,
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

        Assert.Equal(StocktakeStatus.Completed, entity.Status);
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
        entity!.Status = StocktakeStatus.Completed;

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

    [Fact]
    public async Task CreateAsync_CompleteImmediately_WithSplitLot_ShouldCreateNewBranchStockAndEnableHasBatches()
    {
        var branchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var stockId = Guid.NewGuid();
        var origExpiry = new DateTime(2027, 3, 6, 0, 0, 0, DateTimeKind.Unspecified);
        var splitExpiry = new DateTime(2027, 6, 15, 0, 0, 0, DateTimeKind.Unspecified);
        var tenant = new FakeTenantContext { CurrentBranchId = branchId };
        var repo = new Mock<IStocktakeRepository>(MockBehavior.Strict);
        var uow = new Mock<IUnitOfWork>();
        uow.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var product = new Product
        {
            Id = productId,
            TenantId = "tenant-test",
            Name = "Sữa đặc có đường",
            CostPrice = 15000m,
            HasBatches = false,
        };
        var stock = new BranchStock
        {
            Id = stockId,
            TenantId = "tenant-test",
            BranchId = branchId,
            ProductId = productId,
            Product = product,
            BatchCode = "20270306",
            ExpiryDate = origExpiry,
            QuantityOnHand = 60m,
        };

        Stocktake? addedStocktake = null;
        var createdStocks = new List<BranchStock>();

        repo.Setup(r => r.GetBranchStocksForScopeAsync("tenant-test", branchId, "LOT", It.IsAny<List<Guid>?>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync([stock]);
        repo.Setup(r => r.GetBranchStockByLotAsync("tenant-test", branchId, productId, splitExpiry, It.IsAny<CancellationToken>()))
            .ReturnsAsync((BranchStock?)null);
        repo.Setup(r => r.GenerateCodeAsync("tenant-test", It.IsAny<CancellationToken>()))
            .ReturnsAsync("KK-SPLIT-001");
        repo.Setup(r => r.AddAsync(It.IsAny<Stocktake>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stocktake s, CancellationToken _) =>
            {
                addedStocktake = s;
                return s;
            });
        repo.Setup(r => r.AddBranchStocksAsync(It.IsAny<IEnumerable<BranchStock>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<BranchStock>, CancellationToken>((items, _) => createdStocks.AddRange(items))
            .Returns(Task.CompletedTask);
        repo.Setup(r => r.GetDetailDtoByIdAsync("tenant-test", It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid id, CancellationToken _) => EmptyDetail(id, branchId, "KK-SPLIT-001", "COMPLETED"));

        var svc = new StocktakeService(repo.Object, tenant, uow.Object);
        var cmd = new CreateStocktakeCommand(
            BranchId: branchId,
            Scope: "LOT",
            ReasonType: "PERIODIC",
            Note: "Tách lô kiểm kê",
            BranchStockIds: [stockId],
            CategoryId: null,
            Lines:
            [
                new StocktakeLineInputDto(null, productId, stockId, ActualQty: 40m, Note: null, ExpectedSystemQty: 60m),
                new StocktakeLineInputDto(null, productId, null, ActualQty: 20m, Note: "Tách từ lô 20270306", ExpectedSystemQty: 0m, BatchCode: "20270615", ExpiryDate: splitExpiry),
            ],
            CompleteImmediately: true);

        var result = await svc.CreateAsync(cmd, CancellationToken.None);

        Assert.Equal("COMPLETED", result.Status);
        Assert.Equal(40m, stock.QuantityOnHand);
        var created = Assert.Single(createdStocks);
        Assert.Equal("20270615", created.BatchCode);
        Assert.Equal(splitExpiry, created.ExpiryDate);
        Assert.Equal(20m, created.QuantityOnHand);
        Assert.True(product.HasBatches);
        Assert.NotNull(addedStocktake);
        var splitLine = addedStocktake!.Lines.Single(l => l.BatchCode == "20270615");
        Assert.Equal(created.Id, splitLine.BranchStockId);
        Assert.Equal(0m, splitLine.SystemQty);
        Assert.Equal(20m, splitLine.VarianceQty);
    }

    [Fact]
    public async Task CreateAsync_CompleteImmediately_WhenSplitExpiryExistsWithZeroQty_ShouldReuseExistingLot()
    {
        var branchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var stockAId = Guid.NewGuid();
        var zeroLotId = Guid.NewGuid();
        var origExpiry = new DateTime(2027, 3, 6, 0, 0, 0, DateTimeKind.Unspecified);
        var splitExpiry = new DateTime(2027, 6, 15, 0, 0, 0, DateTimeKind.Unspecified);
        var tenant = new FakeTenantContext { CurrentBranchId = branchId };
        var repo = new Mock<IStocktakeRepository>(MockBehavior.Strict);
        var uow = new Mock<IUnitOfWork>();
        uow.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var stockA = new BranchStock
        {
            Id = stockAId,
            TenantId = "tenant-test",
            BranchId = branchId,
            ProductId = productId,
            BatchCode = "20270306",
            ExpiryDate = origExpiry,
            QuantityOnHand = 60m,
        };
        var zeroLot = new BranchStock
        {
            Id = zeroLotId,
            TenantId = "tenant-test",
            BranchId = branchId,
            ProductId = productId,
            BatchCode = "20270615",
            ExpiryDate = splitExpiry,
            QuantityOnHand = 0m,
        };

        repo.Setup(r => r.GetBranchStocksForScopeAsync("tenant-test", branchId, "LOT", It.IsAny<List<Guid>?>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync([stockA]);
        repo.Setup(r => r.GetBranchStockByLotAsync("tenant-test", branchId, productId, splitExpiry, It.IsAny<CancellationToken>()))
            .ReturnsAsync(zeroLot);
        repo.Setup(r => r.GenerateCodeAsync("tenant-test", It.IsAny<CancellationToken>()))
            .ReturnsAsync("KK-REUSE-001");
        repo.Setup(r => r.AddAsync(It.IsAny<Stocktake>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stocktake s, CancellationToken _) => s);
        repo.Setup(r => r.GetDetailDtoByIdAsync("tenant-test", It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid id, CancellationToken _) => EmptyDetail(id, branchId, "KK-REUSE-001", "COMPLETED"));

        var svc = new StocktakeService(repo.Object, tenant, uow.Object);
        var cmd = new CreateStocktakeCommand(
            BranchId: branchId,
            Scope: "LOT",
            ReasonType: "PERIODIC",
            Note: null,
            BranchStockIds: [stockAId],
            CategoryId: null,
            Lines:
            [
                new StocktakeLineInputDto(null, productId, stockAId, ActualQty: 45m, Note: null, ExpectedSystemQty: 60m),
                new StocktakeLineInputDto(null, productId, null, ActualQty: 15m, Note: "Tách sang lô cũ tồn 0", ExpectedSystemQty: 0m, BatchCode: "20270615", ExpiryDate: splitExpiry),
            ],
            CompleteImmediately: true);

        var result = await svc.CreateAsync(cmd, CancellationToken.None);

        Assert.Equal("COMPLETED", result.Status);
        Assert.Equal(45m, stockA.QuantityOnHand);
        Assert.Equal(15m, zeroLot.QuantityOnHand);
        repo.Verify(r => r.AddBranchStocksAsync(It.IsAny<IEnumerable<BranchStock>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateAsync_WithDuplicateSplitExpiryDate_ShouldThrowDuplicateLot()
    {
        var branchId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var stockId = Guid.NewGuid();
        var origExpiry = new DateTime(2027, 3, 6, 0, 0, 0, DateTimeKind.Unspecified);
        var tenant = new FakeTenantContext { CurrentBranchId = branchId };
        var repo = new Mock<IStocktakeRepository>(MockBehavior.Strict);
        var uow = new Mock<IUnitOfWork>(MockBehavior.Strict);

        var stock = new BranchStock
        {
            Id = stockId,
            TenantId = "tenant-test",
            BranchId = branchId,
            ProductId = productId,
            BatchCode = "20270306",
            ExpiryDate = origExpiry,
            QuantityOnHand = 60m,
        };

        repo.Setup(r => r.GetBranchStocksForScopeAsync("tenant-test", branchId, "LOT", It.IsAny<List<Guid>?>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync([stock]);
        repo.Setup(r => r.GetBranchStockByLotAsync("tenant-test", branchId, productId, origExpiry, It.IsAny<CancellationToken>()))
            .ReturnsAsync(stock);

        var svc = new StocktakeService(repo.Object, tenant, uow.Object);
        var cmd = new CreateStocktakeCommand(
            BranchId: branchId,
            Scope: "LOT",
            ReasonType: "PERIODIC",
            Note: null,
            BranchStockIds: [stockId],
            CategoryId: null,
            Lines:
            [
                new StocktakeLineInputDto(null, productId, stockId, ActualQty: 40m, Note: null),
                new StocktakeLineInputDto(null, productId, null, ActualQty: 20m, Note: null, BatchCode: "20270306", ExpiryDate: origExpiry),
            ],
            CompleteImmediately: false);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => svc.CreateAsync(cmd, CancellationToken.None));
        Assert.Equal("DUPLICATE_STOCKTAKE_LOT", ex.ErrorCode);
    }

    [Fact]
    public async Task Complete_WhenMergingTwoPersistedLots_ShouldZeroSourceAndSumTarget()
    {
        var (svc, repo, lotA, lotB, stocktakeId) = BuildServiceWithTwoLots();
        var entity = (await repo.Object.GetByIdAsync("tenant-test", stocktakeId, CancellationToken.None))!;
        var lineA = entity.Lines.First(l => l.BranchStockId == lotA.Id);
        var lineB = entity.Lines.First(l => l.BranchStockId == lotB.Id);

        lineA.ActualQty = 150m;
        lineA.VarianceQty = 50m;
        lineB.ActualQty = 0m;
        lineB.VarianceQty = -50m;
        lineB.Note = "Đã gộp sang lô LOT-A";

        var result = await svc.CompleteAsync(stocktakeId, CancellationToken.None);

        Assert.Equal("COMPLETED", result.Status);
        Assert.Equal(150m, lotA.QuantityOnHand);
        Assert.Equal(0m, lotB.QuantityOnHand);
    }

    [Fact]
    public async Task UpdateAsync_AddSplitLotAndComplete_ShouldCreateNewBranchStock()
    {
        var (svc, repo, lotA, lotB, stocktakeId) = BuildServiceWithTwoLots();
        var entity = (await repo.Object.GetByIdAsync("tenant-test", stocktakeId, CancellationToken.None))!;
        var lineA = entity.Lines.First(l => l.BranchStockId == lotA.Id);
        var lineB = entity.Lines.First(l => l.BranchStockId == lotB.Id);
        var splitExpiry = new DateTime(2027, 8, 20, 0, 0, 0, DateTimeKind.Unspecified);

        var product = new Product
        {
            Id = lotA.ProductId,
            TenantId = "tenant-test",
            Name = "Matcha",
            CostPrice = 50000m,
            HasBatches = true,
        };
        var createdStocks = new List<BranchStock>();

        repo.Setup(r => r.GetBranchStockByLotAsync("tenant-test", entity.BranchId, lotA.ProductId, splitExpiry, It.IsAny<CancellationToken>()))
            .ReturnsAsync((BranchStock?)null);
        repo.Setup(r => r.GetProductByIdAsync("tenant-test", lotA.ProductId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(product);
        repo.Setup(r => r.AddBranchStocksAsync(It.IsAny<IEnumerable<BranchStock>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<BranchStock>, CancellationToken>((items, _) => createdStocks.AddRange(items))
            .Returns(Task.CompletedTask);

        var cmd = new UpdateStocktakeCommand(
            ReasonType: "PERIODIC",
            Note: "Cập nhật tách lô từ bản nháp",
            Lines:
            [
                new StocktakeLineInputDto(lineA.Id, lotA.ProductId, lotA.Id, ActualQty: 70m, Note: null, ExpectedSystemQty: 100m),
                new StocktakeLineInputDto(lineB.Id, lotB.ProductId, lotB.Id, ActualQty: 50m, Note: null, ExpectedSystemQty: 50m),
                new StocktakeLineInputDto(null, lotA.ProductId, null, ActualQty: 30m, Note: "Tách lô mới", ExpectedSystemQty: 0m, BatchCode: "20270820", ExpiryDate: splitExpiry),
            ],
            CompleteImmediately: true);

        var result = await svc.UpdateAsync(stocktakeId, cmd, CancellationToken.None);

        Assert.Equal("COMPLETED", result.Status);
        Assert.Equal(70m, lotA.QuantityOnHand);
        Assert.Equal(50m, lotB.QuantityOnHand);
        var created = Assert.Single(createdStocks);
        Assert.Equal("20270820", created.BatchCode);
        Assert.Equal(30m, created.QuantityOnHand);
    }
}
