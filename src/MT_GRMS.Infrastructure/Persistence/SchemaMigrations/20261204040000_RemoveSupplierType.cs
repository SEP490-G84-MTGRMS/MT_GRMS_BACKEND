using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public class RemoveSupplierType : Migration
{
    public const string MigrationId = "20261204040000_RemoveSupplierType";

    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("ALTER TABLE public.\"Suppliers\" DROP COLUMN IF EXISTS \"SupplierType\";");

    // Khôi phục cấu trúc cột; phân loại cũ đã xóa không thể khôi phục tự động.
    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.AddColumn<int>(name: "SupplierType", table: "Suppliers", type: "integer", nullable: false, defaultValue: 1);
}
