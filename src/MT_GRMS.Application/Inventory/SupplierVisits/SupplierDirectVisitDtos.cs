using System;
using System.Collections.Generic;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.Inventory.SupplierVisits;

public record SupplierVisitSupplierOptionDto(
    Guid Id,
    string Code,
    string Name,
    string? Phone,
    decimal CurrentDebt,
    int PaymentTermDays
);

public record SupplierVisitBranchOptionDto(
    Guid Id,
    string Code,
    string Name
);

public record SupplierVisitEligibilityDto(
    bool IsSingleBranchTenant,
    int ActiveBranchCount,
    Guid? SingleBranchId,
    string SingleBranchCode,
    string SingleBranchName,
    IReadOnlyList<SupplierVisitSupplierOptionDto> Suppliers,
    IReadOnlyList<SupplierVisitBranchOptionDto>? Branches = null,
    bool IsEligible = false
);

public record SupplierVisitUnitOptionDto(
    string UnitName,
    decimal ConversionRate,
    bool IsBaseUnit
);

public record SupplierVisitRestockCandidateDto(
    Guid ProductId,
    string ProductCode,
    string ProductName,
    string BaseUnit,
    bool HasBatches,
    decimal AvailableQty,
    decimal MinStock,
    decimal MaxStock,
    decimal AgreedUnitPrice,
    decimal SuggestedRestockQty,
    bool IsLowStock,
    Guid? DefaultReturnBranchStockId = null,
    string? DefaultReturnBatchCode = null,
    DateTime? DefaultReturnExpiryDate = null,
    decimal MaxReturnableQty = 0m,
    IReadOnlyList<SupplierVisitUnitOptionDto>? UnitOptions = null
);

public record SupplierVisitNearExpiryBatchDto(
    Guid BranchStockId,
    Guid ProductId,
    string ProductCode,
    string ProductName,
    string BaseUnit,
    bool HasBatches,
    string BatchCode,
    DateTime? ExpiryDate,
    int DaysLeft,
    decimal QuantityOnHand,
    decimal MaxReturnableQty,
    decimal LandedCostPerUnit,
    decimal AgreedUnitPrice,
    bool HasMultipleSuppliers,
    IReadOnlyList<SupplierVisitUnitOptionDto>? UnitOptions = null,
    int NearExpiryThresholdDays = 30
);

public record SupplierVisitScopeDto(
    Guid BranchId,
    string BranchCode,
    string BranchName,
    Guid SupplierId,
    string SupplierCode,
    string SupplierName,
    decimal CurrentDebt,
    int PaymentTermDays,
    IReadOnlyList<SupplierVisitRestockCandidateDto> LowStockItems,
    IReadOnlyList<SupplierVisitRestockCandidateDto> OtherSupplierProducts,
    IReadOnlyList<SupplierVisitNearExpiryBatchDto> NearExpiryBatches,
    IReadOnlyList<SupplierVisitNearExpiryBatchDto>? OtherReturnableBatches = null
);

public record ExportSupplierVisitExcelRequest
{
    public Guid SupplierId { get; init; }
    public Guid? BranchId { get; init; }
    public List<Guid> RestockProductIds { get; init; } = new();
    public List<Guid> ExchangeBranchStockIds { get; init; } = new();
}

public record SupplierVisitExcelFileDto(
    byte[] Content,
    string FileName
);

public record SupplierVisitLineInputDto
{
    public int RowNumber { get; init; }
    public string LineType { get; init; } = "RESTOCK"; // RESTOCK | EXCHANGE
    public Guid? ProductId { get; init; }
    public string ProductCode { get; init; } = string.Empty;
    public Guid? BranchStockId { get; init; }
    public string? OldBatchCode { get; init; }
    public decimal RestockQty { get; init; }
    public decimal ImportUnitPrice { get; init; }
    public DateTime? NewExpiryDate { get; init; }
    public decimal ReturnQty { get; init; }
    public decimal ExchangeReceivedQty { get; init; }
    public DateTime? ExchangeNewExpiryDate { get; init; }
    public decimal ExchangeFeeOrDiff { get; init; }
    public string? Note { get; init; }
}

public record PreviewSupplierVisitLinesRequest
{
    public Guid SupplierId { get; init; }
    public Guid? BranchId { get; init; }
    public List<SupplierVisitLineInputDto> Lines { get; init; } = new();
}

public record SupplierVisitPreviewRowDto(
    int RowNumber,
    string Level, // OK | WARNING | ERROR
    string LineType,
    Guid? ProductId,
    string ProductCode,
    string ProductName,
    string BaseUnit,
    bool HasBatches,
    Guid? BranchStockId,
    string? OldBatchCode,
    DateTime? OldExpiryDate,
    decimal MaxReturnableQty,
    decimal AgreedUnitPrice,
    decimal RestockQty,
    decimal ImportUnitPrice,
    DateTime? NewExpiryDate,
    decimal ReturnQty,
    decimal ExchangeReceivedQty,
    DateTime? ExchangeNewExpiryDate,
    decimal ExchangeFeeOrDiff,
    decimal RestockAmount,
    decimal NetLinePayable,
    string? Note,
    IReadOnlyList<string> Messages,
    IReadOnlyList<SupplierVisitUnitOptionDto>? UnitOptions = null
);

public record SupplierVisitFinancialSummaryDto(
    decimal TotalRestockQty,
    decimal TotalReturnQty,
    decimal TotalExchangeReceivedQty,
    decimal TotalRestockAmount,
    decimal TotalExchangeAdjustment,
    decimal NetPayableAmount,
    decimal CurrentSupplierDebt,
    decimal ProjectedDebtIfCredit
);

public record SupplierVisitPreviewResultDto(
    Guid BranchId,
    string BranchCode,
    string BranchName,
    Guid SupplierId,
    string SupplierCode,
    string SupplierName,
    bool CanConfirm,
    int ErrorCount,
    int WarningCount,
    int ValidActiveLineCount,
    IReadOnlyList<string> GlobalErrors,
    IReadOnlyList<SupplierVisitPreviewRowDto> Rows,
    SupplierVisitFinancialSummaryDto Summary
);

public record ConfirmSupplierVisitCommand
{
    public Guid SupplierId { get; init; }
    public Guid? BranchId { get; init; }
    public string PaymentMethod { get; init; } = "AP"; // CASH | BANK | AP
    public decimal? PaidAmount { get; init; } // Null = thanh toán 100% khi CASH/BANK; < |NetPayable| = trả 1 phần, phần còn lại ghi công nợ AP
    public Guid? PaymentSourceAccountId { get; init; }
    public FinanceAccountType? PaymentSourceType { get; init; }
    public string? ReferenceNo { get; init; }
    public string? AttachmentUrl { get; init; }
    public string? Note { get; init; }
    public string? IdempotencyKey { get; init; }
    public List<SupplierVisitLineInputDto> Lines { get; init; } = new();
}

public record ConfirmSupplierVisitResultDto(
    Guid? GoodsReceiptId,
    string? GoodsReceiptCode,
    Guid? SupplierReturnId,
    string? SupplierReturnCode,
    decimal TotalRestockAmount,
    decimal TotalExchangeAdjustment,
    decimal NetPayableAmount,
    string PaymentMethod,
    decimal SupplierDebtAfter,
    decimal SettledAmount = 0m
);

