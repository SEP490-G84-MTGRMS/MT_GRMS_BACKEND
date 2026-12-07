using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MT_GRMS.Domain.Entities.Finance;

namespace MT_GRMS.Infrastructure.Persistence.Configurations.Finance;

/// <summary>
/// Cấu hình Fluent API và ràng buộc chỉ mục cho bảng Sổ quỹ CashbookEntries.
/// </summary>
public class CashbookEntryConfiguration : IEntityTypeConfiguration<CashbookEntry>
{
    public void Configure(EntityTypeBuilder<CashbookEntry> builder)
    {
        builder.ToTable("CashbookEntries");

        builder.Property(e => e.TenantId)
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(e => e.EntryCode)
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(e => e.Amount)
            .HasColumnType("decimal(18,2)")
            .IsRequired();

        builder.Property(e => e.BalanceAfter)
            .HasColumnType("decimal(18,2)")
            .IsRequired();

        builder.Property(e => e.SourceType)
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(e => e.CategoryCode)
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(e => e.CategoryName)
            .HasMaxLength(120);

        builder.Property(e => e.CounterpartyType)
            .HasConversion<string>()
            .HasMaxLength(30);

        builder.Property(e => e.CounterpartyName)
            .HasMaxLength(200);

        builder.Property(e => e.ReferenceCode)
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(e => e.Description)
            .HasMaxLength(500)
            .IsRequired();

        // Khóa ngoại chuẩn 3NF trỏ tới tài khoản quỹ (không xóa cascade để bảo toàn lịch sử sổ quỹ)
        builder.HasOne(e => e.Account)
            .WithMany()
            .HasForeignKey(e => e.AccountId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(e => new { e.TenantId, e.AccountId, e.OccurredAtUtc });
        builder.HasIndex(e => new { e.TenantId, e.SourceType, e.SourceId });
        builder.HasIndex(e => new { e.TenantId, e.IsTaxApplicable, e.OccurredAtUtc });

        // Đảm bảo mã phiếu là duy nhất trong phạm vi cửa hàng
        builder.HasIndex(e => new { e.TenantId, e.EntryCode })
            .HasDatabaseName("UX_CashbookEntries_Tenant_EntryCode")
            .IsUnique()
            .HasFilter("NOT \"IsDeleted\"");

        // Đảm bảo mỗi OperationId chuyển quỹ chỉ có tối đa 1 vế Payment và 1 vế Receipt
        builder.HasIndex(e => new { e.TenantId, e.OperationId, e.EntryType })
            .HasDatabaseName("UX_CashbookEntries_OperationLeg")
            .IsUnique()
            .HasFilter("\"OperationId\" IS NOT NULL AND NOT \"IsDeleted\"");

        // Tăng tốc truy vấn dòng tiền theo ca POS
        builder.HasIndex(e => new { e.TenantId, e.ShiftId })
            .HasFilter("\"ShiftId\" IS NOT NULL");
    }
}
