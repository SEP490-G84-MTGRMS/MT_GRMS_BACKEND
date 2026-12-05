# Worklog: Chuẩn hóa bảng BranchStocks & Xử lý merge nhánh refactor/caculator-sale-price vào dev

- **Ngày**: 2026-12-05
- **Người thực hiện**: Ortus24 / AI Agent
- **Nhánh**: `dev` (merge từ `refactor/caculator-sale-price`)

## 1. Mục tiêu & Quyết định merge
- **Logic nhập hàng (`GoodsReceipts`)**: Giữ hoàn toàn theo nhánh `dev` (module mới trong `MT_GRMS.Domain.Entities.GoodsReceipts`, `MT_GRMS.Application.GoodsReceipts`, `MT_GRMS.Infrastructure.Repositories.GoodsReceipts`, `GoodsReceiptCostCalculator`, công nợ NCC & sổ quỹ). Xóa bỏ 3 file cũ ở `Supplier/GoodsReceipts`.
- **Logic cấu hình giá vốn & tồn kho (`BranchStocks`)**: Giữ theo nhánh `refactor/caculator-sale-price`:
  - Chuẩn hóa định danh dòng tồn kho qua `BranchStockAvailability.ResolveLotIdentity`:
    - Sản phẩm theo lô (`HasBatches = true`): phân biệt theo `ExpiryDate` (ngày), `BatchCode = yyyyMMdd`.
    - Sản phẩm không theo lô (`HasBatches = false`): `ExpiryDate = null`, `BatchCode = UID (Id.ToString("N"))`, duy nhất 1 dòng / sản phẩm / chi nhánh.
  - Tối giản bảng `BranchStocks`: bỏ `SupplierId`, `ManufactureDate`, `QuantityReserved`, `QuantityQuarantined`, `LandedCostPerUnit`, `RetailPrice`, `Status`, `ShelfLocation`, `ZoneArea`.
  - Giá vốn sử dụng thống nhất `Product.CostPrice` (bình quân gia quyền).
  - Bổ sung migration `20261205190000_SimplifyBranchStockSchema` (gộp dòng trùng, chuẩn hóa `BatchCode`, đặt `UX_BranchStocks_UniqueLot` với `NULLS NOT DISTINCT`, `CHECK` constraints, và view tổng hợp `v_ProductStockSummary`).
  - Nối `GoodsReceiptService` (nhánh `dev`) với `BranchStocks` mới: cộng dồn theo `(BranchId, ProductId, ExpiryDate)` khi hoàn thành phiếu và trừ ngược chính xác số lượng khi hủy phiếu đã hoàn thành.

## 2. Các nhóm file chính đã cập nhật
- **Domain & Persistence**: `BranchStock.cs`, `BranchStockConfiguration.cs`, `20261205190000_SimplifyBranchStockSchema.cs`, `AppDbContextModelSnapshot.cs`, `DbInitializer.cs`.
- **Application**: `BranchStockAvailability.cs`, `GoodsReceiptService.cs`, `IGoodsReceiptRepository.cs`, `BatchService.cs`, `StocktakeService.cs`, `TransferService.cs`, `TransferRequestService.cs`, `OrderService.cs`, `BranchProductService.cs`.
- **Infrastructure**: `GoodsReceiptRepository.cs`, `BatchRepository.cs`, `InventoryRepository.cs`, `StocktakeRepository.cs`, `OrderRepository.cs`, `ProductionService.cs`, `BranchProductRepository.cs`, `BranchProductRepository.PagedQuery.cs`, `BranchRepository.cs`, `SupplierRepository.cs`, `PnLReportRepository.cs`.
- **Tests**: Cập nhật toàn bộ 19 file unit/integration tests liên quan (`PosOrderServiceTests`, `PosOrderServiceExtendedTests`, `BranchProductManagementTests`, `BatchRepositoryMappingBranchTests`, `InventoryRepositoryBatchTests`, `ProductionServiceTests`, `TransferServiceTests`, `StocktakeLotAdjustmentTests`, `StocktakeServiceFullTests`, `PnLReportServiceTests`, `BranchStockConcurrencyTests`, `TransferBusinessFlowIntegrationTests`, `EndToEndBusinessFlowIntegrationTests`, `OrderAndBatchRepositoriesIntegrationTests`, `NotificationPostgresHttpTests`, v.v.).

## 3. Kết quả kiểm chứng
- Quét conflict markers trên toàn bộ `src/` và `tests/`: **0 conflict**.
- Build `MT_GRMS.Domain`, `MT_GRMS.Application`, `MT_GRMS.Infrastructure`, `MT_GRMS.Api`, `MT_GRMS.UnitTests`, `MT_GRMS.IntegrationTests`: **0 errors**.
- Integration tests (`TransferBusinessFlow`, `EndToEndBusinessFlow`, `OrderAndBatch`, `InventoryAndStock`, `CatalogAndBranch`): **28/28 passed**.
- Unit tests các phân hệ kho, chuyển kho, kiểm kê, sản xuất, danh mục chi nhánh, P&L, concurrency `BranchStock`: **pass 100%**.
