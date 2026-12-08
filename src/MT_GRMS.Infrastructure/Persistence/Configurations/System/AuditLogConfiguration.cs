using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.System;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.System;

public class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> builder)
    {
        builder.ToTable("AuditLogs");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("LogID");

        builder.Property(x => x.TenantId).HasColumnName("TenantID").HasMaxLength(50);
        builder.Property(x => x.BranchId).HasColumnName("BranchID");
        builder.Property(x => x.ActorId).HasColumnName("ActorID").HasMaxLength(50);
        builder.Property(x => x.ActorName).HasMaxLength(150);
        builder.Property(x => x.ActorRole).HasMaxLength(50);
        builder.Property(x => x.Module).HasMaxLength(50).HasDefaultValue("SYSTEM").IsRequired();
        builder.Property(x => x.Scope).HasMaxLength(20).HasDefaultValue("TENANT").IsRequired();
        builder.Property(x => x.ActionType).HasMaxLength(100).IsRequired();
        builder.Property(x => x.TargetEntity).HasMaxLength(100).IsRequired();
        builder.Property(x => x.TargetId).HasColumnName("TargetID").HasMaxLength(100);
        builder.Property(x => x.Description).HasMaxLength(500);
        builder.Property(x => x.IpAddress).HasMaxLength(100);
        builder.Property(x => x.UserAgent).HasMaxLength(500);

        builder.HasIndex(x => new { x.TenantId, x.CreatedAt });
        builder.HasIndex(x => new { x.TenantId, x.BranchId, x.CreatedAt });
        builder.HasIndex(x => new { x.Scope, x.CreatedAt });

        builder.HasOne(x => x.Tenant)
            .WithMany()
            .HasForeignKey(x => x.TenantId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.Branch)
            .WithMany()
            .HasForeignKey(x => x.BranchId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(x => x.Actor)
            .WithMany()
            .HasForeignKey(x => x.ActorId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
