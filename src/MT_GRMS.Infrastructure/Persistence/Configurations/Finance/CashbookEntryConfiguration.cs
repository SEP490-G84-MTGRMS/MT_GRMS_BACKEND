using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.Finance;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Finance;

public class CashbookEntryConfiguration : IEntityTypeConfiguration<CashbookEntry>
{
    public void Configure(EntityTypeBuilder<CashbookEntry> builder)
    {
        builder.ToTable("CashbookEntries");

        builder.Property(e => e.EntryCode)
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(e => e.Amount)
            .HasColumnType("decimal(18,2)")
            .IsRequired();

        builder.Property(e => e.BalanceAfter)
            .HasColumnType("decimal(18,2)")
            .IsRequired();

        builder.Property(e => e.SourceType)
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(e => e.CategoryCode)
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(e => e.TaxTreatmentReason)
            .HasMaxLength(255);

        builder.Property(e => e.ReferenceCode)
            .HasMaxLength(100);

        builder.Property(e => e.AuditHash)
            .HasMaxLength(256);

        builder.HasIndex(e => new { e.TenantId, e.AccountId, e.OccurredAtUtc });
        builder.HasIndex(e => new { e.TenantId, e.SourceType, e.SourceId });
        builder.HasIndex(e => new { e.TenantId, e.TaxTreatment, e.OccurredAtUtc });
    }
}
