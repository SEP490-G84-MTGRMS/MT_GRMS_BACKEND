using System.Data;
using Moq;
using MT_GRMS.Application.Branches;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.GoodsReceipts;
using MT_GRMS.Application.GoodsReceipts.Dtos;
using MT_GRMS.Application.Suppliers;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.GoodsReceipts;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.UnitTests.GoodsReceipts;

public class GoodsReceiptCancelAndReturnTests
{
    private static readonly Guid BranchId = Guid.NewGuid();
    private static readonly Guid SupplierId = Guid.NewGuid();
    private static readonly Guid ProductId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();

    private static Mock<ITenantContext> CreateTenantContextMock()
    {
        var mock = new Mock<ITenantContext>();
        mock.SetupGet(x => x.CurrentTenantId).Returns("tenant-test");
        mock.SetupGet(x => x.CurrentUserId).Returns(UserId);
        mock.SetupGet(x => x.CurrentUserName).Returns("Chủ cửa hàng Test");
        mock.SetupGet(x => x.CurrentRole).Returns("STORE_OWNER");
        mock.SetupGet(x => x.CurrentBranchId).Returns((Guid?)null);
        return mock;
    }

    private static Mock<IUnitOfWork> CreateUnitOfWorkMock()
    {
        var mock = new Mock<IUnitOfWork>();
        mock.Setup(x => x.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task>>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<IsolationLevel>()))
            .Returns((Func<CancellationToken, Task> op, CancellationToken ct, IsolationLevel _) => op(ct));
        mock.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        return mock;
    }

    private static (GoodsReceipt Receipt, GoodsReceiptDetail Detail, BranchStock Stock, Product Product) BuildCompletedReceiptFixture(
        decimal receivedQty = 10m,
        decimal conversionRate = 1m,
        decimal purchaseUnitCost = 11_000m,
        decimal stockQtyOnHand = 10m,
        decimal productCostPrice = 10_000m,
        decimal paidAmount = 0m,
        string? paymentMethod = null)
    {
        var receiptId = Guid.NewGuid();
        var detailId = Guid.NewGuid();
        var stockId = Guid.NewGuid();
        var baseQty = receivedQty * conversionRate;
        var grandTotal = Math.Round(baseQty * purchaseUnitCost, 2, MidpointRounding.AwayFromZero);

        var product = new Product
        {
            Id = ProductId,
            TenantId = "tenant-test",
            BranchId = BranchId,
            ProductCode = "SP001",
            Name = "Sữa tươi hộp 1L",
            BaseUnit = "Hộp",
            CostPrice = productCostPrice
        };

        var stock = new BranchStock
        {
            Id = stockId,
            TenantId = "tenant-test",
            BranchId = BranchId,
            ProductId = ProductId,
            BatchCode = "20261231",
            ExpiryDate = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc),
            QuantityOnHand = stockQtyOnHand,
            IsDeleted = false
        };

        var detail = new GoodsReceiptDetail
        {
            Id = detailId,
            TenantId = "tenant-test",
            GoodsReceiptId = receiptId,
            ProductId = ProductId,
            Product = product,
            UnitName = conversionRate > 1m ? "Thùng" : "Hộp",
            ConversionRate = conversionRate,
            ReceivedQty = receivedQty,
            UnitPrice = purchaseUnitCost * conversionRate,
            LineAmount = grandTotal,
            PurchaseUnitCost = purchaseUnitCost,
            BranchStockId = stockId,
            BatchCode = stock.BatchCode,
            ExpiryDate = stock.ExpiryDate
        };

        var receipt = new GoodsReceipt
        {
            Id = receiptId,
            TenantId = "tenant-test",
            Code = "GRN-20261206-0001",
            BranchId = BranchId,
            SupplierId = SupplierId,
            Status = "COMPLETED",
            SubTotal = grandTotal,
            GrandTotal = grandTotal,
            PaidAmount = paidAmount,
            PaymentMethod = paymentMethod,
            RowVersion = 1,
            CreatedAt = DateTime.UtcNow.AddHours(-1),
            Lines = new List<GoodsReceiptDetail> { detail }
        };

        return (receipt, detail, stock, product);
    }

    [Fact]
    public async Task CreateReturn_Scenario1_PartialReturn_ReversesWeightedAvgCost_DeductsStock_ReducesDebt()
    {
        // Nhập 10 @ 9.000 + 10 @ 11.000 => tổng tồn 20, CostPrice = 10.000. Nay trả 5 hộp phiếu 2 @ 11.000 (cấn trừ nợ).
        var (receipt, detail, stock, product) = BuildCompletedReceiptFixture(
            receivedQty: 10m,
            conversionRate: 1m,
            purchaseUnitCost: 11_000m,
            stockQtyOnHand: 10m,
            productCostPrice: 10_000m);

        GoodsReceiptReturn? savedReturn = null;
        var savedDebts = new List<SupplierDebtHistory>();

        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetStockQuantityByProductAsync(BranchId, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, decimal> { [ProductId] = 20m });
        receiptRepo.Setup(x => x.GetSupplierCurrentDebtAsync(SupplierId, BranchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(110_000m);
        receiptRepo.Setup(x => x.AddDebtHistoriesAsync(It.IsAny<IEnumerable<SupplierDebtHistory>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<SupplierDebtHistory>, CancellationToken>((entries, _) => savedDebts.AddRange(entries))
            .Returns(Task.CompletedTask);

        var returnRepo = new Mock<IGoodsReceiptReturnRepository>();
        returnRepo.Setup(x => x.GetReturnedBaseQtyByDetailIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, decimal>());
        returnRepo.Setup(x => x.CountByCodePrefixAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(0);
        returnRepo.Setup(x => x.AddAsync(It.IsAny<GoodsReceiptReturn>(), It.IsAny<CancellationToken>()))
            .Callback<GoodsReceiptReturn, CancellationToken>((e, _) => savedReturn = e)
            .Returns(Task.CompletedTask);
        returnRepo.Setup(x => x.GetByIdWithDetailsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => savedReturn);

        var cashbook = new Mock<ICashbookService>();
        var service = new GoodsReceiptReturnService(
            returnRepo.Object,
            receiptRepo.Object,
            CreateUnitOfWorkMock().Object,
            CreateTenantContextMock().Object,
            cashbook.Object);

        var dto = await service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = receipt.Id,
            RefundAmount = 0m,
            RefundMethod = "CASH", // R39: RefundAmount == 0 phải tự normalize RefundMethod -> null
            Lines = new List<CreateGoodsReceiptReturnLineRequest>
            {
                new() { GoodsReceiptDetailId = detail.Id, ProductId = ProductId, ReturnQty = 5m }
            }
        });

        Assert.NotNull(savedReturn);
        Assert.Equal(5m, stock.QuantityOnHand);
        Assert.False(stock.IsDeleted);
        Assert.Equal(9666.6667m, product.CostPrice);
        Assert.Equal(55_000m, dto.TotalReturnAmount);
        Assert.Equal(0m, dto.RefundAmount);
        Assert.Null(dto.RefundMethod);

        var debtEntry = Assert.Single(savedDebts);
        Assert.Equal(APDocType.PurchaseReturn, debtEntry.DocType);
        Assert.Equal(-1, debtEntry.Direction);
        Assert.Equal(55_000m, debtEntry.Amount);
        Assert.Equal(55_000m, debtEntry.BalanceAfter);

        cashbook.Verify(x => x.ReceiveCashAsync(
            It.IsAny<Guid>(), It.IsAny<FinanceAccountType>(), It.IsAny<decimal>(),
            It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task CreateReturn_Scenario2_ExceedsRemainingReceiptBaseQty_ThrowsReturnQtyExceedsReceipt()
    {
        var (receipt, detail, stock, _) = BuildCompletedReceiptFixture(receivedQty: 10m, stockQtyOnHand: 10m);

        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });

        var returnRepo = new Mock<IGoodsReceiptReturnRepository>();
        // Đã trả 5 hộp ở đợt 1
        returnRepo.Setup(x => x.GetReturnedBaseQtyByDetailIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, decimal> { [detail.Id] = 5m });

        var service = new GoodsReceiptReturnService(
            returnRepo.Object,
            receiptRepo.Object,
            CreateUnitOfWorkMock().Object,
            CreateTenantContextMock().Object);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = receipt.Id,
            Lines = new List<CreateGoodsReceiptReturnLineRequest>
            {
                new() { GoodsReceiptDetailId = detail.Id, ReturnQty = 6m }
            }
        }));

        Assert.Equal("RETURN_QTY_EXCEEDS_RECEIPT", ex.ErrorCode);
    }

    [Fact]
    public async Task CreateReturn_Scenario3_ExceedsLiveStockAfterPosSale_ThrowsInsufficientStock()
    {
        // Nhập 10 hộp, đã bán 7 hộp => tồn còn 3, nay cố trả 4
        var (receipt, detail, stock, _) = BuildCompletedReceiptFixture(receivedQty: 10m, stockQtyOnHand: 3m);

        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });

        var returnRepo = new Mock<IGoodsReceiptReturnRepository>();
        returnRepo.Setup(x => x.GetReturnedBaseQtyByDetailIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, decimal>());

        var service = new GoodsReceiptReturnService(
            returnRepo.Object,
            receiptRepo.Object,
            CreateUnitOfWorkMock().Object,
            CreateTenantContextMock().Object);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = receipt.Id,
            Lines = new List<CreateGoodsReceiptReturnLineRequest>
            {
                new() { GoodsReceiptDetailId = detail.Id, ReturnQty = 4m }
            }
        }));

        Assert.Equal("INSUFFICIENT_STOCK_FOR_RETURN", ex.ErrorCode);
    }

    [Fact]
    public async Task CreateReturn_Scenario4_ImmediateCashRefund_WritesTwoDebtEntriesAndCashbookReceipt()
    {
        var (receipt, detail, stock, product) = BuildCompletedReceiptFixture(
            receivedQty: 10m,
            purchaseUnitCost: 11_000m,
            stockQtyOnHand: 10m,
            productCostPrice: 11_000m);

        GoodsReceiptReturn? savedReturn = null;
        var savedDebts = new List<SupplierDebtHistory>();

        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetStockQuantityByProductAsync(BranchId, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, decimal> { [ProductId] = 10m });
        receiptRepo.Setup(x => x.GetSupplierCurrentDebtAsync(SupplierId, BranchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(110_000m);
        receiptRepo.Setup(x => x.AddDebtHistoriesAsync(It.IsAny<IEnumerable<SupplierDebtHistory>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<SupplierDebtHistory>, CancellationToken>((entries, _) => savedDebts.AddRange(entries))
            .Returns(Task.CompletedTask);

        var returnRepo = new Mock<IGoodsReceiptReturnRepository>();
        returnRepo.Setup(x => x.GetReturnedBaseQtyByDetailIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, decimal>());
        returnRepo.Setup(x => x.CountByCodePrefixAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(0);
        returnRepo.Setup(x => x.AddAsync(It.IsAny<GoodsReceiptReturn>(), It.IsAny<CancellationToken>()))
            .Callback<GoodsReceiptReturn, CancellationToken>((e, _) => savedReturn = e)
            .Returns(Task.CompletedTask);
        returnRepo.Setup(x => x.GetByIdWithDetailsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => savedReturn);

        var cashAccount = new FinanceAccount { Id = Guid.NewGuid(), BranchId = BranchId, AccountType = FinanceAccountType.Safe };
        var cashbook = new Mock<ICashbookService>();
        cashbook.Setup(x => x.ResolveDisbursementAccountAsync(BranchId, "CASH", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(cashAccount);

        var service = new GoodsReceiptReturnService(
            returnRepo.Object,
            receiptRepo.Object,
            CreateUnitOfWorkMock().Object,
            CreateTenantContextMock().Object,
            cashbook.Object);

        var dto = await service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = receipt.Id,
            RefundAmount = 55_000m,
            RefundMethod = "CASH",
            Lines = new List<CreateGoodsReceiptReturnLineRequest>
            {
                new() { GoodsReceiptDetailId = detail.Id, ReturnQty = 5m }
            }
        });

        Assert.Equal(55_000m, dto.TotalReturnAmount);
        Assert.Equal(55_000m, dto.RefundAmount);
        Assert.Equal(2, savedDebts.Count);
        Assert.Equal(55_000m, savedDebts[0].BalanceAfter); // 110k - 55k
        Assert.Equal(110_000m, savedDebts[1].BalanceAfter); // 55k + 55k (biến động nợ ròng = 0)

        cashbook.Verify(x => x.ReceiveCashAsync(
            cashAccount.Id, FinanceAccountType.Safe, 55_000m,
            "GOODS_RECEIPT_RETURN", It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task CreateReturn_WithConversionRateAndZeroInitialDebt_DeductsBaseUnitAndAllowsNegativeDebt()
    {
        // Nhập 2 Thùng (24 hộp/thùng = 48 hộp), trả 1 Thùng khi nợ NCC = 0 => tồn giảm 24, nợ âm -120.000đ (R01, R33, R34)
        var (receipt, detail, stock, product) = BuildCompletedReceiptFixture(
            receivedQty: 2m,
            conversionRate: 24m,
            purchaseUnitCost: 5_000m,
            stockQtyOnHand: 24m, // Trả hết 100% tồn còn lại -> về 0 nhưng giữ IsDeleted = false
            productCostPrice: 5_000m);

        GoodsReceiptReturn? savedReturn = null;
        var savedDebts = new List<SupplierDebtHistory>();

        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetStockQuantityByProductAsync(BranchId, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, decimal> { [ProductId] = 24m });
        receiptRepo.Setup(x => x.GetSupplierCurrentDebtAsync(SupplierId, BranchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(0m);
        receiptRepo.Setup(x => x.AddDebtHistoriesAsync(It.IsAny<IEnumerable<SupplierDebtHistory>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<SupplierDebtHistory>, CancellationToken>((entries, _) => savedDebts.AddRange(entries))
            .Returns(Task.CompletedTask);

        var returnRepo = new Mock<IGoodsReceiptReturnRepository>();
        returnRepo.Setup(x => x.GetReturnedBaseQtyByDetailIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, decimal>());
        returnRepo.Setup(x => x.CountByCodePrefixAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(0);
        returnRepo.Setup(x => x.AddAsync(It.IsAny<GoodsReceiptReturn>(), It.IsAny<CancellationToken>()))
            .Callback<GoodsReceiptReturn, CancellationToken>((e, _) => savedReturn = e)
            .Returns(Task.CompletedTask);
        returnRepo.Setup(x => x.GetByIdWithDetailsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => savedReturn);

        var service = new GoodsReceiptReturnService(
            returnRepo.Object,
            receiptRepo.Object,
            CreateUnitOfWorkMock().Object,
            CreateTenantContextMock().Object);

        var dto = await service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = receipt.Id,
            Lines = new List<CreateGoodsReceiptReturnLineRequest>
            {
                new() { GoodsReceiptDetailId = detail.Id, ReturnQty = 1m }
            }
        });

        Assert.Equal(0m, stock.QuantityOnHand);
        Assert.False(stock.IsDeleted);
        Assert.Equal(5_000m, product.CostPrice); // Tồn về 0 -> giữ CostPrice hiện tại (R27)
        Assert.Equal(120_000m, dto.TotalReturnAmount);

        var debtEntry = Assert.Single(savedDebts);
        Assert.Equal(-120_000m, debtEntry.BalanceAfter);
    }

    [Fact]
    public async Task CreateReturn_FreeGiftZeroCost_DeductsStockAndSkipsZeroDebtEntry()
    {
        // Case R41: Hàng tặng 0đ -> trừ tồn, lập phiếu 0đ, không sinh bút toán công nợ 0đ
        var (receipt, detail, stock, product) = BuildCompletedReceiptFixture(
            receivedQty: 5m,
            purchaseUnitCost: 0m,
            stockQtyOnHand: 5m,
            productCostPrice: 0m);

        GoodsReceiptReturn? savedReturn = null;
        var savedDebts = new List<SupplierDebtHistory>();

        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetStockQuantityByProductAsync(BranchId, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, decimal> { [ProductId] = 5m });
        receiptRepo.Setup(x => x.AddDebtHistoriesAsync(It.IsAny<IEnumerable<SupplierDebtHistory>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<SupplierDebtHistory>, CancellationToken>((entries, _) => savedDebts.AddRange(entries))
            .Returns(Task.CompletedTask);

        var returnRepo = new Mock<IGoodsReceiptReturnRepository>();
        returnRepo.Setup(x => x.GetReturnedBaseQtyByDetailIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, decimal>());
        returnRepo.Setup(x => x.CountByCodePrefixAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(0);
        returnRepo.Setup(x => x.AddAsync(It.IsAny<GoodsReceiptReturn>(), It.IsAny<CancellationToken>()))
            .Callback<GoodsReceiptReturn, CancellationToken>((e, _) => savedReturn = e)
            .Returns(Task.CompletedTask);
        returnRepo.Setup(x => x.GetByIdWithDetailsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => savedReturn);

        var service = new GoodsReceiptReturnService(
            returnRepo.Object,
            receiptRepo.Object,
            CreateUnitOfWorkMock().Object,
            CreateTenantContextMock().Object);

        var dto = await service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = receipt.Id,
            Lines = new List<CreateGoodsReceiptReturnLineRequest>
            {
                new() { GoodsReceiptDetailId = detail.Id, ReturnQty = 2m }
            }
        });

        Assert.Equal(3m, stock.QuantityOnHand);
        Assert.Equal(0m, dto.TotalReturnAmount);
        Assert.Empty(savedDebts);
    }

    [Fact]
    public async Task CreateReturn_DuplicateDetailIdOrMismatchedProduct_ThrowsValidationError()
    {
        var (receipt, detail, _, _) = BuildCompletedReceiptFixture();
        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);

        var service = new GoodsReceiptReturnService(
            new Mock<IGoodsReceiptReturnRepository>().Object,
            receiptRepo.Object,
            CreateUnitOfWorkMock().Object,
            CreateTenantContextMock().Object);

        // Trùng GoodsReceiptDetailId trong 1 request
        var dupEx = await Assert.ThrowsAsync<BusinessException>(() => service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = receipt.Id,
            Lines = new List<CreateGoodsReceiptReturnLineRequest>
            {
                new() { GoodsReceiptDetailId = detail.Id, ReturnQty = 1m },
                new() { GoodsReceiptDetailId = detail.Id, ReturnQty = 1m }
            }
        }));
        Assert.Equal("VALIDATION_ERROR", dupEx.ErrorCode);

        // Case T12: ProductId không khớp dòng nhập gốc
        var mismatchEx = await Assert.ThrowsAsync<BusinessException>(() => service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = receipt.Id,
            Lines = new List<CreateGoodsReceiptReturnLineRequest>
            {
                new() { GoodsReceiptDetailId = detail.Id, ProductId = Guid.NewGuid(), ReturnQty = 1m }
            }
        }));
        Assert.Equal("VALIDATION_ERROR", mismatchEx.ErrorCode);
    }

    [Fact]
    public async Task CancelReceipt_Scenario5_HasCompletedReturns_ThrowsGrnHasReturns()
    {
        var (receipt, _, _, _) = BuildCompletedReceiptFixture();
        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);

        var returnRepo = new Mock<IGoodsReceiptReturnRepository>();
        returnRepo.Setup(x => x.HasCompletedReturnsForReceiptAsync(receipt.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var service = new GoodsReceiptService(
            receiptRepo.Object,
            new Mock<IBranchRepository>().Object,
            new Mock<ISupplierRepository>().Object,
            CreateUnitOfWorkMock().Object,
            CreateTenantContextMock().Object,
            returnRepo: returnRepo.Object);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CancelAsync(
            receipt.Id,
            new CancelGoodsReceiptRequest { Reason = "Hủy nhầm" }));

        Assert.Equal("GRN_HAS_RETURNS", ex.ErrorCode);
    }

    [Fact]
    public async Task CancelReceipt_CaseC06_StockHadHistoricalUsageEvenWhenQtyRestored_ThrowsBlocked()
    {
        var (receipt, _, stock, _) = BuildCompletedReceiptFixture(receivedQty: 10m, stockQtyOnHand: 10m);
        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });
        receiptRepo.Setup(x => x.HasAnyStockUsageHistoryAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var service = new GoodsReceiptService(
            receiptRepo.Object,
            new Mock<IBranchRepository>().Object,
            new Mock<ISupplierRepository>().Object,
            CreateUnitOfWorkMock().Object,
            CreateTenantContextMock().Object);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CancelAsync(
            receipt.Id,
            new CancelGoodsReceiptRequest { Reason = "Thử hủy lô đã từng bán rồi trả lại" }));

        Assert.Equal("GRN_STOCK_ALREADY_CONSUMED", ex.ErrorCode);
    }

    [Fact]
    public async Task CancelReceipt_CaseC11_OtherBatchSoldAfterReceipt_ThrowsCostLockedBySales()
    {
        var (receipt, _, stock, _) = BuildCompletedReceiptFixture(receivedQty: 10m, stockQtyOnHand: 10m);
        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });
        receiptRepo.Setup(x => x.HasAnyStockUsageHistoryAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        receiptRepo.Setup(x => x.HasSalesOrProductionAfterReceiptAsync(BranchId, It.IsAny<IReadOnlyCollection<Guid>>(), receipt.CreatedAt, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var service = new GoodsReceiptService(
            receiptRepo.Object,
            new Mock<IBranchRepository>().Object,
            new Mock<ISupplierRepository>().Object,
            CreateUnitOfWorkMock().Object,
            CreateTenantContextMock().Object);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CancelAsync(
            receipt.Id,
            new CancelGoodsReceiptRequest { Reason = "Hủy phiếu khi lô khác đã bán theo giá vốn BQ" }));

        Assert.Equal("GRN_COST_LOCKED_BY_SALES", ex.ErrorCode);
    }

    [Fact]
    public async Task CancelReceipt_Scenario6_IntactPaidReceipt_SoftDeletesSoleStock_ReversesCostDebtAndCashbook()
    {
        var (receipt, _, stock, product) = BuildCompletedReceiptFixture(
            receivedQty: 10m,
            purchaseUnitCost: 11_000m,
            stockQtyOnHand: 10m,
            productCostPrice: 10_000m,
            paidAmount: 60_000m,
            paymentMethod: "CASH");

        var savedDebts = new List<SupplierDebtHistory>();
        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });
        receiptRepo.Setup(x => x.HasAnyStockUsageHistoryAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        receiptRepo.Setup(x => x.HasSalesOrProductionAfterReceiptAsync(BranchId, It.IsAny<IReadOnlyCollection<Guid>>(), receipt.CreatedAt, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        receiptRepo.Setup(x => x.GetStockIdsReferencedByOtherCompletedReceiptsAsync(receipt.Id, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid>());
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetStockQuantityByProductAsync(BranchId, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, decimal> { [ProductId] = 20m });
        receiptRepo.Setup(x => x.GetSupplierCurrentDebtAsync(SupplierId, BranchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(50_000m);
        receiptRepo.Setup(x => x.AddDebtHistoriesAsync(It.IsAny<IEnumerable<SupplierDebtHistory>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<SupplierDebtHistory>, CancellationToken>((entries, _) => savedDebts.AddRange(entries))
            .Returns(Task.CompletedTask);

        var cashAccount = new FinanceAccount { Id = Guid.NewGuid(), BranchId = BranchId, AccountType = FinanceAccountType.Safe };
        var cashbook = new Mock<ICashbookService>();
        cashbook.Setup(x => x.ResolveDisbursementAccountAsync(BranchId, "CASH", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(cashAccount);

        var service = new GoodsReceiptService(
            receiptRepo.Object,
            new Mock<IBranchRepository>().Object,
            new Mock<ISupplierRepository>().Object,
            CreateUnitOfWorkMock().Object,
            CreateTenantContextMock().Object,
            cashbook.Object);

        var dto = await service.CancelAsync(receipt.Id, new CancelGoodsReceiptRequest
        {
            Reason = "Nhập sai nhà cung cấp",
            RefundToCashbook = true
        });

        Assert.Equal("CANCELLED", dto.Status);
        Assert.Equal(0m, stock.QuantityOnHand);
        Assert.True(stock.IsDeleted);
        Assert.Equal(9_000m, product.CostPrice); // (20*10.000 - 10*11.000)/10 = 9.000
        Assert.Equal(2, savedDebts.Count);
        Assert.Equal(0m, savedDebts[1].BalanceAfter); // 50k - 110k + 60k = 0

        cashbook.Verify(x => x.ReceiveCashAsync(
            cashAccount.Id, FinanceAccountType.Safe, 60_000m,
            "GOODS_RECEIPT_CANCEL", receipt.Id, receipt.Code, It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task CancelReceipt_CaseC03AndC21_SharedStockNotSoftDeleted_AndRefundToCashbookFalseSkipsCashbook()
    {
        // Case C03 (2 GRN chung 1 BranchStock, tồn = 15, phiếu hủy = 5 -> về 10 & IsDeleted = false)
        // + Case C21 (RefundToCashbook = false -> không tăng quỹ Cashbook, công nợ tự ghi nhận NCC nợ ngược)
        var (receipt, _, stock, product) = BuildCompletedReceiptFixture(
            receivedQty: 5m,
            purchaseUnitCost: 10_000m,
            stockQtyOnHand: 15m,
            productCostPrice: 10_000m,
            paidAmount: 50_000m,
            paymentMethod: "BANK_TRANSFER");

        var savedDebts = new List<SupplierDebtHistory>();
        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });
        receiptRepo.Setup(x => x.GetStockIdsReferencedByOtherCompletedReceiptsAsync(receipt.Id, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid> { stock.Id });
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetStockQuantityByProductAsync(BranchId, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, decimal> { [ProductId] = 15m });
        receiptRepo.Setup(x => x.GetSupplierCurrentDebtAsync(SupplierId, BranchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(0m);
        receiptRepo.Setup(x => x.AddDebtHistoriesAsync(It.IsAny<IEnumerable<SupplierDebtHistory>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<SupplierDebtHistory>, CancellationToken>((entries, _) => savedDebts.AddRange(entries))
            .Returns(Task.CompletedTask);

        var cashbook = new Mock<ICashbookService>();
        var service = new GoodsReceiptService(
            receiptRepo.Object,
            new Mock<IBranchRepository>().Object,
            new Mock<ISupplierRepository>().Object,
            CreateUnitOfWorkMock().Object,
            CreateTenantContextMock().Object,
            cashbook.Object);

        await service.CancelAsync(receipt.Id, new CancelGoodsReceiptRequest
        {
            Reason = "NCC hẹn hoàn chuyển khoản sau",
            RefundToCashbook = false
        });

        Assert.Equal(10m, stock.QuantityOnHand);
        Assert.False(stock.IsDeleted);

        var onlyDebt = Assert.Single(savedDebts);
        Assert.Equal(APDocType.PurchaseInvoiceReversal, onlyDebt.DocType);
        Assert.Equal(-50_000m, onlyDebt.BalanceAfter); // NCC đang nợ ngược cửa hàng 50.000đ

        cashbook.Verify(x => x.ReceiveCashAsync(
            It.IsAny<Guid>(), It.IsAny<FinanceAccountType>(), It.IsAny<decimal>(),
            It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public void CostCalculator_CaseC16_NegativeRemainingValue_ThrowsInvalidReversedCost()
    {
        var ex = Assert.Throws<BusinessException>(() =>
            GoodsReceiptCostCalculator.CalculateReversedWeightedAverageCost(
                totalQtyBeforeCancel: 10m,
                currentCostPrice: 5_000m, // tổng giá trị 50.000đ
                qtyToReverse: 5m,
                valueToReverse: 60_000m)); // trừ 60.000đ -> còn tồn 5 nhưng giá trị âm -10.000đ

        Assert.Equal("INVALID_REVERSED_COST", ex.ErrorCode);
    }

    [Fact]
    public async Task CreateReturn_CaseR08_DecimalQtyWhenSellRawByWeightFalse_ThrowsDecimalQtyNotAllowed()
    {
        var (receipt, detail, _, product) = BuildCompletedReceiptFixture(receivedQty: 10m, stockQtyOnHand: 10m);
        product.SellRawByWeight = false;

        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);

        var service = new GoodsReceiptReturnService(
            new Mock<IGoodsReceiptReturnRepository>().Object,
            receiptRepo.Object,
            CreateUnitOfWorkMock().Object,
            CreateTenantContextMock().Object);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = receipt.Id,
            Lines = new List<CreateGoodsReceiptReturnLineRequest>
            {
                new() { GoodsReceiptDetailId = detail.Id, ProductId = ProductId, ReturnQty = 0.5m }
            }
        }));

        Assert.Equal("DECIMAL_QTY_NOT_ALLOWED", ex.ErrorCode);
    }
}
