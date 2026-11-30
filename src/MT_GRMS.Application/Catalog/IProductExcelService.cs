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

public sealed record ProductExcelImportSummaryDto(
    int TotalRows,
    int CreateCount,
    int UpdateCount,
    int UnchangedCount,
    int ErrorCount
)
{
    public int ValidCount => CreateCount + UpdateCount + UnchangedCount;
    public int ApplicableCount => CreateCount + UpdateCount;
}

public sealed record ProductExcelImportRowDto(
    int RowNumber,
    string Action, // CREATE | UPDATE | UNCHANGED | ERROR
    string ProductCode,
    string ProductName,
    string CategoryDisplay,
    string BaseUnit,
    string UnitsSummary,
    decimal SellingPrice,
    string StatusDisplay,
    string Message
);

public sealed record ProductExcelImportResultDto(
    string FileName,
    bool IsPreview,
    ProductExcelImportSummaryDto Summary,
    IReadOnlyList<ProductExcelImportRowDto> Rows
);

public interface IProductExcelService
{
    Task<ProductExcelFileDto> ExportAsync(
        ProductQueryFilter? filter = null,
        CancellationToken cancellationToken = default);

    Task<ProductExcelFileDto> GenerateTemplateAsync(
        CancellationToken cancellationToken = default);

    Task<ProductExcelImportResultDto> ImportAsync(
        Stream fileStream,
        string fileName,
        bool previewOnly = false,
        CancellationToken cancellationToken = default);
}

