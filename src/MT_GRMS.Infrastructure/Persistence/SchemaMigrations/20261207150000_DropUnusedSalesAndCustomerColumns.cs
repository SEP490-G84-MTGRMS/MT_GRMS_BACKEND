using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public sealed class DropUnusedSalesAndCustomerColumns : Migration
{
    public const string MigrationId = "20261207150000_DropUnusedSalesAndCustomerColumns";

    public const string UpSql = """
        DROP INDEX IF EXISTS public."IX_Orders_PaymentAccountId";

        ALTER TABLE IF EXISTS public."Orders"
            DROP COLUMN IF EXISTS "PaymentAccountId",
            DROP COLUMN IF EXISTS "FulfilledByCashierName",
            DROP COLUMN IF EXISTS "FulfilledAtUtc",
            DROP COLUMN IF EXISTS "ExpectedPickupDate";

        ALTER TABLE IF EXISTS public."PaymentTransactions"
            DROP COLUMN IF EXISTS "PaymentAccountId";

        ALTER TABLE IF EXISTS public."Customers"
            DROP COLUMN IF EXISTS "MembershipTier",
            DROP COLUMN IF EXISTS "Notes";
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(UpSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE IF EXISTS public."Orders"
                ADD COLUMN IF NOT EXISTS "PaymentAccountId" uuid NULL,
                ADD COLUMN IF NOT EXISTS "FulfilledByCashierName" character varying(150) NULL,
                ADD COLUMN IF NOT EXISTS "FulfilledAtUtc" timestamp without time zone NULL,
                ADD COLUMN IF NOT EXISTS "ExpectedPickupDate" timestamp without time zone NULL;

            ALTER TABLE IF EXISTS public."PaymentTransactions"
                ADD COLUMN IF NOT EXISTS "PaymentAccountId" uuid NULL;

            ALTER TABLE IF EXISTS public."Customers"
                ADD COLUMN IF NOT EXISTS "MembershipTier" character varying(30) NOT NULL DEFAULT 'Standard',
                ADD COLUMN IF NOT EXISTS "Notes" character varying(500) NULL;
            """);
    }
}
