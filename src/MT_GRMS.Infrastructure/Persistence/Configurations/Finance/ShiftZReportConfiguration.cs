using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.Finance;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Finance;

public class ShiftZReportConfiguration : IEntityTypeConfiguration<ShiftZReport>
{
    public void Configure(EntityTypeBuilder<ShiftZReport> builder)
    {
        builder.ToTable("ShiftZReports");

        builder.Property(s => s.ShiftCode)
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(s => s.ShiftName)
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(s => s.Notes)
            .HasMaxLength(1000);

        builder.Property(s => s.OpeningFloat).HasColumnType("decimal(18,2)");
        builder.Property(s => s.TotalCashIn).HasColumnType("decimal(18,2)");
        builder.Property(s => s.TotalCashOut).HasColumnType("decimal(18,2)");
        builder.Property(s => s.TotalCashRefunds).HasColumnType("decimal(18,2)");
        builder.Property(s => s.TotalBankRevenue).HasColumnType("decimal(18,2)");
        builder.Property(s => s.TotalCashSales).HasColumnType("decimal(18,2)");
        builder.Property(s => s.ExpectedCash).HasColumnType("decimal(18,2)");
        builder.Property(s => s.ActualCashCounted).HasColumnType("decimal(18,2)");
        builder.Property(s => s.Discrepancy).HasColumnType("decimal(18,2)");
        builder.Property(s => s.ParticipantsJson).HasColumnType("jsonb").HasDefaultValue("[]");
        builder.Property(s => s.RetainedFloatAmount).HasColumnType("decimal(18,2)");
        builder.Property(s => s.DroppedToSafeAmount).HasColumnType("decimal(18,2)");

        builder.HasOne(s => s.PrevShift)
            .WithMany()
            .HasForeignKey(s => s.PrevShiftId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(s => s.Branch)
            .WithMany()
            .HasForeignKey(s => s.BranchId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(s => s.TillAccount)
            .WithMany()
            .HasForeignKey(s => s.TillId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(s => s.DestinationFund)
            .WithMany()
            .HasForeignKey(s => s.DestinationFundId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(s => s.CashMovements)
            .WithOne(m => m.Shift)
            .HasForeignKey(m => m.ShiftId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(s => new { s.TenantId, s.BranchId, s.Status });
        builder.HasIndex(s => new { s.TenantId, s.TillId, s.Status });
        builder.HasIndex(s => new { s.TenantId, s.ShiftCode });
        // 1 nhân viên chỉ có tối đa 1 ca đang mở (Open/Closing) tại chi nhánh
        builder.HasIndex(s => new { s.TenantId, s.BranchId, s.CashierUserId })
            .HasDatabaseName("IX_ShiftZReports_OneActiveShiftPerCashier")
            .IsUnique()
            .HasFilter("\"Status\" IN (1, 3) AND NOT \"IsDeleted\"");
        // 1 két quầy chỉ có tối đa 1 ca đang mở (Open/Closing) tại cùng thời điểm
        builder.HasIndex(s => new { s.TenantId, s.BranchId, s.TillId })
            .HasDatabaseName("IX_ShiftZReports_OneActiveShiftPerTill")
            .IsUnique()
            .HasFilter("\"Status\" IN (1, 3) AND NOT \"IsDeleted\"");
    }
}
