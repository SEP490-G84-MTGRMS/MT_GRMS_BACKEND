using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.Finance;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Finance;

public class ExpenseVoucherConfiguration : IEntityTypeConfiguration<ExpenseVoucher>
{
    public void Configure(EntityTypeBuilder<ExpenseVoucher> builder)
    {
        builder.ToTable("ExpenseVouchers");
        builder.Property(e => e.Status).IsConcurrencyToken();

        builder.Property(e => e.VoucherCode)
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(e => e.BeneficiaryName)
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(e => e.Category)
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(e => e.Amount)
            .HasColumnType("decimal(18,2)")
            .IsRequired();

        builder.Property(e => e.RefundedAmount)
            .HasColumnType("decimal(18,2)")
            .HasDefaultValue(0);

        builder.Property(e => e.IsSettled)
            .HasDefaultValue(false);

        builder.Property(e => e.ReferenceCode)
            .HasMaxLength(100);

        builder.Property(e => e.InvoiceNumber)
            .HasMaxLength(100);

        builder.Property(e => e.SellerTaxCode)
            .HasMaxLength(50);

        builder.HasOne<HouseholdTaxSnapshot>()
            .WithMany()
            .HasForeignKey(e => e.HouseholdTaxSnapshotId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(e => new { e.TenantId, e.BranchId, e.ExpenseDate });
        builder.HasIndex(e => e.DueDate).HasFilter("\"DueDate\" IS NOT NULL AND \"IsDeleted\" = false");
        builder.HasIndex(e => new { e.TenantId, e.Status });
        builder.HasIndex(e => new { e.TenantId, e.ReferenceCode });
        builder.HasIndex(e => new { e.TenantId, e.Nature });
        builder.HasIndex(e => new { e.TenantId, e.HouseholdTaxSnapshotId });
    }
}
