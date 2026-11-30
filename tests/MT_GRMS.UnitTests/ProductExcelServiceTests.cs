using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Moq;
using MT_GRMS.Application.Catalog;
using MT_GRMS.Application.Catalog.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Services;
using Xunit;

namespace MT_GRMS.UnitTests;

public class ProductExcelServiceTests
{
    private const string TenantId = "tenant-prod-excel-01";

    private static (AppDbContext Db, ProductExcelService Service, Category DrinkCat, Category MeatCat, Product ExistingCola) CreateFixture()
    {
        var tenantCtx = new Mock<ITenantContext>();
        tenantCtx.SetupGet(x => x.CurrentTenantId).Returns(TenantId);
        tenantCtx.SetupGet(x => x.CurrentRole).Returns("STORE_OWNER");
        tenantCtx.SetupGet(x => x.CurrentUserId).Returns(Guid.Empty);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"ProductExcelTests_{Guid.NewGuid():N}")
            .Options;

        var db = new AppDbContext(options, tenantCtx.Object);

        var drinkCat = new Category
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            CategoryCode = "DM001",
            Name = "Nước giải khát",
            Description = "Nước ngọt, nước suối"
        };
        var meatCat = new Category
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            CategoryCode = "DM002",
            Name = "Thực phẩm tươi sống",
            Description = "Thịt, cá, rau củ"
        };
        db.Categories.AddRange(drinkCat, meatCat);

        var cola = new Product
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            ProductCode = "SP000001",
            Barcode = "8935049500544",
            Name = "Coca-Cola 320ml",
            CategoryId = drinkCat.Id,
            BaseUnit = "Lon",
            SellingPrice = 10000m,
            CostPrice = 8000m,
            MinStock = 15m,
            MaxStock = 250m,
            HasBatches = true,
            NearExpiryThresholdDays = 45,
            Status = ProductStatus.Active
        };
        db.Products.Add(cola);

        db.ProductUnits.AddRange(
            new ProductUnit(cola.Id, "Lon", 1m, 10000m, "8935049500544", isBaseUnit: true, isPurchaseUnit: false) { TenantId = TenantId },
            new ProductUnit(cola.Id, "Thùng", 24m, 225000m, "8935049500568", isBaseUnit: false, isPurchaseUnit: true) { TenantId = TenantId }
        );
        db.SaveChanges();

        var catalogMock = new Mock<ICatalogService>();
        catalogMock.Setup(c => c.GetProductsPagedAsync(It.IsAny<ProductQueryFilter>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProductQueryFilter f, CancellationToken _) =>
            {
                var all = db.Products.AsNoTracking()
                    .Where(p => p.TenantId == TenantId && !p.IsDeleted)
                    .OrderBy(p => p.ProductCode)
                    .ToList();
                var cats = db.Categories.AsNoTracking().ToDictionary(c => c.Id, c => c.Name);
                var items = all.Select(p => new ProductResponse(
                    p.Id, p.ProductCode, p.Barcode, p.Name, p.CategoryId,
                    cats.GetValueOrDefault(p.CategoryId, ""), p.BaseUnit,
                    p.SellingPrice, p.CostPrice, p.MinStock, p.MaxStock, p.VatRate,
                    p.ProductType, p.Status.ToString(), p.ImageUrl, p.Description, p.InternalNote,
                    p.HasBatches, p.IsFavorite, p.CreatedAt, p.UpdatedAt,
                    AllowRepack: p.AllowRepack, SellRawByWeight: p.SellRawByWeight,
                    ProcessedSellingPricePerKg: p.ProcessedSellingPricePerKg,
                    NearExpiryThresholdDays: p.NearExpiryThresholdDays)).ToList();
                return new PagedResult<ProductResponse>
                {
                    Items = items,
                    Page = 1,
                    PageSize = 200,
                    TotalItems = items.Count
                };
            });

        var uow = new UnitOfWork(db);
        var service = new ProductExcelService(db, catalogMock.Object, uow, tenantCtx.Object);
        return (db, service, drinkCat, meatCat, cola);
    }

    [Fact]
    public async Task ExportAsync_OmitsMinMaxStockAndIncludesUnitsAndNearExpiryThreshold()
    {
        var (_, service, _, _, _) = CreateFixture();

        var file = await service.ExportAsync();
        Assert.NotEmpty(file.Content);
        Assert.EndsWith(".xlsx", file.FileName);

        using var ms = new MemoryStream(file.Content);
        using var wb = new XLWorkbook(ms);

        Assert.True(wb.Worksheets.Contains(ProductExcelService.ProductSheetName));
        Assert.True(wb.Worksheets.Contains(ProductExcelService.CategorySheetName));
        Assert.True(wb.Worksheets.Contains(ProductExcelService.GuideSheetName));

        var ws = wb.Worksheet(ProductExcelService.ProductSheetName);
        var headers = Enumerable.Range(1, 16).Select(c => ws.Cell(1, c).GetString()).ToList();

        Assert.DoesNotContain(headers, h => h.Contains("Tồn tối thiểu", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(headers, h => h.Contains("Tồn tối đa", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(headers, h => h.Contains("Cận hạn", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(headers, h => h.Contains("Đơn vị quy đổi", StringComparison.OrdinalIgnoreCase));

        Assert.Equal("SP000001", ws.Cell(2, 1).GetString());
        Assert.Equal("DM001", ws.Cell(2, 3).GetString());
        Assert.Equal("Thùng:24:225000:8935049500568", ws.Cell(2, 7).GetString());
        Assert.Equal("Thùng", ws.Cell(2, 8).GetString());
        Assert.Equal("45", ws.Cell(2, 12).GetString());
        Assert.Equal("Đang kinh doanh", ws.Cell(2, 15).GetString());
    }

    [Fact]
    public async Task ImportAsync_PreviewAndCommit_CreatesNewUpdatesExistingAndPreservesMinMaxStock()
    {
        var (db, service, _, _, existingCola) = CreateFixture();

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(ProductExcelService.ProductSheetName);
        ws.Cell(1, 1).Value = "Mã hàng";
        ws.Cell(1, 2).Value = "Tên hàng (*)";
        ws.Cell(1, 3).Value = "Mã nhóm hàng (*)";
        ws.Cell(1, 4).Value = "Mã vạch";
        ws.Cell(1, 5).Value = "ĐVT cơ bản (*)";
        ws.Cell(1, 6).Value = "Đơn vị quy đổi (Tên:HệSố:GiáBán:MãVạch)";
        ws.Cell(1, 7).Value = "Đơn vị nhập";
        ws.Cell(1, 8).Value = "Giá bán (*)";
        ws.Cell(1, 9).Value = "Giá vốn";
        ws.Cell(1, 10).Value = "Quản lý lô & HSD";
        ws.Cell(1, 11).Value = "Cận hạn (ngày)";
        ws.Cell(1, 12).Value = "Cho chia khay";
        ws.Cell(1, 13).Value = "Giá đóng khay (đ/kg)";
        ws.Cell(1, 14).Value = "Trạng thái";

        // Row 2: Update SP000001 (đổi giá bán + thêm ĐVT Lốc)
        ws.Cell(2, 1).Value = "SP000001";
        ws.Cell(2, 2).Value = "Coca-Cola 320ml Mới";
        ws.Cell(2, 3).Value = "DM001";
        ws.Cell(2, 4).Value = "8935049500544";
        ws.Cell(2, 5).Value = "Lon";
        ws.Cell(2, 6).Value = "Lốc:6:60000; Thùng:24:230000:8935049500568";
        ws.Cell(2, 7).Value = "Thùng";
        ws.Cell(2, 8).Value = 11000;
        ws.Cell(2, 9).Value = 8500;
        ws.Cell(2, 10).Value = "Có";
        ws.Cell(2, 11).Value = 60;
        ws.Cell(2, 12).Value = "Không";
        ws.Cell(2, 14).Value = "Đang kinh doanh";

        // Row 3: Create mới sản phẩm chia khay Kg (tự sinh mã SP000002)
        ws.Cell(3, 1).Value = "";
        ws.Cell(3, 2).Value = "Thịt ba rọi heo";
        ws.Cell(3, 3).Value = "DM002";
        ws.Cell(3, 4).Value = "";
        ws.Cell(3, 5).Value = "Kg";
        ws.Cell(3, 6).Value = "";
        ws.Cell(3, 7).Value = "Kg";
        ws.Cell(3, 8).Value = 150000;
        ws.Cell(3, 9).Value = 120000;
        ws.Cell(3, 10).Value = "Không"; // Tự bật HasBatches vì Cho chia khay = Có
        ws.Cell(3, 11).Value = 5;
        ws.Cell(3, 12).Value = "Có";
        ws.Cell(3, 13).Value = 160000;
        ws.Cell(3, 14).Value = "Đang kinh doanh";

        using var ms = new MemoryStream();
        wb.SaveAs(ms);

        // 1. PreviewOnly = true -> KHÔNG ghi DB
        ms.Position = 0;
        var preview = await service.ImportAsync(ms, "test.xlsx", previewOnly: true);
        Assert.True(preview.IsPreview);
        Assert.Equal(1, preview.Summary.CreateCount);
        Assert.Equal(1, preview.Summary.UpdateCount);
        Assert.Equal(0, preview.Summary.ErrorCount);
        Assert.Equal(1, await db.Products.CountAsync());

        // 2. Commit (previewOnly = false)
        ms.Position = 0;
        var committed = await service.ImportAsync(ms, "test.xlsx", previewOnly: false);
        Assert.False(committed.IsPreview);
        Assert.Equal(1, committed.Summary.CreateCount);
        Assert.Equal(1, committed.Summary.UpdateCount);
        Assert.Equal(0, committed.Summary.ErrorCount);

        var updatedCola = await db.Products.Include(p => p.Units).FirstAsync(p => p.Id == existingCola.Id);
        Assert.Equal("Coca-Cola 320ml Mới", updatedCola.Name);
        Assert.Equal(11000m, updatedCola.SellingPrice);
        Assert.Equal(60, updatedCola.NearExpiryThresholdDays);
        // Bảo toàn MinStock / MaxStock hiện có dù Excel không có 2 cột này
        Assert.Equal(15m, updatedCola.MinStock);
        Assert.Equal(250m, updatedCola.MaxStock);
        Assert.Contains(updatedCola.Units, u => u.UnitName == "Lốc" && u.ConversionRate == 6m);

        var createdMeat = await db.Products.Include(p => p.Units).FirstAsync(p => p.ProductCode == "SP000002");
        Assert.True(createdMeat.AllowRepack);
        Assert.True(createdMeat.HasBatches);
        Assert.Equal(5, createdMeat.NearExpiryThresholdDays);
        Assert.Equal(160000m, createdMeat.ProcessedSellingPricePerKg);
    }

    [Fact]
    public async Task ImportAsync_DetectsValidationErrors_WithoutCrashingValidRows()
    {
        var (_, service, _, _, _) = CreateFixture();

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(ProductExcelService.ProductSheetName);
        ws.Cell(1, 1).Value = "Mã hàng";
        ws.Cell(1, 2).Value = "Tên hàng (*)";
        ws.Cell(1, 3).Value = "Mã nhóm hàng (*)";
        ws.Cell(1, 4).Value = "Mã vạch";
        ws.Cell(1, 5).Value = "ĐVT cơ bản (*)";
        ws.Cell(1, 6).Value = "Giá bán (*)";
        ws.Cell(1, 7).Value = "Cho chia khay";

        // Row 2: Sai nhóm hàng + chia khay không phải Kg
        ws.Cell(2, 2).Value = "SP lỗi nhóm & chia khay";
        ws.Cell(2, 3).Value = "DM999";
        ws.Cell(2, 5).Value = "Chai";
        ws.Cell(2, 6).Value = 12000;
        ws.Cell(2, 7).Value = "Có";

        // Row 3: Trùng mã vạch với SP000001
        ws.Cell(3, 2).Value = "SP trùng barcode";
        ws.Cell(3, 3).Value = "DM001";
        ws.Cell(3, 4).Value = "8935049500544";
        ws.Cell(3, 5).Value = "Chai";
        ws.Cell(3, 6).Value = 9000;

        // Row 4: Barcode bị Excel biến thành khoa học E+
        ws.Cell(4, 2).Value = "SP lỗi barcode E+";
        ws.Cell(4, 3).Value = "DM001";
        ws.Cell(4, 4).Value = "8.93505E+12";
        ws.Cell(4, 5).Value = "Chai";
        ws.Cell(4, 6).Value = 9000;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;

        var preview = await service.ImportAsync(ms, "errors.xlsx", previewOnly: true);
        Assert.Equal(3, preview.Summary.ErrorCount);
        Assert.Equal(0, preview.Summary.ApplicableCount);
        Assert.Contains("không tồn tại", preview.Rows[0].Message);
        Assert.Contains("KG", preview.Rows[0].Message);
        Assert.Contains("đã được dùng", preview.Rows[1].Message);
        Assert.Contains("E+", preview.Rows[2].Message);
    }

    [Fact]
    public async Task ImportAsync_NewProductWithMultipleConversionUnits_CreatesProductAndAllUnits()
    {
        var (db, service, _, _, _) = CreateFixture();

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(ProductExcelService.ProductSheetName);
        ws.Cell(1, 1).Value = "Mã hàng";
        ws.Cell(1, 2).Value = "Tên hàng (*)";
        ws.Cell(1, 3).Value = "Mã nhóm hàng (*)";
        ws.Cell(1, 4).Value = "Mã vạch";
        ws.Cell(1, 5).Value = "ĐVT cơ bản (*)";
        ws.Cell(1, 6).Value = "Đơn vị quy đổi (Tên:HệSố:GiáBán:MãVạch)";
        ws.Cell(1, 7).Value = "Đơn vị nhập";
        ws.Cell(1, 8).Value = "Giá bán (*)";
        ws.Cell(1, 9).Value = "Giá vốn";
        ws.Cell(1, 10).Value = "Trạng thái";

        // Row 2: SP hoàn toàn mới (trống mã -> tự sinh SP000002), 3 ĐVT (Lon + Lốc + Thùng), ĐV nhập = Thùng
        ws.Cell(2, 1).Value = "";
        ws.Cell(2, 2).Value = "Pepsi lon 320ml";
        ws.Cell(2, 3).Value = "DM001";
        ws.Cell(2, 4).Value = "8934588012112";
        ws.Cell(2, 5).Value = "Lon";
        ws.Cell(2, 6).Value = "Lốc:6:57000:8934588012129; Thùng:24:220000:8934588012136";
        ws.Cell(2, 7).Value = "Thùng";
        ws.Cell(2, 8).Value = 10000;
        ws.Cell(2, 9).Value = 8000;
        ws.Cell(2, 10).Value = "Đang kinh doanh";

        // Row 3: SP hoàn toàn mới (mã tự nhập sp-new-01 -> chuẩn hóa SP-NEW-01), ngăn cách bằng Alt+Enter,
        // bỏ trống giá để tự tính = SellingPrice * rate, ĐV nhập bỏ trống -> mặc định ĐVT cơ bản
        ws.Cell(3, 1).Value = "sp-new-01";
        ws.Cell(3, 2).Value = "Trà xanh Không Độ 455ml";
        ws.Cell(3, 3).Value = "DM001";
        ws.Cell(3, 4).Value = "";
        ws.Cell(3, 5).Value = "Chai";
        ws.Cell(3, 6).Value = "Lốc:6\nThùng:24::8934588999001";
        ws.Cell(3, 7).Value = "";
        ws.Cell(3, 8).Value = 9000;
        ws.Cell(3, 9).Value = 7000;
        ws.Cell(3, 10).Value = "Đang kinh doanh";

        using var ms = new MemoryStream();
        wb.SaveAs(ms);

        // 1. Dry-run preview
        ms.Position = 0;
        var preview = await service.ImportAsync(ms, "new-multi-units.xlsx", previewOnly: true);
        Assert.Equal(2, preview.Summary.CreateCount);
        Assert.Equal(0, preview.Summary.ErrorCount);
        Assert.Equal("Lon (+Lốc×6, Thùng×24)", preview.Rows[0].UnitsSummary);
        Assert.Equal("Chai (+Lốc×6, Thùng×24)", preview.Rows[1].UnitsSummary);

        // 2. Commit
        ms.Position = 0;
        var committed = await service.ImportAsync(ms, "new-multi-units.xlsx", previewOnly: false);
        Assert.Equal(2, committed.Summary.CreateCount);
        Assert.Equal(0, committed.Summary.ErrorCount);

        var pepsi = await db.Products.Include(p => p.Units).FirstAsync(p => p.ProductCode == "SP000002");
        Assert.Equal(3, pepsi.Units.Count);

        var pepsiBase = pepsi.Units.Single(u => u.IsBaseUnit);
        Assert.Equal("Lon", pepsiBase.UnitName);
        Assert.Equal(1m, pepsiBase.ConversionRate);
        Assert.Equal(10000m, pepsiBase.Price);
        Assert.False(pepsiBase.IsPurchaseUnit);

        var pepsiLoc = pepsi.Units.Single(u => u.UnitName == "Lốc");
        Assert.False(pepsiLoc.IsBaseUnit);
        Assert.False(pepsiLoc.IsPurchaseUnit);
        Assert.Equal(6m, pepsiLoc.ConversionRate);
        Assert.Equal(57000m, pepsiLoc.Price);
        Assert.Equal("8934588012129", pepsiLoc.Barcode);

        var pepsiThung = pepsi.Units.Single(u => u.UnitName == "Thùng");
        Assert.False(pepsiThung.IsBaseUnit);
        Assert.True(pepsiThung.IsPurchaseUnit);
        Assert.Equal(24m, pepsiThung.ConversionRate);
        Assert.Equal(220000m, pepsiThung.Price);
        Assert.Equal("8934588012136", pepsiThung.Barcode);

        var tea = await db.Products.Include(p => p.Units).FirstAsync(p => p.ProductCode == "SP-NEW-01");
        Assert.Equal(3, tea.Units.Count);
        Assert.True(tea.Units.Single(u => u.IsBaseUnit).IsPurchaseUnit);
        Assert.Equal(54000m, tea.Units.Single(u => u.UnitName == "Lốc").Price); // 9000 * 6
        var teaThung = tea.Units.Single(u => u.UnitName == "Thùng");
        Assert.Equal(216000m, teaThung.Price); // 9000 * 24
        Assert.Equal("8934588999001", teaThung.Barcode);
    }
}
