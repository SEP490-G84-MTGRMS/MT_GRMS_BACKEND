using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Inventory;

public class StocktakeConfiguration : IEntityTypeConfiguration<Stocktake>
{
    public void Configure(EntityTypeBuilder<Stocktake> builder)
    {
        builder.ToTable("Stocktakes");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.TenantId).HasMaxLength(50).IsRequired();
        builder.Property(x => x.Code).HasMaxLength(50).IsRequired();
        builder.Property(x => x.BranchId).IsRequired();
        builder.Property(x => x.Scope).HasMaxLength(50).HasDefaultValue("LOT");
        builder.Property(x => x.ReasonType)
            .HasConversion(
                v => v.ToApiString(),
                v => StocktakeReasonTypeExtensions.ParseOrDefault(v))
            .HasMaxLength(50)
            .HasDefaultValue(StocktakeReasonType.Periodic);
        builder.Property(x => x.Status)
            .HasConversion(
                v => v.ToApiString(),
                v => StocktakeStatusExtensions.ParseOrDefault(v))
            .HasMaxLength(50)
            .HasDefaultValue(StocktakeStatus.Draft);
        builder.Property(x => x.CreatedByName).HasMaxLength(150);
        builder.Property(x => x.Note).HasMaxLength(1000);

        builder.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        builder.HasIndex(x => new { x.TenantId, x.BranchId, x.Status });

        builder.HasOne(x => x.Branch)
            .WithMany()
            .HasForeignKey(x => x.BranchId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Lines)
            .WithOne(l => l.Stocktake)
            .HasForeignKey(l => l.StocktakeId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
