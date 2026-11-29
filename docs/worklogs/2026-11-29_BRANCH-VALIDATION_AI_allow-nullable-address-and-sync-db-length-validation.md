# Worklog: Cho phép Address chi nhánh nullable và đồng bộ validate độ dài theo Database

- **Ngày**: 2026-11-29
- **Task**: `BRANCH-VALIDATION`
- **Phạm vi**: `MT_GRMS_BACKEND` (`Branches` DTO, Service, UnitTests)

## Lý do thay đổi
- Cột `Branches.Address` trong database (`BranchConfiguration`) là `nullable` với `MaxLength(255)`, nhưng `CreateBranchAsync` trước đây bắt buộc phải nhập `Address`, trong khi `UpdateBranchAsync` lại thiếu kiểm tra độ dài DB và định dạng `Phone`/`Email`.

## File đã sửa
- `src/MT_GRMS.Application/Branches/Dtos/BranchDtos.cs`: Đổi `CreateBranchRequest.Address` và `UpdateBranchRequest.Address` sang `string?` (mặc định `null`).
- `src/MT_GRMS.Application/Branches/BranchService.cs`: Tách helper `ValidateAndNormalizeBranchFields` dùng chung cho cả `CreateBranchAsync` và `UpdateBranchAsync`, cho phép `Address` rỗng/null (lưu `null`), chuẩn hóa validate `Phone` đúng 10 chữ số hợp lệ tại Việt Nam (`^(03|05|07|08|09)[0-9]{8}$`), đồng thời kiểm tra đầy đủ giới hạn độ dài DB (`BranchCode` <= 30, `Name` 2–150, `Address` <= 255, `Email` <= 150 & đúng định dạng, `ManagerName` <= 150).
- `tests/MT_GRMS.UnitTests/BranchManagementTests.cs`: Cập nhật và bổ sung unit test cho `Address` nullable và kiểm tra giới hạn độ dài DB trên `UpdateBranchAsync`.

## Kiểm chứng
- `dotnet test tests/MT_GRMS.UnitTests/MT_GRMS.UnitTests.csproj --filter BranchManagementTests`
