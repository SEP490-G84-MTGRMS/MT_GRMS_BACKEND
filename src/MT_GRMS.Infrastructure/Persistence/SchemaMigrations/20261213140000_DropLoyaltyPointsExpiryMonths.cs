using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

/// <summary>
/// Gỡ bỏ cột LoyaltyPointsExpiryMonths không còn sử dụng trên bảng Tenants
/// (hệ thống tích điểm không áp dụng cơ chế tự động hết hạn điểm theo tháng).
/// </summary>
[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public sealed class DropLoyaltyPointsExpiryMonths : Migration
{
    public const string MigrationId = "20261213140000_DropLoyaltyPointsExpiryMonths";

    public const string UpSql = """
        ALTER TABLE IF EXISTS public."Tenants"
            DROP COLUMN IF EXISTS "LoyaltyPointsExpiryMonths";
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(UpSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE IF EXISTS public."Tenants"
                ADD COLUMN IF NOT EXISTS "LoyaltyPointsExpiryMonths" integer NOT NULL DEFAULT 12;
            """);
    }
}
