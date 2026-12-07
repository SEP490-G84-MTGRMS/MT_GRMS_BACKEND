# Worklog: Viết gọn phần thêm & lấy sản phẩm trong `CatalogService` theo `if / else`

- **Ngày**: 2026-12-07
- **Task**: `CATALOG-SIMPLIFY`
- **Phạm vi**: `MT_GRMS_BACKEND` (`src/MT_GRMS.Application/Catalog/CatalogService.cs`)

## 1. Lý do thay đổi
- `MapToResponse` và `MapToStaffResponse` lặp nguyên khối xây dựng danh sách đơn vị tính (`unitPrices`) và biểu thức ternary lồng nhau khó theo dõi.
- `CreateProductAsync` dài ~180 dòng, trong đó logic khởi tạo tồn kho ban đầu (`BranchStock`) lặp 2 lần cho nhánh có lô và không lô.
- Cần chuyển các luồng thêm sản phẩm và lấy sản phẩm sang cấu trúc `if / else` tường minh kèm chú thích `/// <summary>` trên từng phương thức.

## 2. Thay đổi chi tiết
- `src/MT_GRMS.Application/Catalog/CatalogService.cs`:
  - Tách helper `BuildUnitPriceList` dùng chung cho cả `MapToResponse` và `MapToStaffResponse`, thay các ternary lồng nhau bằng `if / else` rõ ràng.
  - Viết lại `GetProductsPagedAsync`, `GetStaffProductsPagedAsync`, `GetByIdAsync`, `GetByBarcodeAsync`, `GetAllAsync` và `CanViewCostPrice` theo dạng `if / else` + vòng lặp tường minh kèm `/// <summary>`.
  - Viết lại `CreateProductAsync` thành 8 bước tuần tự rõ ràng; tách phần khởi tạo tồn kho ban đầu ra `CreateInitialBranchStocksAsync` và `AddInitialBranchStockRecordAsync`; viết lại `ResolveProductCodeAsync`, `ValidateAndNormalizeBarcodeAsync`, `AttachProductUnitsAsync` theo dạng `if / else` kèm `/// <summary>`.
  - Giữ nguyên 100% logic nghiệp vụ, validate, mã lỗi và tương thích API.

## 3. Kết quả kiểm thử
- `MT_GRMS.UnitTests` (filter `Catalog|Product`): **237/242 PASS** (3 test `CatalogServiceTests` fail sẵn do message của `ProductCreateRequestValidator` chưa đổi, 2 test `PosOrderServiceExtendedTests` fail sẵn không liên quan).
