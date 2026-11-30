# Bộ tài khoản demo THViet

Chỉ dùng cho phát triển và demo. Nạp vào database backend bằng lệnh sau từ `src/MT_GRMS.Api`.

```powershell
dotnet run --launch-profile http -- --seed-demo-only true
```

Lệnh này chỉ nạp demo và thoát, không chạy đồng bộ schema. Database cần được khởi tạo bằng backend trước.
Khởi động backend bình thường trong Development cũng nạp bộ mẫu nếu `Database:SeedSampleData` không bị tắt.

Mật khẩu các chủ cửa hàng và nhân viên demo là `Demo@123456`. Admin dùng `admin@mtgrms.vn`; chủ cửa hàng dùng `<tên đăng nhập>@mtgrms.vn` (ví dụ `demo.standard@mtgrms.vn`). Nhân viên giữ miền `.example`. tài khoản demo đã xác minh email và tắt 2FA để đăng nhập không gửi thư ra ngoài.

| Điện thoại | Tên đăng nhập | Kịch bản | Chi nhánh | Nhân viên |
|---|---|---|---|---|
| 0910000001 | demo.new | Chưa mua gói, chưa sử dụng trial | 1 | 0 |
| 0910000002 | demo.trial | Trial đúng 3 ngày | 1 | 3 |
| 0910000003 | demo.standard | Standard, mua thêm quản lý nhân viên, 1 tháng | 1 | 3 |
| 0910000004 | demo.pro | Pro 3 tháng | 2 | 6 |
| 0910000005 | demo.pro-extra | Pro 12 tháng, mua thêm 1 chi nhánh | 3 | 9 |
| 0910000006 | demo.expiring | Standard còn 2 ngày | 1 | 3 |
| 0910000007 | demo.grace | Standard hết hạn 2 ngày, còn 5 ngày ân hạn | 1 | 3 |
| 0910000008 | demo.locked | Pro hết hạn 10 ngày, khóa mềm | 2 | 6 |

Ngày hết hạn được chốt lúc nạp đầu tiên, không tự gia hạn khi khởi động lại. Tài khoản đã trial hoặc trả phí có `TrialConsumedAt` để không nhận trial lần hai.

Admin được tái sử dụng nếu database đã có Admin, không đổi mật khẩu hoặc tạo thêm. Với database mới, tạo `admin` / `0901000000`, mật khẩu `Admin@123456`.

Nhân viên có tên đăng nhập `demo.<kịch bản>.<số chi nhánh>.<số nhân viên>`, ví dụ `demo.pro.1.1`. Nhân viên số 1 là quản lý chi nhánh, số 2 và 3 là nhân viên. Có hồ sơ và lịch ca ngày đầu tiên.

Mỗi cửa hàng đã có gói có 5 sản phẩm mẫu, gồm hàng tồn thấp, hết hàng và cận hạn. Mỗi chi nhánh có 7 hóa đơn bán hàng trong 7 ngày và một phiếu chi vận hành. Các kịch bản ngoài `demo.pro` có 2 PO mẫu mỗi chi nhánh. `demo.pro` dùng bộ chứng từ nhập kho ở mục bên dưới.

## Demo đặt hàng và nhập kho với `demo.pro`

1. Đăng nhập `demo.pro` và xem Sản phẩm theo nhà cung cấp, Nhà cung cấp theo chi nhánh và Sản phẩm theo chi nhánh. Nhà phân phối Demo Việt (`DM-pro-NCC`) phục vụ cả hai chi nhánh, còn Thực phẩm Demo (`DM-PRO-NHAP-B`) chỉ phục vụ CN1. Trên database mới, cấu hình sữa của hai chi nhánh chỉ cho phép đặt từ Nhà phân phối Demo Việt.
2. Đăng nhập `demo.pro.1.2` và mở ma trận của CN1. Nhà phân phối Demo Việt có sữa đặt được và nước đang tạm ngưng nhập. Thực phẩm Demo có mì. Đề xuất sữa có sẵn 3 thùng vào một ngày giao tương lai còn mở lúc seed. Nếu ngày mẫu đã qua, chọn ngày giao còn mở để nhập đề xuất mới. Ở CN2, ma trận chỉ có hàng từ Nhà phân phối Demo Việt.
3. Đăng nhập lại `demo.pro`, mở đúng chi nhánh và ngày giao trên ma trận của chủ cửa hàng, điều chỉnh số lượng rồi chốt đơn. Sữa có đơn vị nhập là thùng, mỗi thùng 12 hộp. Có thể mở `DM-PRO-NHAP-1-PENDING_APPROVAL` trong danh sách đơn mua để xem sẵn một đơn sau khi chốt đang chờ duyệt.
4. Mở phiếu `DM-PRO-NHAP-1-APPROVED-GRN` để thử xác nhận nhập 2 thùng từ PO đã duyệt. Phiếu này còn ở trạng thái nháp và lô của phiếu sẽ tăng 24 hộp khi xác nhận. Dùng `DM-PRO-NHAP-1-COMPLETED-GRN` để xem một phiếu đã hoàn tất và lô 24 hộp đã ghi vào tồn. CN2 có bộ tương ứng với mã bắt đầu bằng `DM-PRO-NHAP-2` và tài khoản `demo.pro.2.2`.

Bộ nhập hàng dùng lại sữa, mì, nước và nhà cung cấp chính của seed cũ. Seed có thể bổ sung bộ chứng từ cho tenant Pro đã tồn tại nếu còn đủ danh mục, hai chi nhánh và tài khoản mẫu. Chạy lại seed giữ các chứng từ, ngày giao và trạng thái đã thao tác. Nếu database đã nạp phiên bản tạo riêng mã `DM-PRO-NHAP-A`, các bản ghi của phiên bản đó vẫn còn để giữ liên kết với các giao dịch đã phát sinh. Email nhà cung cấp mẫu dùng miền `.example`.

Các cửa hàng trả phí có chuỗi giao dịch nạp ví → mua gói → mua thêm, số dư khớp nhau. Giá gói lấy từ bảng SubscriptionPlans. Các kịch bản demo dùng giá mua thêm mặc định 30.000 đ/tháng cho nhân viên hoặc 80.000 đ/tháng cho chi nhánh, tiền mua gói gồm VAT 10%.

Seed chạy trong một transaction, không ghi đè tenant, gói hoặc tài khoản hiện có. Nhóm dữ liệu có ID `thviet-demo-*`, không xóa dữ liệu demo cũ vì có thể đã được dùng tạo giao dịch thật. Khi chạy lại không tạo trùng hoặc reset trạng thái/mật khẩu.
