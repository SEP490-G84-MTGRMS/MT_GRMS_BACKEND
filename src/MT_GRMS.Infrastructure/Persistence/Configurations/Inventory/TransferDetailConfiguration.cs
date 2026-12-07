using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.Inventory;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Inventory;

public class TransferDetailConfiguration : IEntityTypeConfiguration<TransferDetail>
{
    public void Configure(EntityTypeBuilder<TransferDetail> builder)
    {
        builder.ToTable("TransferDetails", t =>
        {
            t.HasCheckConstraint("CK_TransferDetails_SentQty_Positive", "\"SentQuantity\" > 0");
            t.HasCheckConstraint(
                "CK_TransferDetails_ReceivedQty_Range",
                "\"ReceivedQuantity\" >= 0 AND \"ReceivedQuantity\" <= \"SentQuantity\"");
            t.HasCheckConstraint("CK_TransferDetails_UnitCost_NonNegative", "\"UnitCost\" >= 0");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("TransferDetailID");

        builder.Property(x => x.TenantId).HasMaxLength(50).IsRequired();
        builder.Property(x => x.TransferId).HasColumnName("TransferID").IsRequired();
        builder.Property(x => x.SourceBranchStockId).IsRequired();
        builder.Property(x => x.DestinationBranchStockId);
        builder.Property(x => x.SentQuantity).HasColumnType("decimal(18,3)").HasDefaultValue(0.000m);
        builder.Property(x => x.ReceivedQuantity).HasColumnType("decimal(18,3)").HasDefaultValue(0.000m);
        builder.Property(x => x.UnitCost).HasColumnType("decimal(18,4)").HasDefaultValue(0.0000m);
        builder.Property(x => x.Note).HasMaxLength(500);

        builder.HasIndex(x => new { x.TenantId, x.TransferId, x.SourceBranchStockId })
            .IsUnique()
            .HasFilter("\"IsDeleted\" = false")
            .HasDatabaseName("UX_TransferDetails_Transfer_SourceStock");

        builder.HasIndex(x => new { x.TenantId, x.SourceBranchStockId })
            .HasFilter("\"IsDeleted\" = false")
            .HasDatabaseName("IX_TransferDetails_SourceStock");

        builder.HasIndex(x => new { x.TenantId, x.DestinationBranchStockId })
            .HasFilter("\"IsDeleted\" = false AND \"DestinationBranchStockId\" IS NOT NULL")
            .HasDatabaseName("IX_TransferDetails_DestStock");

        builder.HasOne(x => x.Transfer)
            .WithMany(t => t.Details)
            .HasForeignKey(x => x.TransferId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.SourceBranchStock)
            .WithMany()
            .HasForeignKey(x => x.SourceBranchStockId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.DestinationBranchStock)
            .WithMany()
            .HasForeignKey(x => x.DestinationBranchStockId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
