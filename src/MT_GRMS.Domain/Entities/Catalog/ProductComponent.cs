using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.Catalog;

/// <summary>
/// Định mức nguyên liệu (BOM) cho sản phẩm tự sản xuất (ProductType = MANUFACTURED).
/// </summary>
public class ProductComponent : BaseTenantEntity
{
    public Guid ParentProductId { get; set; }
    public Guid ComponentProductId { get; set; }
    public decimal Quantity { get; set; } = 1m;
    public int SortOrder { get; set; } = 0;

    public Product? ParentProduct { get; set; }
    public Product? ComponentProduct { get; set; }
}
