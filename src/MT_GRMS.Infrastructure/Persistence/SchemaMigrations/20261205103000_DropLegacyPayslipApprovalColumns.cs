using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public class DropLegacyPayslipApprovalColumns : Migration
{
    public const string MigrationId = "20261205103000_DropLegacyPayslipApprovalColumns";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE IF EXISTS public."Payslips"
                DROP COLUMN IF EXISTS "ApprovedBy",
                DROP COLUMN IF EXISTS "ApprovedAt";
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE IF EXISTS public."Payslips"
                ADD COLUMN IF NOT EXISTS "ApprovedBy" character varying(100) NULL,
                ADD COLUMN IF NOT EXISTS "ApprovedAt" timestamp without time zone NULL;
            """);
    }
}
