using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.Finance;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Finance;

public class ShiftCashMovementConfiguration : IEntityTypeConfiguration<ShiftCashMovement>
{
    public void Configure(EntityTypeBuilder<ShiftCashMovement> builder)
    {
        builder.ToTable("ShiftCashMovements");

        builder.Property(m => m.Amount)
            .HasColumnType("decimal(18,2)")
            .IsRequired();

        builder.Property(m => m.Reason)
            .HasMaxLength(500)
            .IsRequired();

        builder.Property(m => m.CreatedByName)
            .HasMaxLength(150);

        builder.HasIndex(m => new { m.TenantId, m.ShiftId });
        builder.HasIndex(m => new { m.TenantId, m.OccurredAtUtc });
    }
}
