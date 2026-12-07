using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Transfers;

/// <summary>
/// Resolves or clones a matching destination-branch Product under the 1 Branch : N Product model.
/// Matching priority within the same tenant: Barcode (exact, case-insensitive) -> ProductCode (case-insensitive).
/// </summary>
internal static class CrossBranchProductResolver
{
    /// <summary>
    /// Validates that if the destination branch already has a matching product, its BaseUnit and HasBatches match.
    /// </summary>
    public static async Task ValidateCompatibilityIfExistsAsync(
        ITransferRepository transferRepository,
        string tenantId,
        Guid toBranchId,
        Product sourceProduct,
        CancellationToken ct)
    {
        var destProduct = await transferRepository.FindDestinationProductAsync(
            tenantId,
            toBranchId,
            sourceProduct.Barcode,
            sourceProduct.ProductCode,
            ct);

        if (destProduct != null)
        {
            EnsureCompatibleConfiguration(sourceProduct, destProduct);
        }
    }

    /// <summary>
    /// Resolves an existing destination product (locked FOR UPDATE) or auto-clones source Product + ProductUnits
    /// into the destination branch within the active transaction.
    /// </summary>
    public static async Task<(Product Product, bool IsNewlyCloned)> ResolveOrCloneForReceiveAsync(
        ITransferRepository transferRepository,
        string tenantId,
        Guid toBranchId,
        Product sourceProduct,
        decimal initialUnitCost,
        Guid? actorUserId,
        DateTime nowUtc,
        CancellationToken ct)
    {
        var existing = await transferRepository.FindDestinationProductAsync(
            tenantId,
            toBranchId,
            sourceProduct.Barcode,
            sourceProduct.ProductCode,
            ct);

        if (existing != null)
        {
            EnsureCompatibleConfiguration(sourceProduct, existing);
            var locked = await transferRepository.GetProductForUpdateAsync(tenantId, existing.Id, ct)
                ?? throw new NotFoundException("Sản phẩm chi nhánh nhận", existing.Id);
            return (locked, false);
        }

        var cloned = BuildClonedProduct(tenantId, toBranchId, sourceProduct, initialUnitCost, actorUserId, nowUtc);
        await transferRepository.AddProductAsync(cloned, ct);
        return (cloned, true);
    }

    /// <summary>Enforces BR-TRF-06: matching products across branches must share identical BaseUnit and HasBatches.</summary>
    public static void EnsureCompatibleConfiguration(Product sourceProduct, Product destProduct)
    {
        var sameBaseUnit = string.Equals(
            sourceProduct.BaseUnit?.Trim(),
            destProduct.BaseUnit?.Trim(),
            StringComparison.OrdinalIgnoreCase);

        if (!sameBaseUnit || sourceProduct.HasBatches != destProduct.HasBatches)
        {
            throw new BusinessException(
                "PRODUCT_CONFIG_MISMATCH",
                $"Sản phẩm {sourceProduct.ProductCode} ({sourceProduct.Name}) tại chi nhánh nhận đang cấu hình khác đơn vị cơ bản hoặc chế độ quản lý lô với chi nhánh gửi. Vui lòng đồng bộ trước khi điều chuyển.");
        }
    }

    private static Product BuildClonedProduct(
        string tenantId,
        Guid toBranchId,
        Product source,
        decimal initialUnitCost,
        Guid? actorUserId,
        DateTime nowUtc)
    {
        var newProductId = Uuid7.NewGuid();
        var cloned = new Product
        {
            Id = newProductId,
            TenantId = tenantId,
            BranchId = toBranchId,
            CategoryId = source.CategoryId,
            ProductCode = source.ProductCode,
            Barcode = source.Barcode,
            Name = source.Name,
            BaseUnit = source.BaseUnit,
            CostPrice = Math.Round(Math.Max(0m, initialUnitCost), 4, MidpointRounding.AwayFromZero),
            MinStock = source.MinStock,
            MaxStock = source.MaxStock,
            VatRate = source.VatRate,
            TaxCategory = source.TaxCategory,
            ProductType = source.ProductType,
            Status = ProductStatus.Active,
            ImageUrls = source.ImageUrls != null ? new List<string>(source.ImageUrls) : new List<string>(),
            Description = source.Description,
            InternalNote = source.InternalNote,
            HasBatches = source.HasBatches,
            NearExpiryThresholdDays = source.NearExpiryThresholdDays,
            IsFavorite = false,
            IsRawMaterial = source.IsRawMaterial,
            SellRawByWeight = source.SellRawByWeight,
            EligibleForVatReduction = source.EligibleForVatReduction,
            CreatedBy = actorUserId,
            CreatedAt = nowUtc,
            IsDeleted = false
        };

        var activeUnits = (source.Units ?? Array.Empty<ProductUnit>()).Where(u => !u.IsDeleted);
        foreach (var unit in activeUnits)
        {
            cloned.Units.Add(new ProductUnit
            {
                Id = Uuid7.NewGuid(),
                TenantId = tenantId,
                ProductId = newProductId,
                UnitName = unit.UnitName,
                ConversionRate = unit.IsBaseUnit ? 1.00m : unit.ConversionRate,
                Price = unit.Price,
                Barcode = unit.Barcode,
                IsBaseUnit = unit.IsBaseUnit,
                IsPurchaseUnit = unit.IsPurchaseUnit,
                CreatedBy = actorUserId,
                CreatedAt = nowUtc,
                IsDeleted = false
            });
        }

        return cloned;
    }
}
