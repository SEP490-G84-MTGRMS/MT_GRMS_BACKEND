using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

/// <summary>
/// Gọt gọn cột TaxTreatment (enum 7 giá trị dư thừa) trên bảng CashbookEntries thành cờ boolean IsTaxApplicable:
/// - Thêm cột IsTaxApplicable (boolean NOT NULL DEFAULT false).
/// - Backfill dữ liệu cũ: TaxTreatment IN (1 = TaxableRevenue, 3 = DeductibleExpense) -> true, còn lại -> false.
/// - Gỡ chỉ mục và cột TaxTreatment cũ, tạo chỉ mục mới trên (TenantId, IsTaxApplicable, OccurredAtUtc).
/// </summary>
[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public class SimplifyCashbookTaxToBool : Migration
{
    public const string MigrationId = "20261205000000_SimplifyCashbookTaxToBool";

    public const string UpSql = """
        ALTER TABLE IF EXISTS public."CashbookEntries"
            ADD COLUMN IF NOT EXISTS "IsTaxApplicable" boolean NOT NULL DEFAULT false;

        DO $$
        BEGIN
            IF EXISTS (
                SELECT 1
                FROM information_schema.columns
                WHERE table_schema = 'public'
                  AND table_name = 'CashbookEntries'
                  AND column_name = 'TaxTreatment'
            ) THEN
                UPDATE public."CashbookEntries"
                SET "IsTaxApplicable" = ("TaxTreatment" IN (1, 3));

                DROP INDEX IF EXISTS public."IX_CashbookEntries_TenantId_TaxTreatment_OccurredAtUtc";

                ALTER TABLE public."CashbookEntries"
                    DROP COLUMN "TaxTreatment";
            END IF;
        END $$;

        CREATE INDEX IF NOT EXISTS "IX_CashbookEntries_TenantId_IsTaxApplicable_OccurredAtUtc"
            ON public."CashbookEntries" ("TenantId", "IsTaxApplicable", "OccurredAtUtc");
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(UpSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE IF EXISTS public."CashbookEntries"
                ADD COLUMN IF NOT EXISTS "TaxTreatment" integer NOT NULL DEFAULT 0;

            DROP INDEX IF EXISTS public."IX_CashbookEntries_TenantId_IsTaxApplicable_OccurredAtUtc";

            CREATE INDEX IF NOT EXISTS "IX_CashbookEntries_TenantId_TaxTreatment_OccurredAtUtc"
                ON public."CashbookEntries" ("TenantId", "TaxTreatment", "OccurredAtUtc");

            ALTER TABLE IF EXISTS public."CashbookEntries"
                DROP COLUMN IF EXISTS "IsTaxApplicable";
            """);
    }
}
