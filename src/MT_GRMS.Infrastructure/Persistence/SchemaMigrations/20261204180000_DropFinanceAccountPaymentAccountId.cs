using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

/// <summary>
/// Dọn các cột thừa (PaymentAccountId, Currency) trên bảng FinanceAccounts sau khi đã hợp nhất
/// thông tin Ngân hàng / VietQR / SePay và chuẩn hóa toàn hệ thống dùng đơn vị VNĐ.
/// </summary>
[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public class DropFinanceAccountPaymentAccountId : Migration
{
    public const string MigrationId = "20261204180000_DropFinanceAccountPaymentAccountId";

    public const string UpSql = """
        ALTER TABLE IF EXISTS public."FinanceAccounts"
            DROP COLUMN IF EXISTS "PaymentAccountId",
            DROP COLUMN IF EXISTS "Currency";
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(UpSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE IF EXISTS public."FinanceAccounts"
                ADD COLUMN IF NOT EXISTS "PaymentAccountId" uuid NULL,
                ADD COLUMN IF NOT EXISTS "Currency" character varying(3) NOT NULL DEFAULT 'VND';
            """);
    }
}
