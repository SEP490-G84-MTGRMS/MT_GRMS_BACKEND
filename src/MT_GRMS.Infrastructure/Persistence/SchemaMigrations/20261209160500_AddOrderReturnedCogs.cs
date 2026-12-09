using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public sealed class AddOrderReturnedCogs : Migration
{
    public const string MigrationId = "20261209160500_AddOrderReturnedCogs";

    public const string UpSql = """
        -- Lưu tổng giá vốn đích danh của hàng khách trả trên đúng phiếu đổi/trả (DT...) để hạch toán lãi/lỗ chuẩn theo ngày phát sinh
        ALTER TABLE IF EXISTS "Orders"
            ADD COLUMN IF NOT EXISTS "ReturnedCogs" numeric(18,2) NOT NULL DEFAULT 0.00;
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(UpSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE IF EXISTS "Orders"
                DROP COLUMN IF EXISTS "ReturnedCogs";
            """);
    }
}
