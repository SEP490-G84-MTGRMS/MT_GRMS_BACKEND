using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.Supplier;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Supplier;

public class SupplierConfiguration : IEntityTypeConfiguration<Domain.Entities.Supplier.Supplier>
{
    /// <summary>Khai báo chuyển kiểu enum, index và quan hệ; các ràng buộc trường được đặt bằng annotation trên Supplier.</summary>
    public void Configure(EntityTypeBuilder<Domain.Entities.Supplier.Supplier> builder)
    {
        // Tên bảng, khóa chính, Required và MaxLength nằm ngay trên entity Supplier.
        // Fluent API chỉ giữ phần chuyển kiểu, index và quan hệ giữa các bảng.
        builder.Property(x => x.Status).HasConversion<int>().IsRequired();

        builder.HasOne(s => s.Branch).WithMany().HasForeignKey(s => s.BranchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(s => new { s.TenantId, s.BranchId });

        // Indexes
        builder.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        builder.HasIndex(x => new { x.TenantId, x.Phone });
        builder.HasIndex(x => new { x.TenantId, x.BranchId, x.Phone }).IsUnique()
            .HasDatabaseName("IX_Suppliers_TenantId_BranchId_Phone_Active")
            .HasFilter("NOT \"IsDeleted\" AND \"BranchId\" IS NOT NULL");
        builder.HasIndex(x => new { x.TenantId, x.Status });

        // Relationships
        builder.HasMany(x => x.DebtHistories)
            .WithOne(a => a.Supplier)
            .HasForeignKey(a => a.SupplierId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
