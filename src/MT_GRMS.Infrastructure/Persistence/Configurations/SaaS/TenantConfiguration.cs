using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.SaaS;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.SaaS;

public class TenantConfiguration : IEntityTypeConfiguration<Tenant>
{
    public void Configure(EntityTypeBuilder<Tenant> builder)
    {
        builder.ToTable("Tenants");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("TenantID").HasMaxLength(50);

        builder.Property(x => x.Name).HasMaxLength(150).IsRequired();
        builder.Property(x => x.Subdomain).HasMaxLength(100).IsRequired();
        builder.Property(x => x.Code).HasMaxLength(30).IsRequired();
        builder.Property(x => x.TaxCode).HasMaxLength(50);
        builder.Property(x => x.TaxAuthorityName).HasMaxLength(200);
        builder.Property(x => x.TaxSignerName).HasMaxLength(150);
        builder.Property(x => x.DefaultInvoiceSymbol).HasMaxLength(10);
        builder.Property(x => x.TaxApprovedDate);
        builder.Property(x => x.Hotline).HasMaxLength(20);
        builder.Property(x => x.Address).HasMaxLength(255);
        builder.Property(x => x.City).HasMaxLength(100);
        builder.Property(x => x.Status).HasMaxLength(30).HasDefaultValue("ACTIVE");
        builder.Property(x => x.SubscriptionStatus).HasMaxLength(30).HasDefaultValue("NO_PLAN");
        builder.Property(x => x.WalletBalance).HasPrecision(18, 2).HasDefaultValue(0).IsConcurrencyToken();
        builder.Property(x => x.CurrentPlan).HasMaxLength(50);
        builder.Property(x => x.ExtraBranches).HasDefaultValue(0);
        builder.Property(x => x.HasStaffManagementAddon).HasDefaultValue(false);
        builder.Property(x => x.LockType).HasMaxLength(50);
        builder.Property(x => x.LockReason).HasMaxLength(500);
        builder.Property(x => x.LockedBy).HasMaxLength(100);
        builder.Property(x => x.SepayApiKeyEncrypted).HasMaxLength(4000);
        builder.Property(x => x.SepayWebhookSecret).HasMaxLength(200);
        builder.Property(x => x.CashOutApprovalThreshold).HasColumnType("decimal(18,2)");
        builder.Property(x => x.CashOutShiftTotalLimit).HasColumnType("decimal(18,2)");

        // Cấu hình tích điểm & tiêu điểm thành viên (gộp từ LoyaltySettings)
        builder.Property(x => x.LoyaltyIsEnabled).HasDefaultValue(true);
        builder.Property(x => x.LoyaltyEarningRateAmount).HasPrecision(18, 2).HasDefaultValue(10000.00m);
        builder.Property(x => x.LoyaltyEarningPoints).HasDefaultValue(1);
        builder.Property(x => x.LoyaltyRedemptionRatePoints).HasDefaultValue(1);
        builder.Property(x => x.LoyaltyRedemptionRateAmount).HasPrecision(18, 2).HasDefaultValue(1000.00m);
        builder.Property(x => x.LoyaltyMinRedemptionPoints).HasDefaultValue(20);
        builder.Property(x => x.LoyaltyPointsExpiryMonths).HasDefaultValue(12);
        builder.Property(x => x.LoyaltyMaxRedemptionPercent).HasDefaultValue(50);
        builder.Property(x => x.LoyaltyAllowPointsWithPromotions).HasDefaultValue(true);

        builder.HasIndex(x => x.Subdomain).IsUnique();
        builder.HasIndex(x => x.Code).IsUnique();

        builder.HasOne(x => x.SubscriptionPlan)
            .WithMany(p => p.Tenants)
            .HasPrincipalKey(p => p.PlanCode)
            .HasForeignKey(x => x.CurrentPlan)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
