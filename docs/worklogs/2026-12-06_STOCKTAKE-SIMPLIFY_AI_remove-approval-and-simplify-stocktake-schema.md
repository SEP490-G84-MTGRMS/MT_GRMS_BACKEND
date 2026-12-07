# Worklog: Tối giản phân hệ Kiểm kê (Bỏ duyệt, 2 trạng thái DRAFT/COMPLETED, tối giản StocktakeDetails)

- **Ngày thực hiện:** 2026-12-06
- **Mã task:** `STOCKTAKE-SIMPLIFY`
- **Tác giả:** AI Agent

## 1. Mục tiêu
- Bỏ hoàn toàn quy trình duyệt phiếu kiểm kê (`PENDING_APPROVAL`, `APPROVED`, `REJECTED`, `NEEDS_RECOUNT`, endpoint `/submit` và `/review`).
- Chuyển vòng đời phiếu kiểm kê về 2 trạng thái: `DRAFT` (Lưu tạm) và `COMPLETED` (Hoàn thành & cân bằng tồn kho trực tiếp trên `BranchStocks`), áp dụng cho cả `STORE_OWNER` và `EMPLOYEE` tại chi nhánh được phân công.
- Tối giản bảng `StocktakeDetails`: chỉ lưu thông tin tồn kho lô (`ProductId`, `BranchStockId`, `BatchCode`, `ExpiryDate`, `UnitCost`), tồn hệ thống (`SystemQty`), tồn thực tế (`ActualQty`), chênh lệch (`VarianceQty`) và `Note`.

## 2. Các file đã thay đổi
- **Domain & Persistence:**
  - `src/MT_GRMS.Domain/Entities/Inventory/Stocktake.cs` — bỏ `SubmittedAt`, `ReviewedByUserId`, `ReviewedByName`, `ReviewedAt`, `ReviewNote`; thêm `CompletedAt`.
  - `src/MT_GRMS.Domain/Entities/Inventory/StocktakeDetail.cs` — bỏ 5 nhóm số lượng (`GoodQty`, `DefectiveQty`, `DamagedQty`, `NearExpiryQty`, `ExpiredQty`), 4 cột hướng xử lý (`DefectiveReasonCode`, `NearExpiryAction`, `DamagedAction`, `ExpiredAction`), cột truy vết GRN/NCC (`ReturnedQty`, `OriginalGrnId`, `OriginalGrnLineId`, `OriginalGrnCode`, `SupplierId`), `ManufactureDate`, `EvidenceUrl`.
  - `src/MT_GRMS.Infrastructure/Persistence/Configurations/Inventory/StocktakeConfiguration.cs`
  - `src/MT_GRMS.Infrastructure/Persistence/Configurations/Inventory/StocktakeDetailConfiguration.cs`
  - `src/MT_GRMS.Infrastructure/Persistence/SchemaMigrations/20261206170000_SimplifyStocktakeSchema.cs` — migration idempotent chuẩn hóa `APPROVED -> COMPLETED`, đưa trạng thái trung gian cũ về `DRAFT`, thêm `CompletedAt` và drop các cột thừa.
  - `src/MT_GRMS.Infrastructure/Persistence/DbInitializer.cs` — tích hợp `SimplifyStocktakeSchema.UpSql` và cập nhật `EnsureStocktakesSchemaAsync`.
- **Application & Infrastructure & API:**
  - `src/MT_GRMS.Application/Inventory/Stocktakes/Dtos/StocktakeDtos.cs`
  - `src/MT_GRMS.Application/Inventory/Stocktakes/IStocktakeService.cs`
  - `src/MT_GRMS.Application/Inventory/Stocktakes/IStocktakeRepository.cs`
  - `src/MT_GRMS.Application/Inventory/Stocktakes/StocktakeService.cs`
  - `src/MT_GRMS.Infrastructure/Repositories/Inventory/StocktakeRepository.cs`
  - `src/MT_GRMS.Api/Controllers/Inventory/StocktakesController.cs` — thay `/submit` & `/review` bằng `POST /api/stocktakes/{id}/complete`.
- **Đồng bộ liên phân hệ:**
  - `src/MT_GRMS.Application/Sales/PosOrders/OrderService.cs` — phiếu `CUSTOMER_RETURN` hàng lỗi đổi/trả tạo thẳng ở trạng thái `COMPLETED` với `VarianceQty = -x.Quantity`.
  - `src/MT_GRMS.Infrastructure/Repositories/Finance/PnLReportRepository.cs` — tính hao hụt theo phiếu `COMPLETED` dựa trên `CompletedAt` và `VarianceQty < 0`.
  - `src/MT_GRMS.Infrastructure/Repositories/Supplier/SupplierRepository.cs` — bỏ kiểm tra `StocktakeDetails.SupplierId`.
- **Unit & Integration Tests:**
  - `tests/MT_GRMS.UnitTests/Controllers/StocktakesControllerTests.cs`
  - `tests/MT_GRMS.UnitTests/StocktakeLotAdjustmentTests.cs`
  - `tests/MT_GRMS.UnitTests/Stocktakes/StocktakeServiceFullTests.cs`
  - `tests/MT_GRMS.UnitTests/P0ContainmentSliceAuthorizationTests.cs`
  - `tests/MT_GRMS.UnitTests/AdvancedOperationsBranchCoverageTests.cs`
  - `tests/MT_GRMS.UnitTests/DeepBranchCoverageSuite5Tests.cs`
  - `tests/MT_GRMS.UnitTests/OrderAndInventoryBranchCoverageTests.cs`
  - `tests/MT_GRMS.IntegrationTests/InventoryAndStockRepositoriesIntegrationTests.cs`

## 3. Kết quả kiểm thử
- `dotnet build src/MT_GRMS.Api/MT_GRMS.Api.csproj -c Release`: **0 Warning, 0 Error**.
- `dotnet test tests/MT_GRMS.UnitTests -c Release --filter "FullyQualifiedName~Stocktake|FullyQualifiedName~P0_Acceptance_10"`: **30/30 PASSED**.
- `dotnet test tests/MT_GRMS.IntegrationTests -c Release --filter "FullyQualifiedName~StocktakeRepository_AllMethods_ShouldWork"`: **1/1 PASSED**.
