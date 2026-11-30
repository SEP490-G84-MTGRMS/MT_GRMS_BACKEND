using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Moq;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.GoodsReceipts;
using MT_GRMS.Application.Inventory.SupplierVisits;
using MT_GRMS.Application.SupplierReturns;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Identity;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Services;
using Xunit;

namespace MT_GRMS.UnitTests;

public class SupplierDirectVisitServiceTests
{
    private const string TenantId = "tenant-single-01";

    private static (
        AppDbContext Db,
        SupplierDirectVisitService Service,
        Branch Branch,
        Supplier SupplierA,
        Supplier SupplierB,
        Product MilkProduct,
        BranchStock NearExpiryStockA) CreateFixture(
            bool addSecondActiveBranch = false,
            ICashbookService? cashbookService = null,
            string role = "STORE_OWNER",
            Guid? employeeBranchIdOverride = null)
    {
        var branch1Id = employeeBranchIdOverride ?? Guid.NewGuid();
        var tenantCtx = new Mock<ITenantContext>();
        tenantCtx.SetupGet(x => x.CurrentTenantId).Returns(TenantId);
        tenantCtx.SetupGet(x => x.CurrentRole).Returns(role);
        tenantCtx.SetupGet(x => x.CurrentUserId).Returns(Guid.Empty);
        tenantCtx.SetupGet(x => x.CurrentBranchId).Returns(
            string.Equals(role, "EMPLOYEE", StringComparison.OrdinalIgnoreCase) ? branch1Id : (Guid?)null);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"SupplierVisitTests_{Guid.NewGuid():N}")
            .Options;

        var db = new AppDbContext(options, tenantCtx.Object);

        db.Users.Add(new User
        {
            Id = "usr_store_owner",
            Email = "owner@test.local",
            FullName = "Chủ tiệm",
            PasswordHash = "hash"
        });

        var branch1 = new Branch
        {
            Id = branch1Id,
            TenantId = TenantId,
            BranchCode = "CH-01",
            Name = "Tạp hóa Minh Đức",
            IsActive = true
        };
        db.Branches.Add(branch1);

        if (addSecondActiveBranch)
        {
            db.Branches.Add(new Branch
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchCode = "CH-02",
                Name = "Chi nhánh 2",
                IsActive = true
            });
        }

        var supplierA = new Supplier
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            Code = "NCC-VNM",
            Name = "Vinamilk Sales",
            SupplierType = SupplierType.Goods,
            Status = SupplierStatus.Active,
            CurrentDebt = 500_000m,
            PaymentTermDays = 15
        };
        var supplierB = new Supplier
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            Code = "NCC-TH",
            Name = "TH True Milk",
            SupplierType = SupplierType.Goods,
            Status = SupplierStatus.Active,
            CurrentDebt = 0m
        };
        db.Suppliers.AddRange(supplierA, supplierB);

        var milk = new Product
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            CategoryId = Guid.NewGuid(),
            ProductCode = "SUA-VNM-180",
            Name = "Sữa tươi Vinamilk 180ml",
            BaseUnit = "Hộp",
            MinStock = 20m,
            MaxStock = 200m,
            SellingPrice = 8500m,
            HasBatches = true,
            NearExpiryThresholdDays = 20,
            Status = ProductStatus.Active
        };
        db.Products.Add(milk);

        // Giá sỉ theo thùng 48 hộp = 288,000đ -> 6,000đ / Hộp
        db.SupplierProducts.Add(new SupplierProduct
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            SupplierId = supplierA.Id,
            ProductId = milk.Id,
            DeliveryUoM = "Thùng",
            ConversionRate = 48m,
            AgreedWholesalePrice = 288_000m,
            Status = SupplierProductStatus.Active
        });

        // Cùng SKU cũng từng nhập từ NCC B với giá khác (5,500đ) -> kiểm tra cảnh báo đa NCC & không lộ giá NCC B
        db.SupplierProducts.Add(new SupplierProduct
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            SupplierId = supplierB.Id,
            ProductId = milk.Id,
            DeliveryUoM = "Hộp",
            ConversionRate = 1m,
            AgreedWholesalePrice = 5_500m,
            Status = SupplierProductStatus.Active
        });

        var todayVn = DateTime.UtcNow.AddHours(7).Date;
        var stockA = new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch1.Id,
            ProductId = milk.Id,
            SupplierId = supplierA.Id,
            BatchCode = "BAT-OLD-A",
            ExpiryDate = todayVn.AddDays(7),
            QuantityOnHand = 12m,
            QuantityReserved = 2m,
            QuantityQuarantined = 1m,
            LandedCostPerUnit = 6_000m,
            Status = "Active"
        };
        var stockB = new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch1.Id,
            ProductId = milk.Id,
            SupplierId = supplierB.Id,
            BatchCode = "BAT-OLD-B",
            ExpiryDate = todayVn.AddDays(5),
            QuantityOnHand = 5m,
            LandedCostPerUnit = 5_500m,
            Status = "Active"
        };
        db.BranchStocks.AddRange(stockA, stockB);
        db.SaveChanges();

        var grnRepo = new Mock<IGoodsReceiptRepository>();
        var grnSeq = 0;
        grnRepo.Setup(r => r.GenerateCodeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => $"GRN-TEST-{++grnSeq:D3}");
        grnRepo.Setup(r => r.UserExistsAsync("usr_store_owner", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var rtvRepo = new Mock<ISupplierReturnRepository>();
        var rtvSeq = 0;
        rtvRepo.Setup(r => r.GenerateCodeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => $"RTV-TEST-{++rtvSeq:D3}");

        var uow = new UnitOfWork(db);
        var service = new SupplierDirectVisitService(db, uow, tenantCtx.Object, grnRepo.Object, rtvRepo.Object, cashbookService);

        return (db, service, branch1, supplierA, supplierB, milk, stockA);
    }

    [Fact]
    public async Task Eligibility_MultiBranchTenant_AllowsDirectVisit_AndReturnsBranches()
    {
        var (db, service, branch1, supplierA, _, _, _) = CreateFixture(addSecondActiveBranch: true);
        var branch2 = db.Branches.First(b => b.Id != branch1.Id);

        var eligibility = await service.GetEligibilityAsync();
        Assert.False(eligibility.IsSingleBranchTenant);
        Assert.True(eligibility.IsEligible);
        Assert.Equal(2, eligibility.ActiveBranchCount);
        Assert.NotNull(eligibility.Branches);
        Assert.Equal(2, eligibility.Branches!.Count);
        Assert.NotEmpty(eligibility.Suppliers);

        var scope1 = await service.GetSupplierScopeAsync(supplierA.Id, branch1.Id);
        Assert.Equal(branch1.Id, scope1.BranchId);

        var scope2 = await service.GetSupplierScopeAsync(supplierA.Id, branch2.Id);
        Assert.Equal(branch2.Id, scope2.BranchId);
    }

    [Fact]
    public async Task Eligibility_Employee_ScopedToAssignedBranchOnly()
    {
        var (db, service, branch1, supplierA, _, _, _) = CreateFixture(
            addSecondActiveBranch: true,
            role: "EMPLOYEE");
        var branch2 = db.Branches.First(b => b.Id != branch1.Id);

        var eligibility = await service.GetEligibilityAsync();
        Assert.True(eligibility.IsEligible);
        Assert.Single(eligibility.Branches!);
        Assert.Equal(branch1.Id, eligibility.Branches![0].Id);
        Assert.Equal(branch1.Id, eligibility.SingleBranchId);
        Assert.NotEmpty(eligibility.Suppliers);

        var ownScope = await service.GetSupplierScopeAsync(supplierA.Id, branch1.Id);
        Assert.Equal(branch1.Id, ownScope.BranchId);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.GetSupplierScopeAsync(supplierA.Id, branch2.Id));
        Assert.Equal("FORBIDDEN", ex.ErrorCode);
    }

    [Fact]
    public async Task GetSupplierScope_StrictSupplierIsolation_ComputesMaxReturnableAndAgreedUnitCost()
    {
        var (_, service, _, supplierA, _, milk, stockA) = CreateFixture();

        var scope = await service.GetSupplierScopeAsync(supplierA.Id);

        // Available toàn chi nhánh cho milk = (12-2-1) + 5 = 14 <= MinStock(20) -> nằm trong LowStockItems
        var lowItem = Assert.Single(scope.LowStockItems);
        Assert.Equal(milk.Id, lowItem.ProductId);
        Assert.Equal(6_000m, lowItem.AgreedUnitPrice); // 288,000 / 48, không lộ giá 5,500 của NCC B

        // Chỉ trả về lô của NCC A (loại trừ BAT-OLD-B của NCC B), MaxReturnable = 12 - 2 - 1 = 9
        var nearBatch = Assert.Single(scope.NearExpiryBatches);
        Assert.Equal(stockA.Id, nearBatch.BranchStockId);
        Assert.Equal("BAT-OLD-A", nearBatch.BatchCode);
        Assert.Equal(9m, nearBatch.MaxReturnableQty);
        Assert.True(nearBatch.HasMultipleSuppliers);
    }

    [Fact]
    public async Task ExportAndImportExcel_RoundTrip_ValidatesSignatureAndCalculatesFinancials()
    {
        var (_, service, _, supplierA, supplierB, milk, stockA) = CreateFixture();

        var excel = await service.ExportExcelTemplateAsync(new ExportSupplierVisitExcelRequest
        {
            SupplierId = supplierA.Id,
            RestockProductIds = [milk.Id],
            ExchangeBranchStockIds = [stockA.Id]
        });

        Assert.NotEmpty(excel.Content);
        Assert.Contains("NCC-VNM", excel.FileName);

        // Sales điền dữ liệu vào file Excel
        using var editedStream = new MemoryStream();
        using (var wb = new XLWorkbook(new MemoryStream(excel.Content)))
        {
            var ws = wb.Worksheet(SupplierDirectVisitService.MainSheetName);
            // Dòng 4: RESTOCK 20 hộp x 6,000đ, HSD +120 ngày
            ws.Cell(4, 9).Value = 20;
            ws.Cell(4, 10).Value = 6000;
            ws.Cell(4, 11).Value = DateTime.UtcNow.AddDays(120).ToString("yyyy-MM-dd");

            // Dòng 5: EXCHANGE thu hồi 8 hộp, giao bù 8 hộp HSD +90 ngày, phụ thu đổi hàng +4,000đ
            ws.Cell(5, 12).Value = 8;
            ws.Cell(5, 13).Value = 8;
            ws.Cell(5, 14).Value = DateTime.UtcNow.AddDays(90).ToString("yyyy-MM-dd");
            ws.Cell(5, 15).Value = 4000;

            wb.SaveAs(editedStream);
        }

        // Import đúng NCC A -> hợp lệ
        editedStream.Position = 0;
        var preview = await service.PreviewExcelImportAsync(supplierA.Id, null, editedStream);
        Assert.True(preview.CanConfirm);
        Assert.Equal(0, preview.ErrorCount);
        Assert.Equal(120_000m, preview.Summary.TotalRestockAmount);
        Assert.Equal(4_000m, preview.Summary.TotalExchangeAdjustment);
        Assert.Equal(124_000m, preview.Summary.NetPayableAmount);

        // Thử import nhầm sang NCC B -> bị chặn bởi _meta
        editedStream.Position = 0;
        var wrongSupPreview = await service.PreviewExcelImportAsync(supplierB.Id, null, editedStream);
        Assert.False(wrongSupPreview.CanConfirm);
        Assert.True(wrongSupPreview.ErrorCount > 0);
    }

    [Fact]
    public async Task PreviewLines_BlocksExcessReturnAndMissingExpiry()
    {
        var (_, service, _, supplierA, _, milk, stockA) = CreateFixture();

        var preview = await service.PreviewLinesAsync(new PreviewSupplierVisitLinesRequest
        {
            SupplierId = supplierA.Id,
            Lines =
            [
                new SupplierVisitLineInputDto
                {
                    RowNumber = 1,
                    LineType = "RESTOCK",
                    ProductId = milk.Id,
                    ProductCode = milk.ProductCode,
                    RestockQty = 10m,
                    ImportUnitPrice = 6000m,
                    NewExpiryDate = null // Lỗi thiếu HSD
                },
                new SupplierVisitLineInputDto
                {
                    RowNumber = 2,
                    LineType = "EXCHANGE",
                    ProductId = milk.Id,
                    ProductCode = milk.ProductCode,
                    BranchStockId = stockA.Id,
                    ReturnQty = 10m, // Lỗi vượt MaxReturnable = 9
                    ExchangeReceivedQty = 10m,
                    ExchangeNewExpiryDate = DateTime.UtcNow.AddDays(60)
                }
            ]
        });

        Assert.False(preview.CanConfirm);
        Assert.Equal(2, preview.ErrorCount);
    }

    [Fact]
    public async Task Confirm_RestockAndExchangeOnCredit_UpdatesStockLandedCostRtvAndApDebt()
    {
        var (db, service, _, supplierA, _, milk, stockA) = CreateFixture();

        var result = await service.ConfirmAsync(new ConfirmSupplierVisitCommand
        {
            SupplierId = supplierA.Id,
            PaymentMethod = "AP",
            ReferenceNo = "PHIEU-GIAY-01",
            IdempotencyKey = "idem-credit-01",
            Lines =
            [
                new SupplierVisitLineInputDto
                {
                    RowNumber = 1,
                    LineType = "RESTOCK",
                    ProductId = milk.Id,
                    ProductCode = milk.ProductCode,
                    RestockQty = 30m,
                    ImportUnitPrice = 6_000m,
                    NewExpiryDate = DateTime.UtcNow.AddDays(150)
                },
                new SupplierVisitLineInputDto
                {
                    RowNumber = 2,
                    LineType = "EXCHANGE",
                    ProductId = milk.Id,
                    ProductCode = milk.ProductCode,
                    BranchStockId = stockA.Id,
                    ReturnQty = 8m,
                    ExchangeReceivedQty = 8m,
                    ExchangeNewExpiryDate = DateTime.UtcNow.AddDays(120),
                    ExchangeFeeOrDiff = 4_000m // Phụ thu 4,000đ -> giá vốn lô bù = (8*6000 + 4000)/8 = 6,500đ
                }
            ]
        });

        Assert.NotNull(result.GoodsReceiptId);
        Assert.NotNull(result.SupplierReturnId);
        Assert.Equal(180_000m, result.TotalRestockAmount);
        Assert.Equal(4_000m, result.TotalExchangeAdjustment);
        Assert.Equal(184_000m, result.NetPayableAmount);
        Assert.Equal(684_000m, result.SupplierDebtAfter); // 500k + 184k

        // Kiểm tra lô cũ đã trừ 8 (12 -> 4)
        var updatedOld = await db.BranchStocks.FirstAsync(s => s.Id == stockA.Id);
        Assert.Equal(4m, updatedOld.QuantityOnHand);

        // Kiểm tra lô BAT-DR và BAT-EX
        var newRestockBatch = await db.BranchStocks.FirstAsync(s => s.BatchCode != null && s.BatchCode.StartsWith("BAT-DR-"));
        Assert.Equal(30m, newRestockBatch.QuantityOnHand);
        Assert.Equal(6_000m, newRestockBatch.LandedCostPerUnit);

        var newExchangeBatch = await db.BranchStocks.FirstAsync(s => s.BatchCode != null && s.BatchCode.StartsWith("BAT-EX-"));
        Assert.Equal(8m, newExchangeBatch.QuantityOnHand);
        Assert.Equal(6_500m, newExchangeBatch.LandedCostPerUnit);

        // Kiểm tra chứng từ GRN không gắn PO & RTV COMPLETED
        var grn = await db.GoodsReceipts.FirstAsync(g => g.Id == result.GoodsReceiptId);
        Assert.Null(grn.PurchaseOrderId);
        Assert.Equal(180_000m, grn.GrandTotal);

        var rtv = await db.SupplierReturns.FirstAsync(r => r.Id == result.SupplierReturnId);
        Assert.Equal("COMPLETED", rtv.Status);
        Assert.Equal("EXCHANGE", rtv.ResolutionType);

        // Chặn gửi trùng IdempotencyKey
        await Assert.ThrowsAsync<BusinessException>(() => service.ConfirmAsync(new ConfirmSupplierVisitCommand
        {
            SupplierId = supplierA.Id,
            PaymentMethod = "AP",
            IdempotencyKey = "idem-credit-01",
            Lines =
            [
                new SupplierVisitLineInputDto
                {
                    RowNumber = 1,
                    LineType = "RESTOCK",
                    ProductId = milk.Id,
                    RestockQty = 5m,
                    ImportUnitPrice = 6_000m,
                    NewExpiryDate = DateTime.UtcNow.AddDays(90)
                }
            ]
        }));
    }

    [Fact]
    public async Task Confirm_ImmediateCashPayment_AndPureReturnWithoutGrn_WorksCleanly()
    {
        var (db, service, _, supplierA, _, milk, stockA) = CreateFixture();

        // Case 1: Thu hồi thuần túy lô tồn đầu kỳ (không có GRN gốc, không nhập mới), trừ công nợ 48,000đ
        var pureReturn = await service.ConfirmAsync(new ConfirmSupplierVisitCommand
        {
            SupplierId = supplierA.Id,
            PaymentMethod = "AP",
            IdempotencyKey = "idem-pure-return",
            Lines =
            [
                new SupplierVisitLineInputDto
                {
                    RowNumber = 1,
                    LineType = "EXCHANGE",
                    ProductId = milk.Id,
                    BranchStockId = stockA.Id,
                    ReturnQty = 8m,
                    ExchangeReceivedQty = 0m,
                    ExchangeFeeOrDiff = -48_000m
                }
            ]
        });

        Assert.Null(pureReturn.GoodsReceiptId);
        Assert.NotNull(pureReturn.SupplierReturnId);
        Assert.Equal(452_000m, pureReturn.SupplierDebtAfter); // 500k - 48k

        var rtv = await db.SupplierReturns.FirstAsync(r => r.Id == pureReturn.SupplierReturnId);
        Assert.Null(rtv.GoodsReceiptId);
        Assert.Equal("REDUCE_PAYABLE", rtv.ResolutionType);

        // Case 2: Nhập thêm trả tiền mặt ngay -> dư nợ giữ nguyên 452,000đ, sinh PaymentVoucher đối ứng
        var cashConfirm = await service.ConfirmAsync(new ConfirmSupplierVisitCommand
        {
            SupplierId = supplierA.Id,
            PaymentMethod = "CASH",
            IdempotencyKey = "idem-cash-restock",
            Lines =
            [
                new SupplierVisitLineInputDto
                {
                    RowNumber = 1,
                    LineType = "RESTOCK",
                    ProductId = milk.Id,
                    RestockQty = 10m,
                    ImportUnitPrice = 6_000m,
                    NewExpiryDate = DateTime.UtcNow.AddDays(100)
                }
            ]
        });

        Assert.Equal(60_000m, cashConfirm.NetPayableAmount);
        Assert.Equal(452_000m, cashConfirm.SupplierDebtAfter);
        Assert.Contains(db.SupplierAPLedgers, l => l.DocType == APDocType.PaymentVoucher && l.Amount == 60_000m && l.Direction == -1);
    }

    [Fact]
    public async Task Confirm_CombinedRestockAndExchangeOnSameRow_AndNullSupplierSingleVendorStock_Succeeds()
    {
        var (db, service, branch, supplierA, _, _, _) = CreateFixture();

        // Sản phẩm không quản lý lô (VD: Nước ngọt lon), nhập tồn đầu kỳ có SupplierId = null nhưng chỉ gắn 1 NCC A
        var tea = new Product
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            CategoryId = Guid.NewGuid(),
            ProductCode = "IMP-DEMO-003",
            Name = "Trà xanh không đường 455ml",
            BaseUnit = "Chai",
            MinStock = 24m,
            MaxStock = 240m,
            HasBatches = false,
            Status = ProductStatus.Active
        };
        db.Products.Add(tea);
        db.SupplierProducts.Add(new SupplierProduct
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            SupplierId = supplierA.Id,
            ProductId = tea.Id,
            DeliveryUoM = "Chai",
            ConversionRate = 1m,
            AgreedWholesalePrice = 7_000m,
            Status = SupplierProductStatus.Active
        });
        var openingStock = new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            ProductId = tea.Id,
            SupplierId = null, // Tồn import ban đầu chưa gán SupplierId
            QuantityOnHand = 10m,
            LandedCostPerUnit = 7_000m,
            Status = "Active"
        };
        db.BranchStocks.Add(openingStock);
        await db.SaveChangesAsync();

        var scope = await service.GetSupplierScopeAsync(supplierA.Id);
        var teaCandidate = Assert.Single(scope.LowStockItems, x => x.ProductId == tea.Id);
        Assert.Equal(10m, teaCandidate.MaxReturnableQty);
        Assert.Equal(openingStock.Id, teaCandidate.DefaultReturnBranchStockId);

        // Vừa mua mới 15 chai, vừa thu hồi 2 chai móp & nhận đổi bù 2 chai ngay trên CÙNG 1 dòng RESTOCK
        var res = await service.ConfirmAsync(new ConfirmSupplierVisitCommand
        {
            SupplierId = supplierA.Id,
            PaymentMethod = "AP",
            IdempotencyKey = "idem-combined-row-01",
            Lines =
            [
                new SupplierVisitLineInputDto
                {
                    RowNumber = 1,
                    LineType = "RESTOCK",
                    ProductId = tea.Id,
                    ProductCode = tea.ProductCode,
                    RestockQty = 15m,
                    ImportUnitPrice = 7_000m,
                    ReturnQty = 2m,
                    ExchangeReceivedQty = 2m,
                    ExchangeFeeOrDiff = 0m
                }
            ]
        });

        Assert.NotNull(res.GoodsReceiptId);
        Assert.NotNull(res.SupplierReturnId);
        Assert.Equal(105_000m, res.NetPayableAmount);

        // Tồn kho sau giao dịch = 10 - 2 (thu hồi) + 15 (nhập thêm) + 2 (đổi bù) = 25 chai
        var updatedStock = await db.BranchStocks.FirstAsync(s => s.Id == openingStock.Id);
        Assert.Equal(25m, updatedStock.QuantityOnHand);
    }

    [Fact]
    public async Task Confirm_FullBatchExchange_UpdatesExistingBatchInPlaceWithoutCreatingNewBatch()
    {
        var (db, service, branch, supplierA, _, milk, _) = CreateFixture();

        var oldExpiry = DateTime.SpecifyKind(DateTime.UtcNow.AddHours(7).Date.AddDays(5), DateTimeKind.Utc);
        var newExpiry = DateTime.SpecifyKind(DateTime.UtcNow.AddHours(7).Date.AddDays(120), DateTimeKind.Utc);

        var fullStock = new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            ProductId = milk.Id,
            SupplierId = supplierA.Id,
            BatchCode = "BAT-FULL-01",
            ExpiryDate = oldExpiry,
            QuantityOnHand = 10m,
            QuantityReserved = 0m,
            QuantityQuarantined = 0m,
            LandedCostPerUnit = 6_000m,
            Status = "Active"
        };
        db.BranchStocks.Add(fullStock);
        await db.SaveChangesAsync();

        var initialBatchCount = await db.BranchStocks.CountAsync(s => s.ProductId == milk.Id);

        // Thu hồi toàn bộ 10 hộp của BAT-FULL-01, nhận đổi bù 10 hộp + nhập thêm 5 hộp cùng HSD mới
        var res = await service.ConfirmAsync(new ConfirmSupplierVisitCommand
        {
            SupplierId = supplierA.Id,
            PaymentMethod = "AP",
            IdempotencyKey = "idem-full-exchange-inplace-01",
            Lines =
            [
                new SupplierVisitLineInputDto
                {
                    RowNumber = 1,
                    LineType = "EXCHANGE",
                    ProductId = milk.Id,
                    ProductCode = milk.ProductCode,
                    BranchStockId = fullStock.Id,
                    OldBatchCode = fullStock.BatchCode,
                    RestockQty = 5m,
                    ImportUnitPrice = 6_000m,
                    NewExpiryDate = newExpiry,
                    ReturnQty = 10m,
                    ExchangeReceivedQty = 10m,
                    ExchangeNewExpiryDate = newExpiry,
                    ExchangeFeeOrDiff = 0m
                }
            ]
        });

        Assert.NotNull(res.GoodsReceiptId);
        Assert.NotNull(res.SupplierReturnId);

        // Không tạo thêm lô mới (số lượng bản ghi BranchStock của SP giữ nguyên)
        var afterBatchCount = await db.BranchStocks.CountAsync(s => s.ProductId == milk.Id);
        Assert.Equal(initialBatchCount, afterBatchCount);

        // Đúng lô BAT-FULL-01 được cập nhật HSD mới và tồn = 10 - 10 + 10 + 5 = 15
        var updatedFull = await db.BranchStocks.FirstAsync(s => s.Id == fullStock.Id);
        Assert.Equal("BAT-FULL-01", updatedFull.BatchCode);
        Assert.Equal(newExpiry.Date, updatedFull.ExpiryDate?.Date);
        Assert.Equal(15m, updatedFull.QuantityOnHand);

        // Chứng từ trả hàng vẫn giữ đúng HSD cũ của lô đã thu hồi
        var rtvLine = await db.SupplierReturnLines.FirstAsync(l => l.SupplierReturnId == res.SupplierReturnId);
        Assert.Equal(oldExpiry.Date, rtvLine.ExpiryDate?.Date);
    }

    [Fact]
    public async Task GetScope_UsesProductNearExpiryThresholdDays_FromProductConfig()
    {
        var (db, service, branch, supplierA, _, milk, _) = CreateFixture();
        var todayVn = BusinessDateResolver.ToLocal(DateTime.UtcNow).Date;

        // SP đặt ngưỡng cận hạn = 60 ngày -> lô còn 45 ngày PHẢI vào NearExpiryBatches
        var prod60 = new Product
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            ProductCode = "SP-THRESH-60",
            Name = "Sữa hộp ngưỡng 60 ngày",
            BaseUnit = "Hộp",
            MinStock = 5m,
            MaxStock = 50m,
            HasBatches = true,
            NearExpiryThresholdDays = 60,
            Status = ProductStatus.Active
        };
        // SP đặt ngưỡng cận hạn = 7 ngày -> lô còn 15 ngày KHÔNG phải cận hạn (vào OtherReturnableBatches)
        var prod7 = new Product
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            ProductCode = "SP-THRESH-07",
            Name = "Bánh tươi ngưỡng 7 ngày",
            BaseUnit = "Gói",
            MinStock = 5m,
            MaxStock = 50m,
            HasBatches = true,
            NearExpiryThresholdDays = 7,
            Status = ProductStatus.Active
        };
        db.Products.AddRange(prod60, prod7);

        var stock45 = new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            ProductId = prod60.Id,
            SupplierId = supplierA.Id,
            BatchCode = "BAT-45D",
            ExpiryDate = todayVn.AddDays(45),
            QuantityOnHand = 10m,
            LandedCostPerUnit = 10_000m,
            Status = "Active"
        };
        var stock15 = new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            ProductId = prod7.Id,
            SupplierId = supplierA.Id,
            BatchCode = "BAT-15D",
            ExpiryDate = todayVn.AddDays(15),
            QuantityOnHand = 8m,
            LandedCostPerUnit = 8_000m,
            Status = "Active"
        };
        db.BranchStocks.AddRange(stock45, stock15);
        await db.SaveChangesAsync();

        var scope = await service.GetSupplierScopeAsync(supplierA.Id);

        var matched45 = Assert.Single(scope.NearExpiryBatches, b => b.BranchStockId == stock45.Id);
        Assert.Equal(60, matched45.NearExpiryThresholdDays);

        Assert.DoesNotContain(scope.NearExpiryBatches, b => b.BranchStockId == stock15.Id);
        var matched15 = Assert.Single(scope.OtherReturnableBatches!, b => b.BranchStockId == stock15.Id);
        Assert.Equal(7, matched15.NearExpiryThresholdDays);
    }

    [Fact]
    public async Task Confirm_PartialCashPayment_SyncsCashbookAndBooksRemainingToSupplierDebt()
    {
        var cashbookMock = new Mock<ICashbookService>();
        var safeAccountId = Guid.NewGuid();
        var (db, service, _, supplierA, _, milk, _) = CreateFixture(cashbookService: cashbookMock.Object);
        var initialDebt = supplierA.CurrentDebt; // 1_000_000

        // Nhập 100 hộp × 6.000đ = 600.000đ, trả ngay tiền mặt 250.000đ, còn 350.000đ ghi công nợ
        var res = await service.ConfirmAsync(new ConfirmSupplierVisitCommand
        {
            SupplierId = supplierA.Id,
            PaymentMethod = "CASH",
            PaidAmount = 250_000m,
            PaymentSourceAccountId = safeAccountId,
            PaymentSourceType = FinanceAccountType.Safe,
            IdempotencyKey = "idem-partial-cash-01",
            Lines =
            [
                new SupplierVisitLineInputDto
                {
                    RowNumber = 1,
                    LineType = "RESTOCK",
                    ProductId = milk.Id,
                    ProductCode = milk.ProductCode,
                    RestockQty = 100m,
                    ImportUnitPrice = 6_000m,
                    NewExpiryDate = DateTime.UtcNow.AddDays(180)
                }
            ]
        });

        Assert.Equal(600_000m, res.NetPayableAmount);
        Assert.Equal(250_000m, res.SettledAmount);
        Assert.Equal(initialDebt + 350_000m, res.SupplierDebtAfter);

        cashbookMock.Verify(
            c => c.DisburseCashAsync(
                safeAccountId,
                FinanceAccountType.Safe,
                250_000m,
                "SUPPLIER_PAYMENT",
                It.IsAny<Guid?>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Confirm_ZeroMoneyExchange_BlocksDuplicateIdempotencyKey()
    {
        var (_, service, _, supplierA, _, milk, stockA) = CreateFixture();
        var newExp = DateTime.UtcNow.AddDays(120);

        var cmd = new ConfirmSupplierVisitCommand
        {
            SupplierId = supplierA.Id,
            PaymentMethod = "AP",
            IdempotencyKey = "idem-zero-exchange-dup",
            Lines =
            [
                new SupplierVisitLineInputDto
                {
                    RowNumber = 1,
                    LineType = "EXCHANGE",
                    ProductId = milk.Id,
                    ProductCode = milk.ProductCode,
                    BranchStockId = stockA.Id,
                    OldBatchCode = stockA.BatchCode,
                    ReturnQty = 2m,
                    ExchangeReceivedQty = 2m,
                    ExchangeNewExpiryDate = newExp,
                    ExchangeFeeOrDiff = 0m
                }
            ]
        };

        var first = await service.ConfirmAsync(cmd);
        Assert.Equal(0m, first.NetPayableAmount);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.ConfirmAsync(cmd));
        Assert.Equal("DUPLICATE_SUBMISSION", ex.ErrorCode);
    }
}

