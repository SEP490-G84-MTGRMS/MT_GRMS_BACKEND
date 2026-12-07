using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

/// <summary>
/// Xóa cột BusinessDate và các index liên quan trên bảng Orders và ShiftZReports
/// sau khi đã bỏ nghiệp vụ chốt doanh thu cuối ngày (EOD).
/// </summary>
[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public class DropOrderAndShiftBusinessDate : Migration
{
    public const string MigrationId = "20261207000000_DropOrderAndShiftBusinessDate";

    public const string UpSql = """
        DROP INDEX IF EXISTS public."IX_Orders_TenantId_BranchID_BusinessDate";
        DROP INDEX IF EXISTS public."IX_Orders_TenantId_BranchId_BusinessDate";
        DROP INDEX IF EXISTS public."IX_ShiftZReports_TenantId_BranchId_BusinessDate";
        ALTER TABLE IF EXISTS public."Orders"
            DROP COLUMN IF EXISTS "BusinessDate";
        ALTER TABLE IF EXISTS public."ShiftZReports"
            DROP COLUMN IF EXISTS "BusinessDate";
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(UpSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE IF EXISTS public."Orders"
                ADD COLUMN IF NOT EXISTS "BusinessDate" date NOT NULL DEFAULT CURRENT_DATE;
            ALTER TABLE IF EXISTS public."ShiftZReports"
                ADD COLUMN IF NOT EXISTS "BusinessDate" date NOT NULL DEFAULT CURRENT_DATE;
            """);
    }
}
