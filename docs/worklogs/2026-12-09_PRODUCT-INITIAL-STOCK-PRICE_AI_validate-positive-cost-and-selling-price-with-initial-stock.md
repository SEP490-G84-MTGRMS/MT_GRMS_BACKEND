# WORKLOG: PRODUCT-INITIAL-STOCK-PRICE - Validate Giá Vốn & Giá Bán > 0 Khi Có Tồn Kho Ban Đầu

- **Ngày thực hiện**: 2026-12-09
- **Người thực hiện**: AI Agent
- **Nhánh Git (Branch)**: `current`
- **Mã tính năng liên kết**: `CATALOG-PRODUCT-CREATE`
- **Loại thay đổi**: Bugfix / Validation

---

### 1. Mục Đích Thay Đổi (Why)
- Đảm bảo khi tạo mới hàng hóa có nhập số lượng tồn kho ban đầu (`InitialStock > 0` hoặc có bất kỳ lô nào trong `InitialLots` có `Quantity > 0`), hệ thống bắt buộc cả **Giá vốn (`CostPrice`) > 0** và **Giá bán (`SellingPrice`, cũng như giá bán các ĐVT quy đổi) > 0**, tránh tạo tồn kho đầu kỳ với giá vốn/giá bán bằng 0.

### 2. Danh Sách Tệp Đã Sửa Đổi & Thêm Mới (What)
- `src/MT_GRMS.Application/Catalog/Validators/ProductCreateRequestValidator.cs`: Bổ sung rule bắt buộc `CostPrice > 0`, `SellingPrice > 0` và `Units[*].Price > 0` khi có tồn kho ban đầu (`HasInitialStock`).
- `tests/MT_GRMS.UnitTests/Catalog/CatalogDomainAndValidatorTests.cs`: Bổ sung unit tests kiểm thử các trường hợp có tồn kho ban đầu với `CostPrice <= 0` / `SellingPrice <= 0` và trường hợp không nhập tồn đầu vẫn cho phép giá bằng `0`.

### 3. API Endpoints & Contract
- **Method & Route**: `POST /api/products`
- **Request Body (DTO)**: `ProductCreateRequest`
- **Response Data (DTO)**: `ApiResponse<ProductResponse>` (hoặc `400 Bad Request` khi vi phạm validation)
- **Database Migration**: Không có
- **Breaking Changes**: Không có

### 4. Kiểm Thử & Xác Nhận (Verification)
- [x] Đã cập nhật unit test `CatalogDomainAndValidatorTests` và kiểm tra kết quả chạy `dotnet test`.

### 5. Ghi Chú Cho Manager Khi Duyệt & Merge (Manager Merge Notes)
- **Mức độ rủi ro**: Thấp
- **File trọng yếu cần review**: `src/MT_GRMS.Application/Catalog/Validators/ProductCreateRequestValidator.cs`
- **Hành động sau Merge**: Đồng bộ cùng bản cập nhật `ProductFormModal.tsx` ở Frontend.
