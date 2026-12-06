using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.GoodsReceipts.Dtos;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.GoodsReceipts;
using MT_GRMS.Domain.Entities.Supplier;

namespace MT_GRMS.Application.GoodsReceipts;

/// <summary>Hợp đồng truy vấn dữ liệu DB cho module Nhập hàng (GoodsReceipt).</summary>
public interface IGoodsReceiptRepository
{
    /// <summary>Lấy chi tiết phiếu nhập kèm chi nhánh, NCC và các dòng hàng chưa xóa mềm.</summary>
    Task<GoodsReceipt?> GetByIdWithDetailsAsync(Guid id, CancellationToken ct = default);

    /// <summary>Lấy danh sách phiếu nhập có phân trang và lọc theo chi nhánh/NCC/trạng thái/ngày/từ khóa.</summary>
    Task<(IReadOnlyList<GoodsReceipt> Items, int TotalCount)> GetPagedAsync(
        GoodsReceiptQueryFilter filter,
        Guid? effectiveBranchId,
        CancellationToken ct = default);

    /// <summary>Đếm số phiếu theo tiền tố mã (VD: GRN-20261205-) để sinh mã phiếu tăng dần không trùng.</summary>
    Task<int> CountByCodePrefixAsync(string prefix, CancellationToken ct = default);

    /// <summary>Thêm mới bản ghi phiếu nhập (header + lines).</summary>
    Task AddAsync(GoodsReceipt receipt, CancellationToken ct = default);

    /// <summary>Thay thế toàn bộ danh sách dòng hàng khi cập nhật phiếu ở trạng thái DRAFT.</summary>
    Task ReplaceLinesAsync(GoodsReceipt receipt, IReadOnlyList<GoodsReceiptDetail> newLines, CancellationToken ct = default);

    /// <summary>Nạp danh sách sản phẩm (tracked) kèm các đơn vị quy đổi (ProductUnits) để validate ĐVT và cập nhật CostPrice.</summary>
    Task<Dictionary<Guid, Product>> GetProductsWithUnitsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct = default);

    /// <summary>Tính tổng tồn kho hiện tại (Q_old) theo từng sản phẩm tại chi nhánh trước khi nhập hoặc hủy.</summary>
    Task<Dictionary<Guid, decimal>> GetStockQuantityByProductAsync(Guid branchId, IReadOnlyCollection<Guid> productIds, CancellationToken ct = default);

    /// <summary>Lấy các lớp tồn kho BranchStock theo danh sách ID (dùng khi hủy phiếu COMPLETED).</summary>
    Task<List<BranchStock>> GetBranchStocksByIdsAsync(IReadOnlyCollection<Guid> stockIds, CancellationToken ct = default);

    /// <summary>Lấy các lớp tồn kho BranchStock hiện có (tracked) theo chi nhánh và danh sách sản phẩm để cộng dồn theo HSD / UID.</summary>
    Task<List<BranchStock>> GetBranchStocksByBranchAndProductsAsync(Guid branchId, IReadOnlyCollection<Guid> productIds, CancellationToken ct = default)
        => Task.FromResult(new List<BranchStock>());

    /// <summary>Thêm mới các lớp tồn kho theo lô (BranchStocks) khi hoàn thành phiếu nhập.</summary>
    Task AddBranchStocksAsync(IEnumerable<BranchStock> stocks, CancellationToken ct = default);

    /// <summary>Tính dư nợ hiện tại của NCC tại chi nhánh trước khi ghi bút toán công nợ mới.</summary>
    Task<decimal> GetSupplierCurrentDebtAsync(Guid supplierId, Guid branchId, CancellationToken ct = default);

    /// <summary>Ghi các bút toán công nợ (PurchaseInvoice / PaymentVoucher / Reversal) vào SupplierDebtHistories.</summary>
    Task AddDebtHistoriesAsync(IEnumerable<SupplierDebtHistory> entries, CancellationToken ct = default);

    /// <summary>Kiểm tra các lớp tồn kho BranchStock đã từng phát sinh giao dịch (bán POS, chuyển kho, kiểm kê) hay chưa để chặn hủy phiếu nhập gốc.</summary>
    Task<bool> HasAnyStockUsageHistoryAsync(IReadOnlyCollection<Guid> branchStockIds, CancellationToken ct = default)
        => Task.FromResult(false);

    /// <summary>
    /// Kiểm tra đã phát sinh hóa đơn bán hàng (POS) hoặc phiếu sản xuất/đóng khay cho các sản phẩm trong phiếu nhập
    /// sau thời điểm phiếu nhập hoàn tất hay chưa (Case C11 / C04: tránh làm sai lịch sử giá vốn bình quân).
    /// </summary>
    Task<bool> HasSalesOrProductionAfterReceiptAsync(
        Guid branchId,
        IReadOnlyCollection<Guid> productIds,
        DateTime receiptCreatedAtUtc,
        CancellationToken ct = default)
        => Task.FromResult(false);

    /// <summary>
    /// Lấy tập các BranchStockId vẫn còn được tham chiếu bởi phiếu nhập COMPLETED khác (Case C03),
    /// nhằm không xóa mềm nhầm lớp tồn dùng chung khi hủy một phiếu nhập.
    /// </summary>
    Task<HashSet<Guid>> GetStockIdsReferencedByOtherCompletedReceiptsAsync(
        Guid excludeReceiptId,
        IReadOnlyCollection<Guid> branchStockIds,
        CancellationToken ct = default)
        => Task.FromResult(new HashSet<Guid>());
}
