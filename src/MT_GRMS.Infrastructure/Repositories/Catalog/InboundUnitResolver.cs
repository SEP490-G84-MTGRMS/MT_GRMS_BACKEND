using MT_GRMS.Domain.Entities.Catalog;

namespace MT_GRMS.Infrastructure.Repositories;

/// <summary>
/// Helper dùng chung để xác định Đơn vị nhập (DeliveryUoM → IsPurchaseUnit → BaseUnit)
/// và hệ số quy đổi về ĐVT tồn gốc giữa màn Sản phẩm cửa hàng và màn Lô &amp; HSD.
/// </summary>
internal static class InboundUnitResolver
{
    internal static (string UnitName, decimal ConversionRate) Resolve(
        string? deliveryUoM,
        string? purchaseUnitName,
        string? baseUnitName,
        IEnumerable<(string UnitName, decimal ConversionRate, bool IsPurchaseUnit)>? units)
    {
        var stockUnit = string.IsNullOrWhiteSpace(baseUnitName) ? "Cái" : baseUnitName.Trim();
        var unitList = units?.ToList() ?? [];
        var purchase = unitList.FirstOrDefault(u => u.IsPurchaseUnit);

        string inboundName;
        if (!string.IsNullOrWhiteSpace(deliveryUoM))
            inboundName = deliveryUoM.Trim();
        else if (!string.IsNullOrWhiteSpace(purchase.UnitName))
            inboundName = purchase.UnitName.Trim();
        else if (!string.IsNullOrWhiteSpace(purchaseUnitName))
            inboundName = purchaseUnitName.Trim();
        else
            inboundName = stockUnit;

        var matched = unitList.FirstOrDefault(u =>
            string.Equals((u.UnitName ?? string.Empty).Trim(), inboundName, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(matched.UnitName) && matched.ConversionRate > 0)
            return (inboundName, matched.ConversionRate);
        if (!string.IsNullOrWhiteSpace(purchase.UnitName) && purchase.ConversionRate > 0)
            return (inboundName, purchase.ConversionRate);
        return (inboundName, 1m);
    }

    internal static (string UnitName, decimal ConversionRate) Resolve(
        string? deliveryUoM,
        Product? product)
    {
        var activeUnits = product?.Units?
            .Where(u => !u.IsDeleted)
            .Select(u => (u.UnitName, u.ConversionRate, u.IsPurchaseUnit));

        var fallbackPurchase = product?.Units?
            .Where(u => !u.IsDeleted)
            .FirstOrDefault(u => u.IsPurchaseUnit || u.IsBaseUnit)?.UnitName;

        return Resolve(deliveryUoM, fallbackPurchase, product?.BaseUnit, activeUnits);
    }
}
