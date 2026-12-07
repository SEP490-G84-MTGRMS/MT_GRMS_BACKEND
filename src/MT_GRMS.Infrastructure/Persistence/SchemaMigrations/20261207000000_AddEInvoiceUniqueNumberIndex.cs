using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

/// <summary>
/// Tạo partial unique index chống trùng lặp số hóa đơn (TenantId, InvoiceSymbol, InvoiceNumber) cho bản ghi chưa xóa mềm.
/// </summary>
[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public class AddEInvoiceUniqueNumberIndex : Migration
{
    public const string MigrationId = "20261207000000_AddEInvoiceUniqueNumberIndex";

    public const string UpSql = """
        CREATE UNIQUE INDEX IF NOT EXISTS "UX_EInvoices_Tenant_Symbol_Number"
            ON public."EInvoices" ("TenantId", "InvoiceSymbol", "InvoiceNumber")
            WHERE "InvoiceNumber" IS NOT NULL AND NOT "IsDeleted";
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(UpSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP INDEX IF EXISTS public."UX_EInvoices_Tenant_Symbol_Number";
            """);
    }
}
