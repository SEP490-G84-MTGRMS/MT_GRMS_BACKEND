using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Common;

namespace MT_GRMS.Application.Productions;

public interface IProductionService
{
    Task<PagedResult<ProductionOrderDto>> GetPagedAsync(ProductionOrderFilter filter, CancellationToken cancellationToken = default);
    Task<ProductionOrderDto> CreateAsync(CreateProductionOrderRequest request, CancellationToken cancellationToken = default);
}
