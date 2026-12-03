using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.Inventory;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Inventory;

public class ProductionOrderConfiguration : IEntityTypeConfiguration<ProductionOrder>
{
    public void Configure(EntityTypeBuilder<ProductionOrder> builder)
    {
        builder.ToTable("ProductionOrders");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.TenantId).HasMaxLength(50).IsRequired();
        builder.Property(x => x.Code).HasMaxLength(50).IsRequired();
        builder.Property(x => x.ProductId).IsRequired();
        builder.Property(x => x.BranchId).IsRequired();
        builder.Property(x => x.Quantity).HasColumnType("decimal(18,3)").IsRequired();
        builder.Property(x => x.ProductStockBefore).HasColumnType("decimal(18,3)").HasDefaultValue(0m);
        builder.Property(x => x.ProductStockAfter).HasColumnType("decimal(18,3)").HasDefaultValue(0m);
        builder.Property(x => x.TotalCost).HasColumnType("decimal(18,2)").HasDefaultValue(0m);
        builder.Property(x => x.Note).HasMaxLength(1000);
        builder.Property(x => x.Status).HasMaxLength(30).HasDefaultValue("Completed");
        builder.Property(x => x.CreatedByName).HasMaxLength(150).HasDefaultValue("Chủ cửa hàng");

        builder.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        builder.HasIndex(x => new { x.TenantId, x.BranchId, x.CreatedAt });

        builder.HasOne(x => x.Product)
            .WithMany()
            .HasForeignKey(x => x.ProductId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.Branch)
            .WithMany()
            .HasForeignKey(x => x.BranchId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
