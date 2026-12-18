using System.Linq.Expressions;
using MT_GRMS.Application.Catalog;
using MT_GRMS.Application.Catalog.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.UnitTests.Catalog;

public class CatalogServiceTests
{
    private class FakeUnitOfWork : IUnitOfWork
    {
        public bool SaveChangesCalled { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveChangesCalled = true;
            return Task.FromResult(1);
        }
    }

    private class FakeTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-test";
        public Guid CurrentUserId { get; set; } = Guid.NewGuid();
        public Guid? CurrentBranchId { get; set; } = Guid.NewGuid();
        public string CurrentRole { get; set; } = "STORE_OWNER";

        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }

        public void SetRole(string? role)
        {
            CurrentRole = role ?? "STAFF";
        }
    }

    private class FakeProductRepository : IProductRepository
    {
        public List<Product> Products { get; } = new();
        public HashSet<Guid> OrderedProductIds { get; } = new();

        public Task<(IReadOnlyList<Product> Items, int TotalCount)> GetPagedListAsync(
            ProductQueryFilter filter,
            CancellationToken cancellationToken = default)
        {
            var query = Products.Where(p => !p.IsDeleted);

            if (!string.IsNullOrWhiteSpace(filter.SearchTerm))
            {
                var term = filter.SearchTerm.Trim().ToLower();
                query = query.Where(p =>
                    p.Name.ToLower().Contains(term) ||
                    p.ProductCode.ToLower().Contains(term) ||
                    (p.Barcode != null && p.Barcode.ToLower().Contains(term)));
            }

            if (filter.CategoryId.HasValue)
            {
                query = query.Where(p => p.CategoryId == filter.CategoryId.Value);
            }

            var total = query.Count();
            var items = query
                .Skip((filter.PageIndex - 1) * filter.PageSize)
                .Take(filter.PageSize)
                .ToList();

            return Task.FromResult<(IReadOnlyList<Product> Items, int TotalCount)>((items, total));
        }

        public Task<Product?> GetByIdWithCategoryAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Products.FirstOrDefault(p => p.Id == id && !p.IsDeleted));
        }

        public Task<bool> ExistsByCodeAsync(string code, Guid? excludeId = null, Guid? branchId = null, CancellationToken cancellationToken = default)
        {
            var scopedBranchId = branchId.HasValue && branchId.Value != Guid.Empty ? branchId : null;
            var exists = Products.Any(p =>
                !p.IsDeleted &&
                (!scopedBranchId.HasValue || p.BranchId == scopedBranchId.Value) &&
                p.ProductCode.Equals(code.Trim(), StringComparison.OrdinalIgnoreCase) &&
                (!excludeId.HasValue || p.Id != excludeId.Value));
            return Task.FromResult(exists);
        }

        public Task<bool> ExistsByBarcodeAsync(string barcode, Guid? excludeId = null, Guid? branchId = null, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(barcode)) return Task.FromResult(false);
            var scopedBranchId = branchId.HasValue && branchId.Value != Guid.Empty ? branchId : null;
            var exists = Products.Any(p =>
                !p.IsDeleted &&
                (!scopedBranchId.HasValue || p.BranchId == scopedBranchId.Value) &&
                p.Barcode != null &&
                p.Barcode.Equals(barcode.Trim(), StringComparison.OrdinalIgnoreCase) &&
                (!excludeId.HasValue || p.Id != excludeId.Value));
            return Task.FromResult(exists);
        }

        public Task<bool> ExistsByUnitBarcodeAsync(string barcode, Guid? excludeProductId = null, Guid? branchId = null, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(barcode)) return Task.FromResult(false);
            var scopedBranchId = branchId.HasValue && branchId.Value != Guid.Empty ? branchId : null;
            var exists = Products.Any(p =>
                !p.IsDeleted &&
                (!scopedBranchId.HasValue || p.BranchId == scopedBranchId.Value) &&
                (!excludeProductId.HasValue || p.Id != excludeProductId.Value) &&
                p.Units.Any(u =>
                    !u.IsDeleted &&
                    u.Barcode != null &&
                    u.Barcode.Equals(barcode.Trim(), StringComparison.OrdinalIgnoreCase)));
            return Task.FromResult(exists);
        }

        public Task<string?> GetMaxSequentialCodeAsync(string prefix, int totalLength, CancellationToken cancellationToken = default)
        {
            var max = Products
                .Where(p => !p.IsDeleted && p.ProductCode.ToUpper().StartsWith(prefix.ToUpper()) && p.ProductCode.Length == totalLength)
                .OrderByDescending(p => p.ProductCode)
                .Select(p => p.ProductCode)
                .FirstOrDefault();
            return Task.FromResult(max);
        }

        public Task<Product?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Products.FirstOrDefault(p => p.Id == id && !p.IsDeleted));
        }

        public Task<IReadOnlyList<Product>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<Product>>(Products.Where(p => !p.IsDeleted).ToList());
        }

        public Task<IReadOnlyList<Product>> FindAsync(Expression<Func<Product, bool>> predicate, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<Product>>(Products.AsQueryable().Where(predicate).ToList());
        }

        public Task AddAsync(Product entity, CancellationToken cancellationToken = default)
        {
            Products.Add(entity);
            return Task.CompletedTask;
        }

        public void Update(Product entity)
        {
            var idx = Products.FindIndex(p => p.Id == entity.Id);
            if (idx >= 0) Products[idx] = entity;
        }

        public void Delete(Product entity)
        {
            entity.IsDeleted = true;
        }

        public Dictionary<Guid, decimal> OnHandStockByProductId { get; } = new();

        public Task<decimal> GetTotalOnHandStockAsync(Guid productId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(OnHandStockByProductId.TryGetValue(productId, out var qty) ? qty : 0m);
        }

        public Task<bool> HasOrdersAsync(Guid productId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(OrderedProductIds.Contains(productId));
        }

        public Task<HashSet<Guid>> GetProductIdsWithOrdersAsync(IEnumerable<Guid> productIds, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(productIds.Where(id => OrderedProductIds.Contains(id)).ToHashSet());
        }

        public Task DeleteWithUnitsAsync(Product product, CancellationToken cancellationToken = default)
        {
            product.IsDeleted = true;
            foreach (var unit in product.Units)
            {
                unit.IsDeleted = true;
            }
            return Task.CompletedTask;
        }

        public Task<Dictionary<Guid, Product>> GetProductsByIdsAsync(
            IEnumerable<Guid> productIds,
            CancellationToken cancellationToken = default)
        {
            var idSet = productIds.ToHashSet();
            return Task.FromResult(Products.Where(p => !p.IsDeleted && idSet.Contains(p.Id)).ToDictionary(p => p.Id));
        }

        public Task ReplaceProductComponentsAsync(
            Product product,
            IReadOnlyList<ProductComponent> newComponents,
            CancellationToken cancellationToken = default)
        {
            product.Components.Clear();
            foreach (var comp in newComponents)
            {
                product.Components.Add(comp);
            }
            return Task.CompletedTask;
        }
    }

    private class FakeCategoryRepo : ICategoryRepository
    {
        public List<Category> Categories { get; } = new();

        public Task<Category?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Categories.FirstOrDefault(c => c.Id == id && !c.IsDeleted));
        }

        public Task<IReadOnlyList<CategoryResponse>> GetAllWithProductCountAsync(CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
        public Task<CategoryResponse?> GetByIdWithProductCountAsync(Guid id, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
        public Task<bool> ExistsByNameAsync(string name, Guid? excludeId = null, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
        public Task<bool> ExistsByCodeAsync(string code, Guid? excludeId = null, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
        public Task<string?> GetMaxSequentialCodeAsync(string prefix, int totalLength, CancellationToken cancellationToken = default)
            => Task.FromResult<string?>(null);
        public Task<int> GetProductCountAsync(Guid categoryId, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
        public Task<IReadOnlyList<Category>> GetAllAsync(CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
        public Task<IReadOnlyList<Category>> FindAsync(Expression<Func<Category, bool>> predicate, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
        public Task AddAsync(Category entity, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
        public void Update(Category entity) { }
        public void Delete(Category entity) { }
    }

    private static (CatalogService Service, FakeProductRepository ProdRepo, FakeCategoryRepo CatRepo, object? Unused, FakeUnitOfWork Uow, FakeTenantContext Tenant, Guid CategoryId) CreateSut(string role = "STORE_OWNER")
    {
        var prodRepo = new FakeProductRepository();
        var catRepo = new FakeCategoryRepo();
        var uow = new FakeUnitOfWork();
        var tenant = new FakeTenantContext { CurrentRole = role };

        var catId = Guid.NewGuid();
        catRepo.Categories.Add(new Category { Id = catId, Name = "Bánh kẹo", CategoryCode = "CAT000001" });

        var service = new CatalogService(prodRepo, catRepo, uow, tenant);
        return (service, prodRepo, catRepo, null, uow, tenant, catId);
    }

    [Fact]
    public async Task GetProductsPagedAsync_SearchFilter_ReturnsCorrectResult()
    {
        var (service, prodRepo, _, _, _, _, catId) = CreateSut();

        prodRepo.Products.Add(new Product { Id = Guid.NewGuid(), Name = "Bánh quy Danisa", CategoryId = catId, ProductCode = "SP-01", Barcode = "111" });
        prodRepo.Products.Add(new Product { Id = Guid.NewGuid(), Name = "Kẹo mút Chupa Chups", CategoryId = catId, ProductCode = "SP-02", Barcode = "222" });
        prodRepo.Products.Add(new Product { Id = Guid.NewGuid(), Name = "Sữa tươi TH True Milk", CategoryId = Guid.NewGuid(), ProductCode = "SP-03", Barcode = "333" });

        var result = await service.GetProductsPagedAsync(new ProductQueryFilter { SearchTerm = "Bánh", PageIndex = 1, PageSize = 10 });

        Assert.Single(result.Items);
        Assert.Equal("Bánh quy Danisa", result.Items[0].Name);
        Assert.Equal(1, result.TotalItems);
    }

    [Fact]
    public async Task CreateProductAsync_ValidRequest_AutoGeneratesSkuAndDefaultBaseUnit()
    {
        var (service, prodRepo, _, _, uow, _, catId) = CreateSut();

        var request = new ProductCreateRequest(
            Name: "  Coca Cola 320ml  ",
            CategoryId: catId,
            SellingPrice: 10000,
            CostPrice: 7500,
            BaseUnit: "  Lon  ",
            IsBaseUnitPurchaseUnit: true
        );

        var result = await service.CreateProductAsync(request);

        Assert.NotNull(result);
        Assert.Equal("SP000001", result.ProductCode);
        Assert.Null(result.Barcode);
        Assert.Equal("Coca Cola 320ml", result.Name);
        Assert.Equal("Lon", result.BaseUnit);
        Assert.True(result.IsBaseUnitPurchaseUnit);
        Assert.Equal("Lon", result.PurchaseUnit);
        Assert.Single(prodRepo.Products[0].Units);
        Assert.True(prodRepo.Products[0].Units.First().IsBaseUnit);
        Assert.True(prodRepo.Products[0].Units.First().IsPurchaseUnit);
        Assert.True(uow.SaveChangesCalled);
    }

    [Fact]
    public async Task CreateProductAsync_WhenProductCodeIsEmptyAndPreviousExists_GeneratesNextCode_SP000002()
    {
        var (service, prodRepo, _, _, _, _, catId) = CreateSut();
        prodRepo.Products.Add(new Product { Id = Guid.NewGuid(), Name = "Sản phẩm 1", ProductCode = "SP000001" });

        var request = new ProductCreateRequest("Bánh AFC", catId, 15000m, ProductCode: null, Barcode: "");

        var result = await service.CreateProductAsync(request);

        Assert.Equal("SP000002", result.ProductCode);
        Assert.Null(result.Barcode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task CreateProductAsync_EmptyName_ThrowsArgumentException(string invalidName)
    {
        var (service, _, _, _, _, _, catId) = CreateSut();
        var request = new ProductCreateRequest(invalidName, catId, 10000m);

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => service.CreateProductAsync(request));
        Assert.Contains("Tên sản phẩm không được để trống", ex.Message);
    }

    [Fact]
    public async Task CreateProductAsync_NameExceeds200Chars_ThrowsArgumentException()
    {
        var (service, _, _, _, _, _, catId) = CreateSut();
        var request = new ProductCreateRequest(new string('A', 201), catId, 10000m);

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => service.CreateProductAsync(request));
        Assert.Contains("không được vượt quá 200 ký tự", ex.Message);
    }

    [Fact]
    public async Task CreateProductAsync_BaseUnitExceeds30Chars_ThrowsArgumentException()
    {
        var (service, _, _, _, _, _, catId) = CreateSut();
        var request = new ProductCreateRequest("Bánh quy", catId, 10000m, BaseUnit: new string('U', 31));

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => service.CreateProductAsync(request));
        Assert.Contains("Tên đơn vị cơ bản không được vượt quá 30 ký tự", ex.Message);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1_000_000_001)]
    public async Task CreateProductAsync_InvalidSellingPrice_ThrowsArgumentException(decimal invalidSellingPrice)
    {
        var (service, _, _, _, _, _, catId) = CreateSut();
        var request = new ProductCreateRequest("Bánh quy", catId, invalidSellingPrice);

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => service.CreateProductAsync(request));
        Assert.Contains("Giá bán", ex.Message);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1_000_000_001)]
    public async Task CreateProductAsync_InvalidCostPrice_ThrowsArgumentException(decimal invalidCostPrice)
    {
        var (service, _, _, _, _, _, catId) = CreateSut();
        var request = new ProductCreateRequest("Bánh quy", catId, 20000m, CostPrice: invalidCostPrice);

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => service.CreateProductAsync(request));
        Assert.Contains("Giá vốn", ex.Message);
    }

    [Theory]
    [InlineData(-5, 100)]
    [InlineData(50, 20)]
    public async Task CreateProductAsync_InvalidStockThresholds_ThrowsArgumentException(decimal minStock, decimal maxStock)
    {
        var (service, _, _, _, _, _, catId) = CreateSut();
        var request = new ProductCreateRequest("Bánh quy", catId, 20000m, MinStock: minStock, MaxStock: maxStock);

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => service.CreateProductAsync(request));
        Assert.Contains("Định mức tồn kho không hợp lệ", ex.Message);
    }

    [Fact]
    public async Task CreateProductAsync_DescriptionOrInternalNoteTooLong_ThrowsArgumentException()
    {
        var (service, _, _, _, _, _, catId) = CreateSut();

        var reqLongDesc = new ProductCreateRequest("Bánh quy", catId, 20000m, Description: new string('D', 1001));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateProductAsync(reqLongDesc));

        var reqLongNote = new ProductCreateRequest("Bánh quy", catId, 20000m, InternalNote: new string('N', 501));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateProductAsync(reqLongNote));
    }

    [Theory]
    [InlineData("SP 001")]
    [InlineData("SP@001")]
    [InlineData("MÃ_CÓ_DẤU")]
    public async Task CreateProductAsync_InvalidProductCodeFormat_ThrowsArgumentException(string invalidCode)
    {
        var (service, _, _, _, _, _, catId) = CreateSut();
        var request = new ProductCreateRequest("Bánh quy", catId, 20000m, ProductCode: invalidCode);

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => service.CreateProductAsync(request));
        Assert.Contains("Mã hàng", ex.Message);
    }

    [Fact]
    public async Task CreateProductAsync_DuplicateProductCode_ThrowsBusinessException()
    {
        var (service, prodRepo, _, _, _, tenantContext, catId) = CreateSut();
        prodRepo.Products.Add(new Product { Id = Guid.NewGuid(), BranchId = tenantContext.CurrentBranchId!.Value, Name = "Pepsi", ProductCode = "SP-01", CategoryId = catId });

        var request = new ProductCreateRequest("Coca Cola", catId, 10000m, ProductCode: "sp-01");

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateProductAsync(request));
        Assert.Equal("PRODUCT_CODE_EXISTS", ex.ErrorCode);
    }

    [Theory]
    [InlineData("893 123 456")]
    [InlineData("123456789012345678901234567890123456789012345678901")] // 51 chars
    public async Task CreateProductAsync_InvalidBarcodeFormatOrLength_ThrowsArgumentException(string invalidBarcode)
    {
        var (service, _, _, _, _, _, catId) = CreateSut();
        var request = new ProductCreateRequest("Bánh quy", catId, 20000m, Barcode: invalidBarcode);

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => service.CreateProductAsync(request));
        Assert.Contains("Mã vạch không hợp lệ", ex.Message);
    }

    [Fact]
    public async Task CreateProductAsync_DuplicateBarcode_ThrowsBusinessException()
    {
        var (service, prodRepo, _, _, _, tenantContext, catId) = CreateSut();
        prodRepo.Products.Add(new Product { Id = Guid.NewGuid(), BranchId = tenantContext.CurrentBranchId!.Value, Name = "Pepsi 320ml", Barcode = "893111222", ProductCode = "SP-01", CategoryId = catId });

        var request = new ProductCreateRequest(
            Name: "Coca Cola 320ml",
            CategoryId: catId,
            SellingPrice: 10000,
            Barcode: "893111222"
        );

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateProductAsync(request));
        Assert.Equal("PRODUCT_BARCODE_EXISTS", ex.ErrorCode);
    }

    [Fact]
    public async Task CreateProductAsync_EmptyCategoryIdOrNonExistentCategory_ThrowsException()
    {
        var (service, _, _, _, _, _, _) = CreateSut();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.CreateProductAsync(new ProductCreateRequest("SP", Guid.Empty, 10000m)));

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.CreateProductAsync(new ProductCreateRequest("SP", Guid.NewGuid(), 10000m)));
        Assert.Equal("CATEGORY_NOT_FOUND", ex.ErrorCode);
    }

    [Fact]
    public async Task BR_SEC_01_CashierRole_ConcealsCostPrice()
    {
        var (service, prodRepo, _, _, _, _, _) = CreateSut(role: "CASHIER");

        var prodId = Guid.NewGuid();
        prodRepo.Products.Add(new Product
        {
            Id = prodId,
            Name = "Bia Heineken",
            ProductCode = "SP-BEER",
            Barcode = "999888",
            CostPrice = 18000,
            Units = { new ProductUnit(prodId, "Cái", 1m, 22000m, isBaseUnit: true) }
        });

        var result = await service.GetByIdAsync(prodId);

        Assert.NotNull(result);
        Assert.Null(result.CostPrice);
        Assert.Equal(22000, result.SellingPrice);
    }

    [Fact]
    public async Task BR_SEC_01_StoreOwnerRole_RevealsCostPrice()
    {
        var (service, prodRepo, _, _, _, _, _) = CreateSut(role: "STORE_OWNER");

        var prodId = Guid.NewGuid();
        prodRepo.Products.Add(new Product
        {
            Id = prodId,
            Name = "Bia Heineken",
            ProductCode = "SP-BEER",
            Barcode = "999888",
            CostPrice = 18000,
            Units = { new ProductUnit(prodId, "Cái", 1m, 22000m, isBaseUnit: true) }
        });

        var result = await service.GetByIdAsync(prodId);

        Assert.NotNull(result);
        Assert.Equal(18000, result.CostPrice);
        Assert.Equal(22000, result.SellingPrice);
    }

    [Fact]
    public async Task UpdateProductAsync_PriceChanged_UpdatesBaseUnitAndPurchaseUnit()
    {
        var (service, prodRepo, _, _, uow, _, catId) = CreateSut();

        var prodId = Guid.NewGuid();
        var product = new Product
        {
            Id = prodId,
            Name = "Bánh Oreo",
            ProductCode = "SP000001",
            CategoryId = catId,
            BaseUnit = "Gói",
            CostPrice = 15000m
        };
        product.Units.Add(new ProductUnit(prodId, "Gói", 1m, 20000m, isBaseUnit: true, isPurchaseUnit: false));
        product.Units.Add(new ProductUnit(prodId, "Thùng", 24m, 450000m, isBaseUnit: false, isPurchaseUnit: true));
        prodRepo.Products.Add(product);

        var updateReq = new ProductUpdateRequest(
            Name: "Bánh Oreo Vani",
            CategoryId: catId,
            SellingPrice: 12000m, // Dưới giá vốn 15000m
            CostPrice: 15000m,
            BaseUnit: "Hộp",
            IsBaseUnitPurchaseUnit: true
        );

        var response = await service.UpdateProductAsync(prodId, updateReq);

        Assert.Equal("Bánh Oreo Vani", response.Name);
        Assert.Equal("Hộp", response.BaseUnit);
        Assert.Equal(12000m, response.SellingPrice);
        Assert.True(response.IsBaseUnitPurchaseUnit);
        Assert.Equal("Hộp", response.PurchaseUnit);

        var secondaryUnit = product.Units.First(u => !u.IsBaseUnit);
        Assert.False(secondaryUnit.IsPurchaseUnit);
        Assert.True(uow.SaveChangesCalled);
    }

    [Fact]
    public async Task DeleteProductAsync_ExistingProduct_SoftDeletesProductAndUnits()
    {
        var (service, prodRepo, _, _, uow, _, _) = CreateSut();

        var prodId = Guid.NewGuid();
        var product = new Product { Id = prodId, Name = "Sản phẩm test", ProductCode = "SP-DEL", Barcode = "DEL123" };
        var unit = new ProductUnit(prodId, "Thùng", 10, 100000, "BARCODE-THUNG");
        product.Units.Add(unit);
        prodRepo.Products.Add(product);

        await service.DeleteProductAsync(prodId);

        Assert.True(product.IsDeleted);
        Assert.True(unit.IsDeleted);
        Assert.True(uow.SaveChangesCalled);
    }

    [Fact]
    public async Task DeleteProductAsync_WhenProductHasOrders_ThrowsBusinessException()
    {
        var (service, prodRepo, _, _, _, _, _) = CreateSut();

        var prodId = Guid.NewGuid();
        var product = new Product { Id = prodId, Name = "Sản phẩm đã có đơn hàng", ProductCode = "SP-ORDERED" };
        prodRepo.Products.Add(product);
        prodRepo.OrderedProductIds.Add(prodId);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.DeleteProductAsync(prodId));
        Assert.Equal("PRODUCT_HAS_ORDERS", ex.ErrorCode);
        Assert.False(product.IsDeleted);
    }

    [Fact]
    public async Task CreateProduct_WithMultipleImageUrls_StoresListAndSetsAvatarAsFirstImage()
    {
        var (service, prodRepo, _, _, _, _, catId) = CreateSut();

        var request = new ProductCreateRequest(
            Name: "Nước tăng lực RedBull",
            CategoryId: catId,
            SellingPrice: 15000m,
            ImageUrls: new List<string> { "https://res.cloudinary.com/img1.png", "https://res.cloudinary.com/img2.png" }
        );

        var response = await service.CreateProductAsync(request);

        Assert.Equal(2, response.ImageUrls?.Count);
        Assert.Equal("https://res.cloudinary.com/img1.png", response.ImageUrl);
        Assert.Single(prodRepo.Products);
        Assert.Equal(2, prodRepo.Products[0].ImageUrls.Count);
        Assert.Equal("https://res.cloudinary.com/img1.png", prodRepo.Products[0].ImageUrls.FirstOrDefault());
    }

    [Fact]
    public async Task GetByBarcodeAsync_Variants_ShouldWork()
    {
        var (service, prodRepo, _, _, _, _, catId) = CreateSut();

        // 1. Empty/null returns null
        Assert.Null(await service.GetByBarcodeAsync(""));
        Assert.Null(await service.GetByBarcodeAsync("   "));

        // 2. Non-existent returns null
        Assert.Null(await service.GetByBarcodeAsync("NON_EXISTENT_BARCODE"));

        // 3. Match by Barcode
        var prod1 = new Product { Id = Guid.NewGuid(), Name = "Bánh Snack", ProductCode = "SP-SNACK", Barcode = "893500112233", CategoryId = catId };
        prodRepo.Products.Add(prod1);
        var res1 = await service.GetByBarcodeAsync("893500112233");
        Assert.NotNull(res1);
        Assert.Equal(prod1.Id, res1.Id);

        // 4. Match by ProductCode
        var resCode = await service.GetByBarcodeAsync("SP-SNACK");
        Assert.NotNull(resCode);
        Assert.Equal(prod1.Id, resCode.Id);
    }

    [Fact]
    public async Task GetAllAsync_ShouldReturnAllProductsWithOrderFlags()
    {
        var (service, prodRepo, _, _, _, _, catId) = CreateSut();

        var prod1 = new Product { Id = Guid.NewGuid(), Name = "Kem đánh răng", ProductCode = "SP-KDR", CategoryId = catId };
        var prod2 = new Product { Id = Guid.NewGuid(), Name = "Bàn chải", ProductCode = "SP-BC", CategoryId = catId };
        prodRepo.Products.Add(prod1);
        prodRepo.Products.Add(prod2);
        prodRepo.OrderedProductIds.Add(prod1.Id);

        var all = await service.GetAllAsync();
        Assert.Equal(2, all.Count);
        Assert.True(all.First(p => p.Id == prod1.Id).HasOrders);
        Assert.False(all.First(p => p.Id == prod2.Id).HasOrders);
    }

    [Fact]
    public async Task UpdateProductAsync_ValidationErrors_ShouldThrowExpectedExceptions()
    {
        var (service, prodRepo, catRepo, _, _, _, catId) = CreateSut();
        var prodId = Guid.NewGuid();
        var existing = new Product
        {
            Id = prodId,
            Name = "Existing Product",
            ProductCode = "SP-001",
            Barcode = "893000001",
            CostPrice = 30000m,
            CategoryId = catId,
            BaseUnit = "Gói",
            Units = { new ProductUnit(prodId, "Gói", 1m, 50000m, isBaseUnit: true) }
        };
        prodRepo.Products.Add(existing);

        var validReq = new ProductUpdateRequest(
            Name: "Updated Name",
            CategoryId: catId,
            BaseUnit: "Hộp",
            CostPrice: 30000m,
            SellingPrice: 50000m,
            MinStock: 5,
            MaxStock: 50,
            Barcode: "893000002",
            Description: "Mo ta",
            InternalNote: "Ghi chu",
            VatRate: 10,
            Status: "Active"
        );

        // 1. Empty name
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateProductAsync(prodId, validReq with { Name = "" }));

        // 2. Name > 200 chars
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateProductAsync(prodId, validReq with { Name = new string('A', 201) }));

        // 3. BaseUnit > 30 chars
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateProductAsync(prodId, validReq with { BaseUnit = new string('U', 31) }));

        // 4. SellingPrice < 0 or > 1B
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateProductAsync(prodId, validReq with { SellingPrice = -1 }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateProductAsync(prodId, validReq with { SellingPrice = 1_000_000_001m }));

        // 5. CostPrice < 0 or > 1B
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateProductAsync(prodId, validReq with { CostPrice = -1 }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateProductAsync(prodId, validReq with { CostPrice = 1_000_000_001m }));

        // 6. MinStock < 0 or MaxStock < MinStock
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateProductAsync(prodId, validReq with { MinStock = -1 }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateProductAsync(prodId, validReq with { MinStock = 10, MaxStock = 5 }));

        // 7. Description > 1000
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateProductAsync(prodId, validReq with { Description = new string('D', 1001) }));

        // 8. InternalNote > 500
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateProductAsync(prodId, validReq with { InternalNote = new string('N', 501) }));

        // 9. Non-existent product
        await Assert.ThrowsAsync<NotFoundException>(() => service.UpdateProductAsync(Guid.NewGuid(), validReq));

        // 10. Empty category id
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateProductAsync(prodId, validReq with { CategoryId = Guid.Empty }));

        // 11. Category not found
        await Assert.ThrowsAsync<BusinessException>(() => service.UpdateProductAsync(prodId, validReq with { CategoryId = Guid.NewGuid() }));

        // 12. Barcode with whitespace or > 50
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateProductAsync(prodId, validReq with { Barcode = "BAR CODE" }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateProductAsync(prodId, validReq with { Barcode = new string('1', 51) }));

        // 13. Barcode duplicate
        var otherProd = new Product { Id = Guid.NewGuid(), Name = "Other", ProductCode = "SP-002", Barcode = "893999999" };
        prodRepo.Products.Add(otherProd);
        var exDup = await Assert.ThrowsAsync<BusinessException>(() => service.UpdateProductAsync(prodId, validReq with { Barcode = "893999999" }));
        Assert.Equal("PRODUCT_BARCODE_EXISTS", exDup.ErrorCode);

        // 14. Empty barcode clears barcode
        var updatedEmptyBarcode = await service.UpdateProductAsync(prodId, validReq with { Barcode = "" });
        Assert.Null(updatedEmptyBarcode.Barcode);

        // 15. Status change to Inactive
        var updatedInactive = await service.UpdateProductAsync(prodId, validReq with { Status = "Inactive" });
        Assert.Equal("Inactive", updatedInactive.Status);
    }

    [Fact]
    public async Task CreateAndUpdateProduct_EmptyBaseUnit_ThrowsArgumentException()
    {
        var (service, _, _, _, _, _, catId) = CreateSut();

        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateProductAsync(new ProductCreateRequest(
            Name: "Nước lọc",
            CategoryId: catId,
            SellingPrice: 5000m,
            BaseUnit: ""
        )));

        var created = await service.CreateProductAsync(new ProductCreateRequest(
            Name: "Nước lọc",
            CategoryId: catId,
            SellingPrice: 5000m,
            BaseUnit: "Chai"
        ));

        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateProductAsync(created.Id, new ProductUpdateRequest(
            Name: "Nước lọc",
            CategoryId: catId,
            SellingPrice: 5000m,
            BaseUnit: "   "
        )));
    }

    [Fact]
    public async Task UpdateProduct_MultiImageSync_MovesPrimaryImageUrlFirstAndPreservesAllImages()
    {
        var (service, _, _, _, _, _, catId) = CreateSut();

        var created = await service.CreateProductAsync(new ProductCreateRequest(
            Name: "Sữa tươi",
            CategoryId: catId,
            SellingPrice: 30000m,
            BaseUnit: "Hộp",
            ImageUrl: "https://cdn.test/mat-truoc.jpg",
            ImageUrls: new List<string> { "https://cdn.test/mat-truoc.jpg", "https://cdn.test/mat-sau.jpg" }
        ));

        Assert.Equal("https://cdn.test/mat-truoc.jpg", created.ImageUrl);
        Assert.Equal(2, created.ImageUrls!.Count);

        // Switch primary image to mat-sau.jpg while passing both images in original order
        var updated = await service.UpdateProductAsync(created.Id, new ProductUpdateRequest(
            Name: "Sữa tươi",
            CategoryId: catId,
            SellingPrice: 30000m,
            BaseUnit: "Hộp",
            ImageUrl: "https://cdn.test/mat-sau.jpg",
            ImageUrls: new List<string> { "https://cdn.test/mat-truoc.jpg", "https://cdn.test/mat-sau.jpg" }
        ));

        Assert.Equal("https://cdn.test/mat-sau.jpg", updated.ImageUrl);
        Assert.Equal(new[] { "https://cdn.test/mat-sau.jpg", "https://cdn.test/mat-truoc.jpg" }, updated.ImageUrls);

        // Updating only ImageUrl (ImageUrls == null) promotes new image without losing existing images
        var updatedPrimaryOnly = await service.UpdateProductAsync(created.Id, new ProductUpdateRequest(
            Name: "Sữa tươi",
            CategoryId: catId,
            SellingPrice: 30000m,
            BaseUnit: "Hộp",
            ImageUrl: "https://cdn.test/mat-ben.jpg",
            ImageUrls: null
        ));

        Assert.Equal("https://cdn.test/mat-ben.jpg", updatedPrimaryOnly.ImageUrl);
        Assert.Equal(3, updatedPrimaryOnly.ImageUrls!.Count);
        Assert.Equal("https://cdn.test/mat-ben.jpg", updatedPrimaryOnly.ImageUrls[0]);
    }

    [Fact]
    public async Task CreateProductAsync_WithInactiveComponentProduct_ThrowsBusinessException()
    {
        var (service, prodRepo, _, _, _, _, catId) = CreateSut();

        var inactiveRaw = new Product
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-test",
            Name = "Bột mì cũ",
            ProductCode = "NL001",
            CategoryId = catId,
            BaseUnit = "Kg",
            CostPrice = 20000m,
            IsRawMaterial = true,
            Status = ProductStatus.Inactive
        };
        await prodRepo.AddAsync(inactiveRaw);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateProductAsync(new ProductCreateRequest(
            Name: "Bánh mì thành phẩm",
            CategoryId: catId,
            SellingPrice: 15000m,
            BaseUnit: "Ổ",
            ProductType: "MANUFACTURED",
            ComboComponents: new List<ComboComponentDto>
            {
                new(Id: null, ProductId: inactiveRaw.Id, ProductCode: inactiveRaw.ProductCode, ProductName: inactiveRaw.Name, BaseUnit: inactiveRaw.BaseUnit, Quantity: 0.5m, CostPrice: 20000m, SellingPrice: null)
            }
        )));

        Assert.Equal("COMPONENT_PRODUCT_INACTIVE", ex.ErrorCode);
    }

    [Fact]
    public async Task CreateProductAsync_WithNonRawMaterialComponent_ThrowsBusinessException()
    {
        var (service, prodRepo, _, _, _, _, catId) = CreateSut();

        var normalProduct = new Product
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-test",
            Name = "Nước ngọt lon",
            ProductCode = "SP009",
            CategoryId = catId,
            BaseUnit = "Lon",
            CostPrice = 8000m,
            IsRawMaterial = false,
            Status = ProductStatus.Active
        };
        await prodRepo.AddAsync(normalProduct);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.CreateProductAsync(new ProductCreateRequest(
            Name: "Combo sản xuất sai",
            CategoryId: catId,
            SellingPrice: 25000m,
            BaseUnit: "Phần",
            ProductType: "MANUFACTURED",
            ComboComponents: new List<ComboComponentDto>
            {
                new(Id: null, ProductId: normalProduct.Id, ProductCode: normalProduct.ProductCode, ProductName: normalProduct.Name, BaseUnit: normalProduct.BaseUnit, Quantity: 1m, CostPrice: 8000m, SellingPrice: null)
            }
        )));

        Assert.Equal("COMPONENT_PRODUCT_NOT_RAW_MATERIAL", ex.ErrorCode);
    }

    [Fact]
    public async Task UpdateProductAsync_WhenOnHandStockPositive_ChangingHasBatches_ThrowsBusinessException()
    {
        var (service, prodRepo, _, _, _, _, catId) = CreateSut();
        var product = new Product
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-test",
            Name = "Sữa tươi Vinamilk",
            ProductCode = "SP100",
            CategoryId = catId,
            BaseUnit = "Hộp",
            HasBatches = true,
            Status = ProductStatus.Active
        };
        await prodRepo.AddAsync(product);
        prodRepo.OnHandStockByProductId[product.Id] = 15m;

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.UpdateProductAsync(product.Id, new ProductUpdateRequest(
            Name: product.Name,
            CategoryId: catId,
            SellingPrice: 12000m,
            BaseUnit: "Hộp",
            HasBatches: false
        )));

        Assert.Equal("PRODUCT_HAS_STOCK_BATCH_MODE_LOCKED", ex.ErrorCode);
    }

    [Fact]
    public async Task UpdateProductAsync_WhenOnHandStockPositive_ChangingBaseUnit_ThrowsBusinessException()
    {
        var (service, prodRepo, _, _, _, _, catId) = CreateSut();
        var product = new Product
        {
            Id = Guid.NewGuid(),
            TenantId = "tenant-test",
            Name = "Nước suối Aquafina",
            ProductCode = "SP101",
            CategoryId = catId,
            BaseUnit = "Chai",
            HasBatches = false,
            Status = ProductStatus.Active
        };
        await prodRepo.AddAsync(product);
        prodRepo.OnHandStockByProductId[product.Id] = 24m;

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.UpdateProductAsync(product.Id, new ProductUpdateRequest(
            Name: product.Name,
            CategoryId: catId,
            SellingPrice: 5000m,
            BaseUnit: "Thùng",
            HasBatches: false
        )));

        Assert.Equal("PRODUCT_HAS_STOCK_BASE_UNIT_LOCKED", ex.ErrorCode);
    }

    [Fact]
    public async Task CreateProductAsync_SameCodeAndBarcodeAcrossDifferentBranches_ShouldSucceed()
    {
        var (service, _, _, _, _, _, catId) = CreateSut();
        var branchA = Guid.NewGuid();
        var branchB = Guid.NewGuid();

        var createdA = await service.CreateProductAsync(new ProductCreateRequest(
            Name: "Coca-Cola 320ml",
            CategoryId: catId,
            SellingPrice: 10000m,
            ProductCode: "COCA320",
            Barcode: "8935049500544",
            BaseUnit: "Lon",
            BranchId: branchA,
            Units: new List<ProductUnitCreateItem>
            {
                new("Thùng", 24m, 220000m, "8935049500568", true)
            }
        ));

        var createdB = await service.CreateProductAsync(new ProductCreateRequest(
            Name: "Coca-Cola 320ml",
            CategoryId: catId,
            SellingPrice: 11000m,
            ProductCode: "COCA320",
            Barcode: "8935049500544",
            BaseUnit: "Lon",
            BranchId: branchB,
            Units: new List<ProductUnitCreateItem>
            {
                new("Thùng", 24m, 230000m, "8935049500568", true)
            }
        ));

        Assert.NotEqual(createdA.Id, createdB.Id);
        Assert.Equal(branchA, createdA.BranchId);
        Assert.Equal(branchB, createdB.BranchId);
        Assert.Equal("COCA320", createdB.ProductCode);
        Assert.Equal("8935049500544", createdB.Barcode);
    }

    [Fact]
    public async Task CreateProductAsync_SameCodeOrBarcodeInSameBranch_ShouldThrow()
    {
        var (service, _, _, _, _, _, catId) = CreateSut();
        var branchA = Guid.NewGuid();

        await service.CreateProductAsync(new ProductCreateRequest(
            Name: "Coca-Cola 320ml",
            CategoryId: catId,
            SellingPrice: 10000m,
            ProductCode: "COCA320",
            Barcode: "8935049500544",
            BaseUnit: "Lon",
            BranchId: branchA,
            Units: new List<ProductUnitCreateItem>
            {
                new("Thùng", 24m, 220000m, "8935049500568", true)
            }
        ));

        var codeEx = await Assert.ThrowsAsync<BusinessException>(() => service.CreateProductAsync(new ProductCreateRequest(
            Name: "SP Trùng SKU",
            CategoryId: catId,
            SellingPrice: 10000m,
            ProductCode: "COCA320",
            BaseUnit: "Lon",
            BranchId: branchA
        )));
        Assert.Equal("PRODUCT_CODE_EXISTS", codeEx.ErrorCode);

        var barcodeEx = await Assert.ThrowsAsync<BusinessException>(() => service.CreateProductAsync(new ProductCreateRequest(
            Name: "SP Trùng Barcode chính",
            CategoryId: catId,
            SellingPrice: 10000m,
            ProductCode: "COCA320-2",
            Barcode: "8935049500544",
            BaseUnit: "Lon",
            BranchId: branchA
        )));
        Assert.Equal("PRODUCT_BARCODE_EXISTS", barcodeEx.ErrorCode);

        var unitBarcodeEx = await Assert.ThrowsAsync<BusinessException>(() => service.CreateProductAsync(new ProductCreateRequest(
            Name: "SP Trùng Barcode ĐVT quy đổi",
            CategoryId: catId,
            SellingPrice: 10000m,
            ProductCode: "COCA320-3",
            Barcode: "8935049500568",
            BaseUnit: "Lon",
            BranchId: branchA
        )));
        Assert.Equal("PRODUCT_BARCODE_EXISTS", unitBarcodeEx.ErrorCode);
    }

    [Fact]
    public async Task CreateProductAsync_AutoGeneratedCodeAcrossBranches_RemainsUniquePerTenant()
    {
        var (service, _, _, _, _, _, catId) = CreateSut();
        var branchA = Guid.NewGuid();
        var branchB = Guid.NewGuid();

        var first = await service.CreateProductAsync(new ProductCreateRequest(
            Name: "Bánh Oreo",
            CategoryId: catId,
            SellingPrice: 15000m,
            BaseUnit: "Gói",
            BranchId: branchA
        ));
        var second = await service.CreateProductAsync(new ProductCreateRequest(
            Name: "Nước mắm Nam Ngư",
            CategoryId: catId,
            SellingPrice: 35000m,
            BaseUnit: "Chai",
            BranchId: branchB
        ));

        Assert.Equal("SP000001", first.ProductCode);
        Assert.Equal("SP000002", second.ProductCode);
    }

    [Fact]
    public async Task UpdateProductAsync_SameBarcodeInOtherBranchAllowed_SameBranchBlocked()
    {
        var (service, _, _, _, _, _, catId) = CreateSut();
        var branchA = Guid.NewGuid();
        var branchB = Guid.NewGuid();

        await service.CreateProductAsync(new ProductCreateRequest(
            Name: "Pepsi A",
            CategoryId: catId,
            SellingPrice: 10000m,
            ProductCode: "PEPSI-A",
            Barcode: "8930001112223",
            BaseUnit: "Lon",
            BranchId: branchA
        ));

        var prodA2 = await service.CreateProductAsync(new ProductCreateRequest(
            Name: "Pepsi A2",
            CategoryId: catId,
            SellingPrice: 10000m,
            ProductCode: "PEPSI-A2",
            BaseUnit: "Lon",
            BranchId: branchA
        ));

        var prodB = await service.CreateProductAsync(new ProductCreateRequest(
            Name: "Pepsi B",
            CategoryId: catId,
            SellingPrice: 10000m,
            ProductCode: "PEPSI-B",
            BaseUnit: "Lon",
            BranchId: branchB
        ));

        // Khác chi nhánh -> cho phép cập nhật cùng barcode
        var updatedB = await service.UpdateProductAsync(prodB.Id, new ProductUpdateRequest(
            Name: "Pepsi B",
            CategoryId: catId,
            SellingPrice: 10000m,
            Barcode: "8930001112223",
            BaseUnit: "Lon"
        ));
        Assert.Equal("8930001112223", updatedB.Barcode);

        // Cùng chi nhánh A -> chặn trùng barcode
        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.UpdateProductAsync(prodA2.Id, new ProductUpdateRequest(
            Name: "Pepsi A2",
            CategoryId: catId,
            SellingPrice: 10000m,
            Barcode: "8930001112223",
            BaseUnit: "Lon"
        )));
        Assert.Equal("PRODUCT_BARCODE_EXISTS", ex.ErrorCode);
    }

    [Fact]
    public async Task GetByBarcodeAsync_WithBranchId_ReturnsMatchingBranchProduct()
    {
        var (service, prodRepo, _, _, _, _, catId) = CreateSut();
        var branchA = Guid.NewGuid();
        var branchB = Guid.NewGuid();

        var prodA = new Product { Id = Guid.NewGuid(), BranchId = branchA, Name = "Coca A", ProductCode = "COCA", Barcode = "893500112233", CategoryId = catId };
        var prodB = new Product { Id = Guid.NewGuid(), BranchId = branchB, Name = "Coca B", ProductCode = "COCA", Barcode = "893500112233", CategoryId = catId };
        prodRepo.Products.Add(prodA);
        prodRepo.Products.Add(prodB);

        var resA = await service.GetByBarcodeAsync("893500112233", branchA);
        var resB = await service.GetByBarcodeAsync("893500112233", branchB);

        Assert.NotNull(resA);
        Assert.NotNull(resB);
        Assert.Equal(prodA.Id, resA!.Id);
        Assert.Equal(prodB.Id, resB!.Id);
    }
}

