using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.Inventory;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Inventory;

public class BranchStockConfiguration : IEntityTypeConfiguration<BranchStock>
{
    public void Configure(EntityTypeBuilder<BranchStock> builder)
    {
        builder.ToTable("BranchStocks", t =>
        {
            t.HasCheckConstraint("CK_BranchStocks_QuantityOnHand_NonNegative", "\"QuantityOnHand\" >= 0");
            t.HasCheckConstraint("CK_BranchStocks_FefoDiscountPercent_Range", "\"FefoDiscountPercent\" >= 0 AND \"FefoDiscountPercent\" <= 90");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.TenantId).HasMaxLength(50).IsRequired();
        builder.Property(x => x.BranchId).IsRequired();
        builder.Property(x => x.ProductId).IsRequired();
        builder.Property(x => x.BatchCode).HasMaxLength(64).IsRequired();
        builder.Property(x => x.QuantityOnHand).HasColumnType("decimal(18,3)").HasDefaultValue(0.000m);
        builder.Property(x => x.FefoDiscountPercent).HasColumnType("decimal(5,2)").HasDefaultValue(0.00m);
        builder.Property(x => x.IsFefoDiscountActive).HasDefaultValue(false);
        builder.Property(x => x.FefoDiscountStartAtUtc).HasColumnType("timestamp with time zone");
        builder.Property(x => x.FefoDiscountEndAtUtc).HasColumnType("timestamp with time zone");
        builder.Property(x => x.RowVersion).IsConcurrencyToken().HasDefaultValue(1);

        // Có lô: phân biệt theo ExpiryDate; Không lô: ExpiryDate IS NULL (NULLS NOT DISTINCT => tối đa 1 dòng / SP / chi nhánh).
        builder.HasIndex(x => new { x.TenantId, x.BranchId, x.ProductId, x.ExpiryDate })
            .IsUnique()
            .AreNullsDistinct(false)
            .HasFilter("\"IsDeleted\" = false")
            .HasDatabaseName("UX_BranchStocks_UniqueLot");

        builder.HasIndex(x => new { x.TenantId, x.BranchId, x.BatchCode })
            .HasDatabaseName("IX_BranchStocks_BatchCode");

        builder.HasOne(x => x.Branch)
            .WithMany()
            .HasForeignKey(x => x.BranchId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.Product)
            .WithMany()
            .HasForeignKey(x => x.ProductId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
