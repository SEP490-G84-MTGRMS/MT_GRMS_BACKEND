using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.Inventory;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Inventory;

public class ProductionOrderDetailConfiguration : IEntityTypeConfiguration<ProductionOrderDetail>
{
    public void Configure(EntityTypeBuilder<ProductionOrderDetail> builder)
    {
        builder.ToTable("ProductionOrderDetails");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.TenantId).HasMaxLength(50).IsRequired();
        builder.Property(x => x.ProductionOrderId).IsRequired();
        builder.Property(x => x.ComponentProductId).IsRequired();
        builder.Property(x => x.ProductCodeSnapshot).HasMaxLength(50).IsRequired();
        builder.Property(x => x.ProductNameSnapshot).HasMaxLength(200).IsRequired();
        builder.Property(x => x.BaseUnitSnapshot).HasMaxLength(50).IsRequired();
        builder.Property(x => x.PerUnitQty).HasColumnType("decimal(18,4)").IsRequired();
        builder.Property(x => x.RequiredQty).HasColumnType("decimal(18,4)").IsRequired();
        builder.Property(x => x.StockBefore).HasColumnType("decimal(18,3)").HasDefaultValue(0m);
        builder.Property(x => x.StockAfter).HasColumnType("decimal(18,3)").HasDefaultValue(0m);
        builder.Property(x => x.UnitCostSnapshot).HasColumnType("decimal(18,2)").HasDefaultValue(0m);

        builder.HasOne(x => x.ProductionOrder)
            .WithMany(p => p.Components)
            .HasForeignKey(x => x.ProductionOrderId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.ComponentProduct)
            .WithMany()
            .HasForeignKey(x => x.ComponentProductId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
