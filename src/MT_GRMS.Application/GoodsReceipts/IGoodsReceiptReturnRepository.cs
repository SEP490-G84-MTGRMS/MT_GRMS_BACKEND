using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.GoodsReceipts.Dtos;
using MT_GRMS.Domain.Entities.GoodsReceipts;

namespace MT_GRMS.Application.GoodsReceipts;

/// <summary>Hợp đồng truy vấn dữ liệu DB cho module Trả hàng nhập (GoodsReceiptReturn).</summary>
public interface IGoodsReceiptReturnRepository
{
    /// <summary>Lấy chi tiết phiếu trả hàng nhập kèm phiếu nhập gốc, chi nhánh, NCC và các dòng hàng chưa xóa mềm.</summary>
    Task<GoodsReceiptReturn?> GetByIdWithDetailsAsync(Guid id, CancellationToken ct = default);

    /// <summary>Lấy danh sách phiếu trả hàng nhập có phân trang và lọc theo phiếu nhập gốc / chi nhánh / NCC / ngày / từ khóa.</summary>
    Task<(IReadOnlyList<GoodsReceiptReturn> Items, int TotalCount)> GetPagedAsync(
        GoodsReceiptReturnQueryFilter filter,
        Guid? effectiveBranchId,
        CancellationToken ct = default);

    /// <summary>Tính tổng số lượng đã trả theo đơn vị cơ sở (SUM ReturnQty * ConversionRate) từ các phiếu trả COMPLETED theo từng dòng nhập gốc.</summary>
    Task<Dictionary<Guid, decimal>> GetReturnedBaseQtyByDetailIdsAsync(
        IReadOnlyCollection<Guid> detailIds,
        CancellationToken ct = default);

    /// <summary>Kiểm tra phiếu nhập gốc đã phát sinh ít nhất 1 phiếu trả hàng COMPLETED hay chưa (chặn hủy phiếu gốc).</summary>
    Task<bool> HasCompletedReturnsForReceiptAsync(Guid goodsReceiptId, CancellationToken ct = default);

    /// <summary>Đếm số phiếu trả hàng theo tiền tố mã (VD: GRR-20261206-) bằng IgnoreQueryFilters để sinh mã tăng dần không trùng.</summary>
    Task<int> CountByCodePrefixAsync(string prefix, CancellationToken ct = default);

    /// <summary>Thêm mới bản ghi phiếu trả hàng nhập (header + lines).</summary>
    Task AddAsync(GoodsReceiptReturn entity, CancellationToken ct = default);
}
