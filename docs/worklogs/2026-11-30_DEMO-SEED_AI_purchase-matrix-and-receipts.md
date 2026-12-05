# Dữ liệu demo ma trận đặt hàng và phiếu nhập

Bộ seed Pro trước đây có đơn mua mẫu nhưng thiếu hai quan hệ nhà cung cấp cần để hiển thị ma trận. `DbInitializer.cs` dùng lại danh mục, mặt hàng và nhà cung cấp chính để bổ sung đơn vị quy đổi, các quan hệ theo chi nhánh, đề xuất đặt hàng, đơn chờ duyệt, phiếu nhập nháp và phiếu đã xác nhận. Phiếu đã xác nhận truy vết đến lô 24 hộp cho 2 thùng sữa. Seed Pro mới bỏ bốn PO mẫu rời. Database đã seed giữ các chứng từ hiện có. Seed ghi trong transaction và giữ dữ liệu đã chỉnh khi chạy lại.

`DEMO_ACCOUNTS.md` hướng dẫn thao tác của chủ cửa hàng và nhân viên. `DemoScenarioSeedTests.cs` kiểm tra truy vấn ma trận, phiếu nhập, lô tồn và dữ liệu sau khi seed lại.

`DemoScenarioSeedTests` kiểm tra bản seed gộp trên EF Core InMemory. Lần chạy toàn bộ integration tests trước khi gộp có 141 pass, 7 fail và 6 skip. Các bài fail nằm ở nhóm POS, thuế và bộ lọc sản phẩm theo chi nhánh. Chưa kiểm tra qua giao diện và PostgreSQL.
