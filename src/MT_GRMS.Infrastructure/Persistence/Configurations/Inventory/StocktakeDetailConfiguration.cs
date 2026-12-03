using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.Inventory;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Inventory;

public class StocktakeDetailConfiguration : IEntityTypeConfiguration<StocktakeDetail>
{
    public void Configure(EntityTypeBuilder<StocktakeDetail> builder)
    {
        builder.ToTable("StocktakeDetails");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.TenantId).HasMaxLength(50).IsRequired();
        builder.Property(x => x.StocktakeId).IsRequired();
        builder.Property(x => x.ProductId).IsRequired();
        builder.Property(x => x.BatchCode).HasMaxLength(100);
        builder.Property(x => x.UnitCost).HasColumnType("decimal(18,2)").HasDefaultValue(0.00m);

        builder.Property(x => x.SystemQty).HasColumnType("decimal(18,3)").HasDefaultValue(0.000m);
        builder.Property(x => x.GoodQty).HasColumnType("decimal(18,3)").HasDefaultValue(0.000m);
        builder.Property(x => x.DefectiveQty).HasColumnType("decimal(18,3)").HasDefaultValue(0.000m);
        builder.Property(x => x.DamagedQty).HasColumnType("decimal(18,3)").HasDefaultValue(0.000m);
        builder.Property(x => x.NearExpiryQty).HasColumnType("decimal(18,3)").HasDefaultValue(0.000m);
        builder.Property(x => x.ExpiredQty).HasColumnType("decimal(18,3)").HasDefaultValue(0.000m);
        builder.Property(x => x.ActualQty).HasColumnType("decimal(18,3)").HasDefaultValue(0.000m);
        builder.Property(x => x.VarianceQty).HasColumnType("decimal(18,3)").HasDefaultValue(0.000m);
        builder.Property(x => x.ReturnedQty).HasColumnType("decimal(18,3)").HasDefaultValue(0.000m);

        builder.Property(x => x.DefectiveReasonCode).HasMaxLength(50);
        builder.Property(x => x.NearExpiryAction).HasMaxLength(50);
        builder.Property(x => x.DamagedAction).HasMaxLength(50);
        builder.Property(x => x.ExpiredAction).HasMaxLength(50);
        builder.Property(x => x.OriginalGrnCode).HasMaxLength(50);
        builder.Property(x => x.EvidenceUrl).HasMaxLength(1000);
        builder.Property(x => x.Note).HasMaxLength(1000);

        builder.HasIndex(x => x.StocktakeId);
        builder.HasIndex(x => x.BranchStockId);
        builder.HasIndex(x => x.ProductId);

        builder.HasOne(x => x.Product)
            .WithMany()
            .HasForeignKey(x => x.ProductId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.BranchStock)
            .WithMany()
            .HasForeignKey(x => x.BranchStockId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
