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
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Enums;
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
        _mockRepo.Setup(r => r.GetBranchStocksForScopeAsync(TenantId, branchId, "LOT", null, null, It.IsAny<CancellationToken>()))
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
        _mockRepo.Setup(r => r.GetBranchStocksForScopeAsync(TenantId, branchId, "LOT", null, null, It.IsAny<CancellationToken>()))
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
        Assert.Equal(StocktakeStatus.Completed, savedEntity!.Status);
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

        _mockRepo.Setup(r => r.GetBranchStocksForScopeAsync(TenantId, branchId, "LOT", null, null, It.IsAny<CancellationToken>()))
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
            Status = StocktakeStatus.Draft,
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
            ReasonType: "INTERNAL_USE",
            Note: "Hoàn thành kiểm kê",
            Lines: new List<StocktakeLineInputDto>
            {
                new(Id: lineId, ProductId: Guid.NewGuid(), BranchStockId: stockId, ActualQty: 47, Note: "Thiếu 3")
            },
            CompleteImmediately: true
        );

        var result = await _service.UpdateAsync(id, updateCmd);

        Assert.Equal(StocktakeStatus.Completed, stocktake.Status);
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
            Status = StocktakeStatus.Completed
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
            Status = StocktakeStatus.Draft,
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

        Assert.Equal(StocktakeStatus.Completed, stocktake.Status);
        Assert.NotNull(stocktake.CompletedAt);
        Assert.Equal(85m, stock.QuantityOnHand);
        Assert.Equal("COMPLETED", result.Status);
    }

    [Fact]
    public async Task CustomerReturnDraft_BlocksEmployeeComplete_PreservesVarianceOnNoteEdit_AndAllowsOwnerConfirmWithoutRestocking()
    {
        var id = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var stockId = Guid.NewGuid();
        var lineId = Guid.NewGuid();
        var productId = Guid.NewGuid();

        var stock = new BranchStock
        {
            Id = stockId,
            TenantId = TenantId,
            BranchId = branchId,
            ProductId = productId,
            QuantityOnHand = 10m
        };

        var stocktake = new Stocktake
        {
            Id = id,
            TenantId = TenantId,
            BranchId = branchId,
            ReasonType = StocktakeReasonType.CustomerReturn,
            Status = StocktakeStatus.Draft,
            Lines = new List<StocktakeDetail>
            {
                new()
                {
                    Id = lineId,
                    ProductId = productId,
                    BranchStockId = stockId,
                    SystemQty = 10m,
                    ActualQty = 10m,
                    VarianceQty = -2m,
                    Note = "Hàng lỗi ban đầu"
                }
            }
        };

        _mockRepo.Setup(r => r.GetByIdAsync(TenantId, id, It.IsAny<CancellationToken>())).ReturnsAsync(stocktake);
        _mockRepo.Setup(r => r.GetBranchStockByIdAsync(TenantId, stockId, It.IsAny<CancellationToken>())).ReturnsAsync(stock);
        _mockRepo.Setup(r => r.UpdateAsync(stocktake, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        _mockUow.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        _mockRepo.Setup(r => r.GetDetailDtoByIdAsync(TenantId, id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => CreateDetailDto(id, branchId, stocktake.Status.ToApiString(), "KK-RET"));

        // 1. Nhân viên chỉ được sửa ghi chú (không reset VarianceQty về 0) và bị chặn hoàn thành (403)
        var staffTenant = new Mock<ITenantContext>();
        staffTenant.Setup(t => t.CurrentTenantId).Returns(TenantId);
        staffTenant.Setup(t => t.CurrentRole).Returns("EMPLOYEE");
        staffTenant.Setup(t => t.CurrentBranchId).Returns(branchId);
        var staffService = new StocktakeService(_mockRepo.Object, staffTenant.Object, _mockUow.Object);

        await staffService.UpdateAsync(id, new UpdateStocktakeCommand(
            ReasonType: "CUSTOMER_RETURN",
            Note: "NV bổ sung ghi chú",
            Lines: new List<StocktakeLineInputDto>
            {
                new(Id: lineId, ProductId: productId, BranchStockId: stockId, ActualQty: 10m, Note: "Đã cất kho hàng lỗi")
            },
            CompleteImmediately: false));
        Assert.Equal(-2m, stocktake.Lines.First().VarianceQty);
        Assert.Equal("Đã cất kho hàng lỗi", stocktake.Lines.First().Note);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => staffService.CompleteAsync(id));
        Assert.Equal(StocktakeStatus.Draft, stocktake.Status);

        // 2. Chủ cửa hàng xác nhận -> chuyển COMPLETED nhưng không thay đổi tồn kho bán
        var ownerResult = await _service.CompleteAsync(id);
        Assert.Equal(StocktakeStatus.Completed, stocktake.Status);
        Assert.Equal("COMPLETED", ownerResult.Status);
        Assert.Equal(10m, stock.QuantityOnHand);
        Assert.Equal(-2m, stocktake.Lines.First().VarianceQty);
    }

    [Fact]
    public async Task CreateAsync_SupportsOffPosSaleAndInternalUse_AndRejectsInvalidReasonType()
    {
        var branchId = Guid.NewGuid();
        var stockId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var stock = new BranchStock
        {
            Id = stockId,
            BranchId = branchId,
            ProductId = productId,
            QuantityOnHand = 10m,
            Product = new Product { Id = productId, ProductCode = "SP01", Name = "Nước ngọt", CostPrice = 8000m }
        };

        _mockRepo.Setup(r => r.GetBranchStocksForScopeAsync(TenantId, branchId, "LOT", null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });
        _mockRepo.Setup(r => r.GenerateCodeAsync(TenantId, It.IsAny<CancellationToken>())).ReturnsAsync("KK-REASON-01");

        Stocktake? captured = null;
        _mockRepo.Setup(r => r.AddAsync(It.IsAny<Stocktake>(), It.IsAny<CancellationToken>()))
            .Returns((Stocktake s, CancellationToken _) =>
            {
                captured = s;
                return Task.FromResult(s);
            });
        _mockUow.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        _mockRepo.Setup(r => r.GetDetailDtoByIdAsync(TenantId, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid id, CancellationToken _) => CreateDetailDto(id, branchId, "DRAFT", "KK-REASON-01"));

        await _service.CreateAsync(new CreateStocktakeCommand(
            BranchId: branchId,
            Scope: "LOT",
            ReasonType: "off_pos_sale",
            Note: "Bù đơn bán ngoài quầy",
            BranchStockIds: null,
            CategoryId: null,
            Lines: new List<StocktakeLineInputDto>
            {
                new(null, productId, stockId, 8m)
            }));

        Assert.NotNull(captured);
        Assert.Equal(StocktakeReasonType.OffPosSale, captured!.ReasonType);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => _service.CreateAsync(new CreateStocktakeCommand(
            BranchId: branchId,
            Scope: "LOT",
            ReasonType: "UNKNOWN_REASON",
            Note: null,
            BranchStockIds: null,
            CategoryId: null,
            Lines: new List<StocktakeLineInputDto>
            {
                new(null, productId, stockId, 8m)
            })));
        Assert.Equal("INVALID_STOCKTAKE_REASON", ex.ErrorCode);
    }

    [Fact]
    public async Task GetPagedAsync_And_GetByIdAsync_ForStaffRole_ShouldRedactCostFields()
    {
        var branchId = Guid.NewGuid();
        var stocktakeId = Guid.NewGuid();
        _mockTenant.SetupGet(t => t.CurrentRole).Returns("STAFF");
        _mockTenant.SetupGet(t => t.CurrentBranchId).Returns(branchId);

        var listItem = new StocktakeListItemDto(
            Id: stocktakeId,
            Code: "KK-STAFF-01",
            BranchId: branchId,
            BranchCode: "BR-01",
            BranchName: "Main Branch",
            Scope: "LOT",
            ReasonType: "PERIODIC",
            Status: "COMPLETED",
            CreatedByName: "Nhân viên",
            StartedAt: DateTime.UtcNow,
            CompletedAt: DateTime.UtcNow,
            TotalLines: 1,
            DiscrepancyLines: 1,
            Note: null,
            TotalSystemQty: 10m,
            TotalActualQty: 8m,
            TotalVarianceQty: -2m,
            TotalVarianceValue: -40000m);

        _mockRepo.Setup(r => r.GetPagedAsync(TenantId, It.IsAny<StocktakeFilterQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedResult<StocktakeListItemDto>
            {
                Items = new List<StocktakeListItemDto> { listItem },
                Page = 1,
                PageSize = 20,
                TotalItems = 1
            });

        var detail = new StocktakeDetailDto(
            Id: stocktakeId,
            Code: "KK-STAFF-01",
            BranchId: branchId,
            BranchCode: "BR-01",
            BranchName: "Main Branch",
            Scope: "LOT",
            ReasonType: "PERIODIC",
            Status: "COMPLETED",
            CreatedByName: "Nhân viên",
            StartedAt: DateTime.UtcNow,
            CompletedAt: DateTime.UtcNow,
            Note: null,
            Lines: new List<StocktakeLineDto>
            {
                new(
                    Id: Guid.NewGuid(),
                    ProductId: Guid.NewGuid(),
                    Sku: "SP-01",
                    ProductName: "Sữa đặc",
                    CategoryName: "Sữa",
                    Unit: "Hộp",
                    HasBatches: true,
                    BranchStockId: Guid.NewGuid(),
                    BatchCode: "20270306",
                    ExpiryDate: new DateTime(2027, 3, 6),
                    UnitCost: 20000m,
                    SystemQty: 10m,
                    CurrentOnHandQty: 8m,
                    ActualQty: 8m,
                    VarianceQty: -2m,
                    Note: null)
            });

        _mockRepo.Setup(r => r.GetDetailDtoByIdAsync(TenantId, stocktakeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(detail);

        var pagedResult = await _service.GetPagedAsync(new StocktakeFilterQuery { BranchId = branchId });
        Assert.Single(pagedResult.Items);
        Assert.Equal(0m, pagedResult.Items[0].TotalVarianceValue);
        Assert.Equal(-2m, pagedResult.Items[0].TotalVarianceQty);

        var detailResult = await _service.GetByIdAsync(stocktakeId);
        Assert.Single(detailResult.Lines);
        Assert.Equal(0m, detailResult.Lines[0].UnitCost);
        Assert.Equal(-2m, detailResult.Lines[0].VarianceQty);
    }
}
