using System;
using System.Collections.Generic;

namespace MT_GRMS.Application.SupplierReturns.Dtos;

public record SupplierReturnFilterQuery
{
    public string? Keyword { get; init; }
    public List<string>? ReturnCodes { get; init; }
    public List<string>? GrnCodes { get; init; }
    public List<string>? SupplierCodes { get; init; }
    public List<string>? SupplierNames { get; init; }
    public List<string>? BranchNames { get; init; }
    public Guid? BranchId { get; init; }
    public Guid? SupplierId { get; init; }
    public string? Status { get; init; } // ALL, DRAFT, PENDING_SUPPLIER, APPROVED, PARTIALLY_HANDED_OVER, REJECTED, COMPLETED, CANCELLED
    public int PageIndex { get; init; } = 1;
    public int PageSize { get; init; } = 20;
}

public record SupplierReturnKpiSummaryDto(
    int TotalReturns,
    int PendingCount,
    int ApprovedCount,
    int CompletedCount,
    decimal TotalValue
);

public record SupplierReturnListItemDto(
    Guid Id,
    string Code,
    Guid? GoodsReceiptId,
    string GoodsReceiptCode,
    Guid SupplierId,
    string SupplierCode,
    string SupplierName,
    Guid BranchId,
    string BranchCode,
    string BranchName,
    string Status,
    string Reason,
    int ItemCount,
    decimal TotalRequestedQty,
    decimal TotalApprovedQty,
    decimal TotalHandedOverQty,
    decimal TotalEstimatedAmount,
    DateTime CreatedAt,
    DateTime? HandedOverAt,
    Guid? StocktakeId = null,
    string? StocktakeCode = null,
    string? ResolutionType = "REDUCE_PAYABLE",
    string? SettlementStatus = "UNSETTLED"
);

public record SupplierReturnLineDto(
    Guid Id,
    Guid ProductId,
    string Sku,
    string ProductName,
    string Unit,
    Guid? GoodsReceiptLineId,
    string? BatchCode,
    DateTime? ExpiryDate,
    decimal ReceivedQty,
    decimal ReturnedQty,
    decimal PendingReturnQty,
    decimal AvailableReturnQty,
    decimal RequestedQty,
    decimal ApprovedQty,
    decimal RejectedQty,
    decimal HandedOverQty,
    decimal UnitCost,
    decimal LineTotal,
    string? RejectionReason,
    string? Notes,
    Guid? StocktakeLineId = null,
    decimal SupplierAcceptedQty = 0m,
    decimal StockOnHandQty = 0m,
    Guid? CategoryId = null,
    string? CategoryName = null,
    decimal? StoreCostSharePercentSnapshot = null,
    decimal? SupplierCostSharePercentSnapshot = null,
    decimal LineReplacementValue = 0m,
    decimal StorePayableAmount = 0m,
    decimal SupplierBearAmount = 0m,
    decimal ReplacementUnitPrice = 0m
);

public record SupplierReturnDetailDto(
    Guid Id,
    string Code,
    Guid? GoodsReceiptId,
    string GoodsReceiptCode,
    Guid SupplierId,
    string SupplierCode,
    string SupplierName,
    Guid BranchId,
    string BranchCode,
    string BranchName,
    string Status,
    string Reason,
    string? ReasonNotes,
    string? SupplierResponseNote,
    string? CancellationReason,
    string? AttachmentUrl,
    decimal TotalRequestedQty,
    decimal TotalApprovedQty,
    decimal TotalHandedOverQty,
    decimal TotalEstimatedAmount,
    DateTime CreatedAt,
    DateTime? SubmittedAt,
    DateTime? RespondedAt,
    DateTime? HandedOverAt,
    string? HandedOverBy,
    IReadOnlyList<SupplierReturnLineDto> Lines,
    Guid? StocktakeId = null,
    string? StocktakeCode = null,
    string? ResolutionType = "REDUCE_PAYABLE",
    string? SettlementStatus = "UNSETTLED",
    string? ReplacementStatus = "NOT_REQUIRED",
    decimal? StoreCostSharePercentSnapshot = null,
    decimal? SupplierCostSharePercentSnapshot = null,
    decimal ReplacementValue = 0m,
    decimal StorePayableAmount = 0m,
    decimal StorePaidAmount = 0m,
    decimal SupplierBearAmount = 0m
);

public record EligibleGrnLookupDto(
    Guid Id,
    string Code,
    Guid SupplierId,
    string SupplierName,
    Guid BranchId,
    string BranchName,
    DateTime ReceivedDate,
    int LineCount
);

public record GrnReturnableLineDto(
    Guid GoodsReceiptLineId,
    Guid ProductId,
    string Sku,
    string ProductName,
    string Unit,
    string? BatchCode,
    DateTime? ExpiryDate,
    decimal ReceivedQty,
    decimal ReturnedQty,
    decimal PendingReturnQty,
    decimal AvailableReturnQty,
    decimal UnitCost,
    decimal StockOnHandQty = 0m,
    decimal StockReservedQty = 0m,
    Guid? BranchStockId = null
);

public record CreateSupplierReturnLineDto(
    Guid ProductId,
    Guid? GoodsReceiptLineId,
    string? BatchCode,
    DateTime? ExpiryDate,
    decimal RequestedQty,
    decimal UnitCost,
    string? Notes,
    Guid? StocktakeLineId = null
);

public record CreateSupplierReturnCommand(
    Guid GoodsReceiptId,
    string Reason,
    string? ReasonNotes,
    string? AttachmentUrl,
    List<CreateSupplierReturnLineDto> Lines,
    bool AutoSubmit = false,
    Guid? StocktakeId = null,
    string? ResolutionType = "REDUCE_PAYABLE",
    /// <summary>Mã lý do theo chính sách: QUALITY_DEFECT, EXPIRED, NEAR_EXPIRY, WRONG_ITEM, RECALL, OTHER.</summary>
    string? ReturnReasonType = null
);

public record SupplierResponseLineDto(
    Guid LineId,
    decimal ApprovedQty,
    decimal RejectedQty,
    string? RejectionReason
);

public record RecordSupplierResponseCommand(
    string ResultType, // APPROVED_FULL, APPROVED_PARTIAL, REJECTED
    string? SupplierResponseNote,
    List<SupplierResponseLineDto>? LineResponses
);

public record HandoverLineDto(
    Guid LineId,
    decimal HandedOverQty
);

public record CompleteHandoverCommand(
    string? HandedOverBy,
    string? Notes,
    List<HandoverLineDto>? Lines
);

public record CancelSupplierReturnCommand(
    string Reason
);

public record RecordCostSharePaymentCommand(
    decimal Amount,
    string? Note = null
);

public record ExchangePurchaseOrderSummaryDto(
    Guid Id,
    string Code,
    string Status,
    decimal TotalQty,
    decimal TotalAmount,
    DateTime? DeliveryDate,
    DateTime CreatedAt
);
