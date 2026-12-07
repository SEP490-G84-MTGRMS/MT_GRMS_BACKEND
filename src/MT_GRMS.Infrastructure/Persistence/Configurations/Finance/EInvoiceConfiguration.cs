using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.Finance;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Finance;

/// <summary>
/// Cấu hình Fluent API chuẩn 3NF cho bảng Hóa đơn điện tử (EInvoices) trên PostgreSQL.
/// Khớp 1-1 với Data Annotations trên EInvoice.cs.
/// </summary>
public class EInvoiceConfiguration : IEntityTypeConfiguration<EInvoice>
{
    public void Configure(EntityTypeBuilder<EInvoice> builder)
    {
        builder.ToTable("EInvoices");

        builder.HasKey(e => e.Id);

        builder.Property(e => e.TenantId).HasMaxLength(50).IsRequired();
        builder.Property(e => e.BranchId).IsRequired();
        builder.Property(e => e.ReferenceCode).HasMaxLength(80).IsRequired();
        builder.Property(e => e.InvoiceSymbol).HasMaxLength(10).IsRequired();
        builder.Property(e => e.InvoiceNumber).HasMaxLength(20);
        builder.Property(e => e.InvoiceDate).IsRequired();

        builder.Property(e => e.Nature).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(e => e.AdjustmentType).HasConversion<string>().HasMaxLength(30);
        builder.Property(e => e.Amount).HasColumnType("decimal(18,2)").IsRequired();
        builder.Property(e => e.VatTaxable).HasDefaultValue(true).IsRequired();
        builder.Property(e => e.PaymentMethod).HasMaxLength(10).IsRequired();
        builder.Property(e => e.BuyerType).HasConversion<string>().HasMaxLength(30).IsRequired();

        builder.Property(e => e.BuyerName).HasMaxLength(200);
        builder.Property(e => e.BuyerLegalName).HasMaxLength(200);
        builder.Property(e => e.BuyerTaxCode).HasMaxLength(20);
        builder.Property(e => e.BuyerNationalId).HasMaxLength(20);
        builder.Property(e => e.BuyerAddress).HasMaxLength(400);
        builder.Property(e => e.BuyerEmail).HasMaxLength(150);
        builder.Property(e => e.BuyerPhone).HasMaxLength(20);
        builder.Property(e => e.BuyerCode).HasMaxLength(50);
        builder.Property(e => e.AdjustmentReason).HasMaxLength(500);

        builder.Property(e => e.SubmissionStatus).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(e => e.RowVersion).IsConcurrencyToken();

        // Unique ReferenceCode trong phạm vi cửa hàng (chặn trùng khi gửi SePay 409)
        builder.HasIndex(e => new { e.TenantId, e.ReferenceCode })
            .HasDatabaseName("UX_EInvoices_Tenant_ReferenceCode")
            .IsUnique()
            .HasFilter("NOT \"IsDeleted\"");

        builder.HasIndex(e => new { e.TenantId, e.OrderId })
            .HasDatabaseName("IX_EInvoices_Tenant_OrderId");

        // Ràng buộc 1 đơn hàng POS chỉ có tối đa 1 hóa đơn điện tử gốc chưa xóa (chống race condition)
        builder.HasIndex(e => new { e.TenantId, e.OrderId })
            .HasDatabaseName("UX_EInvoices_Tenant_OrderId_Original")
            .IsUnique()
            .HasFilter("\"OrderId\" IS NOT NULL AND \"Nature\" = 'Original' AND NOT \"IsDeleted\"");

        // Ràng buộc duy nhất (TenantId, InvoiceSymbol, InvoiceNumber) khi đã cấp số hóa đơn
        builder.HasIndex(e => new { e.TenantId, e.InvoiceSymbol, e.InvoiceNumber })
            .HasDatabaseName("UX_EInvoices_Tenant_Symbol_Number")
            .IsUnique()
            .HasFilter("\"InvoiceNumber\" IS NOT NULL AND NOT \"IsDeleted\"");

        builder.HasIndex(e => new { e.TenantId, e.InvoiceDate, e.SubmissionStatus })
            .HasDatabaseName("IX_EInvoices_Tenant_Date_Status");

        builder.HasIndex(e => e.OriginalInvoiceId)
            .HasDatabaseName("IX_EInvoices_OriginalInvoiceId");

        builder.HasOne(e => e.Branch)
            .WithMany()
            .HasForeignKey(e => e.BranchId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(e => e.Order)
            .WithMany()
            .HasForeignKey(e => e.OrderId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(e => e.OriginalInvoice)
            .WithMany(e => e.Adjustments)
            .HasForeignKey(e => e.OriginalInvoiceId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
