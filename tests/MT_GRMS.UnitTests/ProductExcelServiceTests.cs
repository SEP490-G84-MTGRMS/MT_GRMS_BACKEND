using System;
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
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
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
                    .Include(p => p.Units)
                    .Where(p => p.TenantId == TenantId && !p.IsDeleted)
                    .OrderBy(p => p.ProductCode)
                    .ToList();
                var cats = db.Categories.AsNoTracking().ToDictionary(c => c.Id, c => c.Name);
                var items = all.Select(p => new ProductResponse(
                    p.Id, p.ProductCode, p.Barcode, p.Name, p.CategoryId,
                    cats.GetValueOrDefault(p.CategoryId, ""), p.BaseUnit,
                    p.GetBaseSellingPrice(), p.CostPrice, p.MinStock, p.MaxStock, p.VatRate,
                    p.ProductType, p.Status.ToString(), p.ImageUrls.FirstOrDefault(), p.Description, p.InternalNote,
                    p.HasBatches, p.IsFavorite, p.CreatedAt, p.UpdatedAt,
                    SellRawByWeight: p.SellRawByWeight,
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
    public async Task ExportAsync_MatchesImport14ColumnSchemaWithConversionUnitRows()
    {
        var (_, service, _, _, _) = CreateFixture();

        var file = await service.ExportAsync();
        Assert.NotEmpty(file.Content);
        Assert.EndsWith(".xlsx", file.FileName);

        using var ms = new MemoryStream(file.Content);
        using var wb = new XLWorkbook(ms);

        Assert.Equal(2, wb.Worksheets.Count);
        Assert.True(wb.Worksheets.Contains(ProductExcelService.ProductSheetName));
        Assert.True(wb.Worksheets.Contains(ProductExcelService.CategorySheetName));

        var ws = wb.Worksheet(ProductExcelService.ProductSheetName);
        Assert.False(ws.AutoFilter.IsEnabled);

        // Dòng 2: SP gốc (Lon)
        Assert.Equal("SP000001", ws.Cell(2, 1).GetString());
        Assert.Equal("Nước giải khát", ws.Cell(2, 3).GetString());
        Assert.Equal("Lon", ws.Cell(2, 5).GetString());
        Assert.Equal("", ws.Cell(2, 6).GetString());
        Assert.Equal("1", ws.Cell(2, 7).GetString());
        Assert.Equal("10000", ws.Cell(2, 8).GetString());
        Assert.Equal("8000", ws.Cell(2, 9).GetString());
        Assert.Equal("1", ws.Cell(2, 11).GetString());
        Assert.Equal("1", ws.Cell(2, 13).GetString());

        // Dòng 3: ĐVT quy đổi (Thùng x 24 gắn vào SP000001)
        Assert.Equal("Thùng", ws.Cell(3, 5).GetString());
        Assert.Equal("SP000001", ws.Cell(3, 6).GetString());
        Assert.Equal("24", ws.Cell(3, 7).GetString());
        Assert.Equal("225000", ws.Cell(3, 8).GetString());
        Assert.Equal("8935049500568", ws.Cell(3, 4).GetString());
    }

    [Fact]
    public async Task GenerateInitialImportTemplateAsync_CreatesTwoSheetsWithTenColumnsAndNoAutoFilter()
    {
        var (_, service, _, _, _) = CreateFixture();

        var file = await service.GenerateInitialImportTemplateAsync();
        Assert.NotEmpty(file.Content);
        Assert.EndsWith(".xlsx", file.FileName);

        using var ms = new MemoryStream(file.Content);
        using var wb = new XLWorkbook(ms);

        Assert.Equal(2, wb.Worksheets.Count);
        Assert.True(wb.Worksheets.Contains(ProductExcelService.ProductSheetName));
        Assert.True(wb.Worksheets.Contains(ProductExcelService.CategorySheetName));

        var ws = wb.Worksheet(ProductExcelService.ProductSheetName);
        Assert.False(ws.AutoFilter.IsEnabled);
        Assert.Equal("Mã ĐVT Cơ bản", ws.Cell(1, 6).GetString());
        Assert.Equal("Quy đổi", ws.Cell(1, 7).GetString());
        Assert.Equal("Tồn kho", ws.Cell(1, 10).GetString());
        Assert.Equal("Quản lý lô-hạn sử dụng (1/0)", ws.Cell(1, 11).GetString());
        Assert.Equal("Hạn sử dụng (yyyy-MM-dd)", ws.Cell(1, 12).GetString());
        Assert.Equal("COCA320", ws.Cell(2, 1).GetString());
        Assert.Equal("Nước giải khát", ws.Cell(2, 3).GetString());
        Assert.Equal("COCA320", ws.Cell(3, 6).GetString());
        Assert.Equal("6", ws.Cell(3, 7).GetString());
        Assert.Equal("24", ws.Cell(4, 7).GetString());
        Assert.Equal("1", ws.Cell(2, 11).GetString());
        Assert.Equal("0", ws.Cell(5, 11).GetString());
    }

    [Fact]
    public async Task ImportInitialInventoryAsync_CreatesNewAndOverwritesExisting_WithStocksAndAuditLog()
    {
        var (db, service, _, _, existingCola) = CreateFixture();
        var branch = new Branch
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchCode = "CN01",
            Name = "Chi nhánh 1"
        };
        db.Branches.Add(branch);
        existingCola.BranchId = branch.Id;
        db.BranchStocks.Add(new BranchStock
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchId = branch.Id,
            ProductId = existingCola.Id,
            BatchCode = "20261231",
            ExpiryDate = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc),
            QuantityOnHand = 20m
        });
        await db.SaveChangesAsync();

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(ProductExcelService.ProductSheetName);
        string[] headers =
        [
            "Mã hàng", "Tên hàng (*)", "Mã nhóm hàng (*)", "Mã vạch", "ĐVT cơ bản (*)",
            "Giá bán (*)", "Giá vốn", "Quản lý lô & HSD", "Tồn kho ban đầu", "Hạn sử dụng (yyyy-MM-dd)"
        ];
        for (var i = 0; i < headers.Length; i++) ws.Cell(1, i + 1).Value = headers[i];

        // Row 2: CREATE hàng thường (không lô) -> tồn 50, giá vốn 16000
        ws.Cell(2, 2).Value = "Khăn giấy rút";
        ws.Cell(2, 3).Value = "DM001";
        ws.Cell(2, 5).Value = "Hộp";
        ws.Cell(2, 6).Value = 22000;
        ws.Cell(2, 7).Value = 16000;
        ws.Cell(2, 8).Value = "Không";
        ws.Cell(2, 9).Value = 50;

        // Row 3: CREATE hàng có lô -> tồn 30, HSD 2026-10-15
        ws.Cell(3, 2).Value = "Sữa tươi 180ml";
        ws.Cell(3, 3).Value = "DM001";
        ws.Cell(3, 5).Value = "Hộp";
        ws.Cell(3, 6).Value = 10000;
        ws.Cell(3, 7).Value = 8000;
        ws.Cell(3, 8).Value = "Có";
        ws.Cell(3, 9).Value = 30;
        ws.Cell(3, 10).Value = "2026-10-15";

        // Row 4: UPDATE (ghi đè) SP000001 -> đổi giá bán 12000, ghi đè tồn lô 20261231 từ 20 -> 75
        ws.Cell(4, 1).Value = "SP000001";
        ws.Cell(4, 2).Value = "Coca-Cola 320ml (Đã cập nhật)";
        ws.Cell(4, 3).Value = "DM001";
        ws.Cell(4, 4).Value = "8935049500544";
        ws.Cell(4, 5).Value = "Lon";
        ws.Cell(4, 6).Value = 12000;
        ws.Cell(4, 7).Value = 8500;
        ws.Cell(4, 8).Value = "Có";
        ws.Cell(4, 9).Value = 75;
        ws.Cell(4, 10).Value = "31/12/2026";

        using var ms = new MemoryStream();
        wb.SaveAs(ms);

        var overwriteOpts = new InitialImportOptions(
            ReplaceDuplicateName: true,
            UpdateStock: true,
            UpdateCostPrice: true,
            UpdateDescription: true);

        // Preview: không ghi DB
        ms.Position = 0;
        var preview = await service.ImportInitialInventoryAsync(ms, "init.xlsx", branch.Id, previewOnly: true, options: overwriteOpts);
        Assert.True(preview.IsPreview);
        Assert.Equal(2, preview.CreateCount);
        Assert.Equal(1, preview.UpdateCount);
        Assert.Equal(0, preview.ErrorCount);
        Assert.Equal(155m, preview.TotalInitialStockQty);
        Assert.Equal(1, await db.Products.CountAsync());

        // Commit
        ms.Position = 0;
        var committed = await service.ImportInitialInventoryAsync(ms, "init.xlsx", branch.Id, previewOnly: false, options: overwriteOpts);
        Assert.False(committed.IsPreview);
        Assert.Equal(2, committed.CreateCount);
        Assert.Equal(1, committed.UpdateCount);
        Assert.Equal(0, committed.ErrorCount);

        var tissue = await db.Products.FirstAsync(p => p.Name == "Khăn giấy rút");
        Assert.Equal(branch.Id, tissue.BranchId);
        var tissueStock = await db.BranchStocks.SingleAsync(s => s.ProductId == tissue.Id);
        Assert.Equal(50m, tissueStock.QuantityOnHand);
        Assert.Null(tissueStock.ExpiryDate);

        var milk = await db.Products.FirstAsync(p => p.Name == "Sữa tươi 180ml");
        var milkStock = await db.BranchStocks.SingleAsync(s => s.ProductId == milk.Id);
        Assert.Equal("20261015", milkStock.BatchCode);
        Assert.Equal(30m, milkStock.QuantityOnHand);

        var updatedCola = await db.Products.Include(p => p.Units).FirstAsync(p => p.Id == existingCola.Id);
        Assert.Equal("Coca-Cola 320ml (Đã cập nhật)", updatedCola.Name);
        Assert.Equal(12000m, updatedCola.GetBaseSellingPrice());
        Assert.Equal(8500m, updatedCola.CostPrice);
        var colaStock = await db.BranchStocks.SingleAsync(s => s.ProductId == existingCola.Id && s.BatchCode == "20261231");
        Assert.Equal(75m, colaStock.QuantityOnHand);

        Assert.Empty(await db.GoodsReceipts.ToListAsync());
        Assert.Empty(await db.CashbookEntries.ToListAsync());
    }

    [Fact]
    public async Task ImportInitialInventoryAsync_ValidatesErrorsAndCostPriceWarning()
    {
        var (db, service, _, _, existingCola) = CreateFixture();
        var branch = new Branch
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchCode = "CN01",
            Name = "Chi nhánh 1"
        };
        db.Branches.Add(branch);
        existingCola.BranchId = branch.Id;
        await db.SaveChangesAsync();

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(ProductExcelService.ProductSheetName);
        string[] headers =
        [
            "Mã hàng", "Tên hàng (*)", "Mã nhóm hàng (*)", "Mã vạch", "ĐVT cơ bản (*)",
            "Giá bán (*)", "Giá vốn", "Quản lý lô & HSD", "Tồn kho ban đầu", "Hạn sử dụng (yyyy-MM-dd)"
        ];
        for (var i = 0; i < headers.Length; i++) ws.Cell(1, i + 1).Value = headers[i];

        // Row 2: Có lô & tồn > 0 nhưng thiếu HSD -> ERROR
        ws.Cell(2, 2).Value = "Sữa chua thiếu HSD";
        ws.Cell(2, 3).Value = "DM001";
        ws.Cell(2, 5).Value = "Hũ";
        ws.Cell(2, 6).Value = 8000;
        ws.Cell(2, 7).Value = 6000;
        ws.Cell(2, 8).Value = "Có";
        ws.Cell(2, 9).Value = 20;

        // Row 3: Trùng barcode với SP000001 -> ERROR
        ws.Cell(3, 2).Value = "SP trùng barcode";
        ws.Cell(3, 3).Value = "DM001";
        ws.Cell(3, 4).Value = "8935049500544";
        ws.Cell(3, 5).Value = "Chai";
        ws.Cell(3, 6).Value = 9000;

        // Row 4: Hợp lệ nhưng có tồn mà thiếu giá vốn -> CREATE + WarningMessage
        ws.Cell(4, 2).Value = "Bút bi xanh";
        ws.Cell(4, 3).Value = "DM001";
        ws.Cell(4, 5).Value = "Cái";
        ws.Cell(4, 6).Value = 5000;
        ws.Cell(4, 8).Value = "Không";
        ws.Cell(4, 9).Value = 100;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;

        var preview = await service.ImportInitialInventoryAsync(ms, "errors.xlsx", branch.Id, previewOnly: true);
        Assert.Equal(2, preview.ErrorCount);
        Assert.Equal(1, preview.CreateCount);
        Assert.Contains("Hạn sử dụng", preview.Rows[0].Message);
        Assert.Contains("đã được dùng", preview.Rows[1].Message);
        Assert.Equal("CREATE", preview.Rows[2].Action);
        Assert.NotNull(preview.Rows[2].WarningMessage);
    }

    [Fact]
    public async Task ImportInitialInventoryAsync_KiotVietFormat_AutoCreatesCategoryParses10BoolsAndConversionUnit()
    {
        var (db, service, _, _, existingCola) = CreateFixture();
        var branch = new Branch
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchCode = "CN01",
            Name = "Chi nhánh 1"
        };
        db.Branches.Add(branch);
        existingCola.BranchId = branch.Id;
        await db.SaveChangesAsync();

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(ProductExcelService.ProductSheetName);
        string[] headers =
        [
            "Loại hàng", "Nhóm hàng", "Mã hàng", "Mã vạch", "Tên hàng",
            "Giá bán", "Giá vốn", "Tồn kho", "ĐVT", "Mã ĐVT Cơ bản",
            "Quy đổi", "Quản lý lô-hạn sử dụng", "Đang kinh doanh", "Mô tả"
        ];
        for (var i = 0; i < headers.Length; i++) ws.Cell(1, i + 1).Value = headers[i];

        // Row 2: SP mới thuộc Nhóm hàng mới ("Bánh kẹo>>Bánh quy") -> tự tạo Category "Bánh quy", bool 0/1
        ws.Cell(2, 1).Value = "Hàng hóa";
        ws.Cell(2, 2).Value = "Bánh kẹo>>Bánh quy";
        ws.Cell(2, 3).Value = "BQ001";
        ws.Cell(2, 4).Value = "8930001112223";
        ws.Cell(2, 5).Value = "Bánh quy bơ hộp";
        ws.Cell(2, 6).Value = 45000;
        ws.Cell(2, 7).Value = 35000;
        ws.Cell(2, 8).Value = 40;
        ws.Cell(2, 9).Value = "Hộp";
        ws.Cell(2, 10).Value = "";
        ws.Cell(2, 11).Value = 1;
        ws.Cell(2, 12).Value = 0;
        ws.Cell(2, 13).Value = 0; // Inactive
        ws.Cell(2, 14).Value = "Hàng nhập khẩu";

        // Row 3: Dòng ĐVT quy đổi Thùng (x12) gắn vào BQ001
        ws.Cell(3, 1).Value = "Hàng hóa";
        ws.Cell(3, 2).Value = "Bánh kẹo>>Bánh quy";
        ws.Cell(3, 3).Value = "BQ001-THUNG";
        ws.Cell(3, 4).Value = "8930001112299";
        ws.Cell(3, 5).Value = "Bánh quy bơ thùng";
        ws.Cell(3, 6).Value = 520000;
        ws.Cell(3, 7).Value = 420000;
        ws.Cell(3, 8).Value = 0;
        ws.Cell(3, 9).Value = "Thùng";
        ws.Cell(3, 10).Value = "BQ001";
        ws.Cell(3, 11).Value = 12;
        ws.Cell(3, 12).Value = 0;
        ws.Cell(3, 13).Value = 1;

        // Row 4: Bool sai giá trị ("abc") -> ERROR
        ws.Cell(4, 2).Value = "Bánh quy";
        ws.Cell(4, 3).Value = "BQ002";
        ws.Cell(4, 5).Value = "Bánh lỗi bool";
        ws.Cell(4, 6).Value = 10000;
        ws.Cell(4, 9).Value = "Gói";
        ws.Cell(4, 12).Value = "abc";
        ws.Cell(4, 13).Value = 1;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;

        var committed = await service.ImportInitialInventoryAsync(ms, "kiotviet.xlsx", branch.Id, previewOnly: false);
        Assert.Equal(1, committed.CreateCount);
        Assert.Equal(1, committed.UpdateCount); // dòng ĐVT quy đổi
        Assert.Equal(1, committed.ErrorCount);
        Assert.Contains("1 hoặc 0", committed.Rows[2].Message);

        var newCat = await db.Categories.FirstOrDefaultAsync(c => c.Name == "Bánh quy");
        Assert.NotNull(newCat);
        Assert.Equal("DM003", newCat!.CategoryCode);

        var prod = await db.Products.Include(p => p.Units).FirstAsync(p => p.ProductCode == "BQ001");
        Assert.Equal(newCat.Id, prod.CategoryId);
        Assert.Equal(ProductStatus.Inactive, prod.Status);
        Assert.Equal("Hàng nhập khẩu", prod.Description);
        Assert.Contains(prod.Units, u => !u.IsBaseUnit && u.UnitName == "Thùng" && u.ConversionRate == 12m && u.Price == 520000m);

        var stock = await db.BranchStocks.SingleAsync(s => s.ProductId == prod.Id);
        Assert.Equal(40m, stock.QuantityOnHand);
    }
}
