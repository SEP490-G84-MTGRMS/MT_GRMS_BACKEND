using System.Data;
using Moq;
using MT_GRMS.Application.Branches;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.GoodsReceipts;
using MT_GRMS.Application.GoodsReceipts.Dtos;
using MT_GRMS.Application.Suppliers;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.GoodsReceipts;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.UnitTests.GoodsReceipts;

public class GoodsReceiptBatchExpiryTests
{
    private static readonly Guid BranchId = Guid.NewGuid();
    private static readonly Guid SupplierId = Guid.NewGuid();
    private static readonly Guid ProductId = Guid.NewGuid();
    private static readonly Guid CartonUnitId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();

    private static (
        GoodsReceiptService Service,
        Mock<IGoodsReceiptRepository> ReceiptRepo,
        Mock<ICashbookService> Cashbook,
        Product Product) CreateFixture()
    {
        var tenant = new Mock<ITenantContext>();
        tenant.SetupGet(x => x.CurrentTenantId).Returns("tenant-test");
        tenant.SetupGet(x => x.CurrentUserId).Returns(UserId);
        tenant.SetupGet(x => x.CurrentUserName).Returns("Chủ cửa hàng");
        tenant.SetupGet(x => x.CurrentRole).Returns("STORE_OWNER");
        tenant.SetupGet(x => x.CurrentBranchId).Returns((Guid?)null);

        var uow = new Mock<IUnitOfWork>();
        uow.Setup(x => x.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task>>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<IsolationLevel>()))
            .Returns((Func<CancellationToken, Task> op, CancellationToken ct, IsolationLevel _) => op(ct));
        uow.Setup(x => x.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Guid>>>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<IsolationLevel>()))
            .Returns((Func<CancellationToken, Task<Guid>> op, CancellationToken ct, IsolationLevel _) => op(ct));
        uow.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var branchRepo = new Mock<IBranchRepository>();
        branchRepo.Setup(x => x.GetByIdAsync(BranchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Branch { Id = BranchId, TenantId = "tenant-test", Name = "Cơ sở 1", IsActive = true });

        var supplierRepo = new Mock<ISupplierRepository>();
        supplierRepo.Setup(x => x.GetByIdAsync(SupplierId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Supplier { Id = SupplierId, TenantId = "tenant-test", BranchId = BranchId, Name = "NCC A", Status = SupplierStatus.Active });

        var product = new Product
        {
            Id = ProductId,
            TenantId = "tenant-test",
            BranchId = BranchId,
            ProductCode = "MILO",
            Name = "Sữa Milo",
            BaseUnit = "Hộp",
            HasBatches = true,
            NearExpiryThresholdDays = 5,
            CostPrice = 7_000m,
            Units = new List<ProductUnit>
            {
                new() { Id = CartonUnitId, ProductId = ProductId, UnitName = "Thùng", ConversionRate = 48m }
            }
        };

        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetStockQuantityByProductAsync(BranchId, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, decimal>());
        receiptRepo.Setup(x => x.GetBranchStocksByBranchAndProductsAsync(BranchId, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock>());
        receiptRepo.Setup(x => x.GetSupplierCurrentDebtAsync(SupplierId, BranchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(0m);

        var cashbook = new Mock<ICashbookService>();
        var service = new GoodsReceiptService(
            receiptRepo.Object, branchRepo.Object, supplierRepo.Object, uow.Object, tenant.Object, cashbook.Object);

        return (service, receiptRepo, cashbook, product);
    }

    [Fact]
    public async Task Case02_CreateAsync_WithOneExpiredLotAmongThree_ShouldRejectEntireReceiptAtomically()
    {
        var (service, receiptRepo, cashbook, product) = CreateFixture();
        var todayVn = DateTime.UtcNow.AddHours(7).Date;

        var request = new CreateGoodsReceiptRequest
        {
            BranchId = BranchId,
            SupplierId = SupplierId,
            IsDraft = false,
            Lines = new List<CreateGoodsReceiptLineRequest>
            {
                new() { ProductId = ProductId, UnitId = CartonUnitId, ReceivedQty = 1m, UnitPrice = 380_000m, BatchCode = "LOT001", ExpiryDate = todayVn.AddDays(-1) },
                new() { ProductId = ProductId, UnitId = CartonUnitId, ReceivedQty = 1m, UnitPrice = 380_000m, BatchCode = "LOT002", ExpiryDate = todayVn.AddDays(5) },
                new() { ProductId = ProductId, UnitId = CartonUnitId, ReceivedQty = 1m, UnitPrice = 380_000m, BatchCode = "LOT003", ExpiryDate = todayVn.AddMonths(6) }
            }
        };

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateAsync(request));

        Assert.Equal("VALIDATION_ERROR", ex.ErrorCode);
        Assert.Contains("LOT001", ex.Message);
        Assert.Equal(7_000m, product.CostPrice);
        receiptRepo.Verify(x => x.AddAsync(It.IsAny<GoodsReceipt>(), It.IsAny<CancellationToken>()), Times.Never);
        receiptRepo.Verify(x => x.AddBranchStocksAsync(It.IsAny<IEnumerable<BranchStock>>(), It.IsAny<CancellationToken>()), Times.Never);
        receiptRepo.Verify(x => x.AddDebtHistoriesAsync(It.IsAny<IEnumerable<SupplierDebtHistory>>(), It.IsAny<CancellationToken>()), Times.Never);
        cashbook.Verify(x => x.DisburseCashAsync(It.IsAny<Guid>(), It.IsAny<FinanceAccountType>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Case02_CompleteDraftAsync_WithExpiredLot001_ShouldBlockWholeReceiptWithoutImportingValidLots()
    {
        var (service, receiptRepo, cashbook, product) = CreateFixture();
        var todayVn = DateTime.UtcNow.AddHours(7).Date;
        var receiptId = Guid.NewGuid();

        var draft = new GoodsReceipt
        {
            Id = receiptId,
            TenantId = "tenant-test",
            Code = "GRN-20261206-0002",
            BranchId = BranchId,
            SupplierId = SupplierId,
            Status = "DRAFT",
            RowVersion = 1,
            Lines = new List<GoodsReceiptDetail>
            {
                new() { Id = Guid.NewGuid(), ProductId = ProductId, UnitId = CartonUnitId, UnitName = "Thùng", ConversionRate = 48m, ReceivedQty = 1m, UnitPrice = 380_000m, BatchCode = "LOT001", ExpiryDate = todayVn.AddDays(-1) },
                new() { Id = Guid.NewGuid(), ProductId = ProductId, UnitId = CartonUnitId, UnitName = "Thùng", ConversionRate = 48m, ReceivedQty = 1m, UnitPrice = 380_000m, BatchCode = "LOT002", ExpiryDate = todayVn.AddDays(5) },
                new() { Id = Guid.NewGuid(), ProductId = ProductId, UnitId = CartonUnitId, UnitName = "Thùng", ConversionRate = 48m, ReceivedQty = 1m, UnitPrice = 380_000m, BatchCode = "LOT003", ExpiryDate = todayVn.AddMonths(6) }
            }
        };

        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receiptId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(draft);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CompleteAsync(receiptId));

        Assert.Equal("EXPIRY_DATE_IN_PAST", ex.ErrorCode);
        Assert.Contains("LOT001", ex.Message);
        Assert.Equal("DRAFT", draft.Status);
        Assert.Equal(7_000m, product.CostPrice);
        receiptRepo.Verify(x => x.AddBranchStocksAsync(It.IsAny<IEnumerable<BranchStock>>(), It.IsAny<CancellationToken>()), Times.Never);
        receiptRepo.Verify(x => x.AddDebtHistoriesAsync(It.IsAny<IEnumerable<SupplierDebtHistory>>(), It.IsAny<CancellationToken>()), Times.Never);
        cashbook.Verify(x => x.DisburseCashAsync(It.IsAny<Guid>(), It.IsAny<FinanceAccountType>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Case02_CreateAsync_WhenExpiredLotRemoved_ShouldImportNearExpiryAndNormalLots()
    {
        var (service, receiptRepo, _, _) = CreateFixture();
        var todayVn = DateTime.UtcNow.AddHours(7).Date;
        List<BranchStock> createdStocks = new();
        GoodsReceipt? savedReceipt = null;

        receiptRepo.Setup(x => x.AddAsync(It.IsAny<GoodsReceipt>(), It.IsAny<CancellationToken>()))
            .Callback<GoodsReceipt, CancellationToken>((r, _) => savedReceipt = r)
            .Returns(Task.CompletedTask);
        receiptRepo.Setup(x => x.AddBranchStocksAsync(It.IsAny<IEnumerable<BranchStock>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<BranchStock>, CancellationToken>((s, _) => createdStocks.AddRange(s))
            .Returns(Task.CompletedTask);
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => createdStocks);
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => savedReceipt);

        var request = new CreateGoodsReceiptRequest
        {
            BranchId = BranchId,
            SupplierId = SupplierId,
            IsDraft = false,
            Lines = new List<CreateGoodsReceiptLineRequest>
            {
                new() { ProductId = ProductId, UnitId = CartonUnitId, ReceivedQty = 1m, UnitPrice = 380_000m, BatchCode = "LOT002", ExpiryDate = todayVn.AddDays(5) },
                new() { ProductId = ProductId, UnitId = CartonUnitId, ReceivedQty = 1m, UnitPrice = 380_000m, BatchCode = "LOT003", ExpiryDate = todayVn.AddMonths(6) }
            }
        };

        var dto = await service.CreateAsync(request);

        Assert.Equal("COMPLETED", dto.Status);
        Assert.Equal(2, createdStocks.Count);
        Assert.Equal(96m, createdStocks.Sum(s => s.QuantityOnHand));
    }
}
