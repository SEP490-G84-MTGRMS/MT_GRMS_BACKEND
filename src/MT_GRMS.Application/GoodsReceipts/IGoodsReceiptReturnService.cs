using System;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.GoodsReceipts.Dtos;

namespace MT_GRMS.Application.GoodsReceipts;

/// <summary>Hợp đồng nghiệp vụ quản lý phiếu trả hàng nhập (GoodsReceiptReturn) cho tầng API gọi.</summary>
public interface IGoodsReceiptReturnService
{
    /// <summary>Lấy danh sách phiếu trả hàng nhập có phân trang và lọc theo quyền chi nhánh.</summary>
    Task<PagedResult<GoodsReceiptReturnDto>> GetPagedAsync(GoodsReceiptReturnQueryFilter filter, CancellationToken ct = default);

    /// <summary>Lấy chi tiết 1 phiếu trả hàng nhập theo ID (trả null nếu không tìm thấy).</summary>
    Task<GoodsReceiptReturnDto?> GetByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>Tạo và hoàn tất phiếu trả hàng nhập (kiểm tra 2 lớp trần SL, đảo giá vốn bình quân, trừ tồn BranchStocks, cập nhật công nợ &amp; sổ quỹ trong 1 transaction).</summary>
    Task<GoodsReceiptReturnDto> CreateAsync(CreateGoodsReceiptReturnRequest request, CancellationToken ct = default);
}
