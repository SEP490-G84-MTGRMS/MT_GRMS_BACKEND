using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.Finance;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Finance;

/// <summary>
/// Cấu hình Fluent API cho bảng trạng thái nộp kỳ kê khai thuế (TaxPeriodFilings).
/// </summary>
public class TaxPeriodFilingConfiguration : IEntityTypeConfiguration<TaxPeriodFiling>
{
    public void Configure(EntityTypeBuilder<TaxPeriodFiling> builder)
    {
        builder.ToTable("TaxPeriodFilings");

        builder.HasKey(e => e.Id);

        builder.Property(e => e.TenantId).HasMaxLength(50).IsRequired();
        builder.Property(e => e.Year).IsRequired();
        builder.Property(e => e.Quarter).IsRequired();
        builder.Property(e => e.Status).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(e => e.RowVersion).IsConcurrencyToken();

        builder.HasIndex(e => new { e.TenantId, e.Year, e.Quarter })
            .HasDatabaseName("UX_TaxPeriodFilings_Tenant_Year_Quarter")
            .IsUnique()
            .HasFilter("NOT \"IsDeleted\"");
    }
}
