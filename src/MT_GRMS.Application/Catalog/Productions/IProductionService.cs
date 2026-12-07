using System;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Common;

namespace MT_GRMS.Application.Productions;

/// <summary>Dịch vụ quản lý phiếu sản xuất (danh sách, tạo mới, cập nhật ngày tạo/ghi chú, xóa mềm).</summary>
public interface IProductionService
{
    Task<PagedResult<ProductionOrderDto>> GetPagedAsync(ProductionOrderFilter filter, CancellationToken cancellationToken = default);
    Task<ProductionOrderDto> CreateAsync(CreateProductionOrderRequest request, CancellationToken cancellationToken = default);
    Task<ProductionOrderDto> UpdateAsync(Guid id, UpdateProductionOrderRequest request, CancellationToken cancellationToken = default);
    Task SoftDeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
