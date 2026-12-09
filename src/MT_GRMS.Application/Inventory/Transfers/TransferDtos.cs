using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.Transfers;

/// <summary>Single line input referencing a specific source branch stock lot.</summary>
public sealed record TransferLineRequest(
    Guid SourceBranchStockId,
    decimal Quantity,
    string? Unit = null,
    string? Note = null);

/// <summary>Request to create a Store-Owner-initiated inter-branch transfer (starts in Pending).</summary>
public sealed record CreateTransferRequest(
    Guid FromBranchId,
    Guid ToBranchId,
    string? Note,
    IReadOnlyList<TransferLineRequest> Items);

/// <summary>Request to dispatch a Pending transfer from the source branch.</summary>
public sealed record DispatchTransferRequest(int? ExpectedRowVersion = null);

/// <summary>Single counted line submitted by the destination branch upon receiving.</summary>
public sealed record ReceiveTransferLineRequest(
    Guid DetailId,
    decimal ReceivedQuantity,
    string? Note = null);

/// <summary>Request to confirm receipt at destination branch and reconcile any discrepancies.</summary>
public sealed record ReceiveTransferRequest(
    string? Note,
    IReadOnlyList<ReceiveTransferLineRequest> Items,
    int? ExpectedRowVersion = null);

/// <summary>Request to cancel a Pending transfer before dispatch.</summary>
public sealed record CancelTransferRequest(string Reason, int? ExpectedRowVersion = null);

/// <summary>Request to confirm an InTransit shipment physically returned to the source branch.</summary>
public sealed record ReturnTransferRequest(string Reason, int? ExpectedRowVersion = null);

/// <summary>Projected transfer line DTO derived from SourceBranchStock and DestinationBranchStock.</summary>
public sealed record TransferLineDto(
    Guid Id,
    Guid SourceBranchStockId,
    Guid? DestinationBranchStockId,
    Guid ProductId,
    string ProductCode,
    string ProductName,
    string Unit,
    string BatchCode,
    DateTime? ExpiryDate,
    decimal SentQuantity,
    decimal ReceivedQuantity,
    decimal UnitCost,
    decimal LineAmount,
    string? Note);

/// <summary>Projected transfer header DTO with timeline stamps, actor names, and concurrency RowVersion.</summary>
public sealed record TransferDto(
    Guid Id,
    string TransferCode,
    Guid FromBranchId,
    string FromBranchName,
    Guid ToBranchId,
    string ToBranchName,
    string Status,
    bool HasDiscrepancy,
    int RowVersion,
    Guid? CreatedBy,
    string CreatedByName,
    DateTime CreatedAt,
    Guid? DispatchedBy,
    string? DispatchedByName,
    DateTime? DispatchedAt,
    Guid? ReceivedBy,
    string? ReceivedByName,
    DateTime? CompletedAt,
    decimal TotalAmount,
    string? Note,
    IReadOnlyList<TransferLineDto> Items);

/// <summary>Filter parameters for paginated transfer queries.</summary>
public sealed record TransferFilterParams(
    string? Search = null,
    Guid? FromBranchId = null,
    Guid? ToBranchId = null,
    TransferStatus? Status = null,
    DateTime? FromDate = null,
    DateTime? ToDate = null,
    int Page = 1,
    int PageSize = 20,
    List<TransferStatus>? Statuses = null,
    string? DateField = null,
    string? ReceiveStatus = null);

/// <summary>Sellable, non-expired stock batch available for transfer at a source branch.</summary>
public sealed record TransferStockBatchDto(
    Guid BranchStockId,
    Guid ProductId,
    string BatchCode,
    DateTime? ExpiryDate,
    decimal AvailableQuantity,
    bool SellRawByWeight);
