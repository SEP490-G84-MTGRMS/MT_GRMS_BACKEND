# Nhà cung cấp theo chi nhánh

## Hành vi

- NCC mới bắt buộc có `BranchId`, chi nhánh tồn tại, còn hoạt động và thuộc tenant hiện tại. Quyền tạo vẫn là Owner/Admin như trước.
- `GET /api/v1/suppliers?branchId=<guid>` lọc tại database trước khi đếm và phân trang. Owner/Admin bỏ `branchId` sẽ thấy toàn tenant.
- Nhân viên chỉ thấy NCC gắn chi nhánh được phân công; gửi ID chi nhánh khác bị từ chối. Đọc chi tiết và gợi ý cũng áp dụng phạm vi này.
- DTO trả thêm `branchId`, `branchName`; danh sách/hồ sơ hiển thị chi nhánh. Form tạo có ô chọn bắt buộc, ưu tiên chi nhánh đang lọc.
- Giữ nguyên validation mã/MST trong tenant, các ràng buộc thông tin liên hệ, quyền ghi, ID NCC và lịch sử công nợ. API sửa không cho chuyển chi nhánh nhằm tránh di chuyển công nợ lịch sử.
- Phiếu nhập lọc lựa chọn NCC theo chi nhánh, xóa lựa chọn không phù hợp khi đổi chi nhánh và backend từ chối NCC có chi nhánh khác. Hồ sơ cũ chưa gán chi nhánh được giữ tương thích cho lịch sử hiện có.

## Thiết kế

- Thêm `Supplier.BranchId` và navigation `Branch`; không tạo service hoặc bảng gán nhiều tầng.
- Service dùng `BranchScopeGuard`; repository xác minh chi nhánh bằng query có tenant filter. Không tin phạm vi do FE gửi lên.
- Thêm hook FE `useSupplierBranches` dùng chung cho form tạo và filter, tải danh sách thực tế và xử lý lỗi/unmount.
- Migration `20261204020000_AddSupplierBranchScope` thêm FK/index; không đổi khóa NCC, không đụng lịch sử công nợ.
- Backfill tự động khi lịch sử NCC chỉ có một chi nhánh cùng tenant; tenant chỉ có một chi nhánh và NCC chưa có phiếu nhập cũng được tự gán.
- NCC cũ từng dùng nhiều chi nhánh hoặc chưa xác định được chi nhánh ở tenant nhiều chi nhánh giữ `BranchId = null`, hiển thị “Chưa phân chi nhánh” cho Owner khi xem tất cả. Cần đối soát riêng; không tự tách/di chuyển giao dịch.
- Migration này không được startup repair tự đánh dấu đã áp dụng. Chưa chạy migration hoặc chỉnh database thật.

## Kiểm tra

- Unit tests liên quan Supplier và GoodsReceiptTests: 74/74 PASS.
- Integration tests SupplierAndPurchaseRepositoriesIntegrationTests: 24/24 PASS, gồm tạo theo chi nhánh, lọc, chặn tenant khác, chi nhánh ngừng hoạt động, thiếu chi nhánh và nhân viên truy cập chéo chi nhánh.
- FE danh sách, filter, API mapping: 19/19 PASS.
- FE build: PASS, có cảnh báo kích thước bundle như trước.
- Chưa kiểm thử migration trên PostgreSQL thật hoặc luồng UI với phiên đăng nhập thật.

## Điều chỉnh UI theo thanh chi nhánh

- Danh sách NCC dùng hook chung `useBranchScope`, theo chi nhánh trên thanh điều hướng và sự kiện `mtgrms:branch-changed`.
- Bỏ dropdown chi nhánh riêng ở bộ lọc NCC và form thêm. Form lấy chi nhánh đã chọn; khi “Toàn hệ thống” thì yêu cầu chọn chi nhánh cụ thể trước khi tạo.
- Tìm kiếm, đặt lại, phân trang và xuất Excel luôn giữ phạm vi chi nhánh trên thanh điều hướng. Response tải danh sách cũ không ghi đè dữ liệu của request mới.
- Chi tiết NCC mở trong native dialog trên danh sách, giữ các tab và form con, đóng bằng nút Đóng/Escape và khôi phục focus. Route chi tiết độc lập vẫn dùng được.
- FE 21/21 test PASS; build PASS (cảnh báo kích thước bundle). Kiểm tra giao diện trực tiếp chưa hoàn tất do trình duyệt không tải được Vite, báo ERR_NETWORK_IO_SUSPENDED.

## Kiểm tra popup tiếp theo

- Đã xem component thực tế bằng fixture không đăng nhập ở viewport 1023x593 và 390x844: dialog nằm trong viewport, không tràn ngang; form sửa mở được trong dialog.
- Phát hiện và sửa Escape ở form con làm đóng luôn dialog cha. `onKeyDownCapture` chặn hành vi mặc định của dialog khi còn modal con; listener của form con vẫn xử lý Escape.
- Đã thao tác Escape trên trình duyệt: lần đầu đóng form sửa nhưng giữ hồ sơ, lần tiếp theo đóng hồ sơ.
- 22/22 test FE danh sách, filter và API mapping PASS, có regression test Escape của form sửa lồng trong popup.
- Trình duyệt kiểm thử chưa đăng nhập (HTTP 401), nên chưa xác nhận tạo/sửa trên dữ liệu backend thật. Không thay đổi đăng nhập hoặc ghi dữ liệu trong kiểm tra giao diện.

## SĐT và công nợ theo chi nhánh

- Popup chi tiết gần toàn viewport; bỏ dropdown chi nhánh ở lịch sử; lưới bộ lọc tự xuống hàng trên màn hình nhỏ.
- FE và backend dùng cùng quy tắc cấu trúc SĐT: di động 0[35789] + 8 số, cố định 02 + 9 số; chấp nhận +84 và chuẩn hóa về đầu 0. Không xác minh số đã được nhà mạng cấp.
- Tạo/sửa kiểm tra trùng SĐT trong TenantId + BranchId, bỏ qua chính NCC khi sửa. MST cũng kiểm tra theo chi nhánh để cùng đối tác có hồ sơ riêng ở CN khác.
- Thêm BranchId cho SupplierDebtHistory, ghi cùng chi nhánh khi nhập hàng hoặc ghi công nợ. Đọc số dư/sổ giao dịch lọc chi nhánh giao dịch, không cộng dòng của chi nhánh khác. Lịch sử phiếu nhập luôn dùng chi nhánh sở hữu hồ sơ NCC.
- NCC cũ chưa phân chi nhánh không được ghi công nợ; dòng lịch sử chưa xác định chi nhánh không được tự gộp vào số dư. Cần đối soát trước khi áp dụng migration.
- Migration 20261204030000_ScopeSupplierDebtAndPhone chưa chạy: backfill chi nhánh xác định được, chuẩn hóa SĐT, tạo unique index số điện thoại chưa xóa trong chi nhánh. Trùng số cũ làm migration dừng; không tự xóa dữ liệu.
- Kiểm tra: backend build PASS; 41 test SupplierManagement/Validator PASS; test tích hợp mới SĐT + tách công nợ hai chi nhánh PASS; 22 test FE hiện có + 11 test SĐT PASS; FE build PASS. Chưa chạy lại toàn bộ integration suite với fixture lịch sử cũ, chưa áp dụng PostgreSQL thật.

## Xóa mềm NCC chưa sử dụng

- Repository `GetDeletionBlockReasonAsync` trả lý do chặn hoặc null: phiếu nhập nháp còn dùng, chứng từ không còn DRAFT (kể cả hủy/xóa mềm), mọi lịch sử công nợ (kể cả đã tất toán/xóa mềm), tham chiếu tồn kho/kiểm kê.
- Phiếu nháp đã xóa mềm không chặn nếu không có dữ liệu nghiệp vụ khác. Không sửa hoặc xóa chứng từ tham chiếu.
- Service kiểm tra quyền Owner/Admin, tồn tại, lý do chặn rồi xóa mềm trong transaction Serializable; giữ mã lỗi SUPPLIER_HAS_HISTORY cho tương thích FE.
- FE có nút xóa và xác nhận trong popup; chỉ gọi API một lần. Thành công đóng popup và refresh, bị chặn thì hiển thị lý do và giữ hồ sơ.
- Chưa có bảng trả hàng NCC riêng trong domain hiện tại; lịch sử trả hàng ghi qua sổ công nợ đã được bảo vệ bằng kiểm tra mọi SupplierDebtHistories.
- Kiểm tra: unit xóa PASS, 6 integration tests xóa PASS, FE danh sách 15/15 PASS (gồm 2 ca xác nhận/từ chối xóa); 22 test FE trước khi thêm 2 ca mới cũng PASS.
- Không cần migration cho riêng tính năng xóa, chưa thao tác xóa dữ liệu thật.

- FE build sau thay đổi xóa: PASS (cảnh báo bundle size).


## Bổ sung case biên (2026-12-04)
- Lỗi GET hồ sơ/lịch sử được chuyển cho giao diện; hiển thị lỗi, loading và nút thử lại thay vì giả lập dữ liệu rỗng.
- Trang danh sách tự điều chỉnh về trang hợp lệ khi tổng dòng giảm sau xóa.
- Phiên chi nhánh và phiên mở form vô hiệu hóa kết quả request cũ; form thêm/sửa được reset theo chi nhánh.
- Tạo NCC chạy trong transaction; PostgreSQL advisory transaction lock theo tenant bảo vệ bước đếm và cấp mã. Khóa tự giải phóng khi commit/rollback; không thay đổi format mã.
- Middleware có thông báo riêng khi unique index phone theo chi nhánh hoặc mã NCC bị vi phạm.
- Email rỗng được lưu null khi tạo; kiểm thử xóa email khi sửa và mở lại. Tên/email không chặn trùng.
- Kết quả: 46 test FE mục tiêu + 1 test email trong audit PASS; FE build PASS; 75 unit backend và 31 integration supplier/purchase PASS.
- Bộ FE rộng ban đầu có 11 failure do các kỳ vọng chưa khớp UI; đã sửa case email bắt buộc sang tùy chọn. Các failure còn lại về contact/bank/AP/history chưa được xử lý trong đợt case biên này.
- Integration sử dụng database kiểm thử hiện có; chưa chạy kiểm thử tải đồng thời trên PostgreSQL thật. Index phone theo chi nhánh vẫn phụ thuộc migration đã ghi ở phần trước; đợt này không áp dụng migration lên database.


## Đơn giản hóa FE theo component (2026-12-04)
- Bỏ supplier/hooks/useSupplierBranches; form thêm tự tải và quản lý trạng thái chi nhánh qua supplierApi.getBranches. Giữ useBranchScope dùng chung toàn hệ thống.
- Form thêm/sửa tự validation, gọi API, hiển thị lỗi và bỏ kết quả của phiên form cũ. Parent nhận onSaved(hồ sơ đã lưu), không gọi API lưu lần nữa.
- Chỉnh trang phiếu nhập dùng onSaved để tiếp tục tự chọn NCC vừa tạo, tránh POST hai lần.
- Tab lịch sử tự tải và map giao dịch, quản lý loading/lỗi/retry. Trang hồ sơ chỉ tải hồ sơ.
- Không thay đổi endpoint, DTO, backend hay database. Giữ các form hiện tại, không sinh hook/file logic mới.


## Bỏ phân loại NCC (2026-12-04)
- Xóa Supplier.SupplierType, enum SupplierType, cấu hình EF và property trong model snapshot hiện tại; giữ nguyên migration lịch sử.
- Bỏ loại NCC khỏi DTO thêm/sửa/danh sách/filter và chữ ký repository. Bỏ quy tắc thu hẹp loại NCC khi có chứng từ; loại chứng từ APDocType không thay đổi.
- FE bỏ type, mapping, payload/filter và badge phân loại; bỏ cột phân loại khi xuất Excel, dịch chỉ số các cột còn lại.
- Migration 20261204040000_RemoveSupplierType xóa cột; chưa áp dụng lên database. Cần chạy migration cùng đợt triển khai backend vì cột cũ có thể còn NOT NULL.
- Validation tên/email/SĐT, quyền, phạm vi chi nhánh và công nợ giữ nguyên. Integration kiểm tra hồ sơ có công nợ vẫn cập nhật được và không đổi số dư.
- Kiểm tra: 47 test FE mục tiêu PASS; 77 unit backend PASS; 31 integration supplier/purchase PASS; FE build PASS. API contract kiểm tra request/response không chứa supplierType.
