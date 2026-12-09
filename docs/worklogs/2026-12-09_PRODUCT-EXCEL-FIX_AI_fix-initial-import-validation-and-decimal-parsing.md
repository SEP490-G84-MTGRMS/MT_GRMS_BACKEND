# Worklog — Sửa lỗi Import/Export Excel danh mục & tồn kho ban đầu

- **Ngày**: 2026-12-09
- **Mã task**: `PRODUCT-EXCEL-FIX`
- **Tác giả**: AI
- **Nhánh**: `dev`

## 1. Lý do thay đổi
Khắc phục các lỗi được phát hiện khi rà soát chức năng nhập danh mục hàng hóa & tồn kho ban đầu từ Excel (`POST /api/products/initial-import`):
1. Ô kiểu số (`XLDataType.Number`) có 3 chữ số thập phân (VD `1.125 kg`, `0.125 kg`) bị stringify rồi dính regex nhận diện dấu ngăn cách hàng nghìn, nhân sai lên **1.000 lần** (`1125`, `125`).
2. Cho phép tạo sản phẩm mới có `InitialStock > 0` mà `CostPrice = null` (chỉ cảnh báo), dẫn đến lỗi `MISSING_OLD_COST_PRICE` chặn cứng phiếu nhập hàng về sau vì UI sửa sản phẩm đã khóa ô giá vốn.
3. Độ dài kiểm tra `BaseUnit` (`<= 50`) và `Description` (`<= 2000`) vượt quá giới hạn DB (`30` và `1000`), và `ProductCode` chưa kiểm tra regex `^[A-Z0-9_-]{1,50}$`.
4. Chưa chặn hạn sử dụng trong quá khứ (`< BranchStockAvailability.StoreToday`) cho sản phẩm mới.
5. Dòng bị `ERROR` vẫn ghi `SeenCodesInFile`, `SeenBarcodesInFile` và `PendingCategories` vào `ImportLookupContext`, gây tạo nhóm hàng mồ côi và cho dòng ĐVT quy đổi tham chiếu mã lỗi lọt qua bước validate.
6. Dòng ĐVT quy đổi chưa kiểm tra độ dài tên (`<= 50`), tên cấm (`Khay`/`Tray`/`Hộp khay`), độ dài & trùng lặp mã vạch trong file/DB.
7. Chưa chặn nhập Excel vào chi nhánh đang tạm ngưng (`!branch.IsActive`) và thiếu `AuditLog` khi ghi sổ thành công.

## 2. File đã chỉnh sửa
- `src/MT_GRMS.Infrastructure/Services/Catalog/ProductExcelService.cs`:
  - Thêm `ExcelNumericInput` + `GetCellNumeric` để giữ nguyên giá trị `decimal` chính xác cho các ô `XLDataType.Number` (tránh qua heuristic dấu ngăn cách hàng nghìn).
  - Bắt lỗi `ERROR` khi sản phẩm mới có `InitialStock > 0` nhưng bỏ trống `CostPrice`; vẫn cho phép nhập rõ `CostPrice = 0` kèm cảnh báo.
  - Đồng bộ `MaxBaseUnitLength = 30`, `MaxConversionUnitLength = 50`, `MaxDescriptionLength = 1000` và `ProductCodeRegex`.
  - Chặn HSD quá khứ (`< BranchStockAvailability.StoreToday`) đối với sản phẩm mới (vẫn cho phép re-import SP đã có do không ghi đè tồn kho).
  - Trì hoãn cập nhật `SeenCodesInFile`, `SeenBarcodesInFile` và `PendingCategories` đến sau khi dòng vượt qua toàn bộ kiểm tra lỗi.
  - Bổ sung kiểm tra `unitName` (độ dài, cấm `Khay`/`Tray`/`Hộp khay`) và `unitBarcode` (độ dài, trùng trong file, trùng SP khác trong DB) cho dòng ĐVT quy đổi.
  - Bổ sung kiểm tra `branch.IsActive` (trả `BRANCH_INACTIVE`) trong `ValidateBranchExistsAsync`.
- `src/MT_GRMS.Api/Controllers/Catalog/ProductsController.cs`:
  - Ghi `AuditLog` (`PRODUCT_INITIAL_IMPORT`) khi import thành công (`!previewOnly` và có dòng tạo mới/cập nhật).
  - Sửa comment file mẫu `10 cột` → `14 cột`.
- `src/MT_GRMS.Api/Controllers/Admin/AuditLogDisplayHelper.cs`:
  - Thêm nhãn hiển thị tiếng Việt cho `PRODUCT_INITIAL_IMPORT`.
- `tests/MT_GRMS.UnitTests/ProductExcelServiceTests.cs`:
  - Chuyển ngày HSD cố định sang ngày tương lai tương đối theo `BranchStockAvailability.StoreToday`, giữ case re-import SP cũ có HSD quá khứ.
  - Cập nhật test thiếu giá vốn thành `ERROR` + thêm case giá vốn `0đ` có warning.
  - Thêm 3 unit test hồi quy: giữ nguyên số thập phân 3 chữ số lẻ (`1.125`, `0.125`), chặn HSD quá khứ / vượt `MaxLength` / sai regex mã / tên cấm ĐVT quy đổi / không rò rỉ state từ dòng lỗi, và chặn chi nhánh tạm ngưng (`BRANCH_INACTIVE`).

## 3. Kết quả kiểm chứng
- `dotnet test tests\MT_GRMS.UnitTests\MT_GRMS.UnitTests.csproj --filter ProductExcelServiceTests --verbosity minimal`: **Passed 20 / Failed 0 / Skipped 0** (gồm cả `BranchProductExcelServiceTests`).
- `dotnet build src\MT_GRMS.Api\MT_GRMS.Api.csproj --no-restore --verbosity minimal`: **Thành công (0 Warnings, 0 Errors)**.
- (Frontend đi kèm: sửa nhãn radio, hiển thị tổng tồn & giá trị tồn đầu kỳ trên `ProductImportModal.tsx`, và truyền `BranchId` khi gọi `GET /api/products/export-excel`; `npm run build` thành công với 0 lỗi.)

## 4. Ghi chú cho Lead
- Không thay đổi schema DB hay DTO response (`InitialImportResultDto` / `InitialImportRowDto`).
- Lưu ý độc lập ngoài phạm vi Excel: luồng tạo lẻ `CatalogService.CreateProductAsync` vẫn cần rà soát ràng buộc `CostPrice` khi `InitialStock > 0` nếu muốn chặn triệt để `MISSING_OLD_COST_PRICE` ở mọi điểm nhập.
