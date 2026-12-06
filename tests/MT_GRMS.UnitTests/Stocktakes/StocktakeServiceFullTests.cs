using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Stocktakes;
using MT_GRMS.Application.Stocktakes.Dtos;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Exceptions;
using Xunit;

namespace MT_GRMS.UnitTests.Stocktakes;

public class StocktakeServiceFullTests
{
    private readonly Mock<IStocktakeRepository> _mockRepo;
    private readonly Mock<ITenantContext> _mockTenant;
    private readonly Mock<IUnitOfWork> _mockUow;
    private readonly StocktakeService _service;
    private const string TenantId = "tenant-stocktake-01";

    public StocktakeServiceFullTests()
    {
        _mockRepo = new Mock<IStocktakeRepository>();
        _mockTenant = new Mock<ITenantContext>();
        _mockTenant.SetupGet(t => t.CurrentTenantId).Returns(TenantId);
        _mockTenant.SetupGet(t => t.CurrentRole).Returns(SystemRoles.StoreOwner);
        _mockUow = new Mock<IUnitOfWork>();

        _service = new StocktakeService(
            _mockRepo.Object,
            _mockTenant.Object,
            _mockUow.Object);
    }

    private static StocktakeDetailDto CreateDetailDto(Guid id, Guid branchId, string status = "DRAFT", string code = "KK-001")
    {
        return new StocktakeDetailDto(
            Id: id,
            Code: code,
            BranchId: branchId,
            BranchCode: "BR-01",
            BranchName: "Main Branch",
            Scope: "ALL",
            ReasonType: "PERIODIC",
            Status: status,
            CreatedByName: "Tester",
            StartedAt: DateTime.UtcNow,
            CompletedAt: status == "COMPLETED" ? DateTime.UtcNow : null,
            Note: null,
            Lines: new List<StocktakeLineDto>()
        );
    }

    [Fact]
    public async Task GetPagedAsync_ShouldCallRepository()
    {
        var query = new StocktakeFilterQuery();
        var paged = new PagedResult<StocktakeListItemDto>
        {
            Items = new List<StocktakeListItemDto>(),
            Page = 1,
            PageSize = 20,
            TotalItems = 0
        };
        _mockRepo.Setup(r => r.GetPagedAsync(TenantId, query, It.IsAny<CancellationToken>()))
            .ReturnsAsync(paged);

        var result = await _service.GetPagedAsync(query);
        Assert.NotNull(result);
        _mockRepo.Verify(r => r.GetPagedAsync(TenantId, query, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetByIdAsync_WhenFound_ShouldReturnDetail()
    {
        var id = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var detail = CreateDetailDto(id, branchId, "DRAFT", "KK-001");
        _mockRepo.Setup(r => r.GetDetailDtoByIdAsync(TenantId, id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(detail);

        var result = await _service.GetByIdAsync(id);
        Assert.NotNull(result);
        Assert.Equal("KK-001", result.Code);
    }

    [Fact]
    public async Task GetByIdAsync_WhenNotFound_ShouldThrowNotFoundException()
    {
        var id = Guid.NewGuid();
        _mockRepo.Setup(r => r.GetDetailDtoByIdAsync(TenantId, id, It.IsAny<CancellationToken>()))
            .ReturnsAsync((StocktakeDetailDto?)null);

        await Assert.ThrowsAsync<NotFoundException>(() => _service.GetByIdAsync(id));
    }

    [Fact]
    public async Task CreateAsync_EmptyBranchId_ShouldThrowBusinessException()
    {
        var command = new CreateStocktakeCommand(
            BranchId: Guid.Empty,
            Scope: "ALL",
            ReasonType: "PERIODIC",
            Note: null,
            BranchStockIds: null,
            CategoryId: null,
            Lines: null
        );

        await Assert.ThrowsAsync<BusinessException>(() => _service.CreateAsync(command));
    }

    [Fact]
    public async Task CreateAsync_NoStocksFound_ShouldThrowBusinessException()
    {
        var branchId = Guid.NewGuid();
        var command = new CreateStocktakeCommand(
            BranchId: branchId,
            Scope: "ALL",
            ReasonType: "PERIODIC",
            Note: null,
            BranchStockIds: null,
            CategoryId: null,
            Lines: new List<StocktakeLineInputDto>()
        );
        _mockRepo.Setup(r => r.GetBranchStocksForScopeAsync(TenantId, branchId, "ALL", null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock>());

        await Assert.ThrowsAsync<BusinessException>(() => _service.CreateAsync(command));
    }

    [Fact]
    public async Task CreateAsync_CompleteImmediately_ShouldCreateCompletedAndBalanceStock()
    {
        var branchId = Guid.NewGuid();
        var stockId = Guid.NewGuid();
        var productId = Guid.NewGuid();

        var stock = new BranchStock
        {
            Id = stockId,
            TenantId = TenantId,
            BranchId = branchId,
            ProductId = productId,
            QuantityOnHand = 100,
            BatchCode = "LOT-01"
        };

        Stocktake? savedEntity = null;
        _mockRepo.Setup(r => r.GetBranchStocksForScopeAsync(TenantId, branchId, "ALL", null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });
        _mockRepo.Setup(r => r.GenerateCodeAsync(TenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("KK-20261206-001");
        _mockRepo.Setup(r => r.AddAsync(It.IsAny<Stocktake>(), It.IsAny<CancellationToken>()))
            .Callback<Stocktake, CancellationToken>((s, _) => savedEntity = s)
            .ReturnsAsync((Stocktake s, CancellationToken _) => s);
        _mockUow.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var detail = CreateDetailDto(Guid.NewGuid(), branchId, "COMPLETED", "KK-20261206-001");
        _mockRepo.Setup(r => r.GetDetailDtoByIdAsync(TenantId, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(detail);

        var command = new CreateStocktakeCommand(
            BranchId: branchId,
            Scope: "ALL",
            ReasonType: "PERIODIC",
            Note: "Kiểm kê định kỳ",
            BranchStockIds: null,
            CategoryId: null,
            Lines: new List<StocktakeLineInputDto>
            {
                new(Id: null, ProductId: productId, BranchStockId: stockId, ActualQty: 92, Note: "Thiếu 8")
            },
            CompleteImmediately: true,
            CreatedByName: "Store Owner"
        );

        var result = await _service.CreateAsync(command);

        Assert.NotNull(result);
        Assert.Equal("COMPLETED", savedEntity!.Status);
        Assert.NotNull(savedEntity.CompletedAt);
        Assert.Equal(-8m, savedEntity.Lines.First().VarianceQty);
        Assert.Equal(92m, stock.QuantityOnHand);
    }

    [Fact]
    public async Task CreateAsync_NegativeQty_ShouldThrowBusinessException()
    {
        var branchId = Guid.NewGuid();
        var stockId = Guid.NewGuid();
        var productId = Guid.NewGuid();

        var stock = new BranchStock
        {
            Id = stockId,
            TenantId = TenantId,
            BranchId = branchId,
            ProductId = productId,
            QuantityOnHand = 50
        };

        _mockRepo.Setup(r => r.GetBranchStocksForScopeAsync(TenantId, branchId, "ALL", null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });

        var command = new CreateStocktakeCommand(
            BranchId: branchId,
            Scope: "ALL",
            ReasonType: "PERIODIC",
            Note: null,
            BranchStockIds: null,
            CategoryId: null,
            Lines: new List<StocktakeLineInputDto>
            {
                new(Id: null, ProductId: productId, BranchStockId: stockId, ActualQty: -10, Note: null)
            }
        );

        await Assert.ThrowsAsync<BusinessException>(() => _service.CreateAsync(command));
    }

    [Fact]
    public async Task UpdateAsync_DraftWithCompleteImmediately_ShouldUpdateLinesAndBalanceStock()
    {
        var id = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var stockId = Guid.NewGuid();
        var lineId = Guid.NewGuid();

        var stock = new BranchStock
        {
            Id = stockId,
            TenantId = TenantId,
            BranchId = branchId,
            QuantityOnHand = 50
        };

        var stocktake = new Stocktake
        {
            Id = id,
            TenantId = TenantId,
            BranchId = branchId,
            Status = "DRAFT",
            Lines = new List<StocktakeDetail>
            {
                new()
                {
                    Id = lineId,
                    BranchStockId = stockId,
                    SystemQty = 50,
                    ActualQty = 40,
                    VarianceQty = -10
                }
            }
        };

        _mockRepo.Setup(r => r.GetByIdAsync(TenantId, id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(stocktake);
        _mockRepo.Setup(r => r.GetBranchStockByIdAsync(TenantId, stockId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(stock);
        _mockRepo.Setup(r => r.UpdateAsync(stocktake, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _mockUow.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var detail = CreateDetailDto(id, branchId, "COMPLETED", "KK-002");
        _mockRepo.Setup(r => r.GetDetailDtoByIdAsync(TenantId, id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(detail);

        var updateCmd = new UpdateStocktakeCommand(
            ReasonType: "ANOMALY",
            Note: "Hoàn thành kiểm kê",
            Lines: new List<StocktakeLineInputDto>
            {
                new(Id: lineId, ProductId: Guid.NewGuid(), BranchStockId: stockId, ActualQty: 47, Note: "Thiếu 3")
            },
            CompleteImmediately: true
        );

        var result = await _service.UpdateAsync(id, updateCmd);

        Assert.Equal("COMPLETED", stocktake.Status);
        Assert.NotNull(stocktake.CompletedAt);
        Assert.Equal(47m, stocktake.Lines.First().ActualQty);
        Assert.Equal(-3m, stocktake.Lines.First().VarianceQty);
        Assert.Equal(47m, stock.QuantityOnHand);
        Assert.Equal("COMPLETED", result.Status);
    }

    [Fact]
    public async Task CompleteAsync_WhenNotFound_ShouldThrowNotFoundException()
    {
        var id = Guid.NewGuid();
        _mockRepo.Setup(r => r.GetByIdAsync(TenantId, id, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stocktake?)null);

        await Assert.ThrowsAsync<NotFoundException>(() => _service.CompleteAsync(id));
    }

    [Fact]
    public async Task CompleteAsync_InvalidStatus_ShouldThrowBusinessException()
    {
        var id = Guid.NewGuid();
        var stocktake = new Stocktake
        {
            Id = id,
            TenantId = TenantId,
            BranchId = Guid.NewGuid(),
            Status = "COMPLETED"
        };
        _mockRepo.Setup(r => r.GetByIdAsync(TenantId, id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(stocktake);

        await Assert.ThrowsAsync<BusinessException>(() => _service.CompleteAsync(id));
    }

    [Fact]
    public async Task CompleteAsync_HappyPath_ShouldTransitionToCompletedAndUpdateStock()
    {
        var id = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var stockId = Guid.NewGuid();

        var stock = new BranchStock
        {
            Id = stockId,
            TenantId = TenantId,
            BranchId = branchId,
            QuantityOnHand = 100
        };

        var stocktake = new Stocktake
        {
            Id = id,
            TenantId = TenantId,
            BranchId = branchId,
            Status = "DRAFT",
            Lines = new List<StocktakeDetail>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    BranchStockId = stockId,
                    SystemQty = 100,
                    ActualQty = 85,
                    VarianceQty = -15
                }
            }
        };

        _mockRepo.Setup(r => r.GetByIdAsync(TenantId, id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(stocktake);
        _mockRepo.Setup(r => r.GetBranchStockByIdAsync(TenantId, stockId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(stock);
        _mockRepo.Setup(r => r.UpdateAsync(stocktake, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _mockUow.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var detail = CreateDetailDto(id, branchId, "COMPLETED", "KK-003");
        _mockRepo.Setup(r => r.GetDetailDtoByIdAsync(TenantId, id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(detail);

        var result = await _service.CompleteAsync(id);

        Assert.Equal("COMPLETED", stocktake.Status);
        Assert.NotNull(stocktake.CompletedAt);
        Assert.Equal(85m, stock.QuantityOnHand);
        Assert.Equal("COMPLETED", result.Status);
    }
}
