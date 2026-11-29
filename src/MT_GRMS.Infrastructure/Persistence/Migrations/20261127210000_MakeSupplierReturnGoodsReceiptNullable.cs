using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MT_GRMS.Infrastructure.Persistence;

#nullable disable

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

/// <summary>
/// Cho phép SupplierReturns.GoodsReceiptId nhận NULL để hỗ trợ đổi/trả trực tiếp tại quầy khi Sales NCC ghé (idempotent).
/// </summary>
[DbContext(typeof(AppDbContext))]
[Migration("20261127210000_MakeSupplierReturnGoodsReceiptNullable")]
public partial class MakeSupplierReturnGoodsReceiptNullable : Migration
{
    internal const string UpSql = """
        ALTER TABLE IF EXISTS "SupplierReturns"
          ALTER COLUMN "GoodsReceiptId" DROP NOT NULL;
        """;

    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- Không ép SET NOT NULL ngược lại nếu đã có chứng từ đổi/trả trực tiếp GoodsReceiptId IS NULL.
        """);
}

