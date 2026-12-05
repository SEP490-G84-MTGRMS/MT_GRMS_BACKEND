using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

/// <summary>
/// Dọn cột thừa PaymentAccountId trên bảng FinanceAccounts sau khi đã hợp nhất hoàn toàn
/// nhóm thông tin Ngân hàng / VietQR / SePay vào FinanceAccounts.
/// </summary>
[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public class DropFinanceAccountPaymentAccountId : Migration
{
    public const string MigrationId = "20261204180000_DropFinanceAccountPaymentAccountId";

    public const string UpSql = """
        ALTER TABLE IF EXISTS public."FinanceAccounts"
            DROP COLUMN IF EXISTS "PaymentAccountId";
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(UpSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE IF EXISTS public."FinanceAccounts"
                ADD COLUMN IF NOT EXISTS "PaymentAccountId" uuid NULL;
            """);
    }
}
