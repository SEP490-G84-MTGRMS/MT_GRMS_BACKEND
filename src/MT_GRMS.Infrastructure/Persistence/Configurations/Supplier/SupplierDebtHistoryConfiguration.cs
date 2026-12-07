using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.GoodsReceipts;
using MT_GRMS.Domain.Entities.Supplier;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Supplier;

public class SupplierDebtHistoryConfiguration : IEntityTypeConfiguration<SupplierDebtHistory>
{
    public void Configure(EntityTypeBuilder<SupplierDebtHistory> builder)
    {
        builder.ToTable("SupplierDebtHistories");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.TenantId).HasMaxLength(50).IsRequired();
        builder.Property(x => x.DocType).HasConversion<int>().IsRequired();
        builder.Property(x => x.DocNo).HasMaxLength(100).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(500).IsRequired();
        builder.Property(x => x.Amount).HasColumnType("decimal(18,2)").IsRequired();
        builder.Property(x => x.Direction).HasDefaultValue(1).IsRequired();
        builder.Property(x => x.BalanceAfter).HasColumnType("decimal(18,2)").IsRequired();
        builder.Property(x => x.CreatedByName).HasMaxLength(150).IsRequired();
        builder.Property(x => x.IdempotencyKey).HasMaxLength(150);
        builder.Property(x => x.PaymentMethod).HasMaxLength(30);
        builder.Property(x => x.ReferenceNo).HasMaxLength(100);

        builder.HasIndex(x => new { x.TenantId, x.SupplierId, x.TransactionDate });
        builder.HasIndex(x => new { x.TenantId, x.BranchId, x.SupplierId });
        builder.HasIndex(x => new { x.TenantId, x.GoodsReceiptId });
        builder.HasIndex(x => new { x.TenantId, x.IdempotencyKey });

        builder.HasOne(x => x.Supplier)
            .WithMany(s => s.DebtHistories)
            .HasForeignKey(x => x.SupplierId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.GoodsReceipt)
            .WithMany()
            .HasForeignKey(x => x.GoodsReceiptId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
