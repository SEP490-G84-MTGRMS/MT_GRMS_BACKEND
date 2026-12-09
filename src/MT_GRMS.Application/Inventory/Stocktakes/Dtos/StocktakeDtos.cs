using System;
using System.Collections.Generic;

namespace MT_GRMS.Application.Stocktakes.Dtos;

public record StocktakeFilterQuery
{
    public string? Keyword { get; init; }
    public Guid? BranchId { get; init; }
    public string? Status { get; init; } // ALL, DRAFT, COMPLETED
    public string? ReasonType { get; init; } // ALL, PERIODIC, ANOMALY, OWNER_REQUEST, INTERNAL_USE, OFF_POS_SALE, CUSTOMER_RETURN
    public int PageIndex { get; init; } = 1;
    public int PageSize { get; init; } = 20;
}

public record StocktakeListItemDto(
    Guid Id,
    string Code,
    Guid BranchId,
    string BranchCode,
    string BranchName,
    string Scope,
    string ReasonType,
    string Status,
    string? CreatedByName,
    DateTime StartedAt,
    DateTime? CompletedAt,
    int TotalLines,
    int DiscrepancyLines,
    string? Note,
    decimal TotalSystemQty = 0m,
    decimal TotalActualQty = 0m,
    decimal TotalVarianceQty = 0m,
    decimal TotalVarianceValue = 0m
);

public record StocktakeLineDto(
    Guid Id,
    Guid ProductId,
    string Sku,
    string ProductName,
    string CategoryName,
    string Unit,
    bool HasBatches,
    Guid? BranchStockId,
    string? BatchCode,
    DateTime? ExpiryDate,
    decimal UnitCost,
    decimal SystemQty,
    decimal CurrentOnHandQty,
    decimal ActualQty,
    decimal VarianceQty,
    string? Note
);

public record StocktakeDetailDto(
    Guid Id,
    string Code,
    Guid BranchId,
    string BranchCode,
    string BranchName,
    string Scope,
    string ReasonType,
    string Status,
    string? CreatedByName,
    DateTime StartedAt,
    DateTime? CompletedAt,
    string? Note,
    IReadOnlyList<StocktakeLineDto> Lines
);

public record StocktakeLineInputDto(
    Guid? Id,
    Guid ProductId,
    Guid? BranchStockId,
    decimal ActualQty,
    string? Note = null,
    decimal? ExpectedSystemQty = null,
    string? BatchCode = null,
    DateTime? ExpiryDate = null
);

public record CreateStocktakeCommand(
    Guid BranchId,
    string? Scope,
    string ReasonType, // PERIODIC, ANOMALY, OWNER_REQUEST, INTERNAL_USE, OFF_POS_SALE
    string? Note,
    List<Guid>? BranchStockIds,
    Guid? CategoryId,
    List<StocktakeLineInputDto>? Lines,
    bool CompleteImmediately = false,
    string? CreatedByName = null
);

public record UpdateStocktakeCommand(
    string? ReasonType,
    string? Note,
    List<StocktakeLineInputDto> Lines,
    bool CompleteImmediately = false
);
