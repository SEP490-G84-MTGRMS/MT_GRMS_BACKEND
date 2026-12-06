# Worklog: Hỗ trợ lưu tồn kho ban đầu vào `BranchStocks` khi tạo sản phẩm và bắt lỗi upload Cloudinary rõ ràng

- **Ngày thực hiện**: 2026-12-06
- **Mã tác vụ**: `PRODUCT-INITIAL-STOCK-CLOUDINARY`
- **Người thực hiện**: AI Agent

## 1. Bối cảnh & Lý do
- Khi tạo sản phẩm mới, người dùng cần nhập tồn kho ban đầu ngay trên form (không theo lô chỉ nhập số lượng; theo lô nhập cả hạn sử dụng + số lượng) để tự động khởi tạo bản ghi `BranchStocks`.
- `ProductsController.Create` / `Update` chưa bắt `InvalidOperationException` từ `CloudinaryService`, khiến lỗi cấu hình/upload Cloudinary trả 500 thô thay vì thông điệp rõ ràng.

## 2. Các tệp đã thay đổi
- `src/MT_GRMS.Application/Catalog/Dtos/ProductDtos.cs`: thêm `InitialStock`, `InitialExpiryDate` và `InitialLots` (`ProductInitialLotRequest`) vào `ProductCreateRequest`.
- `src/MT_GRMS.Application/Catalog/IProductRepository.cs` & `src/MT_GRMS.Infrastructure/Repositories/Catalog/ProductRepository.cs`: thêm `AddInitialBranchStockAsync(BranchStock, CancellationToken)`.
- `src/MT_GRMS.Application/Catalog/CatalogService.cs`: validate và khởi tạo một hoặc nhiều bản ghi `BranchStock` (tự gộp số lượng nếu trùng ngày HSD, dùng `BranchStockAvailability.ResolveLotIdentity` chuẩn hóa `BatchCode` = `yyyyMMdd` nếu có lô / UID nếu không theo lô) trong `CreateProductAsync` khi có tồn ban đầu > 0.
- `src/MT_GRMS.Api/Controllers/Catalog/ProductsController.cs`: bắt `InvalidOperationException` ở `Create` / `Update` để trả `422 UnprocessableEntity` với thông báo lỗi upload rõ ràng.

## 3. Kết quả kiểm thử
- `dotnet test tests/MT_GRMS.UnitTests/MT_GRMS.UnitTests.csproj -c Release --filter "FullyQualifiedName~CatalogServiceTests|FullyQualifiedName~ProductsControllerTests"`: Passed.
