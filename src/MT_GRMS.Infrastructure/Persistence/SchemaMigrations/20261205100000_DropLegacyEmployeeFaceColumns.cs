using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public class DropLegacyEmployeeFaceColumns : Migration
{
    public const string MigrationId = "20261205100000_DropLegacyEmployeeFaceColumns";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE IF EXISTS public."Employees"
                DROP COLUMN IF EXISTS "FaceDescriptor",
                DROP COLUMN IF EXISTS "FaceImageUrls",
                DROP COLUMN IF EXISTS "FaceRegisteredAt";
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE IF EXISTS public."Employees"
                ADD COLUMN IF NOT EXISTS "FaceDescriptor" text NULL,
                ADD COLUMN IF NOT EXISTS "FaceImageUrls" text NULL,
                ADD COLUMN IF NOT EXISTS "FaceRegisteredAt" timestamp without time zone NULL;
            """);
    }
}
