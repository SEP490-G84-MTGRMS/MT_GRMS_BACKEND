using System.Text.Json.Serialization;

namespace MT_GRMS.Application.Catalog.Dtos;

public record ProductResponse(
    Guid Id,
    string ProductCode,
    string? Barcode,
    string Name,
    Guid CategoryId,
    string CategoryName,
    string BaseUnit,
    decimal SellingPrice,
    decimal? CostPrice,
    decimal MinStock,
    decimal MaxStock,
    decimal VatRate,
    string ProductType,
    string Status,
    string? ImageUrl,
    string? Description,
    string? InternalNote,
    bool HasBatches,
    bool IsFavorite,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    List<string>? ImageUrls = null,
    bool HasOrders = false,
    string TaxCategory = "STANDARD_1PCT",
    bool EligibleForVatReduction = false,
    bool IsBaseUnitPurchaseUnit = true,
    string? PurchaseUnit = null,
    List<ProductUnitResponse>? UnitPrices = null,
    bool SellRawByWeight = true,
    int? NearExpiryThresholdDays = null,
    bool IsRawMaterial = false,
    List<ComboComponentDto>? ComboComponents = null,
    Guid BranchId = default
);

/// <summary>
/// DTO danh sách sản phẩm dành cho Nhân viên / tra cứu chung (KHÔNG chứa Giá vốn CostPrice và Ghi chú nội bộ).
/// </summary>
public record StaffProductResponse(
    Guid Id,
    string ProductCode,
    string? Barcode,
    string Name,
    Guid CategoryId,
    string CategoryName,
    string BaseUnit,
    decimal SellingPrice,
    decimal MinStock,
    decimal MaxStock,
    decimal VatRate,
    string ProductType,
    string Status,
    string? ImageUrl,
    string? Description,
    bool HasBatches,
    bool IsFavorite,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    List<string>? ImageUrls = null,
    string TaxCategory = "STANDARD_1PCT",
    bool EligibleForVatReduction = false,
    bool IsBaseUnitPurchaseUnit = true,
    string? PurchaseUnit = null,
    List<ProductUnitResponse>? UnitPrices = null,
    bool SellRawByWeight = true,
    int? NearExpiryThresholdDays = null,
    bool IsRawMaterial = false,
    Guid BranchId = default
);

[method: JsonConstructor]
public record ProductCreateRequest(
    string Name,
    Guid CategoryId,
    decimal SellingPrice,
    string? ProductCode = null,
    string? Barcode = null,
    string BaseUnit = "Cái",
    decimal? CostPrice = null,
    decimal MinStock = 0,
    decimal MaxStock = 1000,
    decimal VatRate = 0,
    string ProductType = "STANDARD",
    string Status = "Active",
    string? ImageUrl = null,
    string? Description = null,
    string? InternalNote = null,
    bool HasBatches = false,
    bool IsFavorite = false,
    List<string>? ImageUrls = null,
    bool EligibleForVatReduction = false,
    string TaxCategory = "STANDARD_1PCT",
    bool IsBaseUnitPurchaseUnit = true,
    bool SellRawByWeight = true,
    int? NearExpiryThresholdDays = null,
    bool IsRawMaterial = false,
    List<ComboComponentDto>? ComboComponents = null,
    Guid? BranchId = null,
    List<ProductUnitCreateItem>? Units = null,
    decimal? InitialStock = null,
    DateTime? InitialExpiryDate = null,
    List<ProductInitialLotRequest>? InitialLots = null
)
{
    // Backward compatibility constructor
    public ProductCreateRequest(
        string SKU,
        string? Barcode,
        string ProductName,
        Guid? CategoryId,
        decimal BasePrice,
        decimal CostPrice,
        string UnitName,
        bool HasBatches,
        bool EligibleForVatReduction = false) : this(
            ProductName,
            CategoryId ?? Guid.Empty,
            BasePrice,
            SKU,
            Barcode,
            string.IsNullOrWhiteSpace(UnitName) ? "Cái" : UnitName,
            CostPrice,
            HasBatches: HasBatches,
            EligibleForVatReduction: EligibleForVatReduction)
    {
    }
}

public record ProductUpdateRequest(
    string Name,
    Guid CategoryId,
    decimal SellingPrice,
    string? Barcode = null,
    string BaseUnit = "Cái",
    decimal? CostPrice = null,
    decimal? MinStock = null,
    decimal? MaxStock = null,
    decimal VatRate = 0,
    string Status = "Active",
    string? ImageUrl = null,
    string? Description = null,
    string? InternalNote = null,
    bool HasBatches = false,
    bool IsFavorite = false,
    List<string>? ImageUrls = null,
    bool EligibleForVatReduction = false,
    string TaxCategory = "STANDARD_1PCT",
    bool? IsBaseUnitPurchaseUnit = null,
    bool SellRawByWeight = true,
    int? NearExpiryThresholdDays = null,
    bool IsRawMaterial = false,
    List<ComboComponentDto>? ComboComponents = null,
    string? ProductType = null,
    List<ProductUnitUpdateItem>? Units = null
);

public record ProductInitialLotRequest(
    DateTime ExpiryDate,
    decimal Quantity
);

public record ProductUnitCreateItem(
    string UnitName,
    decimal ConversionRate,
    decimal Price,
    string? Barcode = null,
    bool IsPurchaseUnit = false
);

public record ProductUnitUpdateItem(
    Guid? Id,
    string UnitName,
    decimal ConversionRate,
    decimal Price,
    string? Barcode = null,
    bool IsPurchaseUnit = false
);

public record BulkUpdateProductStatusRequest(
    List<Guid> ProductIds,
    string Status
);

public record BulkDeleteProductsRequest(
    List<Guid> ProductIds
);

public record ComboComponentDto(
    string? Id,
    Guid ProductId,
    string? ProductCode,
    string? ProductName,
    string? BaseUnit,
    decimal Quantity,
    decimal? CostPrice = null,
    decimal? SellingPrice = null
);

public class ProductQueryFilter
{
    public Guid? BranchId { get; set; }
    public string? SearchTerm { get; set; }
    public List<string>? Skus { get; set; }
    public List<string>? Names { get; set; }
    public List<string>? Barcodes { get; set; }
    public Guid? CategoryId { get; set; }
    public List<Guid>? CategoryIds { get; set; }
    public string? Status { get; set; }
    public string? SortBy { get; set; }
    public string? SortDir { get; set; }
    public int PageIndex { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}
