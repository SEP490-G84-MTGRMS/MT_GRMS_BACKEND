using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public sealed class MakeGoodsReceiptSupplierNullable : Migration
{
    public const string MigrationId = "20261207120000_MakeGoodsReceiptSupplierNullable";

    public const string UpSql = """
        ALTER TABLE IF EXISTS public."GoodsReceipts"
            ALTER COLUMN "SupplierId" DROP NOT NULL;
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(UpSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE IF EXISTS public."GoodsReceipts"
                ALTER COLUMN "SupplierId" SET NOT NULL;
            """);
    }
}
