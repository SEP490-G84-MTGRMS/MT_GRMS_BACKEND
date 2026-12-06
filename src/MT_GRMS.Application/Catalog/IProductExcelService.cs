using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Catalog.Dtos;

namespace MT_GRMS.Application.Catalog;

public sealed record ProductExcelFileDto(
    byte[] Content,
    string FileName
);

// ==================== DTO IMPORT TỒN KHO BAN ĐẦU ====================

public sealed record InitialImportOptions(
    bool ReplaceDuplicateName = false,
    bool ReplaceDuplicateBarcode = false,
    bool UpdateStock = false,
    bool UpdateCostPrice = false,
    bool UpdateDescription = false
);

public sealed record InitialImportRowDto(
    int RowNumber,
    string Action, // CREATE | UPDATE | ERROR
    string ProductCode,
    string ProductName,
    string BaseUnit,
    decimal? CostPrice,
    decimal SellingPrice,
    decimal InitialStock,
    string? ExpiryDateDisplay,
    decimal InitialStockValue,
    string Message,
    string? WarningMessage = null
);

public sealed record InitialImportResultDto(
    string FileName,
    bool IsPreview,
    int CreateCount,
    int UpdateCount,
    int ErrorCount,
    decimal TotalInitialStockQty,
    decimal TotalInitialStockValue,
    IReadOnlyList<InitialImportRowDto> Rows
)
{
    public int ApplicableCount => CreateCount + UpdateCount;
}

public interface IProductExcelService
{
    // --- EXPORT ---
    Task<ProductExcelFileDto> ExportAsync(
        ProductQueryFilter? filter = null,
        CancellationToken cancellationToken = default);

    // --- IMPORT TỒN KHO BAN ĐẦU ---
    Task<ProductExcelFileDto> GenerateInitialImportTemplateAsync(
        CancellationToken cancellationToken = default);

    Task<InitialImportResultDto> ImportInitialInventoryAsync(
        Stream fileStream,
        string fileName,
        Guid branchId,
        bool previewOnly = false,
        InitialImportOptions? options = null,
        CancellationToken cancellationToken = default);
}
