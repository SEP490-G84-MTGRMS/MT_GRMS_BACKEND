using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.Finance;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Finance;

public class FinanceAccountConfiguration : IEntityTypeConfiguration<FinanceAccount>
{
    public void Configure(EntityTypeBuilder<FinanceAccount> builder)
    {
        builder.ToTable("FinanceAccounts");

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
        builder.Property(a => a.Currency).HasMaxLength(3).HasDefaultValue("VND");
        builder.Property(a => a.SepayApiKeyEncrypted).HasMaxLength(4000);
        builder.Property(a => a.SepayWebhookSecret).HasMaxLength(200);
        builder.Property(a => a.SepayConnectionStatus).HasMaxLength(30).HasDefaultValue("NotConfigured");
        builder.Property(a => a.SepayLastError).HasMaxLength(500);

        builder.Property(a => a.RowVersion)
            .IsConcurrencyToken();

        builder.HasIndex(a => new { a.TenantId, a.BranchId });
        builder.HasIndex(a => new { a.TenantId, a.AccountType });
        builder.HasIndex(a => new { a.TenantId, a.BankCode, a.AccountNumber });
        builder.HasIndex(a => new { a.TenantId, a.BranchId, a.AccountType })
            .HasDatabaseName("IX_FinanceAccounts_OneActiveCashFundPerBranch")
            .IsUnique()
            .HasFilter("\"BranchId\" IS NOT NULL AND \"IsActive\" = TRUE AND NOT \"IsDeleted\" AND \"AccountType\" IN (1, 2)");
    }
}
