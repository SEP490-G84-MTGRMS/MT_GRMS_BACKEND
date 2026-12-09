# Phân Tích Sai Lệch Giữa Dashboard Chủ Cửa Hàng (P&L) Và Logic Kiểm Kê Sau Cập Nhật `StocktakeReasonType`

- **Ngày lập**: 2026-12-09
- **Phạm vi**: Báo cáo Kết quả hoạt động kinh doanh (P&L 8 dòng) trên Store Owner Dashboard vs. nghiệp vụ Kiểm kê kho (`Stocktake` / `StocktakeReasonType`), Tách/Gộp lô, Bán ngoài POS (`OFF_POS_SALE`) và Hàng lỗi đổi/trả (`CUSTOMER_RETURN`).
- **Trạng thái mã nguồn tại thời điểm phân tích**:
  - Đã cập nhật xong `StocktakeReasonType` trên Backend & Frontend (`InventoryEnums.cs`, `Stocktake.cs`, `StocktakeService.cs`, `StocktakeRepository.cs`, UI Stocktake).
  - Mã nguồn Dashboard (`StoreOwnerDashboardRepository.cs`, `StoreOwnerDashboardService.cs`) **đang giữ nguyên bản gốc** để đánh giá và chốt phương án trước khi chỉnh sửa.

---

## 1. Tổng Quan Bối Cảnh

### 1.1. Phân loại lý do kiểm kê hiện có (`StocktakeReasonType`)

Định nghĩa tại `src/MT_GRMS.Domain/Enums/InventoryEnums.cs` (dòng 69–86) và `src/MT_GRMS.Domain/Entities/Inventory/Stocktake.cs` (dòng 28–37):

| Enum | Giá trị DB / API | Ý nghĩa nghiệp vụ | Nguồn tạo |
| :--- | :--- | :--- | :--- |
| `Periodic` | `PERIODIC` | Kiểm kê định kỳ (ngày/tuần/tháng) | Thủ công |
| `Anomaly` | `ANOMALY` | Kiểm kê đột xuất (đổ vỡ, hết hạn, thất thoát) | Thủ công |
| `OwnerRequest` | `OWNER_REQUEST` | Kiểm kê theo yêu cầu Chủ cửa hàng | Thủ công |
| `InternalUse` | `INTERNAL_USE` | Xuất dùng nội bộ cho cửa hàng | Thủ công |
| `OffPosSale` | `OFF_POS_SALE` | Cân bằng tồn kho cho hàng bán ngoài POS (mất điện/mạng, đi kèm phiếu thu `OFF_POS_SALE` ở Sổ quỹ) | Thủ công |
| `CustomerReturn` | `CUSTOMER_RETURN` | Phiếu hàng lỗi đổi/trả phát sinh tự động từ POS (không cộng lại tồn bán, ở trạng thái `DRAFT` chờ Chủ cửa hàng xác nhận) | Hệ thống (`OrderService.cs`) |

### 1.2. Cách Dashboard P&L gốc đang tính toán

Tại `src/MT_GRMS.Application/Finance/Reports/StoreOwnerDashboardService.cs` (dòng 80–97):

1. **(1) Doanh thu bán hàng (`grossSales`)** = `orderSummary.GrossSales + cashbookFlows.OffPosSales`
2. **(2) Giảm trừ doanh thu (`revenueDeductions`)** = `discountAmount + returnAmount`
3. **(3) Doanh thu thuần (`netRevenue`)** = `grossSales - revenueDeductions`
4. **(4) Giá vốn hàng bán (`cogs`)** = `cogsSummary.Cogs` (chỉ tính từ `Orders` trên POS)
5. **(5) Lợi nhuận gộp (`grossProfit`)** = `netRevenue - cogs`
6. **(6) Chi phí vận hành (`operatingExpenses`)** = các dòng chi Sổ quỹ + **`shrinkageLoss`** (gộp vào 1 dòng duy nhất `"Hao hụt kiểm kho & điều chuyển"`)
7. **(7) Thu nhập khác (`otherIncome`)** = `cashbookFlows.OtherIncome` (`OTHER_INCOME`, `BANK_INTEREST`)
8. **(8) Lợi nhuận thuần (`netProfit`)** = `grossProfit - operatingExpenses + otherIncome`

Tại `src/MT_GRMS.Infrastructure/Repositories/Finance/StoreOwnerDashboardRepository.cs` (dòng 316–435), hàm `GetShrinkageLossAsync`:
- Lấy **tất cả** phiếu kiểm kê có `Status == StocktakeStatus.Completed` trong khoảng thời gian theo `(CompletedAt ?? UpdatedAt ?? StartedAt)`, **không phân biệt `ReasonType`**.
- Duyệt **từng dòng `StocktakeDetail` độc lập** (`dòng 408–415`): cứ dòng nào `VarianceQty < 0` thì cộng `Math.Abs(line.VarianceQty) * unitCost` vào `totalLoss` (bỏ qua hoàn toàn các dòng `VarianceQty > 0`).
- Cộng gộp chung với hao hụt điều chuyển kho (`Transfers`) và chênh lệch trả hàng NCC (`GoodsReceiptReturns`) rồi đẩy tất cả vào 1 dòng `"Hao hụt kiểm kho & điều chuyển"` ở mục (6).

---

## 2. Bảng Đối Chiếu 6 Loại Kiểm Kê: Hiện Trạng Dashboard Gốc vs. Đề Xuất Hạch Toán Chuẩn

| `StocktakeReasonType` | Hiện trạng Dashboard gốc | Hạch toán P&L chuẩn đề xuất | Trạng thái khớp |
| :--- | :--- | :--- | :--- |
| `Periodic` (`PERIODIC`) | Mục (6) `"Hao hụt kiểm kho & điều chuyển"` | Mục (6) `"Hao hụt kiểm kho & điều chuyển"` (tính theo net variance mỗi sản phẩm trong phiếu) | Khớp mục, **nhưng sai nếu có tách/gộp lô** |
| `Anomaly` (`ANOMALY`) | Mục (6) `"Hao hụt kiểm kho & điều chuyển"` | Mục (6) `"Hao hụt kiểm kho & điều chuyển"` (tính theo net variance mỗi sản phẩm trong phiếu) | Khớp mục, **nhưng sai nếu có tách/gộp lô** |
| `OwnerRequest` (`OWNER_REQUEST`) | Mục (6) `"Hao hụt kiểm kho & điều chuyển"` | Mục (6) `"Hao hụt kiểm kho & điều chuyển"` (tính theo net variance mỗi sản phẩm trong phiếu) | Khớp mục, **nhưng sai nếu có tách/gộp lô** |
| `InternalUse` (`INTERNAL_USE`) | Gộp chung vào Mục (6) `"Hao hụt kiểm kho & điều chuyển"` | Mục (6) tách dòng riêng `"Xuất dùng nội bộ"` | **Chưa tách bạch báo cáo** |
| `OffPosSale` (`OFF_POS_SALE`) | Đẩy vào Mục (6) `"Hao hụt kiểm kho & điều chuyển"` | Mục (4) **Giá vốn hàng bán (COGS)** | **Sai bản chất kế toán (phình Lợi nhuận gộp & Hao hụt)** |
| `CustomerReturn` (`CUSTOMER_RETURN`) | Mục (6) `"Hao hụt kiểm kho & điều chuyển"` tại ngày `CompletedAt` | Mục (6) `"Hao hụt kiểm kho & điều chuyển"` (cảnh báo/đồng bộ kỳ nếu phiếu `DRAFT` duyệt sang kỳ sau) | **Có thể lệch kỳ kế toán** |

---

## 3. Phân Tích Chi Tiết 5 Vấn Đề Chưa Khớp

### Vấn đề 1 [P0 — Nghiêm trọng]: Tách lô / Gộp lô trên cùng phiếu kiểm kê bị tính oan thành Hao hụt (âm Lợi nhuận thuần)

- **Vị trí code**: `StoreOwnerDashboardRepository.cs` dòng 408–415 (`GetShrinkageLossAsync`).
- **Đoạn logic hiện tại**:
  ```csharp
  foreach (var line in allStocktakeLines)
  {
      var totalLossQty = line.VarianceQty < 0 ? Math.Abs(line.VarianceQty) : 0m;
      if (totalLossQty <= 0m) continue;

      var unitCost = line.UnitCost > 0m ? line.UnitCost : productCostMap.GetValueOrDefault(line.ProductId, 0m);
      totalLoss += totalLossQty * unitCost;
  }
  ```
- **Nguyên nhân**: Màn hình kiểm kê (`StocktakeFormPage`) cho phép nghiệp vụ **tách lô** (lô cũ giảm `-10`, lô mới tạo ra `+10`) hoặc **gộp lô** (lô nguồn giảm `-10`, lô đích tăng `+10`) trên cùng một phiếu kiểm kê. Tổng tồn kho thực tế của sản phẩm đó **không hề thay đổi** (`-10 + 10 = 0`). Tuy nhiên `GetShrinkageLossAsync` duyệt từng dòng riêng lẻ, chỉ lấy các dòng `VarianceQty < 0` và bỏ qua dòng `VarianceQty > 0`.
- **Ví dụ minh họa**:
  - Sữa tươi (giá vốn `25.000 đ/hộp`), chủ cửa hàng tách 10 hộp từ lô A sang lô B trên cùng 1 phiếu kiểm kê:
    - Dòng Lô A: `VarianceQty = -10`
    - Dòng Lô B: `VarianceQty = +10`
  - **Thực tế**: Hao hụt = `0 đ`.
  - **Dashboard gốc hiển thị**: `"Hao hụt kiểm kho & điều chuyển"` tăng `+250.000 đ` $\Rightarrow$ **Lợi nhuận thuần (8) bị trừ oan `250.000 đ`**.
- **Phương án khắc phục đề xuất**:
  - Gom nhóm các dòng kiểm kê theo từng `(StocktakeId, ProductId)` để tính **chênh lệch ròng (`netVariance`)** trước khi quy đổi tiền hao hụt; chỉ tính hao hụt khi tổng `netVariance < 0` (hoặc tính theo giá trị ròng `Sum(VarianceQty * UnitCost)` nếu các lô có đơn giá vốn khác nhau, chỉ ghi nhận loss khi tổng giá trị ròng `< 0`).

---

### Vấn đề 2 [P1 — Sai bản chất P&L]: Phiếu kiểm kê `OffPosSale` bị đưa vào Hao hụt thay vì Giá vốn hàng bán (COGS)

- **Vị trí code**:
  - `StoreOwnerDashboardRepository.cs` dòng 266–269 (`GetCashbookPnlFlowsAsync` cộng phiếu thu `OFF_POS_SALE` vào doanh thu).
  - `StoreOwnerDashboardRepository.cs` dòng 327–415 (`GetShrinkageLossAsync` không lọc `ReasonType`).
  - `StoreOwnerDashboardService.cs` dòng 81–97 (ghép P&L 8 dòng).
- **Nguyên nhân**: Khi bán hàng ngoài POS (ví dụ mất điện/mạng), chủ cửa hàng lập phiếu thu `OFF_POS_SALE` ở Sổ quỹ để ghi nhận doanh thu và lập phiếu kiểm kê `ReasonType = OffPosSale` để trừ tồn kho. Dashboard gốc đã cộng doanh thu từ `OFF_POS_SALE` vào mục (1), nhưng toàn bộ giá vốn của số hàng trừ kho lại bị `GetShrinkageLossAsync` đẩy xuống mục (6) `"Hao hụt kiểm kho & điều chuyển"` thay vì mục (4) `COGS`.
- **Ví dụ minh họa**: Bán ngoài POS 1 món giá bán `100.000 đ`, giá vốn `80.000 đ`:

| Chỉ tiêu P&L | Đúng bản chất kế toán | Dashboard gốc hiện tại | Sai lệch |
| :--- | ---: | ---: | :--- |
| (1) Doanh thu bán hàng | `100.000 đ` | `100.000 đ` | Khớp |
| (3) Doanh thu thuần | `100.000 đ` | `100.000 đ` | Khớp |
| (4) Giá vốn hàng bán (COGS) | `80.000 đ` | `0 đ` | **Thiếu `80.000 đ`** |
| (5) Lợi nhuận gộp | `20.000 đ` (biên 20%) | `100.000 đ` (biên 100%) | **Phình ảo `+80.000 đ`** |
| (6) Chi phí vận hành — Hao hụt | `0 đ` | `80.000 đ` | **Bị báo oan mất cắp/hư hỏng** |
| (8) Lợi nhuận thuần | `20.000 đ` | `20.000 đ` | Vô tình khớp số cuối |

- **Hệ quả**: Biên lợi nhuận gộp bị sai lệch nghiêm trọng (ảo cao), trong khi chủ cửa hàng lại thấy báo động hao hụt kho lớn dù thực tế là hàng đã bán lấy tiền.
- **Phương án khắc phục đề xuất**:
  - Tách kết quả `GetStocktakeImpactAsync` theo `ReasonType`:
    - `OffPosSale` $\rightarrow$ cộng vào **(4) Giá vốn hàng bán (`cogs`)** (và cập nhật trạng thái `CogsStatus` phù hợp nếu trong kỳ chỉ có bán ngoài POS).
    - Không cộng `OffPosSale` vào `"Hao hụt kiểm kho & điều chuyển"`.

---

### Vấn đề 3 [P2 — Minh bạch chi phí]: `InternalUse` (Xuất dùng nội bộ) đang bị gộp chung vào `"Hao hụt kiểm kho & điều chuyển"`

- **Vị trí code**: `StoreOwnerDashboardRepository.cs` dòng 327–415 và `StoreOwnerDashboardService.cs` dòng 90–94.
- **Nguyên nhân**: Phiếu kiểm kê hiện đã tách riêng lý do `StocktakeReasonType.InternalUse` (*Xuất dùng nội bộ*, ví dụ lấy nước uống, giấy vệ sinh, đồ dùng trong kho ra phục vụ cửa hàng). Tuy nhiên Dashboard vẫn gộp chung khoản này vào dòng `"Hao hụt kiểm kho & điều chuyển"`.
- **Hệ quả**: Về tổng **(6) Chi phí vận hành** và **(8) Lợi nhuận thuần** thì không sai, nhưng chủ cửa hàng không phân biệt được bao nhiêu tiền là chi phí vận hành chủ động (xuất dùng nội bộ) và bao nhiêu tiền là thất thoát/đổ vỡ thực sự.
- **Phương án khắc phục đề xuất**:
  - Tách riêng tổng giá trị xuất dùng nội bộ (`ReasonType == StocktakeReasonType.InternalUse`) thành một dòng độc lập `"Xuất dùng nội bộ"` trong `ExpenseBreakdown` dưới mục (6) Chi phí vận hành.

---

### Vấn đề 4 [P2 — Lệch kỳ theo ngày]: Khác mốc thời gian giữa Phiếu thu `OFF_POS_SALE` và Phiếu kiểm kê `OffPosSale`

- **Vị trí code**:
  - Sổ quỹ (`GetCashbookPnlFlowsAsync`, `StoreOwnerDashboardRepository.cs` dòng 247–248): lọc theo **`e.OccurredAtUtc`** (ngày nghiệp vụ mà chủ cửa hàng có thể chọn lùi lại).
  - Kiểm kê (`GetShrinkageLossAsync`, `StoreOwnerDashboardRepository.cs` dòng 338–339): lọc theo **`(s.CompletedAt ?? s.UpdatedAt ?? s.StartedAt)`** (thời điểm bấm Hoàn thành phiếu kiểm kê).
- **Kịch bản phát sinh lỗi**:
  - Hôm qua mất điện, cửa hàng bán ngoài POS thu `500.000 đ` (giá vốn `400.000 đ`).
  - Hôm nay có điện, chủ cửa hàng nhập phiếu thu `OFF_POS_SALE` và chỉnh ngày ghi nhận `OccurredAtUtc` về **hôm qua**, đồng thời lập và hoàn thành phiếu kiểm kê `OffPosSale` vào **hôm nay** (`CompletedAt = hôm nay`).
  - Khi xem Dashboard lọc theo từng ngày:
    - **Hôm qua**: Doanh thu `+500.000 đ`, Giá vốn/Hao hụt `0 đ` $\Rightarrow$ Lãi ảo `+500.000 đ`.
    - **Hôm nay**: Doanh thu `0 đ`, Giá vốn/Hao hụt `-400.000 đ` $\Rightarrow$ Lỗ ảo `-400.000 đ`.
  - *(Khi xem gom theo `last7days` hoặc `thisMonth` trong cùng tháng thì tổng 2 ngày tự bù trừ, nhưng nếu rơi vào ngày cuối tháng 31 và ngày mùng 1 tháng sau thì lệch luôn báo cáo tháng.)*
- **Phương án khắc phục đề xuất**:
  - **Phương án A (kỹ thuật)**: Cho phép `Stocktake.StartedAt` lưu đúng ngày nghiệp vụ người dùng chọn trên form (`stocktakeTime`) và dùng mốc ngày nghiệp vụ đó (hoặc thêm cột `BusinessDateUtc`) cho phiếu `OffPosSale` khi lọc P&L.
  - **Phương án B (quy trình — đơn giản)**: Hiển thị ghi chú nhắc người dùng hoàn thành phiếu kiểm kê `OffPosSale` trong cùng ngày hạch toán với phiếu thu Sổ quỹ.

---

### Vấn đề 5 [P2 — Lệch kỳ theo trạng thái]: Phiếu `CustomerReturn` (`DRAFT`) chậm duyệt gây lệch kỳ giữa Hoàn doanh thu và Ghi nhận tổn thất hàng hỏng

- **Vị trí code**:
  - `OrderService.cs` dòng 2383–2425 (`CreateDamagedReturnStocktakeAsync`): khi khách trả hàng lỗi/hỏng, hệ thống **ngay lập tức** ghi nhận giảm doanh thu (`ReturnedAmount`) và giảm giá vốn (`ReturnedCogs`) trên đơn hàng vào ngày trả, đồng thời tự động sinh phiếu kiểm kê `ReasonType = CustomerReturn` ở trạng thái **`Draft`** (`CompletedAt = null`).
  - `StoreOwnerDashboardRepository.cs` dòng 330 & 338–339: Dashboard chỉ lấy phiếu kiểm kê có `Status == StocktakeStatus.Completed` theo mốc `CompletedAt`.
- **Kịch bản phát sinh lỗi**:
  - Ngày 31/10, khách trả lại 1 sản phẩm bị hỏng (giá bán `100.000 đ`, giá vốn `80.000 đ`):
    - Tại ngày 31/10: Doanh thu giảm `-100.000 đ`, COGS giảm `-80.000 đ` (coi như thu hồi giá vốn). Nhưng vì phiếu `CustomerReturn` còn đang ở `DRAFT`, tổn thất hàng hỏng `-80.000 đ` **chưa được ghi nhận trong tháng 10**.
    - Kết quả P&L tháng 10: Lợi nhuận thuần chỉ giảm `-20.000 đ` (thiếu mất khoản lỗ hàng hỏng `-80.000 đ`).
  - Ngày 02/11, chủ cửa hàng mới bấm duyệt phiếu `CustomerReturn` (`CompletedAt = 02/11`):
    - Tháng 11 bị gánh khoản lỗ `-80.000 đ` của đơn hàng phát sinh từ tháng 10.
- **Phương án khắc phục đề xuất**:
  - Quy trình nghiệp vụ: Khuyến nghị chủ cửa hàng duyệt các phiếu `CustomerReturn` đang `DRAFT` trước khi chốt báo cáo cuối kỳ.
  - Hỗ trợ trên Dashboard (tùy chọn): Hiển thị thêm một cảnh báo nhỏ (warning badge/note) nếu còn phiếu `CustomerReturn` ở trạng thái `DRAFT` chưa xác nhận trong kỳ, kèm tổng giá trị ước tính đang treo.

---

## 4. Tóm Tắt Thứ Tự Ưu Tiên Xử Lý Khi Nâng Cấp Dashboard

| Thứ tự | Hạng mục | Mức độ ảnh hưởng | Gợi ý hành động |
| :---: | :--- | :--- | :--- |
| **1** | **Vấn đề 1**: Tách/gộp lô bị tính oan hao hụt | **P0 — Sai số trực tiếp Lợi nhuận thuần** | Sửa ngay trong `GetShrinkageLossAsync`: gộp net variance theo `(StocktakeId, ProductId)` trước khi tính loss |
| **2** | **Vấn đề 2**: `OffPosSale` đẩy nhầm vào Hao hụt thay vì COGS | **P1 — Sai Lợi nhuận gộp & Hao hụt** | Tách kết quả truy vấn Stocktake theo `ReasonType`, đưa `OffPosSale` lên mục (4) `COGS` |
| **3** | **Vấn đề 3**: `InternalUse` gộp chung vào Hao hụt | **P2 — Minh bạch báo cáo chi phí** | Tách dòng `"Xuất dùng nội bộ"` riêng trong `ExpenseBreakdown` mục (6) |
| **4** | **Vấn đề 4 & 5**: Lệch mốc ngày `OffPosSale` & phiếu `CustomerReturn` chậm duyệt | **P2 — Lệch kỳ theo ngày/tháng** | Chốt quy chuẩn mốc thời gian nghiệp vụ (`StartedAt` vs `CompletedAt`) hoặc bổ sung cảnh báo phiếu `DRAFT` chưa duyệt trên UI |

---

## 5. Danh Sách File Tham Chiếu

- `MT_GRMS_BACKEND/src/MT_GRMS.Domain/Enums/InventoryEnums.cs` (dòng 69–143)
- `MT_GRMS_BACKEND/src/MT_GRMS.Domain/Entities/Inventory/Stocktake.cs` (dòng 28–49)
- `MT_GRMS_BACKEND/src/MT_GRMS.Application/Sales/PosOrders/OrderService.cs` (dòng 2383–2425)
- `MT_GRMS_BACKEND/src/MT_GRMS.Application/Finance/Reports/StoreOwnerDashboardService.cs` (dòng 45–135)
- `MT_GRMS_BACKEND/src/MT_GRMS.Infrastructure/Repositories/Finance/StoreOwnerDashboardRepository.cs` (dòng 231–435)
