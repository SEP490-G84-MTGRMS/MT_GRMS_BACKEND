# Worklog: Dọn bỏ method Auth không dùng & viết gọn `AuthService` theo `if / else`

- **Ngày**: 2026-12-07
- **Task**: `AUTH-SIMPLIFY`
- **Phạm vi**: `MT_GRMS_BACKEND` (Application, Api, UnitTests, IntegrationTests)

## 1. Lý do thay đổi
- `IAuthService.LoginAsync` không còn được gọi ở bất kỳ controller/service nào trong `src/` (cả `POST /api/auth/login` và `POST /api/auth/login/send-otp` đều đi qua `SendLoginOtpAsync`).
- `IAuthService.VerifyRegistrationOtpAsync` và endpoint `POST /api/auth/register/verify-otp` không được Frontend sử dụng (Frontend gửi OTP trực tiếp vào `POST /api/auth/register`).
- `AuthService.cs` (~1.200 dòng) có 7 hàm private wrapper 1 dòng chuyển tiếp sang `_otpStore`, lặp logic khởi tạo `UserInfo` và cấp session giữa `IssueLoginSessionAsync` & `RefreshTokenAsync`, cùng nhiều biểu thức lồng nhau khó đọc.

## 2. Các file đã chỉnh sửa
- `src/MT_GRMS.Application/Auth/IAuthService.cs`: Xóa `LoginAsync` và `VerifyRegistrationOtpAsync`.
- `src/MT_GRMS.Application/Auth/Dtos/AuthDtos.cs`: Xóa `VerifyRegistrationOtpRequest`.
- `src/MT_GRMS.Application/Auth/Validators/LoginRequestValidator.cs`: Xóa `VerifyRegistrationOtpRequestValidator`.
- `src/MT_GRMS.Api/Controllers/Auth/AuthController.cs`: Xóa endpoint `POST /api/auth/register/verify-otp`.
- `src/MT_GRMS.Application/Auth/AuthService.cs`:
  - Xóa `LoginAsync`, `VerifyRegistrationOtpAsync` và 7 hàm private wrapper 1 dòng quanh `_otpStore`.
  - Gộp logic cấp phiên vào `IssueSessionInternalAsync` và khởi tạo `UserInfo` vào `BuildUserInfo`.
  - Viết lại toàn bộ luồng điều kiện sang `if / else` phẳng, rõ ràng, giữ nguyên 100% hành vi, mã lỗi và cơ chế bảo mật.
- Cập nhật 7 file test liên quan sang dùng `SendLoginOtpAsync` và giữ độ phủ kiểm thử OTP đăng ký qua `RegisterTenantAsync`:
  - `tests/MT_GRMS.IntegrationTests/AuthenticationHttpTests.cs`
  - `tests/MT_GRMS.UnitTests/AuthRequestValidatorTests.cs`
  - `tests/MT_GRMS.UnitTests/Controllers/AuthControllerTests.cs`
  - `tests/MT_GRMS.UnitTests/DeepBranchCoverageSuite3Tests.cs`
  - `tests/MT_GRMS.UnitTests/DeepBranchCoverageSuite5Tests.cs`
  - `tests/MT_GRMS.UnitTests/PosDbSyncOwnerShiftlessAndBranchCatalogTests.cs`
  - `tests/MT_GRMS.UnitTests/UserAuthenticationTests.cs`

## 3. Kết quả kiểm thử
- `MT_GRMS.UnitTests` (các suite Auth): **103/103 test Auth PASS** (1 test `PaymentsController_Webhook_RejectsAccountMismatchAndAcknowledgesExistingPayment` không liên quan fail sẵn).
- `MT_GRMS.IntegrationTests` (`AuthenticationHttpTests`): **16/16 PASS**.
- `MT_GRMS.IntegrationTests` (`AuthControllerTests`): **9/9 PASS**.
