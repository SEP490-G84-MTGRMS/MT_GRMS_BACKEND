# Worklog: Refactor Product-Branch 1:N, Remove ProductPriceHistory & Native PostgreSQL ImageUrls

- **Date**: 2026-12-04
- **Task**: `CATALOG-SCHEMA-REFACTOR`
- **Author**: AI

## 1. Mục tiêu
1. Xóa hoàn toàn bảng/thực thể `ProductPriceHistory` (không lưu lịch sử thay đổi giá nữa) cùng các repository, DbSet, endpoint và cấu hình liên quan.
2. Bỏ quan hệ N-N giữa `Branch` và `Product` (xóa `BranchProduct` và `BranchProductUnitPrice`), chuyển sang quan hệ **1:N** bằng cách lưu `BranchId` trực tiếp vào bảng `Products` (mỗi chi nhánh có danh mục sản phẩm độc lập).
3. Giữ `ProductUnit` chỉ lưu `Price` (giá bán) và `ConversionRate` (hệ số quy đổi); giá vốn theo ĐVT tính logic từ `Product.CostPrice * ProductUnit.ConversionRate`.
4. Chuyển lưu nhiều ảnh trong `Product` từ cột JSON chuỗi (`ImageUrlsJson` + `[NotMapped]`) sang cột `List<string> ImageUrls` (`text[]` native của PostgreSQL 16).

## 2. Thay đổi chính
- **Domain (`MT_GRMS.Domain`)**:
  - Xóa `Entities/Catalog/ProductPriceHistory.cs`, `BranchProduct.cs`, `BranchProductUnitPrice.cs`.
  - Cập nhật `Entities/Catalog/Product.cs`: thêm `Guid BranchId` + navigation `Branch`, xóa `ImageUrl`, `ImageUrlsJson`, `SellingPrice` và các alias `[NotMapped]`, map trực tiếp `public List<string> ImageUrls { get; set; } = new();`, thêm helper `GetBaseSellingPrice()` đọc giá bán từ `ProductUnits` (`IsBaseUnit = true`).
  - Cập nhật `Entities/SaaS/Branch.cs`: thêm navigation `ICollection<Product> Products`.
  - Bổ sung XML comments mô tả công dụng từng thuộc tính cho 4 entity trong `Entities/Catalog/`.
- **Infrastructure (`MT_GRMS.Infrastructure`)**:
  - Xóa `ProductPriceHistoryConfiguration.cs`, `BranchProductConfiguration.cs`, `BranchProductUnitPriceConfiguration.cs`, `ProductPriceHistoryRepository.cs`.
  - Cập nhật `ProductConfiguration.cs`: map `BranchID` (FK 1:N → `Branch`), đổi unique index sang `(TenantId, BranchId, Barcode)` và `(TenantId, BranchId, ProductCode)`, map `builder.PrimitiveCollection(x => x.ImageUrls)`.
  - Cập nhật `AppDbContext.cs`, `DependencyInjection.cs`, `DbInitializer.cs`.
  - Refactor `ProductRepository`, `BranchProductRepository` (+ `PagedQuery`), `OrderRepository`, `InventoryRepository`, `BranchRepository`, `GoodsReceiptRepository`, `ProductionService` truy vấn trực tiếp theo `Product.BranchId`.
- **Application & API (`MT_GRMS.Application`, `MT_GRMS.Api`)**:
  - Xóa `IProductPriceHistoryRepository.cs`, `ProductPriceHistoryDto`, `ProductPriceHistoryQuery`, endpoint `GET /api/products/{id}/price-history`.
  - Refactor `CatalogService`, `ProductUnitService`, `BranchProductService`, `OrderService`, `TransferService`, `ProductDtos`.
- **Tests (`MT_GRMS.IntegrationTests`)**:
  - Cập nhật các integration tests liên quan (`CatalogAndBranchRepositoriesIntegrationTests`, `EndToEndBusinessFlowIntegrationTests`, `HrAndPosRepositoriesIntegrationTests`, `OrderAndBatchRepositoriesIntegrationTests`, `SupplierAndPurchaseRepositoriesIntegrationTests`, `TransferBusinessFlowIntegrationTests`).

## 3. Kết quả kiểm chứng
- `dotnet build src/MT_GRMS.Api/MT_GRMS.Api.csproj -c Release --no-restore`: **Build succeeded (0 Warning, 0 Error)**.
- `dotnet test tests/MT_GRMS.IntegrationTests/MT_GRMS.IntegrationTests.csproj -c Release --filter "CatalogAndBranchRepositories|EndToEndBusinessFlow|OrderAndBatchRepositories"`: **15/15 Passed**.

## 4. Ghi chú cho Lead
- Một số file unit test cũ trong `tests/MT_GRMS.UnitTests` (`BranchProductManagementTests.cs`, `CatalogServiceTests.cs`, `PosOrderServiceTests.cs`) vẫn còn test các hành vi cũ của `BranchProduct` / `ProductPriceHistory` cần dọn hoặc viết lại theo luồng `Product.BranchId` nếu chạy full suite `MT_GRMS.UnitTests`.

## Cập nhật bổ sung — Chuyển toàn bộ logic Product List sang Backend & xóa Master-assign cũ

- **Backend**:
  - `ProductDtos.cs`: thêm `ProductUpdateRequest.Units` (`List<ProductUnitUpdateItem>`), `BulkUpdateProductStatusRequest`, `BulkDeleteProductsRequest`, và `ProductQueryFilter.SortBy` / `SortDir`.
  - `CatalogService.cs`: đồng bộ thêm/sửa/xóa `ProductUnits` trong 1 transaction ngay trong `UpdateProductAsync`; thêm `BulkUpdateStatusAsync` và `BulkDeleteProductsAsync`.
  - `ProductsController.cs`: thêm `PATCH /api/products/status` và `POST /api/products/bulk-delete`.
  - `ProductRepository.cs`: hỗ trợ sắp xếp toàn bộ tập dữ liệu theo `SortBy` + `SortDir` trước khi phân trang.
  - `BranchesController.cs`: xóa 3 endpoint Master-assign không còn sử dụng (`GetAssignableProducts`, `AssignProducts`, `RemoveProduct`).
