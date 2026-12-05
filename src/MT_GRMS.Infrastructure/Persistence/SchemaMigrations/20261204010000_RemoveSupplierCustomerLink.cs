using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public class RemoveSupplierCustomerLink : Migration
{
    public const string MigrationId = "20261204010000_RemoveSupplierCustomerLink";

    // Chỉ bỏ ID liên kết trên NCC; không xóa hoặc cập nhật hồ sơ khách hàng.
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("""
            ALTER TABLE IF EXISTS public."Suppliers"
                DROP COLUMN IF EXISTS "LinkedCustomerId";
            """);

    // Khôi phục cột trống; các ID liên kết đã xóa chỉ có thể lấy lại từ bản sao lưu.
    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("""
            ALTER TABLE IF EXISTS public."Suppliers"
                ADD COLUMN IF NOT EXISTS "LinkedCustomerId" character varying(64) NULL;
            """);
}
