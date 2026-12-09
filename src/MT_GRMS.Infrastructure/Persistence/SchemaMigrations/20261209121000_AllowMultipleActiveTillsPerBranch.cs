using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public sealed class AllowMultipleActiveTillsPerBranch : Migration
{
    public const string MigrationId = "20261209121000_AllowMultipleActiveTillsPerBranch";

    public const string UpSql = """
        -- Mở khóa cho phép 1 chi nhánh có nhiều Két quầy (AccountType = 1 / Till) hoạt động song song,
        -- chỉ giữ ràng buộc duy nhất 01 Két sắt (AccountType = 2 / Safe) hoạt động trên mỗi chi nhánh.
        DO $$
        BEGIN
            IF EXISTS (
                SELECT 1 FROM information_schema.tables
                WHERE table_schema = 'public' AND table_name = 'FinanceAccounts'
            ) THEN
                DROP INDEX IF EXISTS public."IX_FinanceAccounts_OneActiveCashFundPerBranch";

                CREATE UNIQUE INDEX IF NOT EXISTS "IX_FinanceAccounts_OneActiveCashFundPerBranch"
                    ON public."FinanceAccounts" ("TenantId", "BranchId", "AccountType")
                    WHERE "BranchId" IS NOT NULL AND "IsActive" = TRUE AND NOT "IsDeleted" AND "AccountType" = 2;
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
            DROP INDEX IF EXISTS public."IX_FinanceAccounts_OneActiveCashFundPerBranch";
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_FinanceAccounts_OneActiveCashFundPerBranch"
                ON public."FinanceAccounts" ("TenantId", "BranchId", "AccountType")
                WHERE "BranchId" IS NOT NULL AND "IsActive" = TRUE AND NOT "IsDeleted" AND "AccountType" IN (1, 2);
            """);
    }
}
