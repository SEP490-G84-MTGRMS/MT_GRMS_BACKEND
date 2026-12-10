using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.Sales;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Sales;

/// <summary>Cấu hình ánh xạ EF Core cho bảng Orders (hóa đơn bán lẻ POS, đơn chờ VietQR và phiếu đổi/trả).</summary>
public class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    /// <summary>Khai báo khóa chính, kiểu tiền tệ, chỉ mục và quan hệ khóa ngoại của bảng Orders.</summary>
    public void Configure(EntityTypeBuilder<Order> builder)
    {
        builder.ToTable("Orders");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("OrderID");

        builder.Property(x => x.BranchId).HasColumnName("BranchID").IsRequired();
        builder.Property(x => x.CustomerId).HasColumnName("CustomerID");
        builder.Property(x => x.OrderCode).HasMaxLength(50).IsRequired();
        builder.Property(x => x.TotalAmount).HasColumnType("decimal(18,2)").HasDefaultValue(0.00m);
        builder.Property(x => x.DiscountAmount).HasColumnType("decimal(18,2)").HasDefaultValue(0.00m);
        builder.Property(x => x.FinalAmount).HasColumnType("decimal(18,2)").HasDefaultValue(0.00m);
        // Không dùng HasDefaultValue cho ReturnedAmount vì cột trên PostgreSQL được tạo NOT NULL không có SQL DEFAULT (InitialCleanSchema);
        // giữ ValueGeneratedNever để EF Core luôn gửi tường minh giá trị 0.00m khi INSERT.
        builder.Property(x => x.ReturnedAmount).HasColumnType("decimal(18,2)").ValueGeneratedNever();
        builder.Property(x => x.ReturnedCogs).HasColumnType("decimal(18,2)").HasDefaultValue(0.00m);
        builder.Property(x => x.DepositAmount).HasColumnType("decimal(18,2)").HasDefaultValue(0.00m);
        builder.Property(x => x.PaymentMethod).HasMaxLength(50).HasDefaultValue("CASH");
        builder.Property(x => x.PaymentSplitsJson).HasMaxLength(1000);
        builder.Property(x => x.OverpaidAmount).HasColumnType("decimal(18,2)").HasDefaultValue(0.00m);
        builder.Property(x => x.OverpaidRefunded).HasDefaultValue(false);
        builder.Property(x => x.PaymentStatus).HasMaxLength(30).HasDefaultValue("PAID");
        builder.Property(x => x.ShiftId).HasColumnName("ShiftID");
        builder.Property(x => x.Status).HasMaxLength(30).HasDefaultValue("Completed").IsConcurrencyToken();
        builder.Property(x => x.Note).HasMaxLength(1000);
        builder.Property(x => x.TaxExcludeReason).HasMaxLength(300);
        builder.Property(x => x.AppliedPromotionId);
        builder.Property(x => x.AppliedPromotionSummary).HasMaxLength(300);
        builder.Property(x => x.PromotionDiscountAmount).HasColumnType("decimal(18,2)").HasDefaultValue(0.00m);
        builder.Property(x => x.AppliedVoucherCode).HasMaxLength(50);
        builder.Property(x => x.VoucherDiscountAmount).HasColumnType("decimal(18,2)").HasDefaultValue(0.00m);
        builder.Property(x => x.PointsRedeemed).HasDefaultValue(0);
        builder.Property(x => x.PointsDiscountAmount).HasColumnType("decimal(18,2)").HasDefaultValue(0.00m);

        builder.HasIndex(x => new { x.TenantId, x.OrderCode }).IsUnique();
        builder.HasIndex(x => x.ShiftId);
        builder.HasIndex(x => x.AppliedPromotionId);
        builder.HasIndex(x => x.AppliedVoucherCode);
        builder.HasIndex(x => x.FinanceAccountId);

        builder.HasOne(x => x.Shift)
            .WithMany()
            .HasForeignKey(x => x.ShiftId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(x => x.Branch)
            .WithMany()
            .HasForeignKey(x => x.BranchId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.Customer)
            .WithMany(c => c.Orders)
            .HasForeignKey(x => x.CustomerId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.FinanceAccount).WithMany()
            .HasForeignKey(x => x.FinanceAccountId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
