using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Inventory;

public class TransferConfiguration : IEntityTypeConfiguration<Transfer>
{
    public void Configure(EntityTypeBuilder<Transfer> builder)
    {
        builder.ToTable("Transfers", t =>
        {
            t.HasCheckConstraint("CK_Transfers_DifferentBranches", "\"FromBranchID\" <> \"ToBranchID\"");
            t.HasCheckConstraint(
                "CK_Transfers_ValidStatus",
                "\"Status\" IN ('Pending', 'InTransit', 'Completed', 'Cancelled', 'Returned')");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("TransferID");

        builder.Property(x => x.TenantId).HasMaxLength(50).IsRequired();
        builder.Property(x => x.TransferCode).HasMaxLength(50).IsRequired();
        builder.Property(x => x.FromBranchId).HasColumnName("FromBranchID").IsRequired();
        builder.Property(x => x.ToBranchId).HasColumnName("ToBranchID").IsRequired();
        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(20)
            .HasDefaultValue(TransferStatus.Pending)
            .HasSentinel((TransferStatus)0)
            .IsConcurrencyToken();
        builder.Property(x => x.DispatchedBy);
        builder.Property(x => x.DispatchedAt).HasColumnType("timestamp with time zone");
        builder.Property(x => x.ReceivedBy);
        builder.Property(x => x.CompletedAt).HasColumnType("timestamp with time zone");
        builder.Property(x => x.Note).HasMaxLength(500);
        builder.Property(x => x.RowVersion).IsConcurrencyToken().HasDefaultValue(1);

        builder.HasIndex(x => new { x.TenantId, x.TransferCode })
            .IsUnique()
            .HasFilter("\"IsDeleted\" = false")
            .HasDatabaseName("UX_Transfers_Tenant_Code");

        builder.HasIndex(x => new { x.TenantId, x.FromBranchId, x.Status, x.CreatedAt })
            .HasFilter("\"IsDeleted\" = false")
            .HasDatabaseName("IX_Transfers_FromBranch_Status");

        builder.HasIndex(x => new { x.TenantId, x.ToBranchId, x.Status, x.CreatedAt })
            .HasFilter("\"IsDeleted\" = false")
            .HasDatabaseName("IX_Transfers_ToBranch_Status");

        builder.HasIndex(x => new { x.TenantId, x.ToBranchId, x.CompletedAt })
            .HasFilter("\"IsDeleted\" = false AND \"Status\" = 'Completed'")
            .HasDatabaseName("IX_Transfers_Completed_Dashboard");

        builder.HasOne(x => x.FromBranch)
            .WithMany()
            .HasForeignKey(x => x.FromBranchId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.ToBranch)
            .WithMany()
            .HasForeignKey(x => x.ToBranchId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
