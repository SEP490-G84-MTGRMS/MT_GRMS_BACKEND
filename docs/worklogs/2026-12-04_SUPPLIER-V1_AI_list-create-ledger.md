# Supplier v1: danh sách, thêm mới và mapping FE

## GET /api/v1/suppliers

- Controller: `SuppliersController.GetSuppliers`.
- Service: `SupplierService.GetSuppliersAsync`.
- Repository: `SupplierRepository.GetPagedListAsync`, `GetLedgersForSuppliersAsync`.
- Response: `ApiResponse<PagedResult<SupplierSummaryDto>>`, HTTP 200.
- Filter đang hỗ trợ: `searchTerm`, `code`, `name`, `contactPerson`, `phone`, các mảng `codes`, `names`, `contactPersons`, `phones`, `supplierIds`, `supplierType`, `status`.
- Phân trang: `pageIndex >= 1`, `pageSize` từ 1 đến 100; sai trả `VALIDATION_ERROR`.
- Lọc nhiều giá trị trong cùng nhóm là OR, giữa các nhóm là AND. Sắp xếp `CreatedAt DESC, Id DESC`.
- Từ chối filter sản phẩm/danh mục chưa hỗ trợ thay vì bỏ qua im lặng.
- Bảng: `Suppliers`, `SupplierDebtHistories`, `GoodsReceipts` để tính nợ quá hạn. Giữ tenant filter và xóa mềm. Chỉ Store Owner/Admin nhận công nợ.

## POST /api/v1/suppliers

- Controller: `SuppliersController.Create`.
- Service: `SupplierService.CreateSupplierAsync`.
- Validator: `CreateSupplierCommandValidator`.
- Request: `CreateSupplierCommand`; tên, điện thoại, email bắt buộc theo contract hiện có. Status và SupplierType phải hợp lệ.
- Kiểm tra trùng mã/MST trong tenant; tự sinh mã khi không nhập.
- Chỉ Store Owner/Admin được tạo. Ghi bảng `Suppliers`, không tạo giao dịch công nợ.
- Response: `ApiResponse<SupplierDetailDto>`, HTTP 201; body `statusCode = 201`.

## Entity và công nợ

- Xóa `PaymentTermDays`, `CreditLimit`, `CurrentDebt`, `OverdueDebt`, `Rating` khỏi entity và EF model.
- Giữ `CurrentDebt`, `OverdueDebt` trên response DTO như các giá trị tính toán, không phải cột lưu trữ.
- Dư nợ = tổng `Amount * Direction` của lịch sử chưa xóa thuộc tenant.
- Tuổi nợ phân bổ thanh toán FIFO; hạn thanh toán lấy từ phiếu nhập hoàn tất. Khoản không có ngày đến hạn chưa được coi là quá hạn.
- Luồng nhập hàng và ghi nhận thanh toán lấy số dư từ lịch sử; không cập nhật số dư lên Supplier, không tự tạo ngày đến hạn từ kỳ hạn NCC.
- Migration `20261204000000_RemoveSupplierFinancialFields` chưa áp dụng lên database. Kiểm tra số dư cũ khớp lịch sử trước khi DROP; chênh lệch sẽ dừng migration để đối soát.
- Startup schema repair không tự đánh dấu migration này đã chạy.

## Mapping FE

- `SupplierResponseDto` -> `SupplierSummary` qua `mapBackendSupplierToFrontend`.
- `CreateSupplierInput` -> `CreateSupplierRequestDto` -> `CreateSupplierCommand`.
- Enum số -> enum chuỗi FE; `notes` -> `note`; `bankAccountNumber` -> `bankAccount`; `bankAccountHolder` -> `accountHolder`.
- Trả `tradeName` thật từ backend; bỏ mặc định giả cho kỳ hạn, hạn mức và rating.
- Toàn bộ API Supplier trên FE gọi `/v1/suppliers` trên base URL `/api`; backend chỉ còn route `/api/v1/suppliers`, đã bỏ route `/api/suppliers`.
- Xuất danh sách tải từng trang tối đa 100 dòng, bỏ cột kỳ hạn/hạn mức đã xóa.

## Kiểm tra

- Backend API build: PASS.
- Unit tests liên quan supplier và GoodsReceiptTests: 74/74 PASS.
- Integration tests SupplierAndPurchaseRepositoriesIntegrationTests: 23/23 PASS (8 kiểm tra luồng với EF InMemory, 15 kiểm tra metadata PostgreSQL không mở kết nối).
- FE build: PASS (cảnh báo kích thước bundle).
- FE danh sách và API mapping: 15/15 PASS.
- Bộ UI supplier rộng hơn: 41 PASS, 9 FAIL ở general profile, detail audit, payables (selector/nội dung UI). Chưa xác nhận toàn bộ UI suite xanh.
- Chưa chạy migration trên PostgreSQL, chưa kiểm thử HTTP với database thật.

## Khai báo ràng buộc bằng annotation

- `Supplier` chứa `[Table]`, `[Key]`, `[Required]`, `[MaxLength]`, `[NotMapped]`; bỏ cấu hình lặp lại khỏi `SupplierConfiguration`.
- Fluent API giữ enum conversion, index và quan hệ. Các giới hạn cột và nullability được giữ nguyên.
- Giữ nguyên `SupplierValidators` cho validation từng API và service cho nghiệp vụ. Annotation trên entity không tự validate request DTO; giới hạn nhập liệu hiện có không bị thay đổi.

## Bỏ liên kết khách hàng khỏi nhà cung cấp

- Xóa API `POST /api/v1/suppliers/{id}/link-customer`, `LinkCustomerAsync` và `LinkCustomerRequest`.
- Bỏ `LinkedCustomerId` khỏi entity, request/response DTO và EF model snapshot.
- FE bỏ lời gọi API, mapping/payload, callback, tab liên kết đối tác kép và CSS liên quan.
- Migration `20261204010000_RemoveSupplierCustomerLink` xóa duy nhất cột liên kết trong Suppliers; chưa chạy trên database thật. Không thay đổi bảng Customers.
- Startup schema repair không tự đánh dấu migration xóa cột này đã áp dụng.
- Đã thay test của tính năng bị bỏ bằng kiểm tra endpoint không còn và field không còn trong model/mapping.
- Backend build/test dùng output riêng vì API đang chạy trong Visual Studio. Cần chạy lại backend để dùng code mới.
