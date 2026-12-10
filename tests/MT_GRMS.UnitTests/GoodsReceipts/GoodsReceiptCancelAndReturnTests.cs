using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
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
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;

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
        mock.Setup(x => x.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Guid>>>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<IsolationLevel>()))
            .Returns((Func<CancellationToken, Task<Guid>> op, CancellationToken ct, IsolationLevel _) => op(ct));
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
        // Xuất trả theo giá vốn bình quân hiện tại (10.000đ/hộp) -> không làm biến dạng CostPrice của 15 hộp tồn còn lại
        Assert.Equal(10_000m, product.CostPrice);
        Assert.Equal(10_000m, dto.Lines.Single().UnitCost);
        Assert.Equal(11_000m, dto.Lines.Single().ReturnUnitPrice);
        Assert.Equal(55_000m, dto.TotalReturnAmount);
        Assert.Equal(50_000m, dto.TotalInventoryOutValue);
        Assert.Equal(-5_000m, dto.TotalLossAmount);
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
        cashbook.Setup(x => x.GetActiveEntriesBySourceAsync("GOODS_RECEIPT", receipt.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new MT_GRMS.Application.Cashbook.Dtos.SourceCashbookEntrySummary(
                    Guid.NewGuid(), cashAccount.Id, FinanceAccountType.Safe, CashbookEntryType.Payment, 60_000m, BranchId)
            });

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
            It.Is<MT_GRMS.Application.Cashbook.Dtos.SystemCashReceiptRequest>(r =>
                r.AccountId == cashAccount.Id &&
                r.Amount == 60_000m &&
                r.SourceType == "GOODS_RECEIPT_CANCEL" &&
                r.SourceId == receipt.Id &&
                r.ReferenceCode == receipt.Code &&
                r.BranchId == BranchId),
            It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task CancelReceipt_PaidViaSharedBank_RefundsExactOriginalAccountWithReceiptBranchId()
    {
        var (receipt, _, stock, product) = BuildCompletedReceiptFixture(
            receivedQty: 5m,
            purchaseUnitCost: 10_000m,
            stockQtyOnHand: 5m,
            productCostPrice: 10_000m,
            paidAmount: 50_000m,
            paymentMethod: "BANK_TRANSFER");

        var sharedBankId = Guid.NewGuid();
        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });
        receiptRepo.Setup(x => x.GetStockIdsReferencedByOtherCompletedReceiptsAsync(receipt.Id, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid>());
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetStockQuantityByProductAsync(BranchId, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, decimal> { [ProductId] = 5m });
        receiptRepo.Setup(x => x.GetSupplierCurrentDebtAsync(SupplierId, BranchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(0m);

        var cashbook = new Mock<ICashbookService>();
        cashbook.Setup(x => x.GetActiveEntriesBySourceAsync("GOODS_RECEIPT", receipt.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new MT_GRMS.Application.Cashbook.Dtos.SourceCashbookEntrySummary(
                    Guid.NewGuid(), sharedBankId, FinanceAccountType.Bank, CashbookEntryType.Payment, 50_000m, BranchId)
            });

        var service = new GoodsReceiptService(
            receiptRepo.Object,
            new Mock<IBranchRepository>().Object,
            new Mock<ISupplierRepository>().Object,
            CreateUnitOfWorkMock().Object,
            CreateTenantContextMock().Object,
            cashbook.Object);

        await service.CancelAsync(receipt.Id, new CancelGoodsReceiptRequest
        {
            Reason = "NCC hoàn tiền qua TK dùng chung",
            RefundToCashbook = true
        });

        cashbook.Verify(x => x.ReceiveCashAsync(
            It.Is<MT_GRMS.Application.Cashbook.Dtos.SystemCashReceiptRequest>(r =>
                r.AccountId == sharedBankId &&
                r.Amount == 50_000m &&
                r.SourceType == "GOODS_RECEIPT_CANCEL" &&
                r.SourceId == receipt.Id &&
                r.BranchId == BranchId),
            It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task CancelReceipt_MissingOriginalPaymentEntryWithoutExplicitAccount_ThrowsBusinessException()
    {
        var (receipt, _, stock, product) = BuildCompletedReceiptFixture(
            receivedQty: 5m,
            purchaseUnitCost: 10_000m,
            stockQtyOnHand: 5m,
            productCostPrice: 10_000m,
            paidAmount: 50_000m,
            paymentMethod: "BANK_TRANSFER");

        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });
        receiptRepo.Setup(x => x.GetStockIdsReferencedByOtherCompletedReceiptsAsync(receipt.Id, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid>());
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetStockQuantityByProductAsync(BranchId, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, decimal> { [ProductId] = 5m });
        receiptRepo.Setup(x => x.GetSupplierCurrentDebtAsync(SupplierId, BranchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(0m);

        var cashbook = new Mock<ICashbookService>();
        cashbook.Setup(x => x.GetActiveEntriesBySourceAsync("GOODS_RECEIPT", receipt.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<MT_GRMS.Application.Cashbook.Dtos.SourceCashbookEntrySummary>());

        var service = new GoodsReceiptService(
            receiptRepo.Object,
            new Mock<IBranchRepository>().Object,
            new Mock<ISupplierRepository>().Object,
            CreateUnitOfWorkMock().Object,
            CreateTenantContextMock().Object,
            cashbook.Object);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CancelAsync(receipt.Id, new CancelGoodsReceiptRequest
        {
            Reason = "Hủy phiếu cũ thiếu bút toán chi gốc",
            RefundToCashbook = true
        }));

        Assert.Equal("GRN_ORIGINAL_PAYMENT_ACCOUNT_NOT_FOUND", ex.ErrorCode);
        cashbook.Verify(x => x.ResolveDisbursementAccountAsync(It.IsAny<Guid>(), It.IsAny<string>(), null, It.IsAny<CancellationToken>()), Times.Never);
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

    [Fact]
    public void ProductConfiguration_CostPriceColumn_ShouldUseDecimal18Scale4()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"cost-precision-{Guid.NewGuid()}")
            .Options;

        using var db = new AppDbContext(options);
        var costProp = db.Model.FindEntityType(typeof(Product))!.FindProperty(nameof(Product.CostPrice))!;

        Assert.Equal("decimal(18,4)", costProp[RelationalAnnotationNames.ColumnType]);
    }

    [Fact]
    public async Task Case04_SameLotDifferentImportPrices_ShouldPreserveHistoryCompute4DecimalAvgAndReverseCleanly()
    {
        var expiry = DateTime.UtcNow.AddHours(7).Date.AddMonths(6);
        var receipts = new Dictionary<Guid, GoodsReceipt>();
        var stocks = new List<BranchStock>();
        var product = new Product
        {
            Id = ProductId, TenantId = "tenant-test", BranchId = BranchId,
            ProductCode = "MILO", Name = "Sữa Milo", BaseUnit = "Hộp", HasBatches = true, CostPrice = 0m
        };

        var branchRepo = new Mock<IBranchRepository>();
        branchRepo.Setup(x => x.GetByIdAsync(BranchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Branch { Id = BranchId, TenantId = "tenant-test", Name = "Cơ sở 1", IsActive = true });
        var supplierRepo = new Mock<ISupplierRepository>();
        supplierRepo.Setup(x => x.GetByIdAsync(SupplierId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Supplier { Id = SupplierId, TenantId = "tenant-test", BranchId = BranchId, Name = "NCC A", Status = SupplierStatus.Active });

        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetStockQuantityByProductAsync(BranchId, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new Dictionary<Guid, decimal> { [ProductId] = stocks.Where(s => !s.IsDeleted).Sum(s => s.QuantityOnHand) });
        receiptRepo.Setup(x => x.GetBranchStocksByBranchAndProductsAsync(BranchId, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => stocks.Where(s => !s.IsDeleted).ToList());
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<Guid> ids, CancellationToken _) => stocks.Where(s => ids.Contains(s.Id)).ToList());
        receiptRepo.Setup(x => x.AddBranchStocksAsync(It.IsAny<IEnumerable<BranchStock>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<BranchStock>, CancellationToken>((added, _) => stocks.AddRange(added)).Returns(Task.CompletedTask);
        receiptRepo.Setup(x => x.AddAsync(It.IsAny<GoodsReceipt>(), It.IsAny<CancellationToken>()))
            .Callback<GoodsReceipt, CancellationToken>((r, _) => receipts[r.Id] = r).Returns(Task.CompletedTask);
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => receipts.GetValueOrDefault(id));
        receiptRepo.Setup(x => x.GetStockIdsReferencedByOtherCompletedReceiptsAsync(It.IsAny<Guid>(), It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid excludeId, IReadOnlyCollection<Guid> stockIds, CancellationToken _) =>
                receipts.Values.Where(r => r.Id != excludeId && r.Status == "COMPLETED")
                    .SelectMany(r => r.Lines).Where(l => l.BranchStockId.HasValue && stockIds.Contains(l.BranchStockId.Value))
                    .Select(l => l.BranchStockId!.Value).ToHashSet());

        var service = new GoodsReceiptService(
            receiptRepo.Object, branchRepo.Object, supplierRepo.Object,
            CreateUnitOfWorkMock().Object, CreateTenantContextMock().Object, new Mock<ICashbookService>().Object);

        var grn1 = await service.CreateAsync(new CreateGoodsReceiptRequest
        {
            BranchId = BranchId, SupplierId = SupplierId, IsDraft = false,
            Lines = new() { new() { ProductId = ProductId, ReceivedQty = 100m, UnitPrice = 8_000m, BatchCode = "LOT001", ExpiryDate = expiry } }
        });
        var grn2 = await service.CreateAsync(new CreateGoodsReceiptRequest
        {
            BranchId = BranchId, SupplierId = SupplierId, IsDraft = false,
            Lines = new() { new() { ProductId = ProductId, ReceivedQty = 50m, UnitPrice = 10_000m, BatchCode = "LOT001", ExpiryDate = expiry } }
        });

        Assert.Equal(8_666.6667m, product.CostPrice);
        Assert.Single(stocks);
        Assert.Equal(150m, stocks[0].QuantityOnHand);
        Assert.Equal(8_000m, receipts[grn1.Id].Lines.Single().PurchaseUnitCost);
        Assert.Equal(10_000m, receipts[grn2.Id].Lines.Single().PurchaseUnitCost);

        await service.CancelAsync(grn2.Id, new CancelGoodsReceiptRequest { Reason = "Hủy phiếu nhập đợt 2", RowVersion = grn2.RowVersion });

        Assert.Equal(100m, stocks[0].QuantityOnHand);
        Assert.False(stocks[0].IsDeleted);
        Assert.Equal(8_000m, Math.Round(product.CostPrice!.Value, 2));
    }

    [Fact]
    public async Task Case08_ImportByCartonReturnByBoxPackAndCarton_ShouldEnforceBaseUnitAndAvailableStockCeilings()
    {
        var (boxUnitId, packUnitId, cartonUnitId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (receipt, detail, stock, product) = BuildCompletedReceiptFixture(
            receivedQty: 2m, conversionRate: 48m, purchaseUnitCost: 8_000m, stockQtyOnHand: 96m, productCostPrice: 8_000m);
        product.SellRawByWeight = false;
        product.Units = new List<ProductUnit>
        {
            new() { Id = boxUnitId, ProductId = ProductId, UnitName = "Hộp", ConversionRate = 1m, IsBaseUnit = true },
            new() { Id = packUnitId, ProductId = ProductId, UnitName = "Lốc", ConversionRate = 4m, IsBaseUnit = false },
            new() { Id = cartonUnitId, ProductId = ProductId, UnitName = "Thùng", ConversionRate = 48m, IsBaseUnit = false }
        };
        detail.UnitId = cartonUnitId;

        var returns = new List<GoodsReceiptReturn>();
        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });
        receiptRepo.Setup(x => x.GetStockQuantityByProductAsync(BranchId, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new Dictionary<Guid, decimal> { [ProductId] = stock.QuantityOnHand });

        var returnRepo = new Mock<IGoodsReceiptReturnRepository>();
        returnRepo.Setup(x => x.AddAsync(It.IsAny<GoodsReceiptReturn>(), It.IsAny<CancellationToken>()))
            .Callback<GoodsReceiptReturn, CancellationToken>((r, _) => returns.Add(r)).Returns(Task.CompletedTask);
        returnRepo.Setup(x => x.GetByIdWithDetailsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => returns.FirstOrDefault(r => r.Id == id));
        returnRepo.Setup(x => x.GetReturnedBaseQtyByDetailIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new Dictionary<Guid, decimal>
            {
                [detail.Id] = returns.SelectMany(r => r.Lines).Sum(l => l.ReturnQty * l.ConversionRate)
            });

        var service = new GoodsReceiptReturnService(
            returnRepo.Object, receiptRepo.Object, CreateUnitOfWorkMock().Object, CreateTenantContextMock().Object);

        var r1 = await service.CreateAsync(new CreateGoodsReceiptReturnRequest { GoodsReceiptId = receipt.Id, Lines = new() { new() { GoodsReceiptDetailId = detail.Id, UnitId = boxUnitId, ReturnQty = 5m } } });
        var r2 = await service.CreateAsync(new CreateGoodsReceiptReturnRequest { GoodsReceiptId = receipt.Id, Lines = new() { new() { GoodsReceiptDetailId = detail.Id, UnitId = packUnitId, ReturnQty = 3m } } });
        var r3 = await service.CreateAsync(new CreateGoodsReceiptReturnRequest { GoodsReceiptId = receipt.Id, Lines = new() { new() { GoodsReceiptDetailId = detail.Id, UnitId = cartonUnitId, ReturnQty = 1m } } });

        Assert.Equal(("Hộp", 5m, 40_000m), (r1.Lines.Single().UnitName, r1.Lines.Single().BaseQty, r1.TotalReturnAmount));
        Assert.Equal(("Lốc", 12m, 96_000m), (r2.Lines.Single().UnitName, r2.Lines.Single().BaseQty, r2.TotalReturnAmount));
        Assert.Equal(("Thùng", 48m, 31m), (r3.Lines.Single().UnitName, r3.Lines.Single().BaseQty, stock.QuantityOnHand));

        stock.QuantityOnHand -= 20m; // Bán thêm 20 hộp -> tồn khả dụng còn 11 hộp
        var overEx = await Assert.ThrowsAsync<BusinessException>(() =>
            service.CreateAsync(new CreateGoodsReceiptReturnRequest { GoodsReceiptId = receipt.Id, Lines = new() { new() { GoodsReceiptDetailId = detail.Id, UnitId = packUnitId, ReturnQty = 3m } } }));
        Assert.Equal("INSUFFICIENT_STOCK_FOR_RETURN", overEx.ErrorCode);

        var r4 = await service.CreateAsync(new CreateGoodsReceiptReturnRequest { GoodsReceiptId = receipt.Id, Lines = new() { new() { GoodsReceiptDetailId = detail.Id, UnitId = boxUnitId, ReturnQty = 11m } } });
        Assert.Equal((11m, 88_000m, 0m), (r4.Lines.Single().BaseQty, r4.TotalReturnAmount, stock.QuantityOnHand));
    }

    [Theory]
    [InlineData(8_000, 160_000, 0)]     // Bù 100%
    [InlineData(6_400, 128_000, 32_000)] // Bù 80%
    [InlineData(4_000, 80_000, 80_000)]  // Bù 50%
    [InlineData(3_000, 60_000, 100_000)] // Bù theo thỏa thuận
    [InlineData(0, 0, 160_000)]          // Thu hồi không bù tiền
    public async Task CreateReturn_NegotiatedReturnUnitPrice_ShouldSeparateCompensationFromInventoryOutValue(
        decimal returnUnitPrice, decimal expectedTotalReturn, decimal expectedLoss)
    {
        var (receipt, detail, stock, product) = BuildCompletedReceiptFixture(
            receivedQty: 20m, purchaseUnitCost: 8_000m, stockQtyOnHand: 20m, productCostPrice: 8_000m);

        GoodsReceiptReturn? savedReturn = null;
        var savedDebts = new List<SupplierDebtHistory>();

        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetSupplierCurrentDebtAsync(SupplierId, BranchId, It.IsAny<CancellationToken>())).ReturnsAsync(160_000m);
        receiptRepo.Setup(x => x.AddDebtHistoriesAsync(It.IsAny<IEnumerable<SupplierDebtHistory>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<SupplierDebtHistory>, CancellationToken>((e, _) => savedDebts.AddRange(e)).Returns(Task.CompletedTask);

        var returnRepo = new Mock<IGoodsReceiptReturnRepository>();
        returnRepo.Setup(x => x.GetReturnedBaseQtyByDetailIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, decimal>());
        returnRepo.Setup(x => x.AddAsync(It.IsAny<GoodsReceiptReturn>(), It.IsAny<CancellationToken>()))
            .Callback<GoodsReceiptReturn, CancellationToken>((e, _) => savedReturn = e).Returns(Task.CompletedTask);
        returnRepo.Setup(x => x.GetByIdWithDetailsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => savedReturn);

        var service = new GoodsReceiptReturnService(
            returnRepo.Object, receiptRepo.Object, CreateUnitOfWorkMock().Object, CreateTenantContextMock().Object);

        var dto = await service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = receipt.Id,
            Lines = new() { new() { GoodsReceiptDetailId = detail.Id, ReturnQty = 20m, ReturnUnitPrice = returnUnitPrice } }
        });

        Assert.Equal(0m, stock.QuantityOnHand);
        Assert.Equal(8_000m, product.CostPrice); // Tuyệt đối không dùng ReturnUnitPrice để sửa CostPrice
        Assert.Equal(returnUnitPrice, dto.Lines.Single().ReturnUnitPrice);
        Assert.Equal(8_000m, dto.Lines.Single().UnitCost);
        Assert.Equal(expectedTotalReturn, dto.TotalReturnAmount);
        Assert.Equal(160_000m, dto.TotalInventoryOutValue);
        Assert.Equal(expectedLoss, dto.TotalLossAmount);
        if (expectedTotalReturn == 0m)
            Assert.Empty(savedDebts);
        else
            Assert.Equal(160_000m - expectedTotalReturn, Assert.Single(savedDebts).BalanceAfter);
    }

    [Fact]
    public async Task CreateReturn_MultipleLotsExpiredAndNearExpiryWithDifferentPricesAndPartialRefund_ShouldWorkCleanly()
    {
        var todayVn = DateTime.UtcNow.AddHours(7).Date;
        var (receipt, detailNormal, stockNormal, product) = BuildCompletedReceiptFixture(
            receivedQty: 20m, purchaseUnitCost: 8_000m, stockQtyOnHand: 20m, productCostPrice: 9_000m); // CostPrice (9k) != PurchaseUnitCost (8k) != ReturnUnitPrice

        // Thêm lô 2 đã hết hạn (-5 ngày) vào cùng phiếu nhập gốc
        var stockExpired = new BranchStock
        {
            Id = Guid.NewGuid(), TenantId = "tenant-test", BranchId = BranchId, ProductId = ProductId,
            BatchCode = todayVn.AddDays(-5).ToString("yyyyMMdd"), ExpiryDate = todayVn.AddDays(-5), QuantityOnHand = 10m
        };
        var detailExpired = new GoodsReceiptDetail
        {
            Id = Guid.NewGuid(), GoodsReceiptId = receipt.Id, ProductId = ProductId, Product = product,
            UnitName = "Hộp", ConversionRate = 1m, ReceivedQty = 10m, UnitPrice = 8_000m, LineAmount = 80_000m,
            PurchaseUnitCost = 8_000m, BranchStockId = stockExpired.Id, BatchCode = "LOT-EXPIRED", ExpiryDate = stockExpired.ExpiryDate
        };
        detailNormal.ExpiryDate = todayVn.AddDays(3); // Cận hạn
        stockNormal.ExpiryDate = detailNormal.ExpiryDate;
        receipt.Lines.Add(detailExpired);

        GoodsReceiptReturn? savedReturn = null;
        var savedDebts = new List<SupplierDebtHistory>();

        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stockNormal, stockExpired });
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetSupplierCurrentDebtAsync(SupplierId, BranchId, It.IsAny<CancellationToken>())).ReturnsAsync(200_000m);
        receiptRepo.Setup(x => x.AddDebtHistoriesAsync(It.IsAny<IEnumerable<SupplierDebtHistory>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<SupplierDebtHistory>, CancellationToken>((e, _) => savedDebts.AddRange(e)).Returns(Task.CompletedTask);

        var returnRepo = new Mock<IGoodsReceiptReturnRepository>();
        returnRepo.Setup(x => x.GetReturnedBaseQtyByDetailIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, decimal>());
        returnRepo.Setup(x => x.AddAsync(It.IsAny<GoodsReceiptReturn>(), It.IsAny<CancellationToken>()))
            .Callback<GoodsReceiptReturn, CancellationToken>((e, _) => savedReturn = e).Returns(Task.CompletedTask);
        returnRepo.Setup(x => x.GetByIdWithDetailsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => savedReturn);

        var cashAccount = new FinanceAccount { Id = Guid.NewGuid(), BranchId = BranchId, AccountType = FinanceAccountType.Safe };
        var cashbook = new Mock<ICashbookService>();
        cashbook.Setup(x => x.ResolveDisbursementAccountAsync(BranchId, "CASH", null, It.IsAny<CancellationToken>())).ReturnsAsync(cashAccount);

        var service = new GoodsReceiptReturnService(
            returnRepo.Object, receiptRepo.Object, CreateUnitOfWorkMock().Object, CreateTenantContextMock().Object, cashbook.Object);

        // Lô cận hạn: 10 hộp @ 6.000đ = 60.000đ; Lô hết hạn: 10 hộp @ 3.000đ = 30.000đ -> Tổng NCC bù = 90.000đ, hoàn ngay 40.000đ, trừ nợ 50.000đ
        var dto = await service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = receipt.Id,
            RefundAmount = 40_000m,
            RefundMethod = "CASH",
            Lines = new()
            {
                new() { GoodsReceiptDetailId = detailNormal.Id, ReturnQty = 10m, ReturnUnitPrice = 6_000m },
                new() { GoodsReceiptDetailId = detailExpired.Id, ReturnQty = 10m, ReturnUnitPrice = 3_000m }
            }
        });

        Assert.Equal(10m, stockNormal.QuantityOnHand);
        Assert.Equal(0m, stockExpired.QuantityOnHand);
        Assert.Equal(9_000m, product.CostPrice); // Giá vốn bình quân hiện tại không bị méo
        Assert.Equal(90_000m, dto.TotalReturnAmount);
        Assert.Equal(180_000m, dto.TotalInventoryOutValue); // 20 hộp * UnitCost 9.000đ
        Assert.Equal(90_000m, dto.TotalLossAmount);         // 180.000 - 90.000
        Assert.Equal(50_000m, dto.DebtAdjustmentAmount);    // 90.000 - 40.000
        Assert.Equal(2, savedDebts.Count);
        Assert.Equal(150_000m, savedDebts[1].BalanceAfter); // 200k - 90k + 40k
    }

    [Fact]
    public async Task CreateReturn_NegativeReturnUnitPriceOrRefundExceedsTotal_ShouldThrowValidationError()
    {
        var (receipt, detail, stock, product) = BuildCompletedReceiptFixture(
            receivedQty: 20m, purchaseUnitCost: 8_000m, stockQtyOnHand: 20m, productCostPrice: 8_000m);

        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        var returnRepo = new Mock<IGoodsReceiptReturnRepository>();
        returnRepo.Setup(x => x.GetReturnedBaseQtyByDetailIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, decimal>());

        var service = new GoodsReceiptReturnService(
            returnRepo.Object, receiptRepo.Object, CreateUnitOfWorkMock().Object, CreateTenantContextMock().Object);

        // 1) Giá trả âm
        var negEx = await Assert.ThrowsAsync<BusinessException>(() => service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = receipt.Id,
            Lines = new() { new() { GoodsReceiptDetailId = detail.Id, ReturnQty = 5m, ReturnUnitPrice = -100m } }
        }));
        Assert.Equal("VALIDATION_ERROR", negEx.ErrorCode);

        // 2) Tiền hoàn vượt tổng tiền NCC đồng ý bù (5 * 3.000 = 15.000 nhưng nhập RefundAmount = 20.000)
        var refundEx = await Assert.ThrowsAsync<BusinessException>(() => service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = receipt.Id,
            RefundAmount = 20_000m,
            RefundMethod = "CASH",
            Lines = new() { new() { GoodsReceiptDetailId = detail.Id, ReturnQty = 5m, ReturnUnitPrice = 3_000m } }
        }));
        Assert.Equal("VALIDATION_ERROR", refundEx.ErrorCode);
    }

    [Fact]
    public async Task CreateReturn_ConcurrentSerializationConflictAndRollbackOnCashbookFailure_ShouldRetryAndNeverCommitPartial()
    {
        var (receipt, detail, stock, product) = BuildCompletedReceiptFixture(
            receivedQty: 10m, purchaseUnitCost: 8_000m, stockQtyOnHand: 10m, productCostPrice: 8_000m);

        GoodsReceiptReturn? savedReturn = null;
        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetSupplierCurrentDebtAsync(SupplierId, BranchId, It.IsAny<CancellationToken>())).ReturnsAsync(80_000m);

        var returnRepo = new Mock<IGoodsReceiptReturnRepository>();
        returnRepo.Setup(x => x.GetReturnedBaseQtyByDetailIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, decimal>());
        returnRepo.Setup(x => x.AddAsync(It.IsAny<GoodsReceiptReturn>(), It.IsAny<CancellationToken>()))
            .Callback<GoodsReceiptReturn, CancellationToken>((e, _) => savedReturn = e).Returns(Task.CompletedTask);
        returnRepo.Setup(x => x.GetByIdWithDetailsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => savedReturn);

        // Case A: Xung đột đồng thời (40001) lần 1 -> tự retry và thành công ở lần 2
        var attempt = 0;
        var uowRetry = CreateUnitOfWorkMock();
        uowRetry.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                if (++attempt == 1)
                    throw new InvalidOperationException("40001: could not serialize access due to concurrent update");
                return Task.FromResult(1);
            });

        var serviceRetry = new GoodsReceiptReturnService(
            returnRepo.Object, receiptRepo.Object, uowRetry.Object, CreateTenantContextMock().Object);
        var okDto = await serviceRetry.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = receipt.Id,
            Lines = new() { new() { GoodsReceiptDetailId = detail.Id, ReturnQty = 4m, ReturnUnitPrice = 6_000m } }
        });
        Assert.Equal(2, attempt);
        Assert.Equal(24_000m, okDto.TotalReturnAmount);

        // Case B: Cashbook lỗi giữa chừng -> ném lỗi và KHÔNG gọi SaveChangesAsync (rollback toàn bộ transaction)
        var uowRollback = CreateUnitOfWorkMock();
        var cashAccount = new FinanceAccount { Id = Guid.NewGuid(), BranchId = BranchId, AccountType = FinanceAccountType.Safe };
        var failingCashbook = new Mock<ICashbookService>();
        failingCashbook.Setup(x => x.ResolveDisbursementAccountAsync(BranchId, "CASH", null, It.IsAny<CancellationToken>())).ReturnsAsync(cashAccount);
        failingCashbook.Setup(x => x.ReceiveCashAsync(It.IsAny<Guid>(), It.IsAny<FinanceAccountType>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Cashbook DB error"));

        var serviceRollback = new GoodsReceiptReturnService(
            returnRepo.Object, receiptRepo.Object, uowRollback.Object, CreateTenantContextMock().Object, failingCashbook.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(() => serviceRollback.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = receipt.Id,
            RefundAmount = 10_000m,
            RefundMethod = "CASH",
            Lines = new() { new() { GoodsReceiptDetailId = detail.Id, ReturnQty = 2m, ReturnUnitPrice = 5_000m } }
        }));
        uowRollback.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task PnLReportRepository_GetShrinkageLossAsync_ShouldReflectGoodsReceiptReturnValuationLoss()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"pnl-return-loss-{Guid.NewGuid()}")
            .Options;

        var nowUtc = DateTime.UtcNow;
        await using var db = new AppDbContext(options, CreateTenantContextMock().Object);
        db.GoodsReceiptReturns.Add(new GoodsReceiptReturn
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-test",
            Code = "GRR-20261206-0099",
            GoodsReceiptId = Guid.NewGuid(),
            BranchId = BranchId,
            SupplierId = SupplierId,
            Status = "COMPLETED",
            TotalReturnAmount = 60_000m,
            CreatedAt = nowUtc,
            Lines = new List<GoodsReceiptReturnDetail>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    TenantId = "tenant-test",
                    GoodsReceiptDetailId = Guid.NewGuid(),
                    ProductId = ProductId,
                    UnitName = "Hộp",
                    ConversionRate = 1m,
                    ReturnQty = 20m,
                    UnitCost = 8_000m,        // InventoryOutValue = 160.000đ
                    ReturnUnitPrice = 3_000m, // NCC đồng ý bù 3.000đ/hộp
                    LineAmount = 60_000m      // LossAmount = 100.000đ
                }
            }
        });
        await db.SaveChangesAsync();

        var repo = new StoreOwnerDashboardRepository(db);
        var loss = await repo.GetShrinkageLossAsync(BranchId, new HashSet<Guid> { BranchId }, nowUtc.AddDays(-1), nowUtc.AddDays(1));

        Assert.Equal(100_000m, loss);
    }

    [Fact]
    public async Task Case14_MultipleReturnsRoundingResidual_FinalReturnAtOriginalPriceShouldCloseToExactNetCost()
    {
        // Nhập 3 SP tổng giá trị sau giảm giá = 10.000đ -> PurchaseUnitCost = 3.333,3333đ
        var (receipt, detail, stock, product) = BuildCompletedReceiptFixture(
            receivedQty: 3m, conversionRate: 1m, purchaseUnitCost: 3_333.3333m, stockQtyOnHand: 3m, productCostPrice: 3_333.3333m);
        detail.LineAmount = 10_000m;
        receipt.SubTotal = 10_000m;
        receipt.GrandTotal = 10_000m;

        var returns = new List<GoodsReceiptReturn>();
        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetByIdWithDetailsAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetSupplierCurrentDebtAsync(SupplierId, BranchId, It.IsAny<CancellationToken>())).ReturnsAsync(10_000m);

        var returnRepo = new Mock<IGoodsReceiptReturnRepository>();
        returnRepo.Setup(x => x.AddAsync(It.IsAny<GoodsReceiptReturn>(), It.IsAny<CancellationToken>()))
            .Callback<GoodsReceiptReturn, CancellationToken>((r, _) => returns.Add(r)).Returns(Task.CompletedTask);
        returnRepo.Setup(x => x.GetByIdWithDetailsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => returns.FirstOrDefault(r => r.Id == id));
        returnRepo.Setup(x => x.GetReturnedTotalsByDetailIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new Dictionary<Guid, (decimal BaseQty, decimal Amount)>
            {
                [detail.Id] = (
                    returns.SelectMany(r => r.Lines).Sum(l => l.ReturnQty * l.ConversionRate),
                    returns.SelectMany(r => r.Lines).Sum(l => l.LineAmount))
            });

        var service = new GoodsReceiptReturnService(
            returnRepo.Object, receiptRepo.Object, CreateUnitOfWorkMock().Object, CreateTenantContextMock().Object);

        var r1 = await service.CreateAsync(new CreateGoodsReceiptReturnRequest { GoodsReceiptId = receipt.Id, Lines = new() { new() { GoodsReceiptDetailId = detail.Id, ReturnQty = 1m } } });
        var r2 = await service.CreateAsync(new CreateGoodsReceiptReturnRequest { GoodsReceiptId = receipt.Id, Lines = new() { new() { GoodsReceiptDetailId = detail.Id, ReturnQty = 1m } } });
        var r3 = await service.CreateAsync(new CreateGoodsReceiptReturnRequest { GoodsReceiptId = receipt.Id, Lines = new() { new() { GoodsReceiptDetailId = detail.Id, ReturnQty = 1m } } });

        Assert.Equal(3_333.33m, r1.TotalReturnAmount);
        Assert.Equal(3_333.33m, r2.TotalReturnAmount);
        Assert.Equal(3_333.34m, r3.TotalReturnAmount);
        Assert.Equal(10_000.00m, r1.TotalReturnAmount + r2.TotalReturnAmount + r3.TotalReturnAmount);
        Assert.Equal(0m, stock.QuantityOnHand);
    }

    [Fact]
    public async Task StandaloneReturn_MultiBatchProduct_ShouldDeductExactSelectedBatchesAndRecordDebt()
    {
        var product = new Product
        {
            Id = ProductId,
            TenantId = "tenant-test",
            BranchId = BranchId,
            ProductCode = "SP-BATCH",
            Name = "Sữa tươi 1L",
            BaseUnit = "Hộp",
            CostPrice = 20_000m,
            HasBatches = true,
            SellRawByWeight = false
        };

        var stockA = new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-test",
            BranchId = BranchId,
            ProductId = ProductId,
            BatchCode = "20261215",
            ExpiryDate = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc),
            QuantityOnHand = 10m
        };
        var stockB = new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-test",
            BranchId = BranchId,
            ProductId = ProductId,
            BatchCode = "20270120",
            ExpiryDate = new DateTime(2027, 1, 20, 0, 0, 0, DateTimeKind.Utc),
            QuantityOnHand = 8m
        };

        GoodsReceiptReturn? saved = null;
        var debtEntries = new List<SupplierDebtHistory>();

        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stockA, stockB });
        receiptRepo.Setup(x => x.GetSupplierCurrentDebtAsync(SupplierId, BranchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(500_000m);
        receiptRepo.Setup(x => x.AddDebtHistoriesAsync(It.IsAny<IEnumerable<SupplierDebtHistory>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<SupplierDebtHistory>, CancellationToken>((entries, _) => debtEntries.AddRange(entries))
            .Returns(Task.CompletedTask);

        var returnRepo = new Mock<IGoodsReceiptReturnRepository>();
        returnRepo.Setup(x => x.GetSupplierStockAllowancesAsync(
                BranchId,
                SupplierId,
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, SupplierStockAllowance>
            {
                [stockA.Id] = new(10m, 0m, 18_000m),
                [stockB.Id] = new(8m, 0m, 20_000m)
            });
        returnRepo.Setup(x => x.AddAsync(It.IsAny<GoodsReceiptReturn>(), It.IsAny<CancellationToken>()))
            .Callback<GoodsReceiptReturn, CancellationToken>((r, _) => saved = r)
            .Returns(Task.CompletedTask);
        returnRepo.Setup(x => x.GetByIdWithDetailsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => saved);

        var service = new GoodsReceiptReturnService(
            returnRepo.Object, receiptRepo.Object, CreateUnitOfWorkMock().Object, CreateTenantContextMock().Object);

        var result = await service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = null,
            BranchId = BranchId,
            SupplierId = SupplierId,
            RefundAmount = 40_000m,
            RefundMethod = "CASH",
            Note = "Trả 2 lô cận hạn",
            Lines = new()
            {
                new() { ProductId = ProductId, BranchStockId = stockA.Id, ReturnQty = 3m, ReturnUnitPrice = 18_000m },
                new() { ProductId = ProductId, BranchStockId = stockB.Id, ReturnQty = 2m, ReturnUnitPrice = 20_000m }
            }
        });

        Assert.Null(result.GoodsReceiptId);
        Assert.Equal(94_000m, result.TotalReturnAmount); // 3*18k + 2*20k
        Assert.Equal(40_000m, result.RefundAmount);
        Assert.Equal(54_000m, result.DebtAdjustmentAmount);
        Assert.Equal(7m, stockA.QuantityOnHand);
        Assert.Equal(6m, stockB.QuantityOnHand);
        Assert.Equal(2, result.Lines.Count);
        Assert.All(result.Lines, l => Assert.Null(l.GoodsReceiptDetailId));
        Assert.Equal(2, debtEntries.Count);
        Assert.Equal(406_000m, debtEntries[0].BalanceAfter);
        Assert.Equal(446_000m, debtEntries[1].BalanceAfter);
    }

    [Fact]
    public async Task StandaloneReturn_BatchTrackedWithoutBranchStockId_ShouldThrowBatchRequired()
    {
        var product = new Product
        {
            Id = ProductId,
            TenantId = "tenant-test",
            BranchId = BranchId,
            ProductCode = "SP-BATCH",
            Name = "Sữa tươi 1L",
            BaseUnit = "Hộp",
            CostPrice = 20_000m,
            HasBatches = true
        };

        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetBranchStocksByBranchAndProductsAsync(BranchId, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock>());

        var service = new GoodsReceiptReturnService(
            new Mock<IGoodsReceiptReturnRepository>().Object,
            receiptRepo.Object,
            CreateUnitOfWorkMock().Object,
            CreateTenantContextMock().Object);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = null,
            BranchId = BranchId,
            SupplierId = SupplierId,
            Lines = new() { new() { ProductId = ProductId, ReturnQty = 2m } }
        }));

        Assert.Equal("BATCH_REQUIRED", ex.ErrorCode);
    }

    [Fact]
    public async Task StandaloneReturn_ExceedingBatchStock_ShouldThrowInsufficientStock()
    {
        var product = new Product
        {
            Id = ProductId,
            TenantId = "tenant-test",
            BranchId = BranchId,
            ProductCode = "SP-BATCH",
            Name = "Sữa tươi 1L",
            BaseUnit = "Hộp",
            CostPrice = 20_000m,
            HasBatches = true
        };
        var stock = new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-test",
            BranchId = BranchId,
            ProductId = ProductId,
            BatchCode = "20261215",
            ExpiryDate = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc),
            QuantityOnHand = 4m
        };

        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });

        var returnRepo = new Mock<IGoodsReceiptReturnRepository>();
        returnRepo.Setup(x => x.GetSupplierStockAllowancesAsync(
                BranchId,
                SupplierId,
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, SupplierStockAllowance>
            {
                [stock.Id] = new(10m, 0m, 20_000m)
            });

        var service = new GoodsReceiptReturnService(
            returnRepo.Object,
            receiptRepo.Object,
            CreateUnitOfWorkMock().Object,
            CreateTenantContextMock().Object);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = null,
            BranchId = BranchId,
            SupplierId = SupplierId,
            Lines = new() { new() { ProductId = ProductId, BranchStockId = stock.Id, ReturnQty = 5m } }
        }));

        Assert.Equal("INSUFFICIENT_STOCK_FOR_RETURN", ex.ErrorCode);
    }

    [Fact]
    public async Task StandaloneReturn_StockNotFromSelectedSupplier_ShouldThrowStockNotFromSupplier()
    {
        var product = new Product
        {
            Id = ProductId,
            TenantId = "tenant-test",
            BranchId = BranchId,
            ProductCode = "SP-OTHER-SUP",
            Name = "Sữa tươi NCC khác",
            BaseUnit = "Hộp",
            CostPrice = 20_000m,
            HasBatches = true
        };
        var stock = new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-test",
            BranchId = BranchId,
            ProductId = ProductId,
            BatchCode = "20261220",
            ExpiryDate = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc),
            QuantityOnHand = 10m
        };

        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stock });

        var returnRepo = new Mock<IGoodsReceiptReturnRepository>();
        // NCC đang chọn chưa từng nhập lô này
        returnRepo.Setup(x => x.GetSupplierStockAllowancesAsync(
                BranchId,
                SupplierId,
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, SupplierStockAllowance>());

        var service = new GoodsReceiptReturnService(
            returnRepo.Object,
            receiptRepo.Object,
            CreateUnitOfWorkMock().Object,
            CreateTenantContextMock().Object);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = null,
            BranchId = BranchId,
            SupplierId = SupplierId,
            Lines = new() { new() { ProductId = ProductId, BranchStockId = stock.Id, ReturnQty = 2m } }
        }));

        Assert.Equal("STOCK_NOT_FROM_SUPPLIER", ex.ErrorCode);
    }

    [Fact]
    public async Task StandaloneReturn_ExceedsSupplierImportAllowanceOnSharedBatch_ShouldThrowReturnQtyExceedsSupplierImport()
    {
        // Cùng 1 lô HSD tồn 10 hộp (NCC A nhập 5 hộp, NCC B nhập 5 hộp) -> trả cho NCC A tối đa 5 hộp (trả 6 bị chặn)
        var product = new Product
        {
            Id = ProductId,
            TenantId = "tenant-test",
            BranchId = BranchId,
            ProductCode = "SP-SHARED",
            Name = "Sữa tươi gộp lô",
            BaseUnit = "Hộp",
            CostPrice = 20_000m,
            HasBatches = true
        };
        var sharedStock = new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-test",
            BranchId = BranchId,
            ProductId = ProductId,
            BatchCode = "20261230",
            ExpiryDate = new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc),
            QuantityOnHand = 10m
        };

        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { sharedStock });

        var returnRepo = new Mock<IGoodsReceiptReturnRepository>();
        returnRepo.Setup(x => x.GetSupplierStockAllowancesAsync(
                BranchId,
                SupplierId,
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, SupplierStockAllowance>
            {
                [sharedStock.Id] = new(ImportedBaseQty: 5m, ReturnedBaseQty: 0m, LatestPurchaseUnitCost: 19_500m)
            });

        var service = new GoodsReceiptReturnService(
            returnRepo.Object,
            receiptRepo.Object,
            CreateUnitOfWorkMock().Object,
            CreateTenantContextMock().Object);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = null,
            BranchId = BranchId,
            SupplierId = SupplierId,
            Lines = new() { new() { ProductId = ProductId, BranchStockId = sharedStock.Id, ReturnQty = 6m } }
        }));

        Assert.Equal("RETURN_QTY_EXCEEDS_SUPPLIER_IMPORT", ex.ErrorCode);
    }

    [Fact]
    public async Task StandaloneReturn_ConcurrentStockUpdate_ShouldIncrementRowVersionAndRetryOnConcurrencyException()
    {
        var product = new Product
        {
            Id = ProductId,
            TenantId = "tenant-test",
            BranchId = BranchId,
            ProductCode = "SP-RACE",
            Name = "Sữa tươi Race",
            BaseUnit = "Hộp",
            CostPrice = 20_000m,
            HasBatches = true
        };
        var stockId = Guid.NewGuid();
        var attempt = 0;
        var currentStock = new BranchStock
        {
            Id = stockId,
            TenantId = "tenant-test",
            BranchId = BranchId,
            ProductId = ProductId,
            BatchCode = "20261215",
            ExpiryDate = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc),
            QuantityOnHand = 10m,
            RowVersion = 1
        };

        GoodsReceiptReturn? saved = null;
        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new List<BranchStock> { currentStock });
        receiptRepo.Setup(x => x.GetSupplierCurrentDebtAsync(SupplierId, BranchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(100_000m);

        var returnRepo = new Mock<IGoodsReceiptReturnRepository>();
        returnRepo.Setup(x => x.GetSupplierStockAllowancesAsync(
                BranchId, SupplierId, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, SupplierStockAllowance> { [stockId] = new(10m, 0m, 20_000m) });
        returnRepo.Setup(x => x.AddAsync(It.IsAny<GoodsReceiptReturn>(), It.IsAny<CancellationToken>()))
            .Callback<GoodsReceiptReturn, CancellationToken>((r, _) => saved = r)
            .Returns(Task.CompletedTask);
        returnRepo.Setup(x => x.GetByIdWithDetailsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => saved);

        var uow = CreateUnitOfWorkMock();
        uow.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                attempt++;
                if (attempt == 1)
                {
                    // Giả lập POS vừa bán mất 4 hộp (tồn mới = 6, RowVersion = 2) -> ném DbUpdateConcurrencyException
                    currentStock = new BranchStock
                    {
                        Id = stockId,
                        TenantId = "tenant-test",
                        BranchId = BranchId,
                        ProductId = ProductId,
                        BatchCode = "20261215",
                        ExpiryDate = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc),
                        QuantityOnHand = 6m,
                        RowVersion = 2
                    };
                    throw new DbUpdateConcurrencyException("POS vừa cập nhật BranchStock đồng thời.");
                }
                return 1;
            });

        var service = new GoodsReceiptReturnService(
            returnRepo.Object, receiptRepo.Object, uow.Object, CreateTenantContextMock().Object);

        // Yêu cầu trả 5 hộp -> lần 1 gặp concurrency (tồn cũ 10), retry lần 2 đọc tồn mới = 6 (vẫn đủ) -> thành công & tăng RowVersion = 3
        var result = await service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = null,
            BranchId = BranchId,
            SupplierId = SupplierId,
            Lines = new() { new() { ProductId = ProductId, BranchStockId = stockId, ReturnQty = 5m } }
        });

        Assert.Equal(2, attempt);
        Assert.Equal(1m, currentStock.QuantityOnHand);
        Assert.Equal(3, currentStock.RowVersion);
        Assert.Equal(100_000m, result.TotalReturnAmount);
    }

    [Fact]
    public async Task StandaloneReturn_MultipleShortageBatches_ShouldReportAllShortagesInSingleError()
    {
        var product = new Product
        {
            Id = ProductId,
            TenantId = "tenant-test",
            BranchId = BranchId,
            ProductCode = "SP-MULTI",
            Name = "Sữa nhiều lô",
            BaseUnit = "Hộp",
            CostPrice = 20_000m,
            HasBatches = true
        };
        var stockA = new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-test",
            BranchId = BranchId,
            ProductId = ProductId,
            BatchCode = "LOT-A",
            ExpiryDate = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc),
            QuantityOnHand = 2m
        };
        var stockB = new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-test",
            BranchId = BranchId,
            ProductId = ProductId,
            BatchCode = "LOT-B",
            ExpiryDate = new DateTime(2026, 12, 25, 0, 0, 0, DateTimeKind.Utc),
            QuantityOnHand = 1m
        };

        var receiptRepo = new Mock<IGoodsReceiptRepository>();
        receiptRepo.Setup(x => x.GetProductsWithUnitsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Product> { [ProductId] = product });
        receiptRepo.Setup(x => x.GetBranchStocksByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BranchStock> { stockA, stockB });

        var returnRepo = new Mock<IGoodsReceiptReturnRepository>();
        returnRepo.Setup(x => x.GetSupplierStockAllowancesAsync(
                BranchId, SupplierId, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, SupplierStockAllowance>
            {
                [stockA.Id] = new(10m, 0m, 20_000m),
                [stockB.Id] = new(10m, 0m, 20_000m)
            });

        var service = new GoodsReceiptReturnService(
            returnRepo.Object, receiptRepo.Object, CreateUnitOfWorkMock().Object, CreateTenantContextMock().Object);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateAsync(new CreateGoodsReceiptReturnRequest
        {
            GoodsReceiptId = null,
            BranchId = BranchId,
            SupplierId = SupplierId,
            Lines = new()
            {
                new() { ProductId = ProductId, BranchStockId = stockA.Id, ReturnQty = 5m },
                new() { ProductId = ProductId, BranchStockId = stockB.Id, ReturnQty = 4m }
            }
        }));

        Assert.Equal("INSUFFICIENT_STOCK_FOR_RETURN", ex.ErrorCode);
        Assert.Contains("LOT-A", ex.Message);
        Assert.Contains("LOT-B", ex.Message);
    }
}
