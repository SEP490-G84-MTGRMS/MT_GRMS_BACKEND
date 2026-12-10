# Worklog: Bổ sung dòng "Dịch vụ gói hệ thống" vào Chi phí vận hành (P&L) trên Dashboard Chủ cửa hàng

- **Ngày**: 2026-12-10
- **Mã task**: `DASHBOARD-SUBSCRIPTION-EXPENSE`
- **Tác giả**: AI Agent
- **Phạm vi**: `MT_GRMS_BACKEND` (Application, Infrastructure, UnitTests)

---

## 1. Lý do thay đổi
- Trước đây, giao dịch mua gói/nâng cấp/mua thêm tiện ích (`WalletTransactions` với loại `PURCHASE_PLAN`, `UPGRADE_PLAN`, `PURCHASE_ADDON`) chỉ tính vào doanh thu nền tảng Admin, chưa phản ánh vào mục **Chi phí vận hành** trên Báo cáo Kết quả kinh doanh (P&L) của Chủ cửa hàng.
- Theo yêu cầu nghiệp vụ: chỉ đưa khoản chi mua gói thực tế (loại trừ giao dịch nạp ví `TOPUP`) thành 1 dòng con `"Dịch vụ gói hệ thống"` bên trong mục xổ xuống **(6) Chi phí vận hành**, không làm thay đổi Sổ quỹ (`CashbookEntries`) và không ảnh hưởng Thuế Hộ kinh doanh (tính theo % doanh thu).

---

## 2. Chi tiết các file đã sửa
1. `src/MT_GRMS.Application/Finance/Reports/IStoreOwnerDashboardRepository.cs`
   - Khai báo thêm hàm `GetSubscriptionExpenseAsync(string tenantId, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default)`.
2. `src/MT_GRMS.Infrastructure/Repositories/Finance/StoreOwnerDashboardRepository.cs`
   - Khai báo `SubscriptionExpenseTypes = ["PURCHASE_PLAN", "UPGRADE_PLAN", "PURCHASE_ADDON"]`.
   - Cài đặt `GetSubscriptionExpenseAsync`: tổng `Amount` trên `WalletTransactions` với `TenantId == tenantId`, `!IsDeleted`, `Status == "SUCCESS"`, lọc đúng loại mua gói/add-on và thời gian `(CompletedAt ?? CreatedAt)` thuộc `[fromUtc, toUtc)`.
3. `src/MT_GRMS.Application/Finance/Reports/StoreOwnerDashboardService.cs`
   - Trong `GetAsync`: gọi `GetSubscriptionExpenseAsync` khi xem `"Toàn bộ chi nhánh"` hoặc cửa hàng chỉ có 1 chi nhánh (`!branchId.HasValue || branches.Count <= 1`).
   - Khi `subscriptionExpense > 0m`: bổ sung `new DashboardExpenseLineDto("Dịch vụ gói hệ thống", subscriptionExpense)` vào `expenseBreakdown` và sắp xếp giảm dần theo số tiền; `operatingExpenses` và `netProfit` tự động cập nhật theo.
4. `tests/MT_GRMS.UnitTests/InfrastructureServicesTests.cs`
   - Thêm unit test `StoreOwnerDashboardService_SubscriptionExpense_ShouldIncludePaidPlanAndExcludeTopup` kiểm chứng lọc đúng loại giao dịch, bỏ qua `TOPUP`/`FAILED`/tenant khác và áp dụng đúng scope chi nhánh.

---

## 3. Kết quả kiểm thử
- `dotnet build MT_GRMS_BACKEND.sln -c Release`: **Thành công (0 lỗi)**.
- `dotnet test tests/MT_GRMS.UnitTests/MT_GRMS.UnitTests.csproj -c Release --no-build --filter "FullyQualifiedName~StoreOwnerDashboard|FullyQualifiedName~InfrastructureServicesTests"`: **10/10 PASS (0 Failed, 0 Skipped)**.

---

## 4. Ghi chú triển khai
- Không cần sửa Frontend vì `DashboardPnlCard.tsx` đã tự động render toàn bộ `finance.expenseBreakdown` dưới mục `(6) Chi phí vận hành`.
- Cần khởi động lại tiến trình `MT_GRMS.Api` đang chạy local để áp dụng bản build mới.
