using MT_GRMS.Application.Common;

namespace MT_GRMS.Application.Transfers;

/// <summary>Application service for Store-Owner-initiated inter-branch stock transfers.</summary>
public interface ITransferService
{
    /// <summary>Lists transfers scoped by tenant and caller branch permissions.</summary>
    Task<PagedResult<TransferDto>> GetTransfersAsync(TransferFilterParams filter, CancellationToken ct);

    /// <summary>Gets a single transfer with derived product/batch line projections.</summary>
    Task<TransferDto> GetTransferAsync(Guid id, CancellationToken ct);

    /// <summary>Lists non-expired sellable stock batches available at a source branch.</summary>
    Task<IReadOnlyList<TransferStockBatchDto>> GetStockBatchesAsync(Guid branchId, CancellationToken ct);

    /// <summary>Creates a new transfer in Pending status (Store Owner only).</summary>
    Task<TransferDto> CreateTransferAsync(CreateTransferRequest request, CancellationToken ct);

    /// <summary>Dispatches a Pending transfer, locking source lots FOR UPDATE, deducting stock, and snapshotting UnitCost.</summary>
    Task<TransferDto> DispatchTransferAsync(Guid id, DispatchTransferRequest? request, CancellationToken ct);

    /// <summary>Receives an InTransit transfer at destination, auto-cloning missing destination products and recalculating WAC.</summary>
    Task<TransferDto> ReceiveTransferAsync(Guid id, ReceiveTransferRequest request, CancellationToken ct);

    /// <summary>Cancels a Pending transfer before dispatch without touching stock.</summary>
    Task<TransferDto> CancelTransferAsync(Guid id, CancelTransferRequest request, CancellationToken ct);

    /// <summary>Returns an InTransit transfer back to source branch and restores deducted stock.</summary>
    Task<TransferDto> ReturnTransferAsync(Guid id, ReturnTransferRequest request, CancellationToken ct);
}
