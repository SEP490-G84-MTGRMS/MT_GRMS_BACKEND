using System.Text.Json;
using System.Text.RegularExpressions;
using MT_GRMS.Application.PosOrders.Dtos;
using MT_GRMS.Domain.Entities.Sales;

namespace MT_GRMS.Infrastructure.Repositories;

/// <summary>
/// Các hàm tính giá vốn FEFO theo lô, quy đổi đơn vị và hoàn trả đích danh
/// dùng cho Trang Tổng quan &amp; kết quả kinh doanh.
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
    /// Lấy hệ số quy đổi an toàn từ đơn vị bán trên dòng hàng về đơn vị cơ bản.
    /// </summary>
    public static decimal GetEffectiveConversionRate(OrderDetail item)
    {
        return item.ConversionRate > 0m ? item.ConversionRate : 1m;
    }

    /// <summary>
    /// Xác định đơn giá vốn theo đơn vị bán, ưu tiên CostPriceAtSale (lịch sử) và fallback sang giá nhập danh mục * ConversionRate.
    /// Trả thêm cờ IsEstimatedFromCatalog để Dashboard cảnh báo rõ khi dữ liệu cũ phải ước tính theo giá danh mục hiện tại.
    /// </summary>
    public static (decimal UnitCost, bool HasCost, bool IsEstimatedFromCatalog) ResolveEffectiveLineUnitCost(OrderDetail item, decimal catalogBaseCost)
    {
        if (item.CostPriceAtSale > 0m)
        {
            return (item.CostPriceAtSale, true, false);
        }

        if (catalogBaseCost > 0m)
        {
            return (catalogBaseCost * GetEffectiveConversionRate(item), true, true);
        }

        return (0m, false, false);
    }

    /// <summary>
    /// Tính doanh thu thuần của dòng hàng mà không trừ trùng DiscountAmount khi ActualPrice đã có giá trị.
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
    /// Đọc an toàn danh sách phân bổ lô kho từ StockAllocationsJson.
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
    /// Tính số lượng quy đổi và giá vốn hàng trả đích danh theo lô từ StockAllocationsJson.ReturnedBase (Phương án B).
    /// Trả về false nếu dòng hàng chưa có dữ liệu lô trả lại để caller fallback theo tỷ lệ doanh thu.
    /// </summary>
    public static bool TryCalculateExplicitLineReturn(
        OrderDetail item,
        decimal catalogBaseCost,
        out decimal returnedBaseQty,
        out decimal returnedFefoCogs)
    {
        returnedBaseQty = 0m;
        returnedFefoCogs = 0m;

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

        return true;
    }

    /// <summary>
    /// Fallback tính giá vốn hàng trả theo tỷ lệ trên doanh thu sau chiết khấu cho đơn cũ không có dữ liệu lô trả.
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
    /// Tách mã đơn gốc tham chiếu trên phiếu đổi/trả (DT...) để tránh trừ trùng ReturnedAmount.
    /// </summary>
    public static string? ExtractExchangeOriginOrderCode(string? orderCode, string? note)
    {
        if (string.IsNullOrWhiteSpace(orderCode) ||
            !orderCode.StartsWith("DT", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(note))
        {
            return null;
        }

        var match = ExchangeOriginOrderRegex.Match(note);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }
}
