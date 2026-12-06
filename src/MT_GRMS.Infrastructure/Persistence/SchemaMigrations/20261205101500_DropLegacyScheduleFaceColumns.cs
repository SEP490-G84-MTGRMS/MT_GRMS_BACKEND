using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public class DropLegacyScheduleFaceColumns : Migration
{
    public const string MigrationId = "20261205101500_DropLegacyScheduleFaceColumns";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE IF EXISTS public."EmployeeSchedules"
                DROP COLUMN IF EXISTS "CheckInFaceImageUrl",
                DROP COLUMN IF EXISTS "FaceMatchScore",
                DROP COLUMN IF EXISTS "CheckOutFaceImageUrl";
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE IF EXISTS public."EmployeeSchedules"
                ADD COLUMN IF NOT EXISTS "CheckInFaceImageUrl" character varying(255) NULL,
                ADD COLUMN IF NOT EXISTS "FaceMatchScore" numeric(5,2) NULL,
                ADD COLUMN IF NOT EXISTS "CheckOutFaceImageUrl" character varying(255) NULL;
            """);
    }
}
