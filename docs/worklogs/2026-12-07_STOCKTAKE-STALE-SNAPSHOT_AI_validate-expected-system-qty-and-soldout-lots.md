# Worklog — Chặn ghi đè sai tồn kho khi POS bán hàng trong lúc kiểm kê (`STOCKTAKE_STALE_SNAPSHOT`)

- **Ngày**: 2026-12-07
- **Mã task**: `STOCKTAKE-STALE-SNAPSHOT`
- **Người thực hiện**: AI Assistant
- **Phạm vi**: `MT_GRMS_BACKEND` (Application / Infrastructure / Api / UnitTests)

## 1. Lý do thay đổi
- Trước đây, khi người dùng mở màn hình **Lập phiếu kiểm kê** (`/store-owner/stocktakes/create`, chưa lưu nháp), nhìn thấy tồn hệ thống (ví dụ `6`), nhập tồn thực tế (`4`), nhưng trong lúc đó quầy POS bán `5` cái (tồn DB giảm còn `1`), bấm **HOÀN TẤT KIỂM KÊ** ngay (`CreateAsync` với `CompleteImmediately = true`) sẽ không phát hiện xung đột vì client không gửi `ExpectedSystemQty`. Backend đọc tồn hiện tại (`1`), hiểu nhầm thừa `+3` và ghi đè kho lên lại `4`.
- Ngoài ra, `StocktakeRepository.GetBranchStocksForScopeAsync` luôn lọc `QuantityOnHand > 0` kể cả khi client truyền danh sách `branchStockIds` cụ thể — dẫn tới nếu POS vừa bán hết lô (`6 -> 0`), lô đó bị âm thầm bỏ qua thay vì báo `STOCKTAKE_STALE_SNAPSHOT`.
- Trong `ApplyStockBalanceAsync`, nếu lô 1 khớp và lô 2 bị lệch, lô 1 bị sửa `QuantityOnHand` trong bộ nhớ trước khi lô 2 ném exception.

## 2. Chi tiết thay đổi
- `src/MT_GRMS.Application/Inventory/Stocktakes/Dtos/StocktakeDtos.cs`:
  - Thêm trường tùy chọn `decimal? ExpectedSystemQty = null` vào `StocktakeLineInputDto` (tương thích ngược với các caller cũ).
- `src/MT_GRMS.Infrastructure/Repositories/Inventory/StocktakeRepository.cs`:
  - Trong `GetBranchStocksForScopeAsync`: khi `branchStockIds` được chỉ định tường minh, giữ cả các lô đã giảm về `0` để `StocktakeService` phát hiện và báo lỗi `STOCKTAKE_STALE_SNAPSHOT`.
- `src/MT_GRMS.Application/Inventory/Stocktakes/StocktakeService.cs`:
  - `CreateAsync`: đối chiếu `ExpectedSystemQty` (nếu có) với `stock.QuantityOnHand` (kể cả lô không còn trong `stocks`); gom toàn bộ lô bị lệch và ném `BusinessException("STOCKTAKE_STALE_SNAPSHOT", ...)` kèm tồn `snapshot → hiện tại`.
  - `UpdateAsync`: hỗ trợ đồng bộ lại `line.SystemQty` cho phiếu `DRAFT` khi người kiểm đã làm mới tồn trên UI và `ExpectedSystemQty` khớp `BranchStock.QuantityOnHand` hiện tại; nếu DB đã đổi tiếp thì ném `STOCKTAKE_STALE_SNAPSHOT`. Kiểm tra cả dòng mới thêm vào phiếu nháp.
  - `ApplyStockBalanceAsync` (rút gọn thành `BalanceStockAsync`): kiểm tra toàn bộ dòng trước khi cập nhật `QuantityOnHand` (all-or-nothing, không sửa dở dang), giữ nguyên cơ chế auto-increment `BranchStock.RowVersion` của `AppDbContext.SaveChangesAsync`.
  - Tái cấu trúc `StocktakeService.cs` sang dạng `if / else` tuần tự từng bước, tách helper `SyncDraftLinesAsync`, `FindInputForStock`, `ThrowIfStale` để code dễ đọc hơn (giữ nguyên 100% hành vi và hợp đồng API).
  - Bỏ hẳn luồng chọn `Scope` trên cả Backend và Frontend (chỉ chạy 1 luồng thống nhất theo danh sách `BranchStockIds` trong đúng 1 chi nhánh, cột DB `Stocktakes.Scope` mặc định `"LOT"`), và ẩn chuỗi UID 32 ký tự hex trong thông báo lỗi `FormatStaleLot` cho sản phẩm không theo lô.
- `src/MT_GRMS.Api/Middlewares/ExceptionHandlingMiddleware.cs`:
  - Map mã lỗi `STOCKTAKE_STALE_SNAPSHOT` sang HTTP `409 Conflict`.
- `tests/MT_GRMS.UnitTests/StocktakeLotAdjustmentTests.cs`:
  - Thêm 4 unit test:
    1. `CreateAsync_CompleteImmediately_WhenPosSoldDuringCount_ShouldThrowStaleSnapshot` (tồn `6`, đếm `4`, POS bán `5` → còn `1`).
    2. `CreateAsync_WhenPosSoldOutToZero_ShouldThrowStaleSnapshot` (POS bán hết `6 -> 0`).
    3. `UpdateAsync_AfterUserRefreshesSystemQty_MatchingCurrentDb_ShouldSyncAndComplete` (làm mới snapshot `100 -> 95` và hoàn tất).
    4. `Complete_WhenSecondLotStale_ShouldNotMutateFirstLot` (kiểm tra all-or-nothing).

## 3. Kết quả kiểm chứng
- `dotnet test tests/MT_GRMS.UnitTests/MT_GRMS.UnitTests.csproj -c Release --filter "FullyQualifiedName~Stocktake" --verbosity minimal`:
  - **Passed: 34, Failed: 0, Skipped: 0** (0 warnings / 0 errors trên toàn bộ project `src/`).

## 4. Ghi chú cho Lead / Vận hành
- Không thay đổi schema DB (không cần chạy migration).
- Cần **khởi động lại process `MT_GRMS.Api`** local nếu đang chạy bản build cũ để áp dụng thay đổi.
