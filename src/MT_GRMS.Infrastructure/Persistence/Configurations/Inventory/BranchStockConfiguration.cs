using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.Inventory;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Inventory;

public class BranchStockConfiguration : IEntityTypeConfiguration<BranchStock>
{
    public void Configure(EntityTypeBuilder<BranchStock> builder)
    {
        builder.ToTable("BranchStocks");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.TenantId).HasMaxLength(50).IsRequired();
        builder.Property(x => x.BranchId).IsRequired();
        builder.Property(x => x.ProductId).IsRequired();
        builder.Property(x => x.BatchCode).HasMaxLength(100);
        builder.Property(x => x.QuantityOnHand).HasColumnType("decimal(18,3)").HasDefaultValue(0.000m).IsConcurrencyToken();
        builder.Property(x => x.QuantityReserved).HasColumnType("decimal(18,3)").HasDefaultValue(0.000m).IsConcurrencyToken();
        builder.Property(x => x.QuantityQuarantined).HasColumnType("decimal(18,3)").HasDefaultValue(0.000m).IsConcurrencyToken();
        builder.Property(x => x.LandedCostPerUnit).HasColumnType("decimal(18,2)").HasDefaultValue(0.00m);
        builder.Property(x => x.RetailPrice).HasColumnType("decimal(18,2)").IsRequired(false);
        builder.Property(x => x.FefoDiscountPercent).HasColumnType("decimal(5,2)").HasDefaultValue(0.00m);
        builder.Property(x => x.IsFefoDiscountActive).HasDefaultValue(false);
        builder.Property(x => x.FefoDiscountStartAtUtc).HasColumnType("timestamp with time zone");
        builder.Property(x => x.FefoDiscountEndAtUtc).HasColumnType("timestamp with time zone");
        builder.Property(x => x.Status).HasMaxLength(20).HasDefaultValue("Active");
        builder.Property(x => x.ShelfLocation).HasMaxLength(50);
        builder.Property(x => x.ZoneArea).HasMaxLength(50);
        builder.Property(x => x.RowVersion).IsConcurrencyToken().HasDefaultValue(1);

        // Non-unique index so each completed GRN line creates its own cost layer even with matching BatchCode
        builder.HasIndex(x => new { x.TenantId, x.BranchId, x.ProductId, x.SupplierId, x.BatchCode, x.ExpiryDate });

        builder.HasOne(x => x.Branch)
            .WithMany()
            .HasForeignKey(x => x.BranchId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.Product)
            .WithMany()
            .HasForeignKey(x => x.ProductId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.Supplier)
            .WithMany()
            .HasForeignKey(x => x.SupplierId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
