using System;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.Inventory;

namespace MT_GRMS.Application.Inventory;

/// <summary>
/// RULE-01: công thức khả dụng bán thống nhất toàn hệ thống và quy tắc định danh lô BranchStock.
/// SellableAvailable = max(0, QuantityOnHand - PackagedWeight); hết hạn = 0.
/// </summary>
public static class BranchStockAvailability
{
    /// <summary>Ngày hiện tại theo múi giờ cửa hàng (VN UTC+7) để so hạn sử dụng nhất quán từ 00:00–06:59.</summary>
    public static DateTime StoreToday => BusinessDateResolver.ToLocal(DateTime.UtcNow).Date;

    /// <summary>
    /// Chuẩn hóa mã định danh dòng tồn kho:
    /// - Hàng theo lô (hasBatches = true): dùng ngày HSD định dạng yyyyMMdd (VD: 20261231).
    /// - Hàng không theo lô (hasBatches = false): dùng UID của dòng tồn (stockId.ToString("N")).
    /// </summary>
    public static (DateTime? NormalizedExpiryDate, string BatchCode) ResolveLotIdentity(
        bool hasBatches,
        DateTime? expiryDate,
        Guid stockId)
    {
        if (hasBatches && expiryDate.HasValue)
        {
            var normalizedDate = DateTime.SpecifyKind(expiryDate.Value.Date, DateTimeKind.Unspecified);
            return (normalizedDate, normalizedDate.ToString("yyyyMMdd"));
        }

        var uid = stockId == Guid.Empty ? Domain.Common.Uuid7.NewGuid() : stockId;
        return (null, uid.ToString("N"));
    }

    public static decimal GetSellableAvailable(
        BranchStock stock,
        DateTime? asOfUtcDate = null,
        decimal packagedWeight = 0m)
    {
        ArgumentNullException.ThrowIfNull(stock);

        var today = (asOfUtcDate ?? StoreToday).Date;
        if (stock.ExpiryDate.HasValue && stock.ExpiryDate.Value.Date < today)
        {
            return 0m;
        }

        var packaged = Math.Max(0m, packagedWeight);
        return Math.Max(0m, stock.QuantityOnHand - packaged);
    }

    public static decimal GetRawSellableKg(
        BranchStock stock,
        decimal activePackageWeight,
        DateTime? asOfUtcDate = null)
        => GetSellableAvailable(stock, asOfUtcDate, activePackageWeight);

    public static bool MeetsPackageInvariant(decimal quantityOnHand, decimal activePackageWeight)
        => quantityOnHand >= Math.Max(0m, activePackageWeight) - 0.0005m;

    public static decimal SumSellableAvailable(
        System.Collections.Generic.IEnumerable<BranchStock> stocks,
        DateTime? asOfUtcDate = null)
    {
        var total = 0m;
        foreach (var stock in stocks)
        {
            total += GetSellableAvailable(stock, asOfUtcDate);
        }

        return total;
    }
}
