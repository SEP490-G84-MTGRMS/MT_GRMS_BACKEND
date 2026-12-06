using System;
using System.Collections.Generic;
using System.Linq;
using MT_GRMS.Application.GoodsReceipts.Dtos;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.GoodsReceipts;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.GoodsReceipts;

/// <summary>
/// Bộ tính toán thuần (pure domain logic — không phụ thuộc DB) cho phiếu nhập hàng:
/// 1) Quy đổi BaseQty, tính LineAmount, SubTotal, GrandTotal.
/// 2) Phân bổ giảm giá toàn phiếu theo tỷ trọng LineAmount / SubTotal (bù sai số làm tròn vào dòng dương cuối).
/// 3) Tính giá vốn thực tế lần nhập PurchaseUnitCost (decimal 4 chữ số lẻ).
/// 4) Tính giá vốn bình quân gia quyền mới và đảo giá vốn khi hủy phiếu.
/// </summary>
public static class GoodsReceiptCostCalculator
{
    public sealed record CalculatedLine(GoodsReceiptDetail Detail, decimal BaseQty, decimal NetCost);
    public sealed record CalculationResult(decimal SubTotal, decimal GrandTotal, List<CalculatedLine> Lines);

    /// <summary>Tính tiền từng dòng, phân bổ giảm giá toàn phiếu và tính PurchaseUnitCost theo đơn vị cơ sở.</summary>
    public static CalculationResult CalculateLinesAndTotals(
        IReadOnlyList<CreateGoodsReceiptLineRequest> lines,
        decimal headerDiscount,
        IReadOnlyDictionary<Guid, Product> products)
    {
        var staged = new List<(GoodsReceiptDetail Detail, decimal BaseQty, decimal LineAmount)>(lines.Count);
        decimal subTotal = 0m;

        foreach (var line in lines)
        {
            var product = products[line.ProductId];
            var (resolvedUnitId, unitName, conversionRate) = ResolveUnit(product, line.UnitId);

            var gross = line.ReceivedQty * line.UnitPrice;
            if (line.DiscountAmount < 0m || line.DiscountAmount > gross)
                throw new BusinessException("VALIDATION_ERROR",
                    $"Giảm giá dòng sản phẩm {product.ProductCode} phải nằm trong khoảng [0, {gross:N0}].");

            var baseQty = line.ReceivedQty * conversionRate;
            var lineAmount = Math.Round(gross - line.DiscountAmount, 2, MidpointRounding.AwayFromZero);
            subTotal += lineAmount;

            var detail = new GoodsReceiptDetail
            {
                ProductId = line.ProductId,
                UnitId = resolvedUnitId,
                UnitName = unitName,
                ConversionRate = conversionRate,
                ReceivedQty = line.ReceivedQty,
                UnitPrice = line.UnitPrice,
                DiscountAmount = line.DiscountAmount,
                LineAmount = lineAmount,
                BatchCode = string.IsNullOrWhiteSpace(line.BatchCode) ? null : line.BatchCode.Trim(),
                ExpiryDate = line.ExpiryDate,
                Note = string.IsNullOrWhiteSpace(line.Note) ? null : line.Note.Trim()
            };

            staged.Add((detail, baseQty, lineAmount));
        }

        if (headerDiscount < 0m || headerDiscount > subTotal)
            throw new BusinessException("VALIDATION_ERROR", "Giảm giá toàn phiếu không được âm hoặc lớn hơn tổng tiền hàng.");

        var grandTotal = subTotal - headerDiscount;
        var netCosts = AllocateNetCosts(staged.Select(x => x.LineAmount).ToList(), headerDiscount);
        var calculated = new List<CalculatedLine>(staged.Count);

        for (var i = 0; i < staged.Count; i++)
        {
            var (detail, baseQty, _) = staged[i];
            var netCost = netCosts[i];
            detail.PurchaseUnitCost = baseQty > 0m
                ? Math.Round(netCost / baseQty, 4, MidpointRounding.AwayFromZero)
                : 0m;

            calculated.Add(new CalculatedLine(detail, baseQty, netCost));
        }

        return new CalculationResult(subTotal, grandTotal, calculated);
    }

    /// <summary>Phân bổ giảm giá toàn phiếu theo tỷ trọng LineAmount / SubTotal (bù phần dư vào dòng dương cuối) để tính NetCost chính xác từng dòng.</summary>
    public static List<decimal> AllocateNetCosts(IReadOnlyList<decimal> lineAmounts, decimal headerDiscount)
    {
        var subTotal = lineAmounts.Sum();
        var lastPositiveIndex = -1;
        for (var i = lineAmounts.Count - 1; i >= 0; i--)
        {
            if (lineAmounts[i] > 0m) { lastPositiveIndex = i; break; }
        }

        decimal allocatedSoFar = 0m;
        var result = new List<decimal>(lineAmounts.Count);
        for (var i = 0; i < lineAmounts.Count; i++)
        {
            var lineAmount = lineAmounts[i];
            decimal allocated = 0m;
            if (subTotal > 0m && headerDiscount > 0m && lineAmount > 0m)
            {
                allocated = i == lastPositiveIndex
                    ? headerDiscount - allocatedSoFar
                    : Math.Round(headerDiscount * (lineAmount / subTotal), 2, MidpointRounding.AwayFromZero);
                allocatedSoFar += allocated;
            }
            result.Add(Math.Max(0m, lineAmount - allocated));
        }

        return result;
    }

    /// <summary>
    /// Tính giá vốn bình quân gia quyền mới cho 1 sản phẩm sau khi nhập hàng:
    /// C_new = (Q_old * C_old + V_in) / (Q_old + Q_in).
    /// </summary>
    public static decimal CalculateNewWeightedAverageCost(
        string productCode,
        decimal oldStockQty,
        decimal? oldCostPrice,
        decimal incomingBaseQty,
        decimal incomingNetValue)
    {
        if (oldStockQty < 0m)
            throw new BusinessException("NEGATIVE_STOCK_NOT_ALLOWED",
                $"Sản phẩm {productCode} đang âm tồn ({oldStockQty}). Vui lòng kiểm kê trước khi nhập hàng.");

        if (oldStockQty > 0m && (!oldCostPrice.HasValue || oldCostPrice.Value < 0m))
            throw new BusinessException("MISSING_OLD_COST_PRICE",
                $"Sản phẩm {productCode} có tồn kho ({oldStockQty}) nhưng chưa có giá vốn cũ.");

        if (oldStockQty == 0m)
            return incomingBaseQty > 0m
                ? Math.Round(incomingNetValue / incomingBaseQty, 4, MidpointRounding.AwayFromZero)
                : 0m;

        var totalQty = oldStockQty + incomingBaseQty;
        var totalValue = (oldStockQty * oldCostPrice!.Value) + incomingNetValue;
        return Math.Round(totalValue / totalQty, 4, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Tính lại giá vốn bình quân khi hủy phiếu nhập đã hoàn thành hoặc trả hàng nhập (đảo ngược phần giá trị đã nhập/trả).
    /// Case C09/R27: Nếu tồn sau đảo về 0 → giữ nguyên giá vốn hiện tại (không chia cho 0).
    /// Case C16: Nếu vẫn còn tồn (remainingQty &gt; 0) nhưng giá trị tồn bị âm sâu (&lt; -1đ, vượt dung sai làm tròn)
    ///           → báo lỗi nghiệp vụ thay vì âm thầm gán về 0.
    /// </summary>
    public static decimal? CalculateReversedWeightedAverageCost(
        decimal totalQtyBeforeCancel,
        decimal? currentCostPrice,
        decimal qtyToReverse,
        decimal valueToReverse)
    {
        var remainingQty = totalQtyBeforeCancel - qtyToReverse;
        if (remainingQty <= 0m || !currentCostPrice.HasValue)
            return currentCostPrice;

        var remainingValue = (totalQtyBeforeCancel * currentCostPrice.Value) - valueToReverse;
        if (remainingValue < -1m)
        {
            throw new BusinessException(
                "INVALID_REVERSED_COST",
                $"Giá trị tồn kho sau khi đảo giá vốn bị âm ({remainingValue:N2}đ). Không thể thực hiện do giá vốn bình quân đã biến động bởi các giao dịch khác.");
        }

        return remainingValue > 0m
            ? Math.Round(remainingValue / remainingQty, 4, MidpointRounding.AwayFromZero)
            : 0m;
    }

    /// <summary>Xác thực và quy đổi đơn vị tính hợp lệ của sản phẩm (dùng chung cho Nhập hàng & Trả hàng nhập).</summary>
    public static (Guid? UnitId, string UnitName, decimal ConversionRate) ResolveUnit(
        Product product,
        Guid? requestedUnitId,
        string? requestedUnitName = null)
    {
        var activeUnits = (product.Units ?? Enumerable.Empty<ProductUnit>()).Where(u => !u.IsDeleted).ToList();

        if (requestedUnitId.HasValue && requestedUnitId.Value != Guid.Empty)
        {
            var unit = activeUnits.FirstOrDefault(u => u.Id == requestedUnitId.Value)
                ?? throw new BusinessException("VALIDATION_ERROR", $"Đơn vị tính không thuộc sản phẩm {product.ProductCode}.");
            return (unit.Id, unit.UnitName, unit.ConversionRate > 0m ? unit.ConversionRate : 1m);
        }

        if (!string.IsNullOrWhiteSpace(requestedUnitName))
        {
            var trimmed = requestedUnitName.Trim();
            var matched = activeUnits.FirstOrDefault(u => string.Equals(u.UnitName?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase));
            if (matched != null)
                return (matched.Id, matched.UnitName, matched.ConversionRate > 0m ? matched.ConversionRate : 1m);

            if (!string.IsNullOrWhiteSpace(product.BaseUnit) && string.Equals(product.BaseUnit.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
                return (activeUnits.FirstOrDefault(u => u.IsBaseUnit)?.Id, product.BaseUnit.Trim(), 1m);

            throw new BusinessException("VALIDATION_ERROR", $"Đơn vị tính '{trimmed}' không thuộc sản phẩm {product.ProductCode}.");
        }

        return (null, product.BaseUnit, 1m);
    }
}
