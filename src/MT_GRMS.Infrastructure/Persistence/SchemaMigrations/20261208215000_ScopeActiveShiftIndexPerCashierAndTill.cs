using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public sealed class ScopeActiveShiftIndexPerCashierAndTill : Migration
{
    public const string MigrationId = "20261208215000_ScopeActiveShiftIndexPerCashierAndTill";

    public const string UpSql = """
        -- Chuyển ràng buộc 1 ca đang mở/chi nhánh sang 1 ca/nhân viên và 1 ca/két quầy
        DO $$
        BEGIN
            IF EXISTS (
                SELECT 1 FROM information_schema.tables
                WHERE table_schema = 'public' AND table_name = 'ShiftZReports'
            ) THEN
                DROP INDEX IF EXISTS public."IX_ShiftZReports_OneActiveShiftPerBranch";

                CREATE UNIQUE INDEX IF NOT EXISTS "IX_ShiftZReports_OneActiveShiftPerCashier"
                    ON public."ShiftZReports" ("TenantId", "BranchId", "CashierUserId")
                    WHERE "Status" IN (1, 3) AND NOT "IsDeleted";

                CREATE UNIQUE INDEX IF NOT EXISTS "IX_ShiftZReports_OneActiveShiftPerTill"
                    ON public."ShiftZReports" ("TenantId", "BranchId", "TillId")
                    WHERE "Status" IN (1, 3) AND NOT "IsDeleted";
            END IF;
        END $$;
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(UpSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP INDEX IF EXISTS public."IX_ShiftZReports_OneActiveShiftPerCashier";
            DROP INDEX IF EXISTS public."IX_ShiftZReports_OneActiveShiftPerTill";
            """);
    }
}
