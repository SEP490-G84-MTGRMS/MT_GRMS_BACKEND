using System;
using System.Collections.Generic;

namespace MT_GRMS.Application.Productions;

public class ProductionOrderFilter
{
    public string? SearchTerm { get; set; }
    public Guid? BranchId { get; set; }
    public int PageIndex { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public class CreateProductionOrderRequest
{
    public Guid ProductId { get; set; }
    public Guid BranchId { get; set; }
    public decimal Quantity { get; set; }
    public string? Note { get; set; }
    public List<CreateProductionComponentItem> Components { get; set; } = new();
}

public class CreateProductionComponentItem
{
    public Guid ProductId { get; set; }
    public string? ProductCode { get; set; }
    public string? ProductName { get; set; }
    public string? BaseUnit { get; set; }
    public decimal PerUnitQty { get; set; }
    public decimal? CostPrice { get; set; }
}

public class ProductionComponentUsageDto
{
    public Guid ProductId { get; set; }
    public string ProductCode { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string BaseUnit { get; set; } = "Cái";
    public decimal PerUnitQty { get; set; }
    public decimal RequiredQty { get; set; }
    public decimal StockBefore { get; set; }
    public decimal StockAfter { get; set; }
    public decimal CostPrice { get; set; }
}

public class ProductionOrderDto
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public Guid ProductId { get; set; }
    public string ProductCode { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string BaseUnit { get; set; } = "Cái";
    public Guid BranchId { get; set; }
    public string BranchName { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal ProductStockBefore { get; set; }
    public decimal ProductStockAfter { get; set; }
    public decimal TotalCost { get; set; }
    public string? Note { get; set; }
    public string Status { get; set; } = "Completed";
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public List<ProductionComponentUsageDto> Components { get; set; } = new();
}
