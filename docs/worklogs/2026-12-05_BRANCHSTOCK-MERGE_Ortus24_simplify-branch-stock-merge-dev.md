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
- **Domain & Persistence**: `BranchStock.cs`, `BranchStockConfiguration.cs`, `20261205190000_SimplifyBranchStockSchema.cs`, `20261205193000_SyncCleanGoodsReceiptSchema.cs`, `20261204020000_AddSupplierBranchScope.cs`, `AppDbContextModelSnapshot.cs`, `DbInitializer.cs`.
- **Application**: `BranchStockAvailability.cs`, `GoodsReceiptService.cs`, `IGoodsReceiptRepository.cs`, `StocktakeService.cs`, `TransferService.cs`, `TransferRequestService.cs`, `OrderService.cs`, `BranchProductService.cs`, `DependencyInjection.cs` (gỡ phân hệ quản lý lô `BatchesController`, `BatchService`, `IBatchService`, `IBatchRepository`, `BatchDtos`, `BatchCreateRequestValidator`, `BatchRepository`; giữ lại `FefoDiscountWindow.cs` cho `OrderService`, `InventoryRepository`, `BranchProductRepository`).
- **Infrastructure**: `GoodsReceiptRepository.cs`, `BatchRepository.cs`, `InventoryRepository.cs`, `StocktakeRepository.cs`, `OrderRepository.cs`, `ProductionService.cs`, `BranchProductRepository.cs`, `BranchProductRepository.PagedQuery.cs`, `BranchRepository.cs`, `SupplierRepository.cs`, `PnLReportRepository.cs`.
- **Tests**: Cập nhật toàn bộ 19 file unit/integration tests liên quan (`PosOrderServiceTests`, `PosOrderServiceExtendedTests`, `BranchProductManagementTests`, `BatchRepositoryMappingBranchTests`, `InventoryRepositoryBatchTests`, `ProductionServiceTests`, `TransferServiceTests`, `StocktakeLotAdjustmentTests`, `StocktakeServiceFullTests`, `PnLReportServiceTests`, `BranchStockConcurrencyTests`, `TransferBusinessFlowIntegrationTests`, `EndToEndBusinessFlowIntegrationTests`, `OrderAndBatchRepositoriesIntegrationTests`, `NotificationPostgresHttpTests`, v.v.).

## 3. Các lỗi runtime & lệch schema PostgreSQL đã phát hiện và khắc phục
1. **Crash startup (`42703: column p.Id does not exist`)**: `20261205190000_SimplifyBranchStockSchema.UpSql` join `"Products"` qua `p."Id"` thay vì khóa chính thực `"ProductID"` và chạy trước khi đổi tên bảng cũ (`GoodsReceiptLines` → `GoodsReceiptDetails`). Đã sửa `p."ProductID"`, drop index cũ trước khối merge/chuẩn hóa, thêm guard `information_schema.columns`, và sắp xếp lại thứ tự trong `DbInitializer.cs` (đồng thời bỏ lệnh `ALTER TABLE` thêm lại các cột đã xóa như `Status`, `RetailPrice`, `ZoneArea`, `QuantityQuarantined`).
2. **Lệch schema `GoodsReceipts` & `GoodsReceiptDetails` trên DB có sẵn**: PR #103 trên `dev` reset `InitialCleanSchema` nhưng không có migration nâng cấp DB cũ (còn cột `ReceivedAtUtc`/`ReceiverUserId` `NOT NULL`, `PaymentMethod NOT NULL`, `ReceivedQty = 0`, `ConversionRate = 0`). Đã bổ sung migration idempotent `20261205193000_SyncCleanGoodsReceiptSchema` và tích hợp vào `DbInitializer.cs`.
3. **Lỗi migration `20261204020000_AddSupplierBranchScope` (`42703: column b.Id does not exist`)**: Sửa truy vấn bảng `"Branches"` sang đúng cột `"BranchID"` / `"TenantID"` giúp `dotnet ef database update` áp dụng sạch toàn bộ chuỗi migration `Suppliers` (`AddSupplierBranchScope`, `ScopeSupplierDebtAndPhone`, `RemoveSupplierType`).
4. **Dữ liệu `Products.BranchID = Guid.Empty` trên DB cũ**: Bổ sung điều kiện backfill trong `DbInitializer.SyncMissingColumnsAsync` cho cả `BranchID IS NULL` và `BranchID = '00000000-0000-0000-0000-000000000000'` (kèm guard chống trùng `ProductCode`/`Barcode`), khôi phục toàn bộ 35 sản phẩm demo cũ bị lỗi `PRODUCT_NOT_IN_BRANCH` / `BRANCH_MISMATCH`.

## 4. Kết quả kiểm chứng
- Quét conflict markers trên toàn bộ `src/` và `tests/`: **0 conflict**.
- `dotnet ef database update` & `dotnet ef migrations has-pending-model-changes`: áp dụng sạch 100%, **0 pending model changes**; đối chiếu toàn bộ 52 bảng trong `AppDbContextModelSnapshot` với PostgreSQL thực tế (`mtgrms_db`): **0 bảng thiếu, 0 cột thiếu, 0 cột NOT NULL dư gây lỗi insert**.
- Build toàn bộ `MT_GRMS_BACKEND.sln`: **0 errors** (0 warnings ở `Domain`/`Application`/`Infrastructure`/`Api`).
- Kiểm thử thực tế trên live `MT_GRMS.Api` + PostgreSQL:
  - Startup sạch trong ~356 ms, 0 lỗi 500, 18/18 GET endpoint cốt lõi PASS.
  - Chuỗi E2E thực tế: Nhập hàng có lô (gom 2 phiếu cùng HSD `20280915` thành 1 `BranchStockId`, `BatchCode = "20280915"`), Nhập hàng không lô (`ExpiryDate = null`, `BatchCode = UID`), Phiếu nháp → sửa → hoàn thành có chi tiền mặt → hủy hoàn tồn/giá vốn/công nợ/sổ quỹ, và Nhập (+5) → Bán POS tự động FEFO & chọn lô thủ công (`FOR UPDATE` trên PostgreSQL, -3, `CostPriceAtSale = 20000`) → chặn hủy phiếu nhập khi đã bán (`422 GRN_STOCK_ALREADY_CONSUMED`) → Trả hàng nhập lại kho (+3) → Hủy phiếu nhập về tồn `0.000` đều PASS 100%.
- Integration tests cốt lõi (`DbInitializerIntegrationTests`, `TransferBusinessFlow`, `EndToEndBusinessFlow`, `OrderAndBatch`, `InventoryAndStock`, `CatalogAndBranch`, `SupplierAndPurchase`): **61/61 passed**.
- Unit tests các phân hệ kho, chuyển kho, kiểm kê, sản xuất, danh mục chi nhánh, P&L, concurrency `BranchStock`: **107/107 passed** (toàn bộ `MT_GRMS.UnitTests`: 2.097/2.205 passed; các ca fail còn lại đều là fixture cũ có sẵn trên nhánh `dev` trước khi merge, không liên quan đến `BranchStock` hay `GoodsReceipts`).
