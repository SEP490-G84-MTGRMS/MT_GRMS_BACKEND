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
using MT_GRMS.Application.Inventory;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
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

        var futureExpiry = BranchStockAvailability.StoreToday.AddMonths(6);
        var futureExpiryIso = futureExpiry.ToString("yyyy-MM-dd");
        var futureBatchCode = futureExpiry.ToString("yyyyMMdd");

        // Row 3: CREATE hàng có lô -> tồn 30, HSD tương lai
        ws.Cell(3, 2).Value = "Sữa tươi 180ml";
        ws.Cell(3, 3).Value = "DM001";
        ws.Cell(3, 5).Value = "Hộp";
        ws.Cell(3, 6).Value = 10000;
        ws.Cell(3, 7).Value = 8000;
        ws.Cell(3, 8).Value = "Có";
        ws.Cell(3, 9).Value = 30;
        ws.Cell(3, 10).Value = futureExpiryIso;

        // Row 4: UPDATE (ghi đè) SP000001 -> đổi tên & giá bán 12000, giữ nguyên tồn kho cũ (20) & giá vốn cũ (8000)
        ws.Cell(4, 1).Value = "SP000001";
        ws.Cell(4, 2).Value = "Coca-Cola 320ml (Đã cập nhật)";
        ws.Cell(4, 3).Value = "DM001";
        ws.Cell(4, 4).Value = "8935049500544";
        ws.Cell(4, 5).Value = "Lon";
        ws.Cell(4, 6).Value = 12000;
        ws.Cell(4, 7).Value = 8500;
        ws.Cell(4, 8).Value = "Có";
        ws.Cell(4, 9).Value = 75;
        ws.Cell(4, 10).Value = "2020-01-01"; // SP cũ không ghi lại tồn nên không chặn HSD cũ khi export/re-import

        using var ms = new MemoryStream();
        wb.SaveAs(ms);

        var overwriteOpts = new InitialImportOptions(
            ReplaceDuplicateName: true,
            UpdateDescription: true);

        // Preview: không ghi DB
        ms.Position = 0;
        var preview = await service.ImportInitialInventoryAsync(ms, "init.xlsx", branch.Id, previewOnly: true, options: overwriteOpts);
        Assert.True(preview.IsPreview);
        Assert.Equal(2, preview.CreateCount);
        Assert.Equal(1, preview.UpdateCount);
        Assert.Equal(0, preview.ErrorCount);
        Assert.Equal(80m, preview.TotalInitialStockQty);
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
        Assert.Equal(futureBatchCode, milkStock.BatchCode);
        Assert.Equal(30m, milkStock.QuantityOnHand);

        var updatedCola = await db.Products.Include(p => p.Units).FirstAsync(p => p.Id == existingCola.Id);
        Assert.Equal("Coca-Cola 320ml (Đã cập nhật)", updatedCola.Name);
        Assert.Equal(12000m, updatedCola.GetBaseSellingPrice());
        Assert.Equal(8000m, updatedCola.CostPrice);
        var colaStock = await db.BranchStocks.SingleAsync(s => s.ProductId == existingCola.Id && s.BatchCode == "20261231");
        Assert.Equal(20m, colaStock.QuantityOnHand);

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

        // Row 4: SP mới có tồn > 0 nhưng bỏ trống giá vốn -> ERROR (chặn deadlock MISSING_OLD_COST_PRICE)
        ws.Cell(4, 2).Value = "Bút bi xanh";
        ws.Cell(4, 3).Value = "DM001";
        ws.Cell(4, 5).Value = "Cái";
        ws.Cell(4, 6).Value = 5000;
        ws.Cell(4, 8).Value = "Không";
        ws.Cell(4, 9).Value = 100;

        // Row 5: SP mới có tồn > 0 nhưng giá vốn = 0 -> ERROR (bắt buộc Giá vốn > 0)
        ws.Cell(5, 2).Value = "Bút bi tặng kèm";
        ws.Cell(5, 3).Value = "DM001";
        ws.Cell(5, 5).Value = "Cái";
        ws.Cell(5, 6).Value = 5000;
        ws.Cell(5, 7).Value = 0;
        ws.Cell(5, 8).Value = "Không";
        ws.Cell(5, 9).Value = 10;

        // Row 6: SP đã tồn tại (SP000001, CostPrice = 8000) nhưng nhập Giá vốn = 0 -> UPDATE giữ nguyên 8000 + WarningMessage
        ws.Cell(6, 1).Value = "SP000001";
        ws.Cell(6, 2).Value = "Coca-Cola 320ml";
        ws.Cell(6, 3).Value = "DM001";
        ws.Cell(6, 5).Value = "Lon";
        ws.Cell(6, 6).Value = 10000;
        ws.Cell(6, 7).Value = 0;
        ws.Cell(6, 8).Value = "Có";

        // Row 7: SP mới không có tồn kho (tồn = 0) và nhập Giá vốn = 0 -> CREATE + WarningMessage
        ws.Cell(7, 2).Value = "Bút bi mẫu";
        ws.Cell(7, 3).Value = "DM001";
        ws.Cell(7, 5).Value = "Cái";
        ws.Cell(7, 6).Value = 5000;
        ws.Cell(7, 7).Value = 0;
        ws.Cell(7, 8).Value = "Không";
        ws.Cell(7, 9).Value = 0;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;

        var preview = await service.ImportInitialInventoryAsync(ms, "errors.xlsx", branch.Id, previewOnly: true);
        Assert.Equal(4, preview.ErrorCount);
        Assert.Equal(1, preview.UpdateCount);
        Assert.Equal(1, preview.CreateCount);
        Assert.Contains("Hạn sử dụng", preview.Rows[0].Message);
        Assert.Contains("đã được dùng", preview.Rows[1].Message);
        Assert.Equal("ERROR", preview.Rows[2].Action);
        Assert.Contains("Giá vốn > 0", preview.Rows[2].Message);
        Assert.Equal("ERROR", preview.Rows[3].Action);
        Assert.Contains("Giá vốn > 0", preview.Rows[3].Message);
        Assert.Equal("UPDATE", preview.Rows[4].Action);
        Assert.Equal(8000m, preview.Rows[4].CostPrice);
        Assert.Contains("Không ghi đè Giá vốn", preview.Rows[4].WarningMessage);
        Assert.Equal("CREATE", preview.Rows[5].Action);
        Assert.Equal(0m, preview.Rows[5].CostPrice);
        Assert.NotNull(preview.Rows[5].WarningMessage);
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

    [Fact]
    public async Task ImportInitialInventoryAsync_PreservesThreeDecimalNumericCells()
    {
        var (db, service, _, _, _) = CreateFixture();
        var branch = new Branch { Id = Guid.NewGuid(), TenantId = TenantId, BranchCode = "CN01", Name = "Chi nhánh 1" };
        db.Branches.Add(branch);
        await db.SaveChangesAsync();

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(ProductExcelService.ProductSheetName);
        string[] headers =
        [
            "Mã hàng", "Tên hàng (*)", "Nhóm hàng (*)", "ĐVT (*)",
            "Giá bán (*)", "Giá vốn", "Tồn kho"
        ];
        for (var i = 0; i < headers.Length; i++) ws.Cell(1, i + 1).Value = headers[i];

        ws.Cell(2, 1).Value = "THIT01";
        ws.Cell(2, 2).Value = "Thịt ba rọi";
        ws.Cell(2, 3).Value = "DM002";
        ws.Cell(2, 4).Value = "kg";
        ws.Cell(2, 5).Value = 145000.0;
        ws.Cell(2, 6).Value = 110000.0;
        ws.Cell(2, 7).Value = 1.125;

        ws.Cell(3, 1).Value = "TIEU01";
        ws.Cell(3, 2).Value = "Tiêu đen xay";
        ws.Cell(3, 3).Value = "DM002";
        ws.Cell(3, 4).Value = "kg";
        ws.Cell(3, 5).Value = 200000.0;
        ws.Cell(3, 6).Value = 150000.0;
        ws.Cell(3, 7).Value = 0.125;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;

        var committed = await service.ImportInitialInventoryAsync(ms, "weights.xlsx", branch.Id, previewOnly: false);
        Assert.Equal(2, committed.CreateCount);
        Assert.Equal(0, committed.ErrorCount);
        Assert.Equal(1.25m, committed.TotalInitialStockQty);

        var pork = await db.Products.FirstAsync(p => p.ProductCode == "THIT01");
        var porkStock = await db.BranchStocks.SingleAsync(s => s.ProductId == pork.Id);
        Assert.Equal(1.125m, porkStock.QuantityOnHand);

        var pepper = await db.Products.FirstAsync(p => p.ProductCode == "TIEU01");
        var pepperStock = await db.BranchStocks.SingleAsync(s => s.ProductId == pepper.Id);
        Assert.Equal(0.125m, pepperStock.QuantityOnHand);
    }

    [Fact]
    public async Task ImportInitialInventoryAsync_RejectsPastExpiryMaxLengthInvalidCodeAndDoesNotLeakErroredRowState()
    {
        var (db, service, _, _, existingCola) = CreateFixture();
        var branch = new Branch { Id = Guid.NewGuid(), TenantId = TenantId, BranchCode = "CN01", Name = "Chi nhánh 1" };
        db.Branches.Add(branch);
        existingCola.BranchId = branch.Id;
        await db.SaveChangesAsync();

        var yesterdayIso = BranchStockAvailability.StoreToday.AddDays(-1).ToString("yyyy-MM-dd");

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(ProductExcelService.ProductSheetName);
        string[] headers =
        [
            "Mã hàng", "Tên hàng (*)", "Nhóm hàng (*)", "Mã vạch", "ĐVT (*)",
            "Mã ĐVT Cơ bản", "Quy đổi", "Giá bán (*)", "Giá vốn", "Tồn kho",
            "Quản lý lô-hạn sử dụng (1/0)", "Hạn sử dụng (yyyy-MM-dd)", "Mô tả"
        ];
        for (var i = 0; i < headers.Length; i++) ws.Cell(1, i + 1).Value = headers[i];

        // Row 2: SP mới HSD quá khứ + tạo nhóm mới -> ERROR, không được tạo Category "Nhóm Lỗi" hay giữ mã "ERR01"
        ws.Cell(2, 1).Value = "ERR01";
        ws.Cell(2, 2).Value = "Sữa hết hạn";
        ws.Cell(2, 3).Value = "Nhóm Lỗi";
        ws.Cell(2, 4).Value = "8939990001111";
        ws.Cell(2, 5).Value = "Hộp";
        ws.Cell(2, 8).Value = 10000;
        ws.Cell(2, 9).Value = 7000;
        ws.Cell(2, 10).Value = 5;
        ws.Cell(2, 11).Value = 1;
        ws.Cell(2, 12).Value = yesterdayIso;

        // Row 3: ĐVT quy đổi tham chiếu SP lỗi ERR01 -> phải bị ERROR
        ws.Cell(3, 5).Value = "Thùng";
        ws.Cell(3, 6).Value = "ERR01";
        ws.Cell(3, 7).Value = 12;
        ws.Cell(3, 8).Value = 110000;

        // Row 4: BaseUnit > 30, Description > 1000, mã hàng chứa khoảng trắng -> ERROR
        ws.Cell(4, 1).Value = "BAD CODE!";
        ws.Cell(4, 2).Value = "SP vượt độ dài";
        ws.Cell(4, 3).Value = "DM001";
        ws.Cell(4, 5).Value = new string('A', 31);
        ws.Cell(4, 8).Value = 10000;
        ws.Cell(4, 13).Value = new string('B', 1001);

        // Row 5: ĐVT quy đổi dùng tên cấm "Khay" & trùng barcode DB -> ERROR
        ws.Cell(5, 4).Value = "8935049500544";
        ws.Cell(5, 5).Value = "Khay";
        ws.Cell(5, 6).Value = "SP000001";
        ws.Cell(5, 7).Value = 6;
        ws.Cell(5, 8).Value = 55000;

        // Row 6: Hợp lệ, tái sử dụng mã vạch từ dòng lỗi ERR01 -> CREATE
        ws.Cell(6, 1).Value = "OK01";
        ws.Cell(6, 2).Value = "Nước suối hợp lệ";
        ws.Cell(6, 3).Value = "DM001";
        ws.Cell(6, 4).Value = "8939990001111";
        ws.Cell(6, 5).Value = "Chai";
        ws.Cell(6, 8).Value = 5000;
        ws.Cell(6, 9).Value = 3000;
        ws.Cell(6, 10).Value = 10;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;

        var committed = await service.ImportInitialInventoryAsync(ms, "leak.xlsx", branch.Id, previewOnly: false);
        Assert.Equal(4, committed.ErrorCount);
        Assert.Equal(1, committed.CreateCount);
        Assert.Equal(0, committed.UpdateCount);
        Assert.Contains("nhỏ hơn ngày hiện tại", committed.Rows[0].Message);
        Assert.Contains("Không tìm thấy sản phẩm gốc 'ERR01'", committed.Rows[1].Message);
        Assert.Contains("tối đa 30 ký tự", committed.Rows[2].Message);
        Assert.Contains("tối đa 1000 ký tự", committed.Rows[2].Message);
        Assert.Contains("Khay/Tray", committed.Rows[3].Message);
        Assert.False(await db.Categories.AnyAsync(c => c.Name == "Nhóm Lỗi"));
        Assert.True(await db.Products.AnyAsync(p => p.ProductCode == "OK01"));
    }

    [Fact]
    public async Task ImportInitialInventoryAsync_RejectsInactiveBranch()
    {
        var (db, service, _, _, _) = CreateFixture();
        var inactiveBranch = new Branch
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchCode = "CN02",
            Name = "Chi nhánh tạm ngưng",
            IsActive = false
        };
        db.Branches.Add(inactiveBranch);
        await db.SaveChangesAsync();

        using var ms = new MemoryStream();
        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.ImportInitialInventoryAsync(ms, "init.xlsx", inactiveBranch.Id, previewOnly: true));
        Assert.Equal("BRANCH_INACTIVE", ex.ErrorCode);
    }

    [Fact]
    public async Task ImportInitialInventoryAsync_UpdateSellingPriceOption_PreservesWhenFalseAndUpdatesWhenTrue()
    {
        var fixture = CreateFixture();
        var db = fixture.Db;
        var service = fixture.Service;
        var existingCola = fixture.ExistingCola;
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
        decimal originalPrice = existingCola.GetBaseSellingPrice();

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(ProductExcelService.ProductSheetName);
        string[] headers =
        [
            "Mã hàng", "Tên hàng (*)", "Nhóm hàng (*)", "ĐVT (*)", "Giá bán (*)", "Quản lý lô-hạn sử dụng (1/0)"
        ];
        for (var i = 0; i < headers.Length; i++) ws.Cell(1, i + 1).Value = headers[i];

        ws.Cell(2, 1).Value = existingCola.ProductCode;
        ws.Cell(2, 2).Value = existingCola.Name;
        ws.Cell(2, 3).Value = "DM001";
        ws.Cell(2, 4).Value = "Lon";
        ws.Cell(2, 5).Value = originalPrice + 5000m;
        ws.Cell(2, 6).Value = 1;

        using var msFalse = new MemoryStream();
        wb.SaveAs(msFalse);
        msFalse.Position = 0;

        var keepPriceResult = await service.ImportInitialInventoryAsync(
            msFalse,
            "keep-price.xlsx",
            branch.Id,
            previewOnly: false,
            options: new InitialImportOptions(UpdateSellingPrice: false));

        Assert.Equal(1, keepPriceResult.UpdateCount);
        Assert.Equal(originalPrice, keepPriceResult.Rows[0].SellingPrice);
        Assert.Contains("Không cập nhật Giá bán", keepPriceResult.Rows[0].WarningMessage);
        var productAfterKeep = await db.Products.Include(p => p.Units).SingleAsync(p => p.Id == existingCola.Id);
        Assert.Equal(originalPrice, productAfterKeep.GetBaseSellingPrice());

        using var msTrue = new MemoryStream();
        wb.SaveAs(msTrue);
        msTrue.Position = 0;

        var updatePriceResult = await service.ImportInitialInventoryAsync(
            msTrue,
            "update-price.xlsx",
            branch.Id,
            previewOnly: false,
            options: new InitialImportOptions(UpdateSellingPrice: true));

        Assert.Equal(1, updatePriceResult.UpdateCount);
        Assert.Equal(originalPrice + 5000m, updatePriceResult.Rows[0].SellingPrice);
        var productAfterUpdate = await db.Products.Include(p => p.Units).SingleAsync(p => p.Id == existingCola.Id);
        Assert.Equal(originalPrice + 5000m, productAfterUpdate.GetBaseSellingPrice());
    }

    [Fact]
    public async Task ImportInitialInventoryAsync_MultiBatchNewProduct_CreatesDistinctLotsAndMergesSameExpiry()
    {
        var fixture = CreateFixture();
        var db = fixture.Db;
        var service = fixture.Service;
        var branch = new Branch
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchCode = "CN01",
            Name = "Chi nhánh 1"
        };
        db.Branches.Add(branch);
        await db.SaveChangesAsync();

        string expiry1 = BranchStockAvailability.StoreToday.AddMonths(3).ToString("yyyy-MM-dd");
        string expiry2 = BranchStockAvailability.StoreToday.AddMonths(6).ToString("yyyy-MM-dd");

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(ProductExcelService.ProductSheetName);
        string[] headers =
        [
            "Mã hàng", "Tên hàng (*)", "Nhóm hàng (*)", "Mã vạch", "ĐVT (*)",
            "Giá bán (*)", "Giá vốn", "Tồn kho", "Quản lý lô-hạn sử dụng (1/0)", "Hạn sử dụng (yyyy-MM-dd)"
        ];
        for (var i = 0; i < headers.Length; i++) ws.Cell(1, i + 1).Value = headers[i];

        // Row 2: SP mới MILK01 - Lô 1 (expiry1), tồn 20, giá vốn 10000
        ws.Cell(2, 1).Value = "MILK01";
        ws.Cell(2, 2).Value = "Sữa tươi 1L";
        ws.Cell(2, 3).Value = "DM001";
        ws.Cell(2, 4).Value = "8930001112223";
        ws.Cell(2, 5).Value = "Hộp";
        ws.Cell(2, 6).Value = 15000;
        ws.Cell(2, 7).Value = 10000;
        ws.Cell(2, 8).Value = 20;
        ws.Cell(2, 9).Value = 1;
        ws.Cell(2, 10).Value = expiry1;

        // Row 3: Cùng SP MILK01 - Lô 2 (expiry2 khác), tồn 30, giá vốn 10000
        ws.Cell(3, 1).Value = "MILK01";
        ws.Cell(3, 2).Value = "Sữa tươi 1L";
        ws.Cell(3, 3).Value = "DM001";
        ws.Cell(3, 4).Value = "8930001112223";
        ws.Cell(3, 5).Value = "Hộp";
        ws.Cell(3, 6).Value = 15000;
        ws.Cell(3, 7).Value = 10000;
        ws.Cell(3, 8).Value = 30;
        ws.Cell(3, 9).Value = 1;
        ws.Cell(3, 10).Value = expiry2;

        // Row 4: Cùng SP MILK01 - trùng HSD với Lô 1 (expiry1), tồn 15 -> gộp chung vào Lô 1 (20 + 15 = 35)
        ws.Cell(4, 1).Value = "MILK01";
        ws.Cell(4, 2).Value = "Sữa tươi 1L";
        ws.Cell(4, 3).Value = "DM001";
        ws.Cell(4, 4).Value = "8930001112223";
        ws.Cell(4, 5).Value = "Hộp";
        ws.Cell(4, 6).Value = 15000;
        ws.Cell(4, 7).Value = 10000;
        ws.Cell(4, 8).Value = 15;
        ws.Cell(4, 9).Value = 1;
        ws.Cell(4, 10).Value = expiry1;

        // Row 5 & 6: SP không quản lý lô (HasBatches = 0) trùng mã trong file -> Row 6 phải báo ERROR
        ws.Cell(5, 1).Value = "PEN01";
        ws.Cell(5, 2).Value = "Bút bi thường";
        ws.Cell(5, 3).Value = "DM001";
        ws.Cell(5, 5).Value = "Cái";
        ws.Cell(5, 6).Value = 5000;
        ws.Cell(5, 7).Value = 3000;
        ws.Cell(5, 8).Value = 10;
        ws.Cell(5, 9).Value = 0;

        ws.Cell(6, 1).Value = "PEN01";
        ws.Cell(6, 2).Value = "Bút bi thường";
        ws.Cell(6, 3).Value = "DM001";
        ws.Cell(6, 5).Value = "Cái";
        ws.Cell(6, 6).Value = 5000;
        ws.Cell(6, 7).Value = 3000;
        ws.Cell(6, 8).Value = 5;
        ws.Cell(6, 9).Value = 0;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;

        var committed = await service.ImportInitialInventoryAsync(ms, "multi-batch.xlsx", branch.Id, previewOnly: false);
        Assert.Equal(2, committed.CreateCount); // MILK01 + PEN01
        Assert.Equal(2, committed.UpdateCount); // 2 dòng lô bổ sung/gộp của MILK01
        Assert.Equal(1, committed.ErrorCount);  // Row 6 trùng mã không lô
        Assert.Contains("bổ sung lô HSD", committed.Rows[1].Message);
        Assert.Contains("gộp vào lô HSD", committed.Rows[2].Message);
        Assert.Contains("trùng lặp trong file Excel", committed.Rows[4].Message);

        var milkProduct = await db.Products.SingleAsync(p => p.ProductCode == "MILK01");
        var milkLots = await db.BranchStocks
            .Where(s => s.ProductId == milkProduct.Id && s.BranchId == branch.Id && !s.IsDeleted)
            .OrderBy(s => s.ExpiryDate)
            .ToListAsync();

        Assert.Equal(2, milkLots.Count);
        Assert.Equal(35m, milkLots[0].QuantityOnHand); // 20 + 15 đã gộp
        Assert.Equal(30m, milkLots[1].QuantityOnHand); // lô thứ 2 riêng biệt
    }

    [Fact]
    public async Task ExportAsync_MultiBatchProduct_SplitsPositiveLotsIntoSeparateRows()
    {
        var fixture = CreateFixture();
        var db = fixture.Db;
        var service = fixture.Service;
        var existingCola = fixture.ExistingCola;
        Guid branchId = Guid.NewGuid();
        Guid otherBranchId = Guid.NewGuid();
        existingCola.BranchId = branchId;

        // Seed 2 lô ở chi nhánh đang export + 1 lô ở chi nhánh khác (phải bị loại khi lọc BranchId)
        db.BranchStocks.AddRange(
            new BranchStock
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchId = branchId,
                ProductId = existingCola.Id,
                BatchCode = "20261231",
                ExpiryDate = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc),
                QuantityOnHand = 20m
            },
            new BranchStock
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchId = branchId,
                ProductId = existingCola.Id,
                BatchCode = "20270630",
                ExpiryDate = new DateTime(2027, 6, 30, 0, 0, 0, DateTimeKind.Utc),
                QuantityOnHand = 45m
            },
            new BranchStock
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                BranchId = otherBranchId,
                ProductId = existingCola.Id,
                BatchCode = "20271231",
                ExpiryDate = new DateTime(2027, 12, 31, 0, 0, 0, DateTimeKind.Utc),
                QuantityOnHand = 99m
            });
        await db.SaveChangesAsync();

        var exported = await service.ExportAsync(new ProductQueryFilter { BranchId = branchId });
        using var ms = new MemoryStream(exported.Content);
        using var wb = new XLWorkbook(ms);
        var ws = wb.Worksheet(ProductExcelService.ProductSheetName);

        // Có 2 dòng sản phẩm gốc cùng mã SP000001 ứng với 2 lô (20 lon HSD 2026-12-31 và 45 lon HSD 2027-06-30)
        var colaRows = new List<(decimal Qty, string Expiry)>();
        int lastRow = ws.LastRowUsed()!.RowNumber();
        for (int r = 2; r <= lastRow; r++)
        {
            string code = ws.Cell(r, 1).GetString().Trim();
            if (code == existingCola.ProductCode)
            {
                decimal qty = ws.Cell(r, 10).GetValue<decimal>();
                string exp = ws.Cell(r, 12).GetString().Trim();
                colaRows.Add((qty, exp));
            }
        }

        Assert.Equal(2, colaRows.Count);
        Assert.Equal(20m, colaRows[0].Qty);
        Assert.Equal("2026-12-31", colaRows[0].Expiry);
        Assert.Equal(45m, colaRows[1].Qty);
        Assert.Equal("2027-06-30", colaRows[1].Expiry);
    }

    [Fact]
    public async Task ImportInitialInventoryAsync_AvoidsAutoCodeCollisionDeletedCategoryAndMismatchedBatchBarcode()
    {
        var fixture = CreateFixture();
        var db = fixture.Db;
        var service = fixture.Service;
        var existingCola = fixture.ExistingCola;

        var branch = new Branch
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchCode = "CN01",
            Name = "Chi nhánh 1"
        };
        db.Branches.Add(branch);
        existingCola.BranchId = branch.Id;

        // Seed 1 category đã xóa mềm DM003 -> nhóm mới phải sinh DM004 (không đụng DM003)
        db.Categories.Add(new Category
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            CategoryCode = "DM003",
            Name = "Nhóm đã xóa",
            IsDeleted = true
        });
        await db.SaveChangesAsync();

        string futureExpiry = BranchStockAvailability.StoreToday.AddMonths(6).ToString("yyyy-MM-dd");

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(ProductExcelService.ProductSheetName);
        string[] headers =
        [
            "Mã hàng", "Tên hàng (*)", "Nhóm hàng (*)", "Mã vạch", "ĐVT (*)",
            "Giá bán (*)", "Giá vốn", "Tồn kho", "Quản lý lô-hạn sử dụng (1/0)", "Hạn sử dụng (yyyy-MM-dd)"
        ];
        for (var i = 0; i < headers.Length; i++) ws.Cell(1, i + 1).Value = headers[i];

        // Row 2: Bỏ trống Mã hàng (tự sinh, phải tránh SP000002 đã được Row 3 đăng ký -> sinh SP000003)
        ws.Cell(2, 1).Value = string.Empty;
        ws.Cell(2, 2).Value = "SP tự sinh mã";
        ws.Cell(2, 3).Value = "Nhóm hoàn toàn mới";
        ws.Cell(2, 5).Value = "Cái";
        ws.Cell(2, 6).Value = 10000;
        ws.Cell(2, 7).Value = 7000;
        ws.Cell(2, 8).Value = 5;
        ws.Cell(2, 9).Value = 0;

        // Row 3: Đăng ký tường minh SP000002 (có lô-HSD + Barcode 8930009990001)
        ws.Cell(3, 1).Value = "SP000002";
        ws.Cell(3, 2).Value = "SP mã tường minh";
        ws.Cell(3, 3).Value = "DM001";
        ws.Cell(3, 4).Value = "8930009990001";
        ws.Cell(3, 5).Value = "Hộp";
        ws.Cell(3, 6).Value = 20000;
        ws.Cell(3, 7).Value = 12000;
        ws.Cell(3, 8).Value = 10;
        ws.Cell(3, 9).Value = 1;
        ws.Cell(3, 10).Value = futureExpiry;

        // Row 4: Dòng bổ sung lô cho SP000002 nhưng đổi sang mã vạch khác -> ERROR (EX-4)
        ws.Cell(4, 1).Value = "SP000002";
        ws.Cell(4, 2).Value = "SP mã tường minh";
        ws.Cell(4, 3).Value = "DM001";
        ws.Cell(4, 4).Value = "8930009999999";
        ws.Cell(4, 5).Value = "Hộp";
        ws.Cell(4, 6).Value = 20000;
        ws.Cell(4, 7).Value = 12000;
        ws.Cell(4, 8).Value = 5;
        ws.Cell(4, 9).Value = 1;
        ws.Cell(4, 10).Value = futureExpiry;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;

        var committed = await service.ImportInitialInventoryAsync(ms, "edge-cases.xlsx", branch.Id, previewOnly: false);

        Assert.Equal(2, committed.CreateCount);
        Assert.Equal(1, committed.ErrorCount);
        Assert.Equal("SP000003", committed.Rows[0].ProductCode);
        Assert.Equal("SP000002", committed.Rows[1].ProductCode);
        Assert.Equal("ERROR", committed.Rows[2].Action);
        Assert.Contains("không được thay đổi Mã vạch", committed.Rows[2].Message);

        var newCat = await db.Categories.SingleAsync(c => c.Name == "Nhóm hoàn toàn mới");
        Assert.Equal("DM004", newCat.CategoryCode);
    }

    [Fact]
    public async Task ImportInitialInventoryAsync_SyncedCreateValidationRules_ShouldRejectInvalidRows()
    {
        var fixture = CreateFixture();
        var db = fixture.Db;
        var service = fixture.Service;

        var branch = new Branch
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            BranchCode = "CN-SYNC",
            Name = "CN Sync Validate"
        };
        db.Branches.Add(branch);
        await db.SaveChangesAsync();

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(ProductExcelService.ProductSheetName);
        string[] headers =
        [
            "Mã hàng", "Tên hàng (*)", "Nhóm hàng (*)", "Mã vạch", "ĐVT (*)",
            "Mã ĐVT Cơ bản", "Quy đổi", "Giá bán (*)", "Giá vốn", "Tồn kho"
        ];
        for (var i = 0; i < headers.Length; i++) ws.Cell(1, i + 1).Value = headers[i];

        // Row 2: SP mới có tồn kho > 0 nhưng Giá bán = 0 -> ERROR
        ws.Cell(2, 1).Value = "SP-ZERO-PRICE";
        ws.Cell(2, 2).Value = "SP giá bán 0 có tồn";
        ws.Cell(2, 3).Value = "DM001";
        ws.Cell(2, 5).Value = "Cái";
        ws.Cell(2, 8).Value = 0;
        ws.Cell(2, 9).Value = 5000;
        ws.Cell(2, 10).Value = 10;

        // Row 3: Giá bán vượt trần 1.000.000.000 đ & Mã vạch chứa khoảng trắng & Tên nhóm > 100 ký tự -> ERROR
        ws.Cell(3, 1).Value = "SP-OVER-CAP";
        ws.Cell(3, 2).Value = "SP vượt trần giá";
        ws.Cell(3, 3).Value = new string('A', 101);
        ws.Cell(3, 4).Value = "893 123456";
        ws.Cell(3, 5).Value = "Cái";
        ws.Cell(3, 8).Value = 1_500_000_000m;
        ws.Cell(3, 9).Value = 1_200_000_000m;
        ws.Cell(3, 10).Value = 0;

        // Row 4: SP gốc hợp lệ có tồn kho ban đầu > 0 (để test các dòng ĐVT quy đổi bên dưới)
        ws.Cell(4, 1).Value = "SP-BASE-OK";
        ws.Cell(4, 2).Value = "SP gốc hợp lệ";
        ws.Cell(4, 3).Value = "DM001";
        ws.Cell(4, 5).Value = "Lon";
        ws.Cell(4, 8).Value = 10000;
        ws.Cell(4, 9).Value = 7000;
        ws.Cell(4, 10).Value = 20;

        // Row 5: ĐVT quy đổi trùng BaseUnit ("Lon"), giá bán = 0 khi SP có tồn, tỷ lệ > 100_000, barcode có khoảng trắng -> ERROR
        ws.Cell(5, 5).Value = "Lon";
        ws.Cell(5, 6).Value = "SP-BASE-OK";
        ws.Cell(5, 7).Value = 100001;
        ws.Cell(5, 8).Value = 0;
        ws.Cell(5, 4).Value = "893 999999";

        // Row 6: ĐVT quy đổi tên > 30 ký tự -> ERROR
        ws.Cell(6, 5).Value = new string('B', 31);
        ws.Cell(6, 6).Value = "SP-BASE-OK";
        ws.Cell(6, 7).Value = 24;
        ws.Cell(6, 8).Value = 220000;

        // Row 7: ĐVT quy đổi hợp lệ ("Thùng") -> OK
        ws.Cell(7, 5).Value = "Thùng";
        ws.Cell(7, 6).Value = "SP-BASE-OK";
        ws.Cell(7, 7).Value = 24;
        ws.Cell(7, 8).Value = 220000;

        // Row 8: ĐVT quy đổi trùng tên "Thùng" trong cùng file -> ERROR
        ws.Cell(8, 5).Value = "Thùng";
        ws.Cell(8, 6).Value = "SP-BASE-OK";
        ws.Cell(8, 7).Value = 12;
        ws.Cell(8, 8).Value = 110000;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;

        var preview = await service.ImportInitialInventoryAsync(ms, "sync-validate.xlsx", branch.Id, previewOnly: true);

        Assert.Equal(1, preview.CreateCount);
        Assert.Equal(1, preview.UpdateCount);
        Assert.Equal(5, preview.ErrorCount);

        Assert.Equal("ERROR", preview.Rows[0].Action);
        Assert.Contains("bắt buộc phải nhập Giá bán > 0", preview.Rows[0].Message);

        Assert.Equal("ERROR", preview.Rows[1].Action);
        Assert.Contains("Tên nhóm hàng tối đa 100 ký tự", preview.Rows[1].Message);
        Assert.Contains("Mã vạch không được chứa khoảng trắng", preview.Rows[1].Message);
        Assert.Contains("1.000.000.000", preview.Rows[1].Message);

        Assert.Equal("CREATE", preview.Rows[2].Action);

        Assert.Equal("ERROR", preview.Rows[3].Action);
        Assert.Contains("không được vượt quá 100.000", preview.Rows[3].Message);
        Assert.Contains("không được chứa khoảng trắng", preview.Rows[3].Message);
        Assert.Contains("không được trùng với ĐVT cơ bản", preview.Rows[3].Message);
        Assert.Contains("phải lớn hơn 0 khi sản phẩm có tồn kho ban đầu", preview.Rows[3].Message);

        Assert.Equal("ERROR", preview.Rows[4].Action);
        Assert.Contains("tối đa 30 ký tự", preview.Rows[4].Message);

        Assert.Equal("UPDATE", preview.Rows[5].Action);

        Assert.Equal("ERROR", preview.Rows[6].Action);
        Assert.Contains("bị trùng trong file Excel", preview.Rows[6].Message);
    }
}
