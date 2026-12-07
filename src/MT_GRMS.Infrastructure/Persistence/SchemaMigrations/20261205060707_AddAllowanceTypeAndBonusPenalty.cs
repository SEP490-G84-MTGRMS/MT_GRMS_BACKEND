using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public class AddAllowanceTypeAndBonusPenalty : Migration
{
    public const string MigrationId = "20261205060707_AddAllowanceTypeAndBonusPenalty";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE public."Payslips"
                ADD COLUMN IF NOT EXISTS "TotalBonus" numeric(18,2) NOT NULL DEFAULT 0.00,
                ADD COLUMN IF NOT EXISTS "TotalPenalty" numeric(18,2) NOT NULL DEFAULT 0.00;

            ALTER TABLE public."EmployeeSchedules"
                ADD COLUMN IF NOT EXISTS "BonusAmount" numeric(18,2) NOT NULL DEFAULT 0.00,
                ADD COLUMN IF NOT EXISTS "PenaltyAmount" numeric(18,2) NOT NULL DEFAULT 0.00,
                ADD COLUMN IF NOT EXISTS "AdjustmentsJson" text NULL;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE public."Payslips"
                DROP COLUMN IF EXISTS "TotalBonus",
                DROP COLUMN IF EXISTS "TotalPenalty";

            ALTER TABLE public."EmployeeSchedules"
                DROP COLUMN IF EXISTS "BonusAmount",
                DROP COLUMN IF EXISTS "PenaltyAmount",
                DROP COLUMN IF EXISTS "AdjustmentsJson";
            """);
    }
}
