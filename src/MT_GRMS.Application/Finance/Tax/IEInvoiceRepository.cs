using MT_GRMS.Application.Common;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;

namespace MT_GRMS.Application.Tax;

public interface IEInvoiceRepository
{
    Task<(IReadOnlyList<EInvoice> Items, int TotalItems)> GetPagedAsync(
        EInvoiceQuery query,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EInvoice>> GetListForExportAsync(
        ExportEInvoicesRequest request,
        CancellationToken cancellationToken = default);

    Task<EInvoice?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<EInvoice?> GetByIdForUpdateAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EInvoice>> GetByIdsForUpdateAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<Guid, EInvoice>> GetByIdsAsNoTrackingMapAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);
    Task<bool> ExistsForOrderAsync(Guid orderId, CancellationToken cancellationToken = default);
    Task<bool> HasActiveEInvoiceForOrderAsync(Guid orderId, CancellationToken cancellationToken = default);
    Task<bool> HasSubmittedEInvoiceForOrderAsync(Guid orderId, CancellationToken cancellationToken = default);
    Task<(decimal SumIncrease, decimal SumDecrease)> GetAdjustmentTotalsAsync(string tenantId, Guid originalInvoiceId, CancellationToken cancellationToken = default);
    Task<bool> ExistsInvoiceNumberAsync(string tenantId, string invoiceSymbol, string invoiceNumber, Guid excludeInvoiceId, CancellationToken cancellationToken = default);
    Task<int> GetNextAdjustmentSequenceAsync(string tenantId, Guid originalInvoiceId, CancellationToken cancellationToken = default);
    Task<Order?> GetOrderWithDetailsAsync(Guid orderId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<OrderDetail>> GetOrderDetailsByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<OrderDetail>>> GetOrderDetailsByOrderIdsMapAsync(IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken = default);
    Task<Branch?> GetBranchAsync(Guid branchId, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<Guid, Branch>> GetBranchesMapAsync(IReadOnlyCollection<Guid> branchIds, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<Guid, string>> GetOrderCodesMapAsync(IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken = default);
    Task AddAsync(EInvoice invoice, CancellationToken cancellationToken = default);
}
