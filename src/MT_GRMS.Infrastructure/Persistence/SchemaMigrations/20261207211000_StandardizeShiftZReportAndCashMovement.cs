using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MT_GRMS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration(MigrationId)]
public sealed class StandardizeShiftZReportAndCashMovement : Migration
{
    public const string MigrationId = "20261207211000_StandardizeShiftZReportAndCashMovement";

    public const string UpSql = """
        -- 1. Chuẩn hóa bảng ShiftZReports: thêm 4 cột tổng hợp, chuẩn hóa FK TillId -> FinanceAccounts, bỏ 8 cột thừa
        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'ShiftZReports') THEN
                ALTER TABLE public."ShiftZReports"
                    ADD COLUMN IF NOT EXISTS "TotalCashRefunds" numeric(18,2) NOT NULL DEFAULT 0,
                    ADD COLUMN IF NOT EXISTS "ReturnOrdersCount" integer NOT NULL DEFAULT 0,
                    ADD COLUMN IF NOT EXISTS "CashInCount" integer NOT NULL DEFAULT 0,
                    ADD COLUMN IF NOT EXISTS "CashOutCount" integer NOT NULL DEFAULT 0;

                -- Gộp DiscrepancyReason vào Notes trước khi xóa cột
                IF EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = 'ShiftZReports' AND column_name = 'DiscrepancyReason'
                ) THEN
                    UPDATE public."ShiftZReports"
                    SET "Notes" = CASE
                        WHEN "Notes" IS NULL OR btrim("Notes") = '' THEN left(btrim("DiscrepancyReason"), 1000)
                        WHEN position(btrim("DiscrepancyReason") in "Notes") > 0 THEN "Notes"
                        ELSE left("Notes" || ' | ' || btrim("DiscrepancyReason"), 1000)
                    END
                    WHERE "DiscrepancyReason" IS NOT NULL AND btrim("DiscrepancyReason") <> '';
                END IF;

                -- Backfill 4 cột đếm/tổng hợp từ ShiftCashMovements (Category: 6 = RETURN_REFUND, MovementType: 1 = IN, 2 = OUT, Status: 1 = Recorded)
                IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'ShiftCashMovements') THEN
                    WITH agg AS (
                        SELECT
                            m."ShiftId",
                            COUNT(*) FILTER (WHERE m."MovementType" = 1) AS cash_in_cnt,
                            COUNT(*) FILTER (WHERE m."MovementType" = 2 AND m."Category" <> 6) AS cash_out_cnt,
                            COUNT(*) FILTER (WHERE m."MovementType" = 2 AND m."Category" = 6) AS refund_cnt,
                            COALESCE(SUM(m."Amount") FILTER (WHERE m."MovementType" = 2 AND m."Category" = 6), 0) AS refund_sum
                        FROM public."ShiftCashMovements" m
                        WHERE NOT m."IsDeleted" AND m."Status" = 1
                        GROUP BY m."ShiftId"
                    )
                    UPDATE public."ShiftZReports" s
                    SET
                        "CashInCount" = agg.cash_in_cnt,
                        "CashOutCount" = agg.cash_out_cnt,
                        "ReturnOrdersCount" = agg.refund_cnt,
                        "TotalCashRefunds" = agg.refund_sum,
                        "TotalCashOut" = GREATEST(0, s."TotalCashOut" - agg.refund_sum)
                    FROM agg
                    WHERE s."Id" = agg."ShiftId"
                      AND s."TotalCashRefunds" = 0
                      AND s."ReturnOrdersCount" = 0;
                END IF;

                -- Backfill TillId sang FinanceAccounts.Id (AccountType = 1 là Till) cùng TenantId & BranchId
                IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'FinanceAccounts') THEN
                    UPDATE public."ShiftZReports" s
                    SET "TillId" = f."Id"
                    FROM public."FinanceAccounts" f
                    WHERE f."TenantId" = s."TenantId"
                      AND f."BranchId" = s."BranchId"
                      AND f."AccountType" = 1
                      AND NOT f."IsDeleted"
                      AND NOT EXISTS (
                          SELECT 1 FROM public."FinanceAccounts" cur WHERE cur."Id" = s."TillId"
                      );

                    -- Chỉ thêm FK nếu toàn bộ TillId đã khớp FinanceAccounts
                    IF NOT EXISTS (
                        SELECT 1 FROM pg_constraint WHERE conname = 'FK_ShiftZReports_FinanceAccounts_TillId'
                    ) AND NOT EXISTS (
                        SELECT 1 FROM public."ShiftZReports" s
                        WHERE NOT EXISTS (SELECT 1 FROM public."FinanceAccounts" f WHERE f."Id" = s."TillId")
                    ) THEN
                        ALTER TABLE public."ShiftZReports"
                            ADD CONSTRAINT "FK_ShiftZReports_FinanceAccounts_TillId"
                            FOREIGN KEY ("TillId") REFERENCES public."FinanceAccounts" ("Id") ON DELETE RESTRICT;
                    END IF;
                END IF;

                ALTER TABLE public."ShiftZReports"
                    DROP COLUMN IF EXISTS "ReceiverUserId",
                    DROP COLUMN IF EXISTS "OpeningFloatExpected",
                    DROP COLUMN IF EXISTS "OpeningDiscrepancy",
                    DROP COLUMN IF EXISTS "DiscrepancyReason",
                    DROP COLUMN IF EXISTS "ClosingVersion",
                    DROP COLUMN IF EXISTS "ClosingStartedByUserId",
                    DROP COLUMN IF EXISTS "ClosingStartedAtUtc",
                    DROP COLUMN IF EXISTS "SnapshotLocked";
            END IF;
        END $$;
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(UpSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Forward-only schema standardization migration.
    }
}
