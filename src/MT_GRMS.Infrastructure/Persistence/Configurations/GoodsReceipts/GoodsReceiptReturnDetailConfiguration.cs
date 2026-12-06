using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.GoodsReceipts;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.GoodsReceipts;

public class GoodsReceiptReturnDetailConfiguration : IEntityTypeConfiguration<GoodsReceiptReturnDetail>
{
    public void Configure(EntityTypeBuilder<GoodsReceiptReturnDetail> builder)
    {
        builder.ToTable("GoodsReceiptReturnDetails");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.TenantId).HasMaxLength(50).IsRequired();
        builder.Property(x => x.GoodsReceiptReturnId).IsRequired();
        builder.Property(x => x.GoodsReceiptDetailId).IsRequired();
        builder.Property(x => x.ProductId).IsRequired();
        builder.Property(x => x.UnitName).HasMaxLength(50).HasDefaultValue("").IsRequired();
        builder.Property(x => x.ConversionRate).HasColumnType("decimal(18,4)").HasDefaultValue(1.0000m);
        builder.Property(x => x.BatchCode).HasMaxLength(100);
        builder.Property(x => x.ReturnQty).HasColumnType("decimal(18,3)").HasDefaultValue(0.000m);
        builder.Property(x => x.UnitCost).HasColumnType("decimal(18,4)").HasDefaultValue(0.0000m);
        builder.Property(x => x.ReturnUnitPrice).HasColumnType("decimal(18,4)").HasDefaultValue(0.0000m);
        builder.Property(x => x.LineAmount).HasColumnType("decimal(18,2)").HasDefaultValue(0.00m);

        // Tối ưu tính tổng số lượng đã trả (SUM ReturnQty) theo từng dòng nhập gốc
        builder.HasIndex(x => new { x.TenantId, x.GoodsReceiptDetailId });
        builder.HasIndex(x => x.GoodsReceiptReturnId);

        builder.HasOne(x => x.GoodsReceiptReturn)
            .WithMany(r => r.Lines)
            .HasForeignKey(x => x.GoodsReceiptReturnId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.GoodsReceiptDetail)
            .WithMany()
            .HasForeignKey(x => x.GoodsReceiptDetailId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.Product)
            .WithMany()
            .HasForeignKey(x => x.ProductId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.BranchStock)
            .WithMany()
            .HasForeignKey(x => x.BranchStockId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
