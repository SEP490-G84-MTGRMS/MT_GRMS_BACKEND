using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MT_GRMS.Infrastructure.Persistence;

#nullable disable

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

/// <summary>
/// Bổ sung cột AllowedSupplierIdsJson trên bảng BranchProducts (idempotent).
/// </summary>
[DbContext(typeof(AppDbContext))]
[Migration("20261124120000_AddBranchProductAllowedSupplierIds")]
public partial class AddBranchProductAllowedSupplierIds : Migration
{
    internal const string UpSql = """
        ALTER TABLE IF EXISTS "BranchProducts"
          ADD COLUMN IF NOT EXISTS "AllowedSupplierIdsJson" text NULL;
        """;

    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE IF EXISTS "BranchProducts"
          DROP COLUMN IF EXISTS "AllowedSupplierIdsJson";
        """);
}

