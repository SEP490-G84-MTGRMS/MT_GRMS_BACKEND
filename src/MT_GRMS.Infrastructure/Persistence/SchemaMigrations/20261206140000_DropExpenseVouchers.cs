using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

/// <summary>
/// Xóa tận gốc bảng thừa ExpenseVouchers sau khi toàn bộ phân hệ (P&amp;L, Thuế, Bảng lương, SePay Webhook) đã hợp nhất về CashbookEntries.
/// </summary>
[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public class DropExpenseVouchers : Migration
{
    public const string MigrationId = "20261206140000_DropExpenseVouchers";

    public const string UpSql = """
        DROP TABLE IF EXISTS public."ExpenseVouchers" CASCADE;
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(UpSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Bảng thừa ExpenseVouchers không hỗ trợ khôi phục ngược.
    }
}
