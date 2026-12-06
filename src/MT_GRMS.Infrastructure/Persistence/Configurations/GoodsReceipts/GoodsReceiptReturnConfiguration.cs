using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.GoodsReceipts;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.GoodsReceipts;

public class GoodsReceiptReturnConfiguration : IEntityTypeConfiguration<GoodsReceiptReturn>
{
    public void Configure(EntityTypeBuilder<GoodsReceiptReturn> builder)
    {
        builder.ToTable("GoodsReceiptReturns");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.TenantId).HasMaxLength(50).IsRequired();
        builder.Property(x => x.Code).HasMaxLength(50).IsRequired();
        builder.Property(x => x.GoodsReceiptId).IsRequired();
        builder.Property(x => x.BranchId).IsRequired();
        builder.Property(x => x.SupplierId).IsRequired();
        builder.Property(x => x.Status).HasMaxLength(30).HasDefaultValue("COMPLETED");
        builder.Property(x => x.TotalReturnAmount).HasColumnType("decimal(18,2)").HasDefaultValue(0.00m);
        builder.Property(x => x.RefundAmount).HasColumnType("decimal(18,2)").HasDefaultValue(0.00m);
        builder.Property(x => x.RefundMethod).HasMaxLength(30);
        builder.Property(x => x.Note).HasMaxLength(1000);
        builder.Property(x => x.RowVersion).IsConcurrencyToken().HasDefaultValue(1);

        // Mã phiếu trả hàng duy nhất trong từng gian hàng (Tenant)
        builder.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();

        // Tối ưu kiểm tra phiếu nhập gốc đã phát sinh phiếu trả hàng hay chưa & lấy lịch sử trả theo GRN
        builder.HasIndex(x => new { x.TenantId, x.GoodsReceiptId });

        // Tối ưu truy vấn danh sách phiếu trả theo chi nhánh & thời gian
        builder.HasIndex(x => new { x.TenantId, x.BranchId, x.CreatedAt });

        builder.HasOne(x => x.GoodsReceipt)
            .WithMany()
            .HasForeignKey(x => x.GoodsReceiptId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.Branch)
            .WithMany()
            .HasForeignKey(x => x.BranchId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.Supplier)
            .WithMany()
            .HasForeignKey(x => x.SupplierId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
