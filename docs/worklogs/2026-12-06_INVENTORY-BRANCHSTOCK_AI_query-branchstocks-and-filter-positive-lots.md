# Worklog: Chuẩn hóa truy vấn tồn kho đọc trực tiếp từ `BranchStocks` và lọc lô còn tồn (`QuantityOnHand > 0`)

- **Ngày thực hiện**: 2026-12-06
- **Mã tác vụ**: `INVENTORY-BRANCHSTOCK`
- **Người thực hiện**: AI Agent

## 1. Bối cảnh & Lý do
Sau migration `20261205190000_SimplifyBranchStockSchema`, bảng `BranchStocks` đã rút gọn chỉ giữ các trường tồn kho thực tế (`BranchId`, `ProductId`, `BatchCode`, `ExpiryDate`, `QuantityOnHand` và thông tin giảm giá FEFO). Tuy nhiên `InventoryRepository` vẫn:
- Truy vấn xuất phát từ bảng `Products` (kéo cả sản phẩm chưa từng có trong `BranchStocks`).
- Không lọc `QuantityOnHand > 0` ở API lấy danh sách lô (`GET /api/inventory/{productId}/batches`) và `BatchCount`, dẫn đến hiển thị cả các lô đã hết (`0`).
- Tự tính fallback `AvgCost = BaseSellingPrice * 0.7m` khi `Product.CostPrice <= 0` thay vì dùng đúng `Product.CostPrice`.

## 2. Các tệp đã thay đổi
- `src/MT_GRMS.Infrastructure/Repositories/Inventory/InventoryRepository.cs`:
  - `GetPagedStockSummaryAsync`: truy vấn trực tiếp từ `_appContext.BranchStocks` (không kéo từ `Products` trước), chỉ đếm và trả các lô có `QuantityOnHand > 0` trong `BatchCount` và `Batches`, dùng thống nhất `Product.CostPrice ?? 0m` làm giá vốn, bỏ code thừa (`shelfByPair`, `ResolvePurchaseToStockRate`).
  - `GetProductBatchesAsync`: lọc `stock.QuantityOnHand > 0m` trực tiếp trên `BranchStocks`.
- `tests/MT_GRMS.UnitTests/InventoryRepositoryBatchTests.cs`:
  - Bổ sung kiểm chứng `GetProductBatchesAsync` loại bỏ lô có `QuantityOnHand == 0`.
  - Thêm unit test `GetPagedStockSummaryAsync_ReadsFromBranchStocksOnlyAndExcludesZeroQtyBatches`.

## 3. Kết quả kiểm thử
- `dotnet test tests/MT_GRMS.UnitTests/MT_GRMS.UnitTests.csproj -c Release --no-build --filter "FullyQualifiedName~InventoryRepositoryBatchTests|FullyQualifiedName~InventoryTests|FullyQualifiedName~InventoryControllerTests"`: **7/7 Passed (0 Failed)**.

## 4. Ghi chú cho Lead
- DTO `InventoryStockItemDto` và `InventoryBatchSummaryDto` giữ nguyên chữ ký constructor để không phá vỡ các service/test khác (`StoreOwnerDashboardService`, `InventoryTests`), các trường đã xóa khỏi `BranchStocks` (`ReservedQty`, `QuarantinedQty`, `OnOrderQty`, `PendingReturnQty`, `DamagedQty`, `LocationShelf`) trả về `0`/`""`.
- Cần khởi động lại tiến trình `MT_GRMS.Api` đang chạy cục bộ để API mới có hiệu lực.
