using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public class RemoveSupplierFinancialFields : Migration
{
    public const string MigrationId = "20261204000000_RemoveSupplierFinancialFields";

    // Reconcile legacy balances before applying this migration. Never discard an
    // opening balance that has not yet been recorded in the supplier ledger.
    public const string UpSql = """
        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM information_schema.columns
                WHERE table_schema = 'public' AND table_name = 'Suppliers' AND column_name = 'CurrentDebt') THEN
                IF EXISTS (
                    SELECT 1 FROM public."Suppliers" s
                    WHERE NOT s."IsDeleted" AND s."CurrentDebt" <> COALESCE((
                        SELECT SUM(h."Amount" * h."Direction")
                        FROM public."SupplierDebtHistories" h
                        WHERE h."SupplierId" = s."Id" AND h."TenantId" = s."TenantId" AND NOT h."IsDeleted"
                    ), 0)
                ) THEN
                    RAISE EXCEPTION 'Reconcile supplier balances with SupplierDebtHistories before removing CurrentDebt.';
                END IF;
            END IF;
        END $$;

        ALTER TABLE IF EXISTS public."Suppliers"
            DROP COLUMN IF EXISTS "PaymentTermDays",
            DROP COLUMN IF EXISTS "CreditLimit",
            DROP COLUMN IF EXISTS "CurrentDebt",
            DROP COLUMN IF EXISTS "OverdueDebt",
            DROP COLUMN IF EXISTS "Rating";
        """;

    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("Restore removed supplier configuration from a database backup.");
}
