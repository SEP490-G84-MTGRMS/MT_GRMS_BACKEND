using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Finance;

/// <summary>Cấu hình ánh xạ EF Core cho bảng FinanceAccounts (két quầy Till, két sắt Safe và tài khoản ngân hàng Bank).</summary>
public class FinanceAccountConfiguration : IEntityTypeConfiguration<FinanceAccount>
{
    /// <summary>Khai báo kiểu dữ liệu, chỉ mục ngân hàng và ràng buộc mỗi chi nhánh tối đa 1 két Till / 1 két Safe đang bật.</summary>
    public void Configure(EntityTypeBuilder<FinanceAccount> builder)
    {
        builder.ToTable("FinanceAccounts");

        builder.Property(a => a.TenantId)
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(a => a.AccountName)
            .HasMaxLength(150)
            .IsRequired();

        builder.Property(a => a.CurrentBalance)
            .HasColumnType("decimal(18,2)")
            .IsRequired();

        builder.Property(a => a.BankName)
            .HasMaxLength(100);

        builder.Property(a => a.AccountNumber)
            .HasMaxLength(50);

        builder.Property(a => a.AccountHolderName)
            .HasMaxLength(200);

        builder.Property(a => a.BankCode).HasMaxLength(30);
        builder.Property(a => a.SepayConnectionStatus)
            .HasConversion<string>()
            .HasMaxLength(30)
            .HasDefaultValue(SepayConnectionStatus.NotConfigured);
        builder.Property(a => a.SepayLastError).HasMaxLength(500);

        builder.Property(a => a.RowVersion)
            .IsConcurrencyToken();

        builder.HasIndex(a => new { a.TenantId, a.BranchId });
        builder.HasIndex(a => new { a.TenantId, a.AccountType });
        builder.HasIndex(a => new { a.TenantId, a.BankCode, a.AccountNumber });
        // Chỉ khóa 1:1 đối với Két sắt (Safe = 2) trên mỗi chi nhánh; Két quầy (Till = 1) cho phép 1..N két hoạt động song song
        builder.HasIndex(a => new { a.TenantId, a.BranchId, a.AccountType })
            .HasDatabaseName("IX_FinanceAccounts_OneActiveCashFundPerBranch")
            .IsUnique()
            .HasFilter("\"BranchId\" IS NOT NULL AND \"IsActive\" = TRUE AND NOT \"IsDeleted\" AND \"AccountType\" = 2");
    }
}
