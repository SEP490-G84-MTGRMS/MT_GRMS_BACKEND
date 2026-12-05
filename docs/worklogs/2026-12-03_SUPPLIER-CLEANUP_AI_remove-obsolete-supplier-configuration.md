# Thu gọn hồ sơ nhà cung cấp

- **Ngày thực hiện** 2026-12-03
- **Người thực hiện** Codex
- **Nhánh backend** `dev`
- **Loại thay đổi** Refactor

## Thay đổi

- Migration `20261203000000_RemoveObsoleteSupplierConfiguration` xóa bảng ngày nghỉ, gán chi nhánh, gán sản phẩm, chính sách đổi trả và phân bổ chi phí theo danh mục. Migration cũng xử lý tên bảng gán chi nhánh cũ và 12 cột cấu hình trên `Suppliers`.
- Cập nhật snapshot EF Core và bỏ DDL tạo bảng gán chi nhánh lúc khởi động. Migration dọn dữ liệu được thực hiện riêng và có lịch sử riêng trong EF Core.
- Gỡ các API client, màn hình, fixture và test dành riêng cho các chức năng NCC đã bỏ. API hồ sơ và giao dịch NCC vẫn có trong Swagger.

## Kiểm chứng

- Build API và frontend thành công. Kiểm thử frontend NCC đạt 50/50.
- Ba bài kiểm thử tích hợp repository NCC và phiếu nhập đều đạt. Dự án unit test còn lỗi biên dịch sẵn có vì thiếu biến `stock` trong `BatchRepositoryMappingBranchTests.cs`.
- SQL migration chạy thử hai lần trong một transaction rồi rollback. Sau khi áp dụng trên Docker, đã xác nhận schema có 69 bảng và đối chiếu số dòng của hồ sơ NCC, phiếu nhập, tồn kho, công nợ và đơn mua.
- Bản sao lưu Docker được kiểm tra sau khi schema đã được thu gọn. Bản sao này có hồ sơ NCC và dữ liệu đang dùng, nhưng không chứa dữ liệu tại các bảng cũ đã bị xóa.
