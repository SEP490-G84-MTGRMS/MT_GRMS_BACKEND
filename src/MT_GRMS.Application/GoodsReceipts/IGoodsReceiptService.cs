using MT_GRMS.Domain.Entities.GoodsReceipts;
using System;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.GoodsReceipts.Dtos;

namespace MT_GRMS.Application.GoodsReceipts;

/// <summary>Hợp đồng nghiệp vụ quản lý phiếu nhập hàng (GoodsReceipt) cho tầng API gọi.</summary>
public interface IGoodsReceiptService
{
    /// <summary>Lấy danh sách phiếu nhập có phân trang và lọc theo quyền chi nhánh.</summary>
    Task<PagedResult<GoodsReceiptDto>> GetPagedAsync(GoodsReceiptQueryFilter filter, CancellationToken ct = default);

    /// <summary>Lấy chi tiết 1 phiếu nhập theo ID (trả null nếu không tìm thấy).</summary>
    Task<GoodsReceiptDto?> GetByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>Tạo mới phiếu nhập (IsDraft = true lưu nháp DRAFT; IsDraft = false hoàn tất ngay COMPLETED trong 1 transaction).</summary>
    Task<GoodsReceiptDto> CreateAsync(CreateGoodsReceiptRequest request, CancellationToken ct = default);

    /// <summary>Cập nhật phiếu nhập đang ở trạng thái DRAFT (tính lại tiền và giá vốn dự kiến).</summary>
    Task<GoodsReceiptDto> UpdateDraftAsync(Guid id, UpdateDraftGoodsReceiptRequest request, CancellationToken ct = default);

    /// <summary>Hoàn thành phiếu nhập từ DRAFT sang COMPLETED (cập nhật tồn kho, giá vốn bình quân, công nợ và sổ quỹ trong 1 transaction).</summary>
    Task<GoodsReceiptDto> CompleteAsync(Guid id, CompleteGoodsReceiptRequest? request = null, CancellationToken ct = default);

    /// <summary>Hủy phiếu nhập (DRAFT hoặc COMPLETED — nếu COMPLETED thì đảo tồn, hoàn giá vốn, đảo công nợ và hoàn quỹ).</summary>
    Task<GoodsReceiptDto> CancelAsync(Guid id, CancelGoodsReceiptRequest request, CancellationToken ct = default);

    /// <summary>Xóa mềm phiếu nhập ở trạng thái DRAFT.</summary>
    Task DeleteDraftAsync(Guid id, CancellationToken ct = default);
}
