using System.Text.Json;
using System.Text.RegularExpressions;
using MT_GRMS.Application.PosOrders.Dtos;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Entities.GoodsReceipts;
using MT_GRMS.Domain.Entities.Supplier;

namespace MT_GRMS.Infrastructure.Repositories;

/// <summary>
/// Shared COGS, unit-conversion, and explicit-return valuation helpers used consistently
/// across P&amp;L reports, household tax calculations, and Circular 152 accounting books.
/// </summary>
internal static class CogsCalculationHelper
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly Regex ExchangeOriginOrderRegex = new(
        @"từ đơn '([^']+)'",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Returns a safe conversion rate from the sold unit on an order line to the product base unit.
    /// </summary>
    public static decimal GetEffectiveConversionRate(OrderDetail item)
    {
        return item.ConversionRate > 0m ? item.ConversionRate : 1m;
    }

    /// <summary>
    /// Resolves how many base stock units equal 1 purchase unit on a goods receipt line.
    /// </summary>
    public static decimal ResolvePurchaseToStockRate(
        Product? product,
        string? deliveryUoM,
        string? purchaseUnitSnapshot)
    {
        if (product?.Units == null)
        {
            return 1m;
        }

        var active = product.Units.Where(u => !u.IsDeleted).ToList();
        if (active.Count == 0)
        {
            return 1m;
        }

        ProductUnit? matched = null;
        if (!string.IsNullOrWhiteSpace(deliveryUoM))
        {
            matched = active.FirstOrDefault(u =>
                string.Equals(u.UnitName, deliveryUoM.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (matched == null && !string.IsNullOrWhiteSpace(purchaseUnitSnapshot))
        {
            matched = active.FirstOrDefault(u =>
                string.Equals(u.UnitName, purchaseUnitSnapshot.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        matched ??= active.FirstOrDefault(u => u.IsPurchaseUnit)
                    ?? active.FirstOrDefault(u => u.IsBaseUnit);

        return matched != null && matched.ConversionRate > 0m ? matched.ConversionRate : 1m;
    }

    /// <summary>
    /// Returns the raw purchase quantity on a goods receipt line.
    /// </summary>
    public static decimal GetReceiptLineQuantity(GoodsReceiptDetail line)
    {
        return line.ReceivedQty;
    }

    /// <summary>
    /// Returns the goods receipt line quantity converted to the product base unit.
    /// </summary>
    public static decimal CalculateReceiptBaseQuantity(GoodsReceiptDetail line)
    {
        var qty = GetReceiptLineQuantity(line);
        decimal rate;
        if (line.ConversionRate > 1m)
        {
            rate = line.ConversionRate;
        }
        else if (line.Product?.Units != null && line.Product.Units.Any(u => !u.IsDeleted))
        {
            rate = ResolvePurchaseToStockRate(line.Product, line.UnitName, line.UnitName);
        }
        else
        {
            rate = line.ConversionRate > 0m ? line.ConversionRate : 1m;
        }

        return qty * rate;
    }

    /// <summary>
    /// Calculates the actual landed purchase cost of a goods receipt line in base units:
    /// prefers PurchaseUnitCost (base-unit cost) * base quantity when populated.
    /// </summary>
    public static decimal CalculateNetReceiptLineCost(GoodsReceiptDetail line)
    {
        var baseQty = CalculateReceiptBaseQuantity(line);
        if (line.PurchaseUnitCost > 0m && baseQty > 0m)
        {
            return Math.Max(0m, line.PurchaseUnitCost * baseQty);
        }

        var qty = GetReceiptLineQuantity(line);
        var grossLineAmt = line.LineAmount > 0m
            ? line.LineAmount
            : Math.Max(0m, (line.UnitPrice * qty) - line.DiscountAmount);
        if (line.GoodsReceipt is { SubTotal: > 0m } gr && (gr.DiscountAmount != 0m || gr.SupplierExpenseAmount != 0m))
        {
            var ratio = grossLineAmt / gr.SubTotal;
            return Math.Max(0m, grossLineAmt - (gr.DiscountAmount * ratio) + (gr.SupplierExpenseAmount * ratio));
        }

        return Math.Max(0m, grossLineAmt);
    }

    /// <summary>
    /// Resolves unit cost per sold unit, applying ConversionRate whenever falling back to catalog BaseUnit CostPrice.
    /// </summary>
    public static (decimal UnitCost, bool HasCost) ResolveEffectiveLineUnitCost(OrderDetail item, decimal catalogBaseCost)
    {
        if (item.CostPriceAtSale > 0m)
        {
            return (item.CostPriceAtSale, true);
        }

        if (catalogBaseCost > 0m)
        {
            return (catalogBaseCost * GetEffectiveConversionRate(item), true);
        }

        return (0m, false);
    }

    /// <summary>
    /// Calculates line net revenue without double-subtracting DiscountAmount when ActualPrice is already populated.
    /// </summary>
    public static decimal CalculateLineNetRevenue(OrderDetail item)
    {
        if (item.IsGift)
        {
            return 0m;
        }

        if (item.ActualPrice > 0m)
        {
            return item.ActualPrice * item.Qty;
        }

        return Math.Max(0m, (item.UnitPrice * item.Qty) - item.DiscountAmount);
    }

    /// <summary>
    /// Parses per-lot stock allocations from StockAllocationsJson safely.
    /// </summary>
    public static List<OrderStockAllocationDto> ReadStockAllocations(string? stockAllocationsJson)
    {
        if (string.IsNullOrWhiteSpace(stockAllocationsJson))
        {
            return new List<OrderStockAllocationDto>();
        }

        try
        {
            return JsonSerializer.Deserialize<List<OrderStockAllocationDto>>(stockAllocationsJson, JsonOptions)
                ?? new List<OrderStockAllocationDto>();
        }
        catch (JsonException)
        {
            return new List<OrderStockAllocationDto>();
        }
    }

    /// <summary>
    /// Computes exact line-level returned base quantity and COGS from StockAllocationsJson.ReturnedBase (Method B).
    /// Returns false when the line has no tracked lot returns so callers can fall back cleanly for legacy orders.
    /// </summary>
    public static bool TryCalculateExplicitLineReturn(
        OrderDetail item,
        decimal catalogBaseCost,
        decimal? weightedCostPerBase,
        out decimal returnedBaseQty,
        out decimal returnedFefoCogs,
        out decimal returnedWeightedCogs)
    {
        returnedBaseQty = 0m;
        returnedFefoCogs = 0m;
        returnedWeightedCogs = 0m;

        var allocations = ReadStockAllocations(item.StockAllocationsJson);
        if (allocations.Count == 0)
        {
            return false;
        }

        var rawReturnedBase = allocations.Sum(a => Math.Max(0m, a.ReturnedBase));
        if (rawReturnedBase <= 0m)
        {
            return false;
        }

        var convRate = GetEffectiveConversionRate(item);
        var maxSoldBase = Math.Max(0m, item.Qty * convRate);
        var scale = maxSoldBase > 0m && rawReturnedBase > maxSoldBase ? (maxSoldBase / rawReturnedBase) : 1m;
        returnedBaseQty = rawReturnedBase * scale;

        foreach (var alloc in allocations)
        {
            var allocReturnedBase = Math.Max(0m, alloc.ReturnedBase) * scale;
            if (allocReturnedBase <= 0m)
            {
                continue;
            }

            if (alloc.CostPerBase > 0m)
            {
                returnedFefoCogs += allocReturnedBase * alloc.CostPerBase;
            }
            else if (item.CostPriceAtSale > 0m)
            {
                returnedFefoCogs += (allocReturnedBase / convRate) * item.CostPriceAtSale;
            }
            else if (catalogBaseCost > 0m)
            {
                returnedFefoCogs += allocReturnedBase * catalogBaseCost;
            }
        }

        if (weightedCostPerBase.HasValue && weightedCostPerBase.Value > 0m)
        {
            returnedWeightedCogs = returnedBaseQty * weightedCostPerBase.Value;
        }
        else
        {
            returnedWeightedCogs = returnedFefoCogs;
        }

        return true;
    }

    /// <summary>
    /// Computes fallback return COGS using post-discount net sales (TotalAmount - DiscountAmount)
    /// as the denominator so returning a discounted order reverses 100% of its COGS.
    /// </summary>
    public static decimal CalculateFallbackReturnCogs(
        decimal returnedAmount,
        decimal postDiscountRevenue,
        decimal grossCogs)
    {
        if (returnedAmount <= 0m || postDiscountRevenue <= 0m || grossCogs <= 0m)
        {
            return 0m;
        }

        var cappedReturns = Math.Min(returnedAmount, postDiscountRevenue);
        return Math.Round(cappedReturns * (grossCogs / postDiscountRevenue), 0, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Extracts the original order code referenced by an exchange/return order (DT...) note, if present.
    /// </summary>
    public static string? ExtractExchangeOriginOrderCode(Order order)
    {
        if (string.IsNullOrWhiteSpace(order.OrderCode) ||
            !order.OrderCode.StartsWith("DT", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(order.Note))
        {
            return null;
        }

        var match = ExchangeOriginOrderRegex.Match(order.Note);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }
}
