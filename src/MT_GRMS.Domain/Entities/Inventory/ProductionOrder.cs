using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Domain.Entities.Inventory;

/// <summary>
/// Phiếu sản xuất / chế biến tại chi nhánh (trừ nguyên liệu FEFO, cộng tồn thành phẩm).
/// </summary>
public class ProductionOrder : BaseTenantEntity
{
    public string Code { get; set; } = string.Empty;
    public Guid ProductId { get; set; }
    public Guid BranchId { get; set; }
    public decimal Quantity { get; set; }
    public decimal ProductStockBefore { get; set; }
    public decimal ProductStockAfter { get; set; }
    public decimal TotalCost { get; set; }
    public string? Note { get; set; }
    public string Status { get; set; } = "Completed";
    public string CreatedByName { get; set; } = "Chủ cửa hàng";

    public Product? Product { get; set; }
    public Branch? Branch { get; set; }
    public ICollection<ProductionOrderComponent> Components { get; set; } = new List<ProductionOrderComponent>();
}

public class ProductionOrderComponent : BaseTenantEntity
{
    public Guid ProductionOrderId { get; set; }
    public Guid ComponentProductId { get; set; }
    public string ProductCodeSnapshot { get; set; } = string.Empty;
    public string ProductNameSnapshot { get; set; } = string.Empty;
    public string BaseUnitSnapshot { get; set; } = "Cái";
    public decimal PerUnitQty { get; set; }
    public decimal RequiredQty { get; set; }
    public decimal StockBefore { get; set; }
    public decimal StockAfter { get; set; }
    public decimal UnitCostSnapshot { get; set; }

    public ProductionOrder? ProductionOrder { get; set; }
    public Product? ComponentProduct { get; set; }
}
